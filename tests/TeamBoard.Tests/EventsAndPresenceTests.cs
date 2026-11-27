using Microsoft.Extensions.Logging.Abstractions;
using TeamBoard.Services;
using Xunit;

namespace TeamBoard.Tests;

public class EventsAndPresenceTests
{
    [Fact]
    public async Task Events_reach_only_subscribers_of_the_changed_board()
    {
        using var env = new TestEnv();
        var (alice, board1, cols1) = await env.CreateBoardAsync();
        var board2 = await env.Service.CreateBoardAsync(alice, "Вторая доска");
        var cols2 = (await env.Service.GetBoardAsync(board2, alice))!.Columns.Select(c => c.Id).ToArray();

        var received = new List<BoardEventKind>();
        using var subscription = env.Events.Subscribe(board1, kind =>
        {
            lock (received) received.Add(kind);
            return Task.CompletedTask;
        });

        await env.Service.AddCardAsync(board2, alice, cols2[0], "Чужая доска");   // другая доска
        Assert.Empty(received);

        await env.Service.AddCardAsync(board1, alice, cols1[0], "Наша доска");
        Assert.Equal(new[] { BoardEventKind.DataChanged }, received);
    }

    [Fact]
    public async Task Disposed_subscription_stops_receiving_events()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        var count = 0;
        var subscription = env.Events.Subscribe(boardId, _ =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });

        await env.Service.AddCardAsync(boardId, alice, cols[0], "1");
        subscription.Dispose();
        await env.Service.AddCardAsync(boardId, alice, cols[0], "2");

        Assert.Equal(1, count);
    }

    [Fact]
    public void A_failing_handler_does_not_break_other_subscribers()
    {
        var events = new BoardEvents(NullLogger<BoardEvents>.Instance);
        var healthyCalls = 0;
        using var bad = events.Subscribe(1, _ => throw new InvalidOperationException("вкладку закрыли"));
        using var good = events.Subscribe(1, _ =>
        {
            Interlocked.Increment(ref healthyCalls);
            return Task.CompletedTask;
        });

        events.Raise(1);

        Assert.Equal(1, healthyCalls);
    }

    [Fact]
    public void Presence_counts_a_user_once_and_removes_them_after_the_last_tab_closes()
    {
        var events = new BoardEvents(NullLogger<BoardEvents>.Instance);
        var presence = new PresenceService(events);
        var aliceTab1 = Guid.NewGuid();
        var aliceTab2 = Guid.NewGuid();
        var bobTab = Guid.NewGuid();

        presence.Join(7, aliceTab1, new PresenceUser(1, "alice", "#e11d48"));
        presence.Join(7, aliceTab2, new PresenceUser(1, "alice", "#e11d48"));
        presence.Join(7, bobTab, new PresenceUser(2, "bob", "#2563eb"));

        Assert.Equal(new[] { "alice", "bob" }, presence.GetOnline(7).Select(u => u.Nick).ToArray());

        presence.Leave(7, aliceTab1);
        Assert.Equal(2, presence.GetOnline(7).Count);   // у alice осталась вторая вкладка

        presence.Leave(7, aliceTab2);
        Assert.Equal(new[] { "bob" }, presence.GetOnline(7).Select(u => u.Nick).ToArray());

        presence.Leave(7, bobTab);
        Assert.Empty(presence.GetOnline(7));
        Assert.Empty(presence.GetOnline(999));   // доска, на которой никого не было
    }

    [Fact]
    public void Presence_changes_notify_only_that_boards_subscribers_with_presence_kind()
    {
        var events = new BoardEvents(NullLogger<BoardEvents>.Instance);
        var presence = new PresenceService(events);
        var onBoard7 = new List<BoardEventKind>();
        var onBoard8 = new List<BoardEventKind>();
        using var s7 = events.Subscribe(7, k => { lock (onBoard7) onBoard7.Add(k); return Task.CompletedTask; });
        using var s8 = events.Subscribe(8, k => { lock (onBoard8) onBoard8.Add(k); return Task.CompletedTask; });
        var tab = Guid.NewGuid();

        presence.Join(7, tab, new PresenceUser(1, "alice", "#e11d48"));
        presence.Leave(7, tab);

        Assert.Equal(new[] { BoardEventKind.PresenceChanged, BoardEventKind.PresenceChanged }, onBoard7);
        Assert.Empty(onBoard8);
    }
}
