using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TeamBoard.Data;

namespace TeamBoard.Services;

public enum BoardRole { Owner, Member }
public enum JoinResult { Joined, AlreadyMember, NotFound }

public record BoardListItem(int Id, string Name, bool IsOwner, int MembersCount);
public record MemberView(int UserId, string Nick, string Color, bool IsOwner);
public record CardView(int Id, string Title, string? Description, string? Label,
                       int Priority, DateOnly? DueDate, string? AssigneeNick);
public record ColumnView(int Id, string Name, List<CardView> Cards);
public record BoardView(int Id, string Name, string InviteCode, BoardRole Role,
                        List<ColumnView> Columns, List<MemberView> Members);

/// <summary>
/// Вся бизнес-логика досок. Каждый метод открывает короткоживущий DbContext
/// из фабрики (а не один DbContext на весь circuit Blazor).
/// </summary>
public class BoardService
{
    // Алфавит без похожих символов (нет 0/O, 1/I) — код удобно диктовать.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly IDbContextFactory<AppDbContext> _factory;
    public BoardService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public static string NewInviteCode()
    {
        var code = new char[6];
        for (var i = 0; i < code.Length; i++)
            code[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(code);
    }

    public async Task<List<BoardListItem>> GetMyBoardsAsync(int userId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.BoardMembers.AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.Board.Name)
            .Select(m => new BoardListItem(
                m.BoardId,
                m.Board.Name,
                m.Board.OwnerId == userId,
                m.Board.Members.Count))
            .ToListAsync();
    }

