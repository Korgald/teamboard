using TeamBoard.Services;
using Xunit;

namespace TeamBoard.Tests;

public class BoardServiceTests
{
    private static string[] Titles(IEnumerable<CardRow> rows) => rows.Select(r => r.Title).ToArray();
    private static int[] Pos(IEnumerable<CardRow> rows) => rows.Select(r => r.Position).ToArray();

    // ---------- доски, вступление ----------

    [Fact]
    public async Task CreateBoard_makes_default_columns_owner_membership_and_journal_entry()
    {
        using var env = new TestEnv();
        var alice = await env.AddUserAsync("alice");

        var boardId = await env.Service.CreateBoardAsync(alice, "  Моя доска  ");
        var view = await env.Service.GetBoardAsync(boardId, alice);

        Assert.NotNull(view);
        Assert.Equal("Моя доска", view!.Name);   // пробелы по краям обрезаны
        Assert.Equal(BoardRole.Owner, view.Role);
        Assert.Equal(BoardService.DefaultColumns, view.Columns.Select(c => c.Name).ToArray());
        Assert.Equal(6, view.InviteCode.Length);
        Assert.Single(view.Members);
        Assert.Equal(1, await env.ActivityCountAsync(boardId));
    }

    [Fact]
    public async Task CreateBoard_rejects_empty_name()
    {
        using var env = new TestEnv();
        var alice = await env.AddUserAsync("alice");

        await Assert.ThrowsAsync<ArgumentException>(() => env.Service.CreateBoardAsync(alice, "   "));
    }

    [Fact]
    public async Task JoinByCode_joins_once_is_case_insensitive_and_rejects_unknown_codes()
    {
        using var env = new TestEnv();
        var (alice, boardId, _) = await env.CreateBoardAsync();
        var bob = await env.AddUserAsync("bob");
        var carol = await env.AddUserAsync("carol");
        var code = (await env.Service.GetBoardAsync(boardId, alice))!.InviteCode;

        var first = await env.Service.JoinByCodeAsync(bob, code);
        var second = await env.Service.JoinByCodeAsync(bob, code);
        var lower = await env.Service.JoinByCodeAsync(carol, code.ToLowerInvariant());
        var unknown = await env.Service.JoinByCodeAsync(carol, "ZZZZZZ");

        Assert.Equal((JoinResult.Joined, (int?)boardId), first);
        Assert.Equal(JoinResult.AlreadyMember, second.Result);
        Assert.Equal(JoinResult.Joined, lower.Result);
        Assert.Equal(JoinResult.NotFound, unknown.Result);
        Assert.Equal(3, (await env.Service.GetBoardAsync(boardId, alice))!.Members.Count);
    }

    [Fact]
    public async Task Outsider_cannot_see_or_change_the_board()
    {
        using var env = new TestEnv();
        var (_, boardId, cols) = await env.CreateBoardAsync();
        var carol = await env.AddUserAsync("carol");

        Assert.Null(await env.Service.GetBoardAsync(boardId, carol));
        await Assert.ThrowsAsync<BoardException>(() => env.Service.AddCardAsync(boardId, carol, cols[0], "X"));
    }

    // ---------- колонки ----------

    [Fact]
    public async Task Only_owner_can_manage_columns_but_members_can_add_cards()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        var bob = await env.AddUserAsync("bob");
        await env.AddMemberAsync(boardId, bob);

        await Assert.ThrowsAsync<BoardException>(() => env.Service.AddColumnAsync(boardId, bob, "Новая"));
        await Assert.ThrowsAsync<BoardException>(() => env.Service.RenameColumnAsync(boardId, bob, cols[0], "Иначе"));
        await Assert.ThrowsAsync<BoardException>(() => env.Service.DeleteColumnAsync(boardId, bob, cols[2]));

        await env.Service.AddColumnAsync(boardId, alice, "Новая");     // владелец — можно
        await env.Service.AddCardAsync(boardId, bob, cols[0], "Карточка участника");   // участник — можно

