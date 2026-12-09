using Chaos.Application.History;
using Chaos.Application.Planning;
using Chaos.Application.Queries;
using Chaos.Application.Tasks;
using Chaos.Desktop.Services;
using Chaos.Desktop.Tests.Testing;
using Chaos.Infrastructure.Bootstrap;

namespace Chaos.Desktop.Tests.Rpc;

public sealed class MyDayRpcTests
{
    private static TaskQueryRequest MyDay(string day) =>
        new("MyDay", null, null, null, null, null, null, null, null, null, null, null, false, false, null, null, null, day);

    [Test]
    public async Task OpenReturnsDiaryEntriesWithinTheSelectedLocalDay()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero));
        var ids = new SequentialIdGenerator();
        using var storage = await StorageBootstrap.StartAsync(StorageOptions.FromDataRoot(TestPaths.NewDataRoot()), "0.1.0", ids, clock, CancellationToken.None);
        await storage.Store.ExecuteAsync(async (session, ct) =>
        {
            var profile = (await session.Profiles.GetPrimaryAsync(ct))!;
            return await session.Profiles.UpdateGeneralSettingsAsync(profile with { ZoneId = "America/New_York", Version = profile.Version + 1 }, profile.Version, ct);
        });

        var task = (await new TaskCommands(storage.Store, ids, clock).CaptureAsync(new(Guid.NewGuid().ToString(), "", "Task outside the plan", null))).Task;
        var diary = new DiaryCommands(storage.Store, ids, clock);
        async Task<DiaryMutationResult> Add(string body, int day, int hour, int minute = 0) =>
            await diary.AddAsync(new(Guid.NewGuid().ToString(), task.Id, body, new DateTimeOffset(2026, 3, day, hour, minute, 0, TimeSpan.Zero)));

        await Add("Previous local day", 8, 4, 59);
        var first = await Add("Local midnight", 8, 5);
        var latest = await Add("Late evening", 9, 3, 59);
        await Add("Next local day", 9, 4);
        var deleted = await Add("Deleted update", 8, 15);
        await diary.DeleteAsync(new(Guid.NewGuid().ToString(), deleted.Entry.Id, deleted.Entry.Version));

        var rpc = new MyDayRpcService(new MyDayCommands(storage.Store, clock));
        var opened = await rpc.OpenAsync(new("2026-03-08"), CancellationToken.None);

        await Assert.That(opened.Ok).IsTrue();
        await Assert.That(opened.Day!.Exists).IsFalse();
        var updates = opened.DiaryUpdates!.ToArray();
        await Assert.That(updates.Select(entry => entry.Id).ToArray()).IsEquivalentTo(new[] { latest.Entry.Id, first.Entry.Id });
        await Assert.That(updates[0].Id).IsEqualTo(latest.Entry.Id);
        await Assert.That(updates[0].TaskId).IsEqualTo(task.Id);
        await Assert.That(updates[0].TaskTitle).IsEqualTo(task.Title);
        await Assert.That(updates[0].Markdown).IsEqualTo("Late evening");
        await Assert.That(updates[0].LocalTime).IsEqualTo("23:59:00");
        await Assert.That(updates[1].LocalTime).IsEqualTo("00:00:00");
    }

    [Test]
    public async Task AddThroughRpc_Restart_TaskIsStillOnThatDay()
    {
        var root = TestPaths.NewDataRoot();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero));
        string today;
        using (var storage = await StorageBootstrap.StartAsync(StorageOptions.FromDataRoot(root), "0.1.0", new SequentialIdGenerator(), clock, CancellationToken.None))
        {
            var ids = new SequentialIdGenerator();
            var tasks = new TaskCommands(storage.Store, ids, clock);
            var task = (await tasks.CaptureAsync(new(Guid.NewGuid().ToString(), "", "Read the contract", null))).Task;
            var rpc = new MyDayRpcService(new MyDayCommands(storage.Store, clock));
            var clockResult = await rpc.ClockAsync(new(), CancellationToken.None);
            today = clockResult.Clock!.Today;

            var added = await rpc.AddAsync(new(Guid.NewGuid().ToString(), today, task.Id), CancellationToken.None);
            await Assert.That(added.Ok).IsTrue();
            await Assert.That(added.Day!.OpenCount).IsEqualTo(1);
            await Assert.That(added.Day.Editable).IsTrue();

            var invalid = await rpc.AddAsync(new(Guid.NewGuid().ToString(), "10/11/2026", task.Id), CancellationToken.None);
            await Assert.That(invalid.Ok).IsFalse();
            await Assert.That(invalid.Error!.Fields.Single().FieldPath).IsEqualTo("date");
        }

        using var reopened = await StorageBootstrap.StartAsync(StorageOptions.FromDataRoot(root), "0.1.0", new SequentialIdGenerator(), clock, CancellationToken.None);
        var queries = new QueryRpcService(new TaskQueries(reopened.Store, clock));
        var rows = await queries.RunAsync(MyDay(today), CancellationToken.None);
        await Assert.That(rows.Ok).IsTrue();
        await Assert.That(rows.Rows.Single().Task.Title).IsEqualTo("Read the contract");
        var counts = await queries.CountsAsync(new(), CancellationToken.None);
        await Assert.That(counts.Views.Single(view => view.View == "MyDay").Count).IsEqualTo(1);
        var opened = await new MyDayRpcService(new MyDayCommands(reopened.Store, clock)).OpenAsync(new(today), CancellationToken.None);
        await Assert.That(opened.Day!.OpenCount).IsEqualTo(1);
    }
}
