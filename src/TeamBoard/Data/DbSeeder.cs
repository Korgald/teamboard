using Microsoft.EntityFrameworkCore;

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

        var todo = new BoardColumn { Name = "К выполнению", Position = 10 };
        var doing = new BoardColumn { Name = "В работе", Position = 20 };
        var done = new BoardColumn { Name = "Готово", Position = 30 };

        var board = new Board
        {
            Name = "Демо-доска",
            InviteCode = "DEMO42",
            OwnerId = alice.Id,
            CreatedAt = now,
        };
        board.Members.Add(new BoardMember { UserId = alice.Id, JoinedAt = now });
        board.Members.Add(new BoardMember { UserId = bob.Id, JoinedAt = now });
        board.Columns.AddRange(new[] { todo, doing, done });
        db.Boards.Add(board);
        await db.SaveChangesAsync();   // теперь у колонок есть Id

        db.Cards.AddRange(
            NewCard(board.Id, todo.Id, 10, "Придумать схему БД", alice.Id, bob.Id, "backend", 2, now),
            NewCard(board.Id, todo.Id, 20, "Страница входа по нику", alice.Id, null, "frontend", 1, now),
            NewCard(board.Id, doing.Id, 10, "Настроить cloudflared tunnel", bob.Id, alice.Id, "devops", 3, now),
            NewCard(board.Id, done.Id, 10, "Создать решение и скелет", alice.Id, alice.Id, "setup", 0, now));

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
        int createdBy, int? assignee, string label, int priority, DateTime now) => new()
    {
        BoardId = boardId,
        ColumnId = columnId,
        Position = pos,
        Title = title,
        CreatedById = createdBy,
        AssigneeId = assignee,
        Label = label,
        Priority = priority,
        CreatedAt = now,
        UpdatedAt = now,
    };
}
