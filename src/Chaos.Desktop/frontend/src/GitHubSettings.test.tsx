import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import { gitHubRpc, type GitHubStatusResponse, type GitHubAddRequest } from "#neoastra";
const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, {
  window: { value: dom.window, configurable: true },
  document: { value: dom.window.document, configurable: true },
  navigator: { value: dom.window.navigator, configurable: true },
  HTMLElement: { value: dom.window.HTMLElement, configurable: true },
  getComputedStyle: { value: dom.window.getComputedStyle.bind(dom.window), configurable: true },
});
const { render, screen, waitFor, cleanup, within } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { fakeActivity } = await import("./activityTestApi");
const { configureActivity } = await import("./activity");
const { GitHubSettings } = await import("./GitHubSettings");
const disconnected: GitHubStatusResponse = {
  ok: true,
  connection: null,
  sync: null,
  repositories: [],
  targets: [{ id: "inbox", name: "Inbox", sections: [] }],
  error: null,
  isOwner: true,
  spaceId: null,
  spaceName: null,
  memberCount: 1,
  syncIntervalMinutes: 5,
};
const connected: GitHubStatusResponse = {
  ...disconnected,
  connection: {
    id: "c1",
    version: "1",
    accountId: "3000000000",
    accountLogin: "person",
    state: "Active",
    postDiaryByDefault: true,
    createLabelsForTags: false,
    runnerDeviceName: "Desktop",
    isRunner: true,
  },
};
const remote = {
  repositoryId: "4000000000",
  owner: "person",
  name: "repo",
  fullName: "person/repo",
  isPrivate: true,
  hasIssues: true,
  alreadyAdded: false,
};

