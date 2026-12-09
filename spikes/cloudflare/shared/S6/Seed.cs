using Chaos.Server.Data;

namespace S6;

/// <summary>The same rows go into the real SQLite file (SchemaProbe) and into local D1 (Worker), so both sides can be compared.</summary>
public static class Seed
{
    public static readonly Guid Stream1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Stream2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Space1 = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly DateTimeOffset T0 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    public static SyncStream[] Streams() =>
    [
        new() { Id = Stream1, Kind = SyncStream.AccountKind, AccountId = Stream1, NextSeq = 21, CreatedAt = T0 },
        new() { Id = Stream2, Kind = SyncStream.SpaceKind, SpaceId = Stream2, NextSeq = 4, CreatedAt = T0, DeletedAt = T0.AddDays(1) },
    ];

    public static SyncChangeRow[] Changes()
    {
        var rows = new List<SyncChangeRow>();
        for (var i = 1; i <= 20; i++)
        {
            rows.Add(new()
            {
                AccountId = Stream1, Seq = i, ChangeId = Guid.Parse($"aaaaaaaa-0000-0000-0000-{i:D12}"),
                Kind = i % 3 == 0 ? "page" : "task", EntityKey = "e" + i, Op = i == 20 ? "purge" : "upsert",
                Groups = "{\"title\":{\"v\":\"t" + i + "\"}}", OriginDevice = i % 2 == 0 ? Guid.Parse("dddddddd-0000-0000-0000-000000000001") : null,
                ActorId = null, PreviousGroups = i % 5 == 0 ? "{\"title\":{\"v\":\"old\"}}" : null, CreatedAt = T0.AddMinutes(i),
            });
        }
        for (var i = 1; i <= 3; i++)
        {
            rows.Add(new()
            {
                AccountId = Stream2, Seq = i, ChangeId = Guid.Parse($"bbbbbbbb-0000-0000-0000-{i:D12}"),
                Kind = "task", EntityKey = "s" + i, Op = "upsert", Groups = "{}", CreatedAt = T0.AddMinutes(100 + i),
            });
        }
        return [.. rows];
    }

    public static SpaceMember[] Members() =>
    [
        new() { SpaceId = Space1, MemberId = Guid.Parse("44444444-0000-0000-0000-000000000001"), MemberKind = SpaceMember.PersonKind, AccountId = Stream1, Role = SpaceMember.OwnerRole, DisplayName = "Ada", JoinedAt = T0 },
        new() { SpaceId = Space1, MemberId = Guid.Parse("44444444-0000-0000-0000-000000000002"), MemberKind = SpaceMember.PersonKind, Role = SpaceMember.EditorRole, DisplayName = "Bo \"B\" O'Neil", JoinedAt = T0.AddDays(1), AllowedContainers = "[\"c1\",\"c2\"]", GitHubLogin = "bo" },
        new() { SpaceId = Space1, MemberId = Guid.Parse("44444444-0000-0000-0000-000000000003"), MemberKind = SpaceMember.AgentKind, Role = SpaceMember.AgentRole, DisplayName = "Agent", JoinedAt = T0.AddDays(2), InvitedByMemberId = Guid.Parse("44444444-0000-0000-0000-000000000001") },
        new() { SpaceId = Space1, MemberId = Guid.Parse("44444444-0000-0000-0000-000000000004"), MemberKind = SpaceMember.PersonKind, Role = SpaceMember.ViewerRole, DisplayName = "Gone", JoinedAt = T0.AddDays(3), RemovedAt = T0.AddDays(4) },
    ];
}
