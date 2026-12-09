using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chaos.Api.Conformance;

/// <summary>What the desktop does once on a new account: register its device, bind the canonical ids, and sync the Inbox. Web writes need this first.</summary>
internal sealed record SeededAccount(string Email, string Token, Guid DeviceId, Guid ProfileId, Guid PersonalSpaceId, Guid InboxId)
{
    private const int Schema = 15;
    private static readonly Guid RawDevice = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static async Task<SeededAccount> CreateAsync(string? email = null)
    {
        email ??= Pages.Unique("seed");
        var flow = new DesktopClient();
        var tokens = await flow.SignInAsync(email);
        using var http = Pages.NewBrowser();
        using var register = flow.Api(HttpMethod.Post, "/v1/devices", tokens.AccessToken,
            new { deviceId = flow.DeviceId, name = "Conformance desktop", platform = "windows", clientVersion = "test", clientSchema = Schema });
        (await http.SendAsync(register)).EnsureSuccessStatusCode();
        var account = new SeededAccount(email, tokens.AccessToken, flow.DeviceId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        using var bind = flow.Api(HttpMethod.Post, "/v1/account/bind", tokens.AccessToken,
            new { profileId = account.ProfileId, personalSpaceId = account.PersonalSpaceId, inboxId = account.InboxId });
        (await http.SendAsync(bind)).EnsureSuccessStatusCode();

        var pushed = await account.PushAsync(
            Change("space", account.PersonalSpaceId.ToString("D"), ("create", new { OwnerProfileId = account.ProfileId.ToString("D"), CreatedAtUtc = Now() }), ("name", new { Name = "Personal" })),
            Change("container", account.InboxId.ToString("D"),
                ("create", new { SpaceId = account.PersonalSpaceId.ToString("D"), Kind = 2L, IsInbox = 1L, CreatedAtUtc = Now() }),
                ("name", new { Name = "Inbox" }),
                ("position", new { Position = 0L })));
        if (pushed.Status != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Seeding the inbox failed {(int)pushed.Status}: {pushed.Body}");
        }

        return account;
    }

    public static string Now() => DateTimeOffset.UtcNow.ToString("o");

    public async Task<(HttpStatusCode Status, string Body)> PushAsync(params RawChange[] changes) =>
        await CallAsync(HttpMethod.Post, "/v2/sync/push", JsonSerializer.Serialize(new { changes }));

    public async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpMethod method, string path, string? json = null)
    {
        using var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        request.Headers.TryAddWithoutValidation("Chaos-Protocol", path.StartsWith("/v2/", StringComparison.Ordinal) ? "2" : "1");
        request.Headers.TryAddWithoutValidation("Chaos-Client-Schema", Schema.ToString());
        request.Headers.TryAddWithoutValidation("Chaos-Device", DeviceId.ToString("D"));
        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>One upsert change with several groups, all at the clock of "now" for a fixed raw device.</summary>
    public static RawChange Change(string kind, string key, params (string Group, object Values)[] groups)
    {
        var wall = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new RawChange(Guid.NewGuid().ToString("D"), kind, key, "upsert",
            groups.ToDictionary(g => g.Group, g => new RawGroup($"{wall:D13}-{0:D5}-{RawDevice:N}", g.Values)));
    }
}

internal sealed record RawGroup(
    [property: JsonPropertyName("hlc")] string Hlc,
    [property: JsonPropertyName("values")] object Values);

internal sealed record RawChange(
    [property: JsonPropertyName("changeId")] string ChangeId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("op")] string Op,
    [property: JsonPropertyName("groups")] IReadOnlyDictionary<string, RawGroup> Groups);