test("opening GitHub settings reads local status without discovery or connecting", async () => {
  let connects = 0,
    discoveries = 0;
  const api = {
    ...gitHubRpc,
    status: async () => disconnected,
    connect: async () => {
      connects++;
      return { ok: true, error: null };
    },
    listRepositories: async () => {
      discoveries++;
      return { ok: true, repositories: [], nextCursor: null, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  try {
    await screen.findByRole("button", { name: "Connect using GitHub CLI" });
    assert.equal(connects, 0);
    assert.equal(discoveries, 0);
    assert.match(screen.getByText(/gh auth login/).textContent!, /github.com/);
  } finally {
    cleanup();
  }
});

test("Connect reports a setup error and can be retried", async () => {
  let status = disconnected,
    attempts = 0;
  const api = {
    ...gitHubRpc,
    status: async () => status,
    connect: async () => {
      if (++attempts === 1)
        return {
          ok: false,
          error: { kind: "githubCliUnavailable", message: "Install GitHub CLI first.", fields: [], correlationId: "id" },
        };
      status = connected;
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Connect using GitHub CLI" }));
    await screen.findByText("Install GitHub CLI first.");
    await user.click(screen.getByRole("button", { name: "Connect using GitHub CLI" }));
    await screen.findByText("@person");
    assert.equal(attempts, 2);
  } finally {
    cleanup();
  }
});

test("browsing and adding a repository sends filters and string identity", async () => {
  const added: GitHubAddRequest[] = [];
  const api = {
    ...gitHubRpc,
    status: async () => connected,
    listRepositories: async () => ({ ok: true, repositories: [remote], nextCursor: null, error: null }),
    addRepository: async (request: GitHubAddRequest) => {
      added.push(request);
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Browse repositories" }));
    await user.click(await screen.findByRole("button", { name: "Choose" }));
    const filters = screen.getByRole("group", { name: "Sync filters" });
    const destination = screen.getByRole("group", { name: "Task destination" });
    assert.ok(within(filters).getByLabelText("Labels (comma separated)"));
    assert.ok(within(filters).getByLabelText("Only issues without a milestone"));
    assert.ok(within(destination).getByLabelText("Destination"));
    assert.ok(within(destination).getByLabelText("Section"));
    assert.equal((within(destination).getByLabelText("Task category") as HTMLSelectElement).value, "Personal");
    assert.ok(within(destination).getByLabelText("Use milestones as projects"));
    await user.type(within(filters).getByLabelText("Labels (comma separated)"), "bug, urgent");
    await user.selectOptions(screen.getByLabelText("Assigned to"), "me");
    await user.selectOptions(within(destination).getByLabelText("Task category"), "Work");
    await user.click(screen.getByRole("button", { name: "Save repository" }));
    await waitFor(() => assert.equal(added.length, 1));
    assert.equal(added[0].repositoryId, "4000000000");
    assert.equal(added[0].targetContainerId, "inbox");
    assert.deepEqual(added[0].filter.labels, ["bug", "urgent"]);
    assert.equal(added[0].filter.assignee, "me");
    assert.equal(added[0].taskCategory, "Work");
  } finally {
    cleanup();
  }
});

const teamSpace = "11111111-1111-4111-8111-111111111111";

test("a private repository in a shared space with other members is added only after the owner confirms", async () => {
  const added: GitHubAddRequest[] = [];
  const sharedStatus: GitHubStatusResponse = { ...connected, isOwner: true, spaceId: teamSpace, spaceName: "Team", memberCount: 3 };
  const api = {
    ...gitHubRpc,
    status: async () => sharedStatus,
    listRepositories: async () => ({ ok: true, repositories: [remote], nextCursor: null, error: null }),
    addRepository: async (request: GitHubAddRequest) => {
      added.push(request);
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} spaceId={teamSpace} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    assert.ok(await screen.findByText(/Members need no GitHub setup; owners alone manage the connection/));
    await user.click(screen.getByRole("button", { name: "Browse repositories" }));
    await user.click(await screen.findByRole("button", { name: "Choose" }));
    await user.click(screen.getByRole("button", { name: "Save repository" }));
    const warning = await screen.findByRole("alertdialog", { name: "Add a private repository?" });
    assert.match(
      warning.textContent ?? "",
      /Everyone in Team will see issues from person\/repo, including people without access to it on GitHub\./,
    );
    assert.equal(added.length, 0);
    await user.click(within(warning).getByRole("button", { name: "Add private repository" }));
    await waitFor(() => assert.equal(added.length, 1));
  } finally {
    cleanup();
  }
});

test("a private repository for an owner alone is added without a warning", async () => {
  const added: GitHubAddRequest[] = [];
  const api = {
    ...gitHubRpc,
    status: async () => ({ ...connected, isOwner: true, spaceId: teamSpace, spaceName: "Team", memberCount: 1 }),
    listRepositories: async () => ({ ok: true, repositories: [remote], nextCursor: null, error: null }),
    addRepository: async (request: GitHubAddRequest) => {
      added.push(request);
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} spaceId={teamSpace} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Browse repositories" }));
    await user.click(await screen.findByRole("button", { name: "Choose" }));
    await user.click(screen.getByRole("button", { name: "Save repository" }));
    await waitFor(() => assert.equal(added.length, 1));
    assert.equal(screen.queryByRole("alertdialog", { name: "Add a private repository?" }), null);
  } finally {
    cleanup();
  }
});

test("a member who is not an owner sees the space's connection read-only", async () => {
  const api = {
    ...gitHubRpc,
    status: async () => ({
      ...connected,
      repositories: [repository],
      isOwner: false,
      spaceId: teamSpace,
      spaceName: "Team",
      memberCount: 3,
    }),
  };
  render(<GitHubSettings api={api} spaceId={teamSpace} />);
  try {
    const panel = await screen.findByRole("region", { name: "GitHub connection (read-only)" });
    assert.match(panel.textContent ?? "", /Connected as @person\. Only owners of Team manage its GitHub connection\./);
    assert.ok(within(panel).getByText("person/repo"));
    assert.equal(screen.queryByRole("button", { name: "Disconnect" }), null);
    assert.equal(screen.queryByRole("button", { name: "Run GitHub sync on this device" }), null);
    assert.equal(screen.queryByRole("button", { name: "Sync now" }), null);
  } finally {
    cleanup();
  }
});

test("disconnect requires confirmation and explains the preserved CLI login", async () => {
  let status = connected,
    calls = 0;
  const api = {
    ...gitHubRpc,
    status: async () => status,
    disconnect: async () => {
      calls++;
      status = disconnected;
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Disconnect" }));
    assert.equal(calls, 0);
    assert.match(screen.getByRole("alertdialog").textContent!, /CLI remains signed in/);
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    assert.equal(calls, 0);
    await user.click(screen.getByRole("button", { name: "Disconnect" }));
    await user.click(screen.getByRole("button", { name: "Confirm disconnect" }));
    await screen.findByRole("button", { name: "Connect using GitHub CLI" });
    assert.equal(calls, 1);
  } finally {
    cleanup();
  }
});

test("a lost connection response retries the same operation ID", async () => {
  const operations: string[] = [];
  let status = disconnected;
  const api = {
    ...gitHubRpc,
    status: async () => status,
    connect: async (request: { operationId: string }) => {
      operations.push(request.operationId);
      if (operations.length === 1) throw new Error("Response lost. Retry the same change.");
      status = connected;
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Connect using GitHub CLI" }));
    await screen.findByText("Response lost. Retry the same change.");
    await user.click(screen.getByRole("button", { name: "Connect using GitHub CLI" }));
    await screen.findByText("@person");
    assert.equal(operations.length, 2);
    assert.equal(operations[0], operations[1]);
  } finally {
    cleanup();
  }
});

const repository = {
  id: "r1",
  version: "1",
  repositoryId: "4000000000",
  fullName: "person/repo",
  state: "Active",
  targetContainerId: "inbox",
  targetSectionId: null,
  filter: { labels: [], labelMode: "any", assignee: "any", milestones: [], noMilestone: false, includeClosedDays: 0 },
  milestonesAsProjects: false,
  taskCategory: "Work",
  isPrivate: false,
};
const idleSync = {
  running: false,
  startedAtUtc: null,
  finishedAtUtc: null,
  created: null,
  updated: null,
  commentChanges: null,
  conflicts: null,
  morePages: false,
  error: null,
  currentRepositoryId: null,
};

test("the repository being synced shows a Syncing indicator while a pass runs", async () => {
  const api = {
    ...gitHubRpc,
    status: async () => ({
      ...connected,
      repositories: [repository],
      sync: { ...idleSync, running: true, currentRepositoryId: repository.id },
    }),
  };
  render(<GitHubSettings api={api} />);
  try {
    const row = (await screen.findByText(repository.fullName)).closest("[data-syncing]");
    assert.ok(row);
    assert.ok(within(row as HTMLElement).getByRole("status"));
  } finally {
    cleanup();
  }
});

test("editing a repository shows its category and saves a new selection", async () => {
  const updates: Array<{ taskCategory: string | null }> = [];
  const api = {
    ...gitHubRpc,
    status: async () => ({ ...connected, repositories: [repository] }),
    updateRepository: async (request: { taskCategory: string | null }) => {
      updates.push(request);
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Edit repository" }));
    const category = screen.getByLabelText("Task category") as HTMLSelectElement;
    assert.equal(category.value, "Work");
    await user.selectOptions(category, "Personal");
    await user.click(screen.getByRole("button", { name: "Save repository" }));
    await waitFor(() => assert.equal(updates[0]?.taskCategory, "Personal"));
  } finally {
    cleanup();
  }
});

test("editing a repository saves comma-separated milestone numbers and blocks invalid ones", async () => {
  const updates: Array<{ filter: { milestones: ReadonlyArray<string> } }> = [];
  const api = {
    ...gitHubRpc,
    status: async () => ({ ...connected, repositories: [repository] }),
    updateRepository: async (request: { filter: { milestones: ReadonlyArray<string> } }) => {
      updates.push(request);
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Edit repository" }));
    const field = screen.getByLabelText("Milestone numbers (comma separated, optional)");
    await user.type(field, "3, x");
    assert.equal((screen.getByRole("button", { name: "Save repository" }) as HTMLButtonElement).disabled, true);
    await user.clear(field);
    await user.type(field, "3, 5");
    await user.click(screen.getByRole("button", { name: "Save repository" }));
    await waitFor(() => assert.deepEqual(updates[0]?.filter.milestones, ["3", "5"]));
  } finally {
    cleanup();
  }
});

test("Sync now returns immediately, follows the pushed job state and refreshes views after completion", async () => {
  const feed = fakeActivity();
  configureActivity(feed.api);
  let sync = idleSync as NonNullable<GitHubStatusResponse["sync"]>;
  let starts = 0,
    refreshes = 0;
  const api = {
    ...gitHubRpc,
    status: async () => ({ ...connected, repositories: [repository], sync }),
    syncNow: async () => {
      starts++;
      sync = { ...idleSync, running: true, startedAtUtc: "2026-11-12T09:00:00Z" };
      return { ok: true, sync, error: null };
    },
  };
  render(
    <GitHubSettings
      api={api}
      onSynced={() => {
        refreshes++;
      }}
    />,
  );
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Sync now" }));
    await screen.findByText("Fetching GitHub issues and comments…");
    assert.equal(starts, 1);
    assert.equal((screen.getByRole("button", { name: "Disconnect" }) as HTMLButtonElement).disabled, true);
    await waitFor(() => assert.equal(feed.subscribed, true));
    feed.setJobs([{ job: "github.sync", running: true, lastRunId: "r1" }]);
    feed.emit();
    await waitFor(() => assert.equal(feed.calls.jobs >= 2, true));
    sync = {
      ...idleSync,
      startedAtUtc: "2026-11-12T09:00:00Z",
      finishedAtUtc: "2026-11-12T09:00:01Z",
      created: 2,
      updated: 1,
      commentChanges: 3,
      conflicts: 0,
      morePages: true,
    };
    feed.setJobs([{ job: "github.sync", running: false, lastRunId: "r1", lastOutcome: "ok" }]);
    feed.emit();
    await screen.findByText(/Imported 2 tasks; updated 1 task; 3 comment changes/);
    await screen.findByRole("button", { name: "Continue sync" });
    await waitFor(() => assert.equal(refreshes, 1));
    assert.match(screen.getByText(/Actions on linked tasks sync/).textContent!, /newest 100 comments/);
  } finally {
    cleanup();
    configureActivity();
  }
});

test("repository Sync uses its subscription ID and surfaces an account error with a fix", async () => {
  const requests: string[] = [];
  let state: GitHubStatusResponse = { ...connected, repositories: [repository], sync: idleSync };
  const api = {
    ...gitHubRpc,
    status: async () => state,
    syncNow: async (request: { repositoryId: string | null }) => {
      requests.push(request.repositoryId!);
      state = {
        ...state,
        connection: { ...connected.connection!, state: "NeedsSignIn" },
        sync: {
          ...idleSync,
          startedAtUtc: "2026-11-12T09:00:00Z",
          finishedAtUtc: "2026-11-12T09:00:01Z",
          error: { kind: "githubAccountMismatch", message: "Sign in to the connected account again.", fields: [], correlationId: "id" },
        },
      };
      return { ok: true, sync: state.sync, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  const user = userEvent.setup({ document: dom.window.document });
  try {
    await user.click(await screen.findByRole("button", { name: "Sync person/repo" }));
    await screen.findByText(/Sign in to the connected account again/);
    assert.deepEqual(requests, ["r1"]);
    assert.equal((screen.getByRole("button", { name: "Sync now" }) as HTMLButtonElement).disabled, true);
    assert.ok(screen.getByRole("button", { name: "Verify login" }));
  } finally {
    cleanup();
  }
});

test("runner selection identifies the current runner and selects this device", async () => {
  let current = { ...connected, connection: { ...connected.connection!, isRunner: false, runnerDeviceName: "Laptop" } };
  let selected = 0;
  const api = {
    ...gitHubRpc,
    status: async () => current,
    runOnThisDevice: async () => {
      selected++;
      current = { ...current, connection: { ...current.connection, isRunner: true } };
      return { ok: true, error: null };
    },
  };
  render(<GitHubSettings api={api} />);
  try {
    await screen.findByText("GitHub sync runs on Laptop.");
    await userEvent.click(screen.getByRole("button", { name: "Run GitHub sync on this device" }));
    await screen.findByText("GitHub sync runs on this device.");
    assert.equal(selected, 1);
  } finally {
    cleanup();
  }
});
