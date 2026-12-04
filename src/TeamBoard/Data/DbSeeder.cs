using Microsoft.EntityFrameworkCore;
using TeamBoard.Services;

namespace TeamBoard.Data;

public static class DbSeeder
{
    // Заполняет пустую базу демо-данными. Повторный вызов ничего не делает.
    public static async Task SeedAsync(AppDbContext db)
    {
        if (await db.Users.AnyAsync()) return;

        var now = DateTime.UtcNow;
        var alice = new User { Nick = "alice", Color = "#e11d48", CreatedAt = now };
        var bob = new User { Nick = "bob", Color = "#2563eb", CreatedAt = now };
        var carol = new User { Nick = "carol", Color = "#16a34a", CreatedAt = now };
        db.Users.AddRange(alice, bob, carol);
        await db.SaveChangesAsync();

        // Колонки — те же, что получает любая новая доска (BoardService.DefaultColumns):
        // 0 Бэклог, 1 К выполнению, 2 В работе, 3 На проверке, 4 Готово.
        var columns = BoardService.DefaultColumns
            .Select((name, i) => new BoardColumn { Name = name, Position = (i + 1) * Positions.Step })
            .ToArray();

        var board = new Board
        {
            Name = "Демо-доска",
            InviteCode = "DEMO42",
            OwnerId = alice.Id,
            CreatedAt = now,
        };
        board.Members.Add(new BoardMember { UserId = alice.Id, JoinedAt = now, Role = MemberRoles.TeamLead });
        board.Members.Add(new BoardMember { UserId = bob.Id, JoinedAt = now, Role = "Бэкенд-разработчик" });
        board.Columns.AddRange(columns);
        db.Boards.Add(board);
        await db.SaveChangesAsync();   // теперь у колонок есть Id

        var soon = DateOnly.FromDateTime(DateTime.Today.AddDays(2));
        db.Cards.AddRange(
            NewCard(board.Id, columns[0].Id, 10, "Идея: тёмная тема", alice.Id, null, "idea", 0, now),
            NewCard(board.Id, columns[0].Id, 20, "Экспорт доски в CSV", alice.Id, null, "feature", 1, now),
            NewCard(board.Id, columns[1].Id, 10, "Придумать схему БД", alice.Id, bob.Id, "backend", 2, now),
            NewCard(board.Id, columns[1].Id, 20, "Страница входа по нику", alice.Id, null, "frontend", 1, now, soon),
            NewCard(board.Id, columns[2].Id, 10, "Настроить cloudflared tunnel", bob.Id, alice.Id, "devops", 3, now),
            NewCard(board.Id, columns[2].Id, 20, "Перетаскивание карточек", alice.Id, bob.Id, "frontend", 2, now),
            NewCard(board.Id, columns[3].Id, 10, "Тесты бизнес-логики", bob.Id, bob.Id, "qa", 2, now),
            NewCard(board.Id, columns[4].Id, 10, "Создать решение и скелет", alice.Id, alice.Id, "setup", 0, now),
            NewCard(board.Id, columns[4].Id, 20, "Вход и коды приглашения", alice.Id, bob.Id, "backend", 1, now));

        db.Activities.Add(new Activity
        {
            BoardId = board.Id,
            ActorUserId = alice.Id,
            ActorNick = alice.Nick,
            Message = "создал(а) доску «Демо-доска»",
            CreatedAt = now,
        });
        await db.SaveChangesAsync();
    }

    private static Card NewCard(int boardId, int columnId, int pos, string title,
        int createdBy, int? assignee, string label, int priority, DateTime now, DateOnly? due = null) => new()
    {
        BoardId = boardId,
        ColumnId = columnId,
        Position = pos,
        Title = title,
        CreatedById = createdBy,
        AssigneeId = assignee,
        Label = label,
        Priority = priority,
        DueDate = due,
        CreatedAt = now,
        UpdatedAt = now,
    };
}
