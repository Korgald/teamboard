namespace TeamBoard.Data;

public class User
{
    public int Id { get; set; }
    public string Nick { get; set; } = "";
    public string Color { get; set; } = "#4f46e5";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Board
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string InviteCode { get; set; } = "";
    public int OwnerId { get; set; }
    public User Owner { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<BoardMember> Members { get; set; } = new();
    public List<BoardColumn> Columns { get; set; } = new();
}

public class BoardMember
{
    public int BoardId { get; set; }
    public Board Board { get; set; } = null!;
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public string? Role { get; set; }   // рабочая роль на этой доске (фронтенд, дизайнер…); null — не выбрана
}

// Класс назван BoardColumn (а не Column), чтобы не путаться с атрибутом [Column];
// в базе таблица называется Columns, как в утверждённой схеме.
public class BoardColumn
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public Board Board { get; set; } = null!;
    public string Name { get; set; } = "";
    public int Position { get; set; }

    public List<Card> Cards { get; set; } = new();
}

public class Card
{
    public int Id { get; set; }
    public int BoardId { get; set; }          // денормализация: без FK, нужен для индекса (BoardId, ColumnId, Position)
    public int ColumnId { get; set; }
    public BoardColumn Column { get; set; } = null!;
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public int? AssigneeId { get; set; }
    public User? Assignee { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? Label { get; set; }
    public int Priority { get; set; }          // 0..3
    public int Position { get; set; }          // шаг 10
    public int CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }   // мягкое удаление
}

public class Activity
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public Board Board { get; set; } = null!;
    public int ActorUserId { get; set; }
    public string ActorNick { get; set; } = "";   // снимок ника на момент действия
    public string Message { get; set; } = "";      // готовая фраза
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
