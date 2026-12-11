import { argon2idAsync } from "@noble/hashes/argon2.js";

/**
 * Locked text: a page or pad note whose body is encrypted with a password. The password never leaves the device; the server and the
 * desktop's backend only ever hold the envelope below, in the field that normally holds the text.
 *
 *   chaos-lock:1:<m>:<t>:<p>:<salt>:<nonce>:<ciphertext>
 *
 * The key is Argon2id (memory m KiB, t passes, p lanes, 32 bytes) over the NFKC-normalised password and the salt; the text is encrypted
 * with AES-256-GCM, and the header (version, Argon2 settings, salt) is authenticated, so changing any of it fails the check. The three
 * binary fields are base64url. A new envelope version is a new number, so old text stays readable.
 */
const prefix = "chaos-lock:";
const version = "1";

/** What new locks use. Stored in each envelope, so these can be raised later without breaking old text. */
export const lockSettings = { m: 32 * 1024, t: 3, p: 1 };
/** What an envelope may ask for, so a hostile one cannot make the device allocate gigabytes. */
const limits = { maxMemory: 256 * 1024, maxPasses: 10, maxLanes: 4 };
export const minPasswordLength = 10;

export type LockFailure = "wrong-password" | "damaged" | "unsupported";

export class LockError extends Error {
  constructor(
    readonly reason: LockFailure,
    message: string,
  ) {
    super(message);
    this.name = "LockError";
  }
}

/** A derived key plus the header it belongs to; saving again reuses it with a fresh nonce, so editing does not re-run Argon2. */
export type LockKey = { header: string; key: CryptoKey };

export const isLocked = (text: string | null | undefined): boolean => typeof text === "string" && text.startsWith(prefix);

/** Why a password is not acceptable for a new lock, or null. There is no recovery, so it has to be a real passphrase. */
export function passwordProblem(password: string): string | null {
  return Array.from(password).length < minPasswordLength ? `Use at least ${minPasswordLength} characters.` : null;
}

const encoder = new TextEncoder();
const decoder = new TextDecoder("utf-8", { fatal: true });

function toBase64Url(bytes: Uint8Array): string {
  let text = "";
  for (const byte of bytes) text += String.fromCharCode(byte);
  return btoa(text).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
}

function fromBase64Url(value: string): Uint8Array {
  if (!/^[A-Za-z0-9_-]*$/.test(value)) throw new LockError("damaged", "This locked text is damaged.");
  const padded = value
    .replaceAll("-", "+")
    .replaceAll("_", "/")
    .padEnd(Math.ceil(value.length / 4) * 4, "=");
  const text = atob(padded);
  return Uint8Array.from(text, (char) => char.charCodeAt(0));
}

const subtle = (): SubtleCrypto => {
  const api = globalThis.crypto?.subtle;
  if (!api) throw new LockError("unsupported", "This browser cannot encrypt here. Use a secure (https) page.");
  return api;
};

async function deriveKey(password: string, salt: Uint8Array, m: number, t: number, p: number): Promise<CryptoKey> {
  const raw = await argon2idAsync(password.normalize("NFKC"), salt, { m, t, p, dkLen: 32, asyncTick: 20 });
  return subtle().importKey("raw", raw as BufferSource, "AES-GCM", false, ["encrypt", "decrypt"]);
}

const headerOf = (m: number, t: number, p: number, salt: Uint8Array) => `${prefix}${version}:${m}:${t}:${p}:${toBase64Url(salt)}`;

/** Encrypts the text under a new salt. The returned key lets later edits be sealed without asking for the password again. */
export async function lock(text: string, password: string): Promise<{ envelope: string; key: LockKey }> {
  const problem = passwordProblem(password);
  if (problem) throw new LockError("unsupported", problem);
  const salt = crypto.getRandomValues(new Uint8Array(16));
  const { m, t, p } = lockSettings;
  const key = { header: headerOf(m, t, p, salt), key: await deriveKey(password, salt, m, t, p) };
  return { envelope: await seal(text, key), key };
}

/** Encrypts new text with an already derived key and a fresh random nonce. */
export async function seal(text: string, { header, key }: LockKey): Promise<string> {
  const nonce = crypto.getRandomValues(new Uint8Array(12));
  const data = await subtle().encrypt(
    { name: "AES-GCM", iv: nonce as BufferSource, additionalData: encoder.encode(header) as BufferSource },
    key,
    encoder.encode(text) as BufferSource,
  );
  return `${header}:${toBase64Url(nonce)}:${toBase64Url(new Uint8Array(data))}`;
}

/** Decrypts an envelope. A wrong password and tampered text both fail the check, and the error says which of those it is likely to be. */
export async function unlock(envelope: string, password: string): Promise<{ text: string; key: LockKey }> {
  const parts = envelope.trim().split(":");
  // chaos-lock : 1 : m : t : p : salt : nonce : ciphertext
  if (parts.length !== 8 || `${parts[0]}:` !== prefix) throw new LockError("damaged", "This locked text is damaged.");
  if (parts[1] !== version) throw new LockError("unsupported", "This was locked by a newer version of Chaos. Update the app to open it.");
  const [m, t, p] = [Number(parts[2]), Number(parts[3]), Number(parts[4])];
  if (
    ![m, t, p].every(Number.isInteger) ||
    m < 8 * p ||
    m > limits.maxMemory ||
    t < 1 ||
    t > limits.maxPasses ||
    p < 1 ||
    p > limits.maxLanes
  )
    throw new LockError("damaged", "This locked text is damaged.");

  const salt = fromBase64Url(parts[5]);
  const nonce = fromBase64Url(parts[6]);
  const data = fromBase64Url(parts[7]);
  if (salt.length < 8 || nonce.length !== 12 || data.length < 16) throw new LockError("damaged", "This locked text is damaged.");

  const header = headerOf(m, t, p, salt);
  const key = await deriveKey(password, salt, m, t, p);
  try {
    const plain = await subtle().decrypt(
      { name: "AES-GCM", iv: nonce as BufferSource, additionalData: encoder.encode(header) as BufferSource },
      key,
      data as BufferSource,
    );
    return { text: decoder.decode(plain), key: { header, key } };
  } catch {
    throw new LockError("wrong-password", "That password does not open this.");
  }
}
