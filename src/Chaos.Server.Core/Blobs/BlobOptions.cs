namespace Chaos.Server.Blobs;

/// <summary>Blob settings (<c>Blob</c> section, <c>Blob__*</c> in the container host).</summary>
public sealed class BlobOptions
{
    public const string Section = "Blob";

    /// <summary>Where the file store keeps objects. Required outside development.</summary>
    public string? Directory { get; set; }

    /// <summary>An S3-compatible bucket (Less3 in local development). Used instead of <see cref="Directory"/> when <c>Blob:S3:ServiceUrl</c> is set.</summary>
    public S3Options S3 { get; set; } = new();

    /// <summary>Most bytes in one blob (PLAN2 D5: 100 MiB).</summary>
    public long MaxBlobBytes { get; set; } = 100L * 1024 * 1024;

    /// <summary>The size of one uploaded part.</summary>
    public int PartSize { get; set; } = 1024 * 1024;

    /// <summary>How long an unreferenced blob is kept (PLAN2 §9.2: 7 days).</summary>
    public TimeSpan UnreferencedGrace { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How long an upload may sit unfinished before its parts are discarded.</summary>
    public TimeSpan UploadExpiry { get; set; } = TimeSpan.FromDays(1);

    public TimeSpan JobInterval { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>Connection settings for an S3-compatible object store (<c>Blob:S3</c> section, <c>Blob__S3__*</c> in the container host).</summary>
public sealed class S3Options
{
    /// <summary>The store's endpoint, for example Less3 at <c>http://localhost:8000</c>. When unset the folder store is used.</summary>
    public string? ServiceUrl { get; set; }

    public string Bucket { get; set; } = "default";

    public string? AccessKey { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>The signing region. Less3 answers to <c>us-west-1</c> unless its <c>RegionString</c> says otherwise.</summary>
    public string Region { get; set; } = "us-west-1";

    /// <summary>Path-style addressing (<c>host/bucket/key</c>); self-hosted stores have no wildcard DNS for virtual-host style.</summary>
    public bool ForcePathStyle { get; set; } = true;

    /// <summary>A key prefix inside the bucket, so one bucket can serve several deployments. Empty or ending in a slash.</summary>
    public string Prefix { get; set; } = "";
}