    public async Task<int> CreateBoardAsync(int userId, string name)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 1 or > 60)
            throw new ArgumentException("Название доски: от 1 до 60 символов.");

        // Код случайный; при (редкой) коллизии уникального индекса пробуем другой.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await using var db = await _factory.CreateDbContextAsync();
            var user = await db.Users.FindAsync(userId)
                       ?? throw new InvalidOperationException("Пользователь не найден.");
            var now = DateTime.UtcNow;

            var board = new Board
            {
                Name = name,
                InviteCode = NewInviteCode(),
                OwnerId = userId,
                CreatedAt = now,
            };
            board.Members.Add(new BoardMember { UserId = userId, JoinedAt = now });
            board.Columns.Add(new BoardColumn { Name = "К выполнению", Position = 10 });
            board.Columns.Add(new BoardColumn { Name = "В работе", Position = 20 });
            board.Columns.Add(new BoardColumn { Name = "Готово", Position = 30 });
            db.Boards.Add(board);

            // Запись журнала — в том же SaveChanges, то есть в той же транзакции.
            db.Activities.Add(new Activity
            {
                Board = board,
                ActorUserId = userId,
                ActorNick = user.Nick,
                Message = $"создал(а) доску «{name}»",
                CreatedAt = now,
            });

            try
            {
                await db.SaveChangesAsync();
                return board.Id;
            }
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
            {
                // коллизия кода приглашения — следующая попытка
            }
        }
        throw new InvalidOperationException("Не удалось сгенерировать уникальный код приглашения.");
    }

    public async Task<(JoinResult Result, int? BoardId)> JoinByCodeAsync(int userId, string code)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length != 6) return (JoinResult.NotFound, null);

        await using var db = await _factory.CreateDbContextAsync();
        var board = await db.Boards.AsNoTracking().FirstOrDefaultAsync(b => b.InviteCode == code);
        if (board is null) return (JoinResult.NotFound, null);

        var already = await db.BoardMembers.AnyAsync(m => m.BoardId == board.Id && m.UserId == userId);
        if (already) return (JoinResult.AlreadyMember, board.Id);

        var user = await db.Users.FindAsync(userId)
                   ?? throw new InvalidOperationException("Пользователь не найден.");
        var now = DateTime.UtcNow;
        db.BoardMembers.Add(new BoardMember { BoardId = board.Id, UserId = userId, JoinedAt = now });
        db.Activities.Add(new Activity
        {
            BoardId = board.Id,
            ActorUserId = userId,
            ActorNick = user.Nick,
            Message = "присоединился(лась) к доске",
            CreatedAt = now,
        });

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return (JoinResult.AlreadyMember, board.Id);   // гонка: успели добавить параллельно
        }
        return (JoinResult.Joined, board.Id);
    }

    /// <summary>Возвращает доску только если пользователь — её участник, иначе null.</summary>
    public async Task<BoardView?> GetBoardAsync(int boardId, int userId)
    {
        await using var db = await _factory.CreateDbContextAsync();

        var board = await db.Boards.AsNoTracking()
            .Where(b => b.Id == boardId && b.Members.Any(m => m.UserId == userId))
            .Select(b => new { b.Id, b.Name, b.InviteCode, b.OwnerId })
            .FirstOrDefaultAsync();
        if (board is null) return null;

        var columns = await db.Columns.AsNoTracking()
            .Where(c => c.BoardId == boardId)
            .OrderBy(c => c.Position)
            .Select(c => new { c.Id, c.Name })
            .ToListAsync();

        // Фильтр и сортировка совпадают с индексом Cards(BoardId, ColumnId, Position).
        var cards = await db.Cards.AsNoTracking()
            .Where(c => c.BoardId == boardId && c.DeletedAt == null)
            .OrderBy(c => c.ColumnId).ThenBy(c => c.Position)
            .Select(c => new
            {
                c.Id, c.ColumnId, c.Title, c.Description, c.Label, c.Priority, c.DueDate,
                AssigneeNick = c.Assignee == null ? null : c.Assignee.Nick,
            })
            .ToListAsync();

        var members = await db.BoardMembers.AsNoTracking()
            .Where(m => m.BoardId == boardId)
            .OrderBy(m => m.JoinedAt)
            .Select(m => new { m.UserId, m.User.Nick, m.User.Color })
            .ToListAsync();

        var columnViews = columns
            .Select(col => new ColumnView(
                col.Id, col.Name,
                cards.Where(c => c.ColumnId == col.Id)
                     .Select(c => new CardView(c.Id, c.Title, c.Description, c.Label,
                                               c.Priority, c.DueDate, c.AssigneeNick))
                     .ToList()))
            .ToList();

        return new BoardView(
            board.Id, board.Name, board.InviteCode,
            board.OwnerId == userId ? BoardRole.Owner : BoardRole.Member,
            columnViews,
            members.Select(m => new MemberView(m.UserId, m.Nick, m.Color, m.UserId == board.OwnerId)).ToList());
    }

    // ================= Этап 2: колонки и карточки =================
    // Колонки меняет только владелец доски. Карточки добавляют и двигают все участники.
    // Каждая операция — один SaveChanges: изменение и запись журнала в одной транзакции.

    private static string ValidateName(string? value, string what, int max)
    {
        var v = (value ?? "").Trim();
        if (v.Length < 1 || v.Length > max)
            throw new BoardException($"{what}: от 1 до {max} символов.");
        return v;
    }

    private static async Task<(Board Board, User User)> RequireMemberAsync(AppDbContext db, int boardId, int userId)
    {
        var board = await db.Boards.FirstOrDefaultAsync(b => b.Id == boardId && b.Members.Any(m => m.UserId == userId))
                    ?? throw new BoardException("Доска недоступна.");
        var user = await db.Users.FindAsync(userId)
                   ?? throw new BoardException("Пользователь не найден.");
        return (board, user);
    }

    private static async Task<(Board Board, User User)> RequireOwnerAsync(AppDbContext db, int boardId, int userId)
    {
        var (board, user) = await RequireMemberAsync(db, boardId, userId);
        if (board.OwnerId != userId)
            throw new BoardException("Это действие доступно только владельцу доски.");
        return (board, user);
    }

    private static void AddActivity(AppDbContext db, int boardId, User user, string message) =>
        db.Activities.Add(new Activity
        {
            BoardId = boardId,
            ActorUserId = user.Id,
            ActorNick = user.Nick,
            Message = message,
            CreatedAt = DateTime.UtcNow,
        });

    public async Task AddColumnAsync(int boardId, int userId, string name)
    {
        name = ValidateName(name, "Название колонки", 60);
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireOwnerAsync(db, boardId, userId);

        var last = await db.Columns.Where(c => c.BoardId == boardId)
            .MaxAsync(c => (int?)c.Position) ?? 0;
        db.Columns.Add(new BoardColumn { BoardId = boardId, Name = name, Position = last + Positions.Step });
        AddActivity(db, boardId, user, $"добавил(а) колонку «{name}»");
        await db.SaveChangesAsync();
    }

    public async Task RenameColumnAsync(int boardId, int userId, int columnId, string name)
    {
        name = ValidateName(name, "Название колонки", 60);
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireOwnerAsync(db, boardId, userId);

        var column = await db.Columns.FirstOrDefaultAsync(c => c.Id == columnId && c.BoardId == boardId)
                     ?? throw new BoardException("Колонка не найдена.");
        if (column.Name == name) return;

        var old = column.Name;
        column.Name = name;
        AddActivity(db, boardId, user, $"переименовал(а) колонку «{old}» в «{name}»");
        await db.SaveChangesAsync();
    }

    public async Task MoveColumnAsync(int boardId, int userId, int columnId, int direction)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireOwnerAsync(db, boardId, userId);

        var columns = await db.Columns.Where(c => c.BoardId == boardId)
            .OrderBy(c => c.Position).ToListAsync();
        var i = columns.FindIndex(c => c.Id == columnId);
        if (i < 0) throw new BoardException("Колонка не найдена.");

        var j = i + Math.Sign(direction);
        if (j < 0 || j >= columns.Count) return;   // уже с краю

        (columns[i].Position, columns[j].Position) = (columns[j].Position, columns[i].Position);
        AddActivity(db, boardId, user, $"изменил(а) порядок колонок: «{columns[i].Name}» и «{columns[j].Name}»");
        await db.SaveChangesAsync();
    }

    public async Task DeleteColumnAsync(int boardId, int userId, int columnId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireOwnerAsync(db, boardId, userId);

        var column = await db.Columns.FirstOrDefaultAsync(c => c.Id == columnId && c.BoardId == boardId)
                     ?? throw new BoardException("Колонка не найдена.");

        // Каскад в схеме удалил бы карточки молча — поэтому непустую колонку не удаляем.
        var hasCards = await db.Cards.AnyAsync(c => c.ColumnId == columnId && c.DeletedAt == null);
        if (hasCards)
            throw new BoardException("Колонка не пуста: сначала переместите карточки в другую колонку.");

        db.Columns.Remove(column);
        AddActivity(db, boardId, user, $"удалил(а) колонку «{column.Name}»");
        await db.SaveChangesAsync();
    }

    public async Task AddCardAsync(int boardId, int userId, int columnId, string title)
    {
        title = ValidateName(title, "Название карточки", 200);
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireMemberAsync(db, boardId, userId);

        var column = await db.Columns.FirstOrDefaultAsync(c => c.Id == columnId && c.BoardId == boardId)
                     ?? throw new BoardException("Колонка не найдена.");

        var last = await db.Cards.Where(c => c.ColumnId == columnId)
            .MaxAsync(c => (int?)c.Position) ?? 0;
        var now = DateTime.UtcNow;
        db.Cards.Add(new Card
        {
            BoardId = boardId,
            ColumnId = columnId,
            Title = title,
            Position = last + Positions.Step,
            CreatedById = userId,
            CreatedAt = now,
            UpdatedAt = now,
        });
        AddActivity(db, boardId, user, $"добавил(а) карточку «{title}» в «{column.Name}»");
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Переносит карточку в колонку targetColumnId на место с индексом targetIndex
    /// (индекс считается в списке этой колонки БЕЗ самой карточки; слишком большой — в конец).
    /// </summary>
    public async Task MoveCardAsync(int boardId, int userId, int cardId, int targetColumnId, int targetIndex)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireMemberAsync(db, boardId, userId);

        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == cardId && c.BoardId == boardId && c.DeletedAt == null)
                   ?? throw new BoardException("Карточка не найдена.");
        var target = await db.Columns.FirstOrDefaultAsync(c => c.Id == targetColumnId && c.BoardId == boardId)
                     ?? throw new BoardException("Колонка не найдена.");

        var sameColumn = card.ColumnId == targetColumnId;
        var siblings = await db.Cards
            .Where(c => c.ColumnId == targetColumnId && c.DeletedAt == null && c.Id != cardId)
            .OrderBy(c => c.Position)
            .ToListAsync();

        var index = Math.Clamp(targetIndex, 0, siblings.Count);

        if (sameColumn)
        {
            var currentIndex = siblings.Count(c => c.Position < card.Position);
            if (currentIndex == index) return;   // карточка уже на этом месте
        }

        int? prev = index > 0 ? siblings[index - 1].Position : null;
        int? next = index < siblings.Count ? siblings[index].Position : null;
        var newPosition = Positions.Between(prev, next);

        card.ColumnId = targetColumnId;
        card.UpdatedAt = DateTime.UtcNow;

        if (newPosition is int p)
        {
            card.Position = p;   // обычный случай: обновляется одна строка
        }
        else
        {
            // Зазор исчерпан: перенумеруем колонку заново с шагом 10.
            var ordered = new List<Card>(siblings);
            ordered.Insert(index, card);
            Positions.Renumber(ordered, (c, pos) => c.Position = pos);
        }

        AddActivity(db, boardId, user, sameColumn
            ? $"изменил(а) порядок карточки «{card.Title}» в колонке «{target.Name}»"
            : $"переместил(а) карточку «{card.Title}» в колонку «{target.Name}»");
        await db.SaveChangesAsync();
    }
}
