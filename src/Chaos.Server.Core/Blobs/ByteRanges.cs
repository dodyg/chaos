using System.Globalization;

namespace Chaos.Server.Blobs;

/// <summary>One satisfiable (or not) <c>bytes=</c> range of a blob.</summary>
public sealed record BlobRange(bool Satisfiable, long Start, long End);

public static class ByteRanges
{
    /// <summary>One <c>bytes=</c> range; anything else (several ranges, other units) is served whole, as the standard allows.</summary>
    public static BlobRange? Parse(string header, long size)
    {
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(','))
        {
            return null;
        }

        var spec = header["bytes=".Length..].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return null;
        }

        var from = spec[..dash];
        var to = spec[(dash + 1)..];
        long start;
        long end;
        if (from.Length == 0)
        {
            if (!long.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix == 0)
            {
                return new BlobRange(false, 0, 0);
            }

            start = Math.Max(size - suffix, 0);
            end = size - 1;
        }
        else
        {
            if (!long.TryParse(from, NumberStyles.None, CultureInfo.InvariantCulture, out start))
            {
                return null;
            }

            end = size - 1;
            if (to.Length > 0 && (!long.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out end) || end < start))
            {
                return to.Length > 0 && long.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? new BlobRange(false, 0, 0) : null;
            }

            end = Math.Min(end, size - 1);
        }

        return start >= size ? new BlobRange(false, 0, 0) : new BlobRange(true, start, end);
    }
}