        Assert.Equal(BoardService.DefaultColumns.Length + 1, (await env.Service.GetBoardAsync(boardId, alice))!.Columns.Count);
        Assert.Single(await env.CardsAsync(cols[0]));
    }

    [Fact]
    public async Task Non_empty_column_cannot_be_deleted_but_empty_one_can()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A");

        await Assert.ThrowsAsync<BoardException>(() => env.Service.DeleteColumnAsync(boardId, alice, cols[0]));
        await env.Service.DeleteColumnAsync(boardId, alice, cols[2]);

        Assert.Equal(BoardService.DefaultColumns.Length - 1, (await env.Service.GetBoardAsync(boardId, alice))!.Columns.Count);
    }

    [Fact]
    public async Task MoveColumn_swaps_neighbours_and_ignores_moves_past_the_edge()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();

        await env.Service.MoveColumnAsync(boardId, alice, cols[2], -1);   // «Готово» влево
        await env.Service.MoveColumnAsync(boardId, alice, cols[0], -1);   // первая — уже с краю

        var order = (await env.Service.GetBoardAsync(boardId, alice))!.Columns.Select(c => c.Id).ToArray();
        Assert.Equal(new[] { cols[0], cols[2], cols[1], cols[3], cols[4] }, order);
    }

    // ---------- позиции карточек ----------

    [Fact]
    public async Task AddCard_appends_to_the_end_with_step_10()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();

        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B", "C");

        var cards = await env.CardsAsync(cols[0]);
        Assert.Equal(new[] { "A", "B", "C" }, Titles(cards));
        Assert.Equal(new[] { 10, 20, 30 }, Pos(cards));
    }

    [Fact]
    public async Task MoveCard_between_neighbours_changes_only_that_card()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B", "C");
        var c = (await env.CardsAsync(cols[0]))[2];

        await env.Service.MoveCardAsync(boardId, alice, c.Id, cols[0], 1);

        var cards = await env.CardsAsync(cols[0]);
        Assert.Equal(new[] { "A", "C", "B" }, Titles(cards));
        Assert.Equal(new[] { 10, 15, 20 }, Pos(cards));   // A и B не тронуты: перенумерация не понадобилась
    }

    [Fact]
    public async Task MoveCard_renumbers_the_column_when_there_is_no_gap()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B", "C");

        // Искусственно «слипаем» позиции: 10, 11, 12 — между A и B вставить нечего.
        await using (var db = env.Factory.CreateDbContext())
        {
            var rows = db.Cards.Where(x => x.ColumnId == cols[0]).OrderBy(x => x.Id).ToList();
            rows[0].Position = 10;
            rows[1].Position = 11;
            rows[2].Position = 12;
            await db.SaveChangesAsync();
        }
        var c = (await env.CardsAsync(cols[0]))[2];

        await env.Service.MoveCardAsync(boardId, alice, c.Id, cols[0], 1);

        var cards = await env.CardsAsync(cols[0]);
        Assert.Equal(new[] { "A", "C", "B" }, Titles(cards));
        Assert.Equal(new[] { 10, 20, 30 }, Pos(cards));
    }

    [Fact]
    public async Task MoveCard_to_another_column_goes_to_the_end_of_it()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B");
        await env.AddCardsAsync(boardId, alice, cols[1], "X");
        var a = (await env.CardsAsync(cols[0]))[0];

        await env.Service.MoveCardAsync(boardId, alice, a.Id, cols[1], int.MaxValue);

        Assert.Equal(new[] { "B" }, Titles(await env.CardsAsync(cols[0])));
        var target = await env.CardsAsync(cols[1]);
        Assert.Equal(new[] { "X", "A" }, Titles(target));
        Assert.Equal(new[] { 10, 20 }, Pos(target));
    }

    [Fact]
    public async Task MoveCard_to_the_same_place_does_nothing_and_writes_no_journal()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B", "C");
        var b = (await env.CardsAsync(cols[0]))[1];
        var before = await env.ActivityCountAsync(boardId);

        await env.Service.MoveCardAsync(boardId, alice, b.Id, cols[0], 1);

        Assert.Equal(before, await env.ActivityCountAsync(boardId));
        Assert.Equal(new[] { 10, 20, 30 }, Pos(await env.CardsAsync(cols[0])));
    }

    // ---------- мягкое удаление и возврат ----------

    [Fact]
    public async Task Delete_hides_the_card_and_restore_brings_it_back_in_place()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B", "C");
        var b = (await env.CardsAsync(cols[0]))[1];

        await env.Service.DeleteCardAsync(boardId, alice, b.Id);
        Assert.Equal(new[] { "A", "C" }, Titles(await env.CardsAsync(cols[0])));
        Assert.DoesNotContain(
            (await env.Service.GetBoardAsync(boardId, alice))!.Columns.SelectMany(c => c.Cards),
            card => card.Id == b.Id);

        await env.Service.RestoreCardAsync(boardId, alice, b.Id);

        var cards = await env.CardsAsync(cols[0]);
        Assert.Equal(new[] { "A", "B", "C" }, Titles(cards));
        Assert.Equal(new[] { 10, 20, 30 }, Pos(cards));
    }

    [Fact]
    public async Task Restore_renumbers_when_another_card_took_the_deleted_position()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A", "B", "C", "D");   // 10, 20, 30, 40
        var rows = await env.CardsAsync(cols[0]);
        var b = rows[1];
        var d = rows[3];

        await env.Service.DeleteCardAsync(boardId, alice, b.Id);
        // D вставляется между A и C — и получает позицию 20, ту самую, что занимала удалённая B.
        await env.Service.MoveCardAsync(boardId, alice, d.Id, cols[0], 1);
        Assert.Equal(20, (await env.CardsAsync(cols[0])).Single(r => r.Id == d.Id).Position);

        await env.Service.RestoreCardAsync(boardId, alice, b.Id);

        var cards = await env.CardsAsync(cols[0]);
        Assert.Equal(new[] { "A", "B", "D", "C" }, Titles(cards));
        Assert.Equal(new[] { 10, 20, 30, 40 }, Pos(cards));   // позиции снова уникальны
    }

    [Fact]
    public async Task Restore_fails_after_the_undo_window_has_passed()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A");
        var a = (await env.CardsAsync(cols[0]))[0];
        await env.Service.DeleteCardAsync(boardId, alice, a.Id);

        // «Состариваем» удаление на 10 секунд — фоновая очистка в тесте не запущена, строка ещё есть.
        await using (var db = env.Factory.CreateDbContext())
        {
            var card = db.Cards.Single(x => x.Id == a.Id);
            card.DeletedAt = DateTime.UtcNow.AddSeconds(-10);
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<BoardException>(() => env.Service.RestoreCardAsync(boardId, alice, a.Id));
        Assert.Empty(await env.CardsAsync(cols[0]));
    }

    [Fact]
    public async Task Deleted_card_cannot_be_deleted_again_or_edited()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        await env.AddCardsAsync(boardId, alice, cols[0], "A");
        var a = (await env.CardsAsync(cols[0]))[0];
        await env.Service.DeleteCardAsync(boardId, alice, a.Id);

        await Assert.ThrowsAsync<BoardException>(() => env.Service.DeleteCardAsync(boardId, alice, a.Id));
        await Assert.ThrowsAsync<BoardException>(() =>
            env.Service.UpdateCardAsync(boardId, alice, new CardEdit(a.Id, "Иначе", null, null, null, null, 0)));
        Assert.Null(await env.Service.GetCardAsync(boardId, alice, a.Id));
    }

    // ---------- редактор карточки ----------

    [Fact]
    public async Task UpdateCard_saves_fields_and_writes_one_journal_entry_only_when_something_changed()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        var bob = await env.AddUserAsync("bob");
        await env.AddMemberAsync(boardId, bob);
        await env.AddCardsAsync(boardId, alice, cols[0], "A");
        var a = (await env.CardsAsync(cols[0]))[0];
        var edit = new CardEdit(a.Id, "Новое название", "Описание", bob, new DateOnly(2026, 12, 1), "backend", 2);
        var before = await env.ActivityCountAsync(boardId);

        await env.Service.UpdateCardAsync(boardId, alice, edit);
        var saved = await env.Service.GetCardAsync(boardId, alice, a.Id);

        Assert.Equal(edit, saved);
        Assert.Equal(before + 1, await env.ActivityCountAsync(boardId));

        await env.Service.UpdateCardAsync(boardId, alice, edit);   // то же самое ещё раз
        Assert.Equal(before + 1, await env.ActivityCountAsync(boardId));
    }

    [Fact]
    public async Task UpdateCard_rejects_invalid_input()
    {
        using var env = new TestEnv();
        var (alice, boardId, cols) = await env.CreateBoardAsync();
        var carol = await env.AddUserAsync("carol");   // не участник доски
        await env.AddCardsAsync(boardId, alice, cols[0], "A");
        var id = (await env.CardsAsync(cols[0]))[0].Id;

        await Assert.ThrowsAsync<BoardException>(() =>
            env.Service.UpdateCardAsync(boardId, alice, new CardEdit(id, "A", null, carol, null, null, 0)));   // исполнитель не из доски
        await Assert.ThrowsAsync<BoardException>(() =>
            env.Service.UpdateCardAsync(boardId, alice, new CardEdit(id, "A", null, null, null, null, 5)));    // приоритет вне 0..3
        await Assert.ThrowsAsync<BoardException>(() =>
            env.Service.UpdateCardAsync(boardId, alice, new CardEdit(id, "   ", null, null, null, null, 0)));  // пустое название
        await Assert.ThrowsAsync<BoardException>(() =>
            env.Service.UpdateCardAsync(boardId, alice, new CardEdit(id, "A", null, null, null, new string('x', 33), 0)));   // метка длиннее 32
    }

    // ---------- рабочие роли ----------

    [Fact]
    public async Task Owner_is_team_lead_and_members_can_choose_change_and_clear_their_role()
    {
        using var env = new TestEnv();
        var (alice, boardId, _) = await env.CreateBoardAsync();
        var bob = await env.AddUserAsync("bob");
        var code = (await env.Service.GetBoardAsync(boardId, alice))!.InviteCode;

        await env.Service.JoinByCodeAsync(bob, code, "фронтенд-разработчик");   // регистр не важен

        var members = (await env.Service.GetBoardAsync(boardId, alice))!.Members;
        Assert.Equal(MemberRoles.TeamLead, members.Single(m => m.UserId == alice).Role);
        Assert.Equal("Фронтенд-разработчик", members.Single(m => m.UserId == bob).Role);

        await env.Service.SetMyRoleAsync(boardId, bob, "Дизайнер");
        members = (await env.Service.GetBoardAsync(boardId, alice))!.Members;
        Assert.Equal("Дизайнер", members.Single(m => m.UserId == bob).Role);

        await env.Service.SetMyRoleAsync(boardId, bob, "");   // пустое значение — роль сброшена
        members = (await env.Service.GetBoardAsync(boardId, alice))!.Members;
        Assert.Null(members.Single(m => m.UserId == bob).Role);
    }

    [Fact]
    public async Task Unknown_role_is_rejected_and_outsider_cannot_set_a_role()
    {
        using var env = new TestEnv();
        var (alice, boardId, _) = await env.CreateBoardAsync();
        var carol = await env.AddUserAsync("carol");
        var code = (await env.Service.GetBoardAsync(boardId, alice))!.InviteCode;

        await Assert.ThrowsAsync<BoardException>(() => env.Service.SetMyRoleAsync(boardId, alice, "Космонавт"));
        await Assert.ThrowsAsync<BoardException>(() => env.Service.SetMyRoleAsync(boardId, carol, "Дизайнер"));   // не участник
        await Assert.ThrowsAsync<BoardException>(() => env.Service.JoinByCodeAsync(carol, code, "Космонавт"));
        Assert.Null(await env.Service.GetBoardAsync(boardId, carol));   // с неверной ролью вступить не удалось
    }

    [Fact]
    public async Task Changing_the_role_notifies_subscribers_and_writes_one_journal_entry()
    {
        using var env = new TestEnv();
        var (alice, boardId, _) = await env.CreateBoardAsync();
        var received = 0;
        using var subscription = env.Events.Subscribe(boardId, _ =>
        {
            Interlocked.Increment(ref received);
            return Task.CompletedTask;
        });
        var before = await env.ActivityCountAsync(boardId);

        await env.Service.SetMyRoleAsync(boardId, alice, "Бэкенд-разработчик");
        await env.Service.SetMyRoleAsync(boardId, alice, "Бэкенд-разработчик");   // то же значение — ничего не происходит

        Assert.Equal(1, received);
        Assert.Equal(before + 1, await env.ActivityCountAsync(boardId));
    }
}
