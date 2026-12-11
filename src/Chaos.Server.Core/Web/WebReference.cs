using Chaos.Server.Data;

namespace Chaos.Server.Web;

internal sealed partial class WebReadModel
{
    public async Task<IReadOnlyList<WebNote>> PadAsync(ReadScope scope, CancellationToken ct)
    {
        var rows = await store.EntitiesAsync(scope.StreamIds, "pad", false, ct);
        var drawings = (await store.EntitiesAsync(scope.StreamIds, "pad_drawing", false, ct))
            .ToDictionary(row => (row.AccountId, row.EntityKey), row => new WebEntity(row));
        return rows.Select(row => ReadNote(scope, row, drawings.GetValueOrDefault((row.AccountId, row.EntityKey)))).OfType<WebNote>()
            .OrderBy(note => note.IsArchived).ThenBy(note => note.Position).ThenBy(note => note.Id).ToArray();
    }

    public async Task<WebNote?> PadItemAsync(ReadScope scope, Guid id, CancellationToken ct)
    {
        var row = await ReferenceRowAsync(scope.StreamIds, "pad", id, ct);
        if (row is null || ReadNote(scope, row, null) is not { } note) return null;
        if (note.Kind == 1 && await ReferenceRowAsync([row.AccountId], "pad_drawing", id, ct) is { } drawing)
            note = ReadNote(scope, row, new WebEntity(drawing))!;
        return note with { Attachments = await ReferenceFilesAsync(row.AccountId, "pad", id, ct) };
    }

    public async Task<IReadOnlyList<WebPage>> PagesAsync(ReadScope scope, CancellationToken ct)
    {
        var rows = await store.EntitiesAsync(scope.StreamIds, "page", false, ct);
        return rows.Select(row => ReadPage(scope, row)).OfType<WebPage>().OrderBy(page => page.Position).ThenBy(page => page.Id).ToArray();
    }

    public async Task<WebPage?> PageAsync(ReadScope scope, Guid id, CancellationToken ct)
    {
        if (await ReferenceRowAsync(scope.StreamIds, "page", id, ct) is not { } row || ReadPage(scope, row) is not { } page)
            return null;
        return page with { Attachments = await ReferenceFilesAsync(row.AccountId, "page", id, ct) };
    }

    private async Task<IReadOnlyList<WebReferenceFile>> ReferenceFilesAsync(Guid stream, string kind, Guid ownerId, CancellationToken ct)
    {
        var owner = ownerId.ToString("D");
        var rows = await store.AttachmentsOwnedByAsync(stream, owner, ct);
        return [.. rows.Select(row => (Row: row, File: new WebEntity(row)))
            .Where(item => !item.File.IsDeleted && OwnerKind(item.File) == kind && Guid.TryParse(item.Row.EntityKey, out _))
            .Select(item => new WebReferenceFile(Guid.Parse(item.Row.EntityKey), item.File.Text("name", "FileName") ?? "Attachment"))
            .OrderBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(file => file.Id)];
    }

    public async Task<WebAttachment?> AttachmentAsync(ReadScope scope, Guid id, CancellationToken ct)
    {
        if (await ReferenceRowAsync(scope.StreamIds, "attachment", id, ct) is not { } row)
            return null;

        var entity = new WebEntity(row);
        if (entity.IsDeleted || !scope.IsReadable(row.AccountId, entity)
            || entity.Text("file", "Sha256") is not { Length: > 0 } sha || entity.Id("create", "OwnerId") is not { } ownerId)
            return null;

        // AttachmentOwnerKind is persisted in sync. Every owner must be live in the same stream.
        var kind = OwnerKind(entity);
        if (kind is null || await ReferenceRowAsync([row.AccountId], kind, ownerId, ct) is not { } ownerRow)
            return null;

        var owner = new WebEntity(ownerRow);
        if (owner.IsDeleted) return null;
        if (kind == "diary_entry")
        {
            if (owner.Id("create", "TaskId") is not { } taskId
                || await ReferenceRowAsync([row.AccountId], "task", taskId, ct) is not { } taskRow)
                return null;
            owner = new WebEntity(taskRow);
        }
        if (owner.IsDeleted || !scope.IsReadable(row.AccountId, owner)
            || (kind is "task" or "diary_entry" && (owner.Id("place", "ContainerId") is not { } listId
                || await ListAsync(scope, listId, ct) is null)))
            return null;

        var mediaType = entity.Text("file", "MediaType") ?? "";
        var inline = ImageTypes.Contains(mediaType);
        var filename = entity.Text("name", "FileName");
        return new(row.AccountId, sha, inline ? mediaType : "application/octet-stream",
            string.IsNullOrWhiteSpace(filename) ? "Attachment" : filename, inline);
    }

