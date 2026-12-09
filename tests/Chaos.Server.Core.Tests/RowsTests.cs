namespace Chaos.Server.Core.Tests;

using Chaos.Server.Data;

public class RowsTests
{
    [Test]
    public async Task Stream_kinds_are_distinct_and_stable()
    {
        var account = new SyncStream { Kind = SyncStream.AccountKind };
        var space = new SyncStream { Kind = SyncStream.SpaceKind };
        await Assert.That(account.Kind).IsEqualTo((short)1);
        await Assert.That(space.Kind).IsEqualTo((short)2);
        await Assert.That(account.NextSeq).IsEqualTo(1L);
    }
}