    private static string? OwnerKind(WebEntity entity) => entity.Number("create", "OwnerKind") switch
    {
        1 => "task",
        2 => "diary_entry",
        3 => "pad",
        4 => "page",
        _ => entity.Text("create", "OwnerKind")?.ToLowerInvariant() switch
        {
            "task" => "task",
            "diary" => "diary_entry",
            "pad" => "pad",
            "page" => "page",
            _ => null,
        },
    };

    private static readonly HashSet<string> ImageTypes = new(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/gif", "image/webp" };

    private Task<SyncEntityRow?> ReferenceRowAsync(Guid[] streams, string kind, Guid id, CancellationToken ct)
    {
        var key = id.ToString("D");
        return store.EntityAsync(streams, kind, key, false, ct);
    }

    private static WebNote? ReadNote(ReadScope scope, SyncEntityRow row, WebEntity? drawing)
    {
        var entity = new WebEntity(row);
        return !entity.IsDeleted && scope.IsReadable(row.AccountId, entity) && Guid.TryParse(row.EntityKey, out var id)
            ? new(id, entity.Text("text", "RawMarkdown") ?? "", entity.Number("create", "Kind") ?? 0,
                entity.Number("position", "Position") ?? 0, entity.Text("archived", "ArchivedAtUtc") is not null)
            {
                SpaceId = scope.SpaceOf(row.AccountId, entity),
                CanChange = scope.CanChange(scope.SpaceOf(row.AccountId, entity)),
                PublicPath = PublicPathOf("pad", row.AccountId, id, entity),
                Strokes = drawing?.Text("strokes", "StrokesJson"),
                DrawingWidth = drawing?.Number("strokes", "Width"),
                DrawingHeight = drawing?.Number("strokes", "Height"),
            }
            : null;
    }

    private static WebPage? ReadPage(ReadScope scope, SyncEntityRow row)
    {
        var entity = new WebEntity(row);
        return !entity.IsDeleted && scope.IsReadable(row.AccountId, entity) && Guid.TryParse(row.EntityKey, out var id)
            ? new(id, entity.Text("title", "Title") ?? "Untitled", entity.Text("text", "RawMarkdown") ?? "",
                entity.Id("tree", "ParentPageId"), entity.Date("create", "DailyDate"), entity.Number("position", "Position") ?? 0,
                scope.SpaceOf(row.AccountId, entity), null, scope.CanChange(scope.SpaceOf(row.AccountId, entity)),
                PublicPathOf("page", row.AccountId, id, entity))
            : null;
    }

    /// <summary>The path of a shared page's or note's public link, or null when it is not shared.</summary>
    private static string? PublicPathOf(string kind, Guid stream, Guid id, WebEntity entity) =>
        entity.Text("share", "ShareToken") is { Length: > 0 } token ? $"{kind}/{stream:D}/{id:D}/{token}" : null;

    /// <summary>
    /// What a public link shows, or null for anything that does not match: another kind, a missing or deleted item, a drawing, a
    /// page that is not shared, or a wrong secret. The secret is compared in constant time and nothing says which part was wrong.
    /// </summary>
    public async Task<WebPublicItem?> PublicItemAsync(string kind, Guid stream, Guid id, string secret, CancellationToken ct) =>
        await PublicShareAsync(kind, stream, id, ct) is { } share && share.Matches(secret) ? share.Item : null;

    /// <summary>The shared item and its secret as stored, or null when nothing is shared there. This is what the Worker keeps in KV.</summary>
    public async Task<WebPublicShare?> PublicShareAsync(string kind, Guid stream, Guid id, CancellationToken ct)
    {
        if (kind is not ("page" or "pad")) return null;
        if (await store.EntityAsync([stream], kind, id.ToString("D"), false, ct) is not { } row) return null;
        var entity = new WebEntity(row);
        if (entity.IsDeleted || entity.Text("share", "ShareToken") is not { Length: > 0 } token) return null;
        WebPublicItem? item = kind == "pad"
            ? (entity.Number("create", "Kind") ?? 0) == 0 ? new("pad", "", entity.Text("text", "RawMarkdown") ?? "") : null
            : new("page", entity.Text("title", "Title") ?? "Untitled", entity.Text("text", "RawMarkdown") ?? "");
        return item is null ? null : new WebPublicShare(token, item);
    }
}
