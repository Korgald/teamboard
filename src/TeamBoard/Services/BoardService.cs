using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TeamBoard.Data;

namespace TeamBoard.Services;

public enum BoardRole { Owner, Member }
public enum JoinResult { Joined, AlreadyMember, NotFound }

public record BoardListItem(int Id, string Name, bool IsOwner, int MembersCount);
public record MemberView(int UserId, string Nick, string Color, bool IsOwner, string? Role);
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

    /// <summary>Колонки новой доски — статусы задач слева направо.</summary>
    public static readonly string[] DefaultColumns =
        { "Бэклог", "К выполнению", "В работе", "На проверке", "Готово" };

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly BoardEvents _events;

    public BoardService(IDbContextFactory<AppDbContext> factory, BoardEvents events)
    {
        _factory = factory;
        _events = events;
    }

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
            board.Members.Add(new BoardMember { UserId = userId, JoinedAt = now, Role = MemberRoles.TeamLead });
            for (var i = 0; i < DefaultColumns.Length; i++)
                board.Columns.Add(new BoardColumn { Name = DefaultColumns[i], Position = (i + 1) * Positions.Step });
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

    public async Task<(JoinResult Result, int? BoardId)> JoinByCodeAsync(int userId, string code, string? role = null)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        var memberRole = MemberRoles.Normalize(role);   // неизвестная роль — ошибка до любых обращений к БД
        if (code.Length != 6) return (JoinResult.NotFound, null);

        await using var db = await _factory.CreateDbContextAsync();
        var board = await db.Boards.AsNoTracking().FirstOrDefaultAsync(b => b.InviteCode == code);
        if (board is null) return (JoinResult.NotFound, null);

        var already = await db.BoardMembers.AnyAsync(m => m.BoardId == board.Id && m.UserId == userId);
        if (already) return (JoinResult.AlreadyMember, board.Id);

        var user = await db.Users.FindAsync(userId)
                   ?? throw new InvalidOperationException("Пользователь не найден.");
        var now = DateTime.UtcNow;
        db.BoardMembers.Add(new BoardMember { BoardId = board.Id, UserId = userId, JoinedAt = now, Role = memberRole });
        db.Activities.Add(new Activity
        {
            BoardId = board.Id,
            ActorUserId = userId,
            ActorNick = user.Nick,
            Message = memberRole is null
                ? "присоединился(лась) к доске"
                : $"присоединился(лась) к доске как «{memberRole}»",
            CreatedAt = now,
        });

        try
        {
            await db.SaveChangesAsync();
            _events.Raise(board.Id);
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
            .Select(m => new { m.UserId, m.User.Nick, m.User.Color, m.Role })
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
            members.Select(m => new MemberView(m.UserId, m.Nick, m.Color, m.UserId == board.OwnerId, m.Role)).ToList());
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
        _events.Raise(boardId);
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
        _events.Raise(boardId);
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
        _events.Raise(boardId);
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
        _events.Raise(boardId);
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
        _events.Raise(boardId);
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
        _events.Raise(boardId);
    }

    // ================= Этап 3: редактор карточки =================

    /// <summary>Свежие данные карточки для редактора; null — нет доступа или карточки нет.</summary>
    public async Task<CardEdit?> GetCardAsync(int boardId, int userId, int cardId)
    {
        await using var db = await _factory.CreateDbContextAsync();

        var isMember = await db.BoardMembers.AnyAsync(m => m.BoardId == boardId && m.UserId == userId);
        if (!isMember) return null;

        return await db.Cards.AsNoTracking()
            .Where(c => c.Id == cardId && c.BoardId == boardId && c.DeletedAt == null)
            .Select(c => new CardEdit(c.Id, c.Title, c.Description, c.AssigneeId, c.DueDate, c.Label, c.Priority))
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Сохраняет правки карточки. Проверки делаются здесь, а не только в форме:
    /// интерфейсу доверять нельзя. Конфликты правок — last-write-wins (осознанное упрощение).
    /// </summary>
    public async Task UpdateCardAsync(int boardId, int userId, CardEdit input)
    {
        var title = ValidateName(input.Title, "Название карточки", 200);

        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description is { Length: > 4000 })
            throw new BoardException("Описание: не больше 4000 символов.");

        var label = string.IsNullOrWhiteSpace(input.Label) ? null : input.Label.Trim();
        if (label is { Length: > 32 })
            throw new BoardException("Метка: не больше 32 символов.");

        if (input.Priority is < 0 or > 3)
            throw new BoardException("Приоритет: число от 0 до 3.");

        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireMemberAsync(db, boardId, userId);

        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == input.Id && c.BoardId == boardId && c.DeletedAt == null)
                   ?? throw new BoardException("Карточка не найдена (возможно, её уже удалили).");

        // Исполнитель обязан быть участником ЭТОЙ доски — проверяем на сервере.
        string? assigneeNick = null;
        if (input.AssigneeId is int assigneeId)
        {
            assigneeNick = await db.BoardMembers
                .Where(m => m.BoardId == boardId && m.UserId == assigneeId)
                .Select(m => m.User.Nick)
                .FirstOrDefaultAsync()
                ?? throw new BoardException("Исполнитель должен быть участником доски.");
        }

        var oldTitle = card.Title;
        var changes = new List<string>();

        if (card.Title != title)
        {
            changes.Add($"название → «{title}»");
            card.Title = title;
        }
        if (card.Description != description)
        {
            changes.Add("описание");
            card.Description = description;
        }
        if (card.AssigneeId != input.AssigneeId)
        {
            changes.Add($"исполнитель → {assigneeNick ?? "не назначен"}");
            card.AssigneeId = input.AssigneeId;
        }
        if (card.DueDate != input.DueDate)
        {
            changes.Add("срок → " + (input.DueDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "нет"));
            card.DueDate = input.DueDate;
        }
        if (card.Label != label)
        {
            changes.Add($"метка → {label ?? "нет"}");
            card.Label = label;
        }
        if (card.Priority != input.Priority)
        {
            changes.Add($"приоритет → {input.Priority}");
            card.Priority = input.Priority;
        }

        if (changes.Count == 0) return;   // ничего не поменялось — не пишем ни карточку, ни журнал

        card.UpdatedAt = DateTime.UtcNow;

        var message = $"изменил(а) карточку «{oldTitle}»: {string.Join(", ", changes)}";
        if (message.Length > 500) message = message[..499] + "…";   // колонка Message — 500 символов
        AddActivity(db, boardId, user, message);

        await db.SaveChangesAsync();   // карточка и журнал — одной транзакцией
        _events.Raise(boardId);
    }

    // ================= Этап 4: мягкое удаление, отмена, история =================

    /// <summary>Сколько секунд можно отменить удаление. Столько же — до физической очистки.</summary>
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(5);

    public async Task DeleteCardAsync(int boardId, int userId, int cardId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireMemberAsync(db, boardId, userId);

        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == cardId && c.BoardId == boardId && c.DeletedAt == null)
                   ?? throw new BoardException("Карточка не найдена (возможно, её уже удалили).");

        var now = DateTime.UtcNow;
        card.DeletedAt = now;   // мягкое удаление: строка остаётся, но во всех выборках отфильтрована
        card.UpdatedAt = now;
        AddActivity(db, boardId, user, $"удалил(а) карточку «{card.Title}»");
        await db.SaveChangesAsync();
        _events.Raise(boardId);
    }

    public async Task RestoreCardAsync(int boardId, int userId, int cardId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireMemberAsync(db, boardId, userId);

        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == cardId && c.BoardId == boardId && c.DeletedAt != null)
                   ?? throw new BoardException("Карточку уже не вернуть: она удалена окончательно.");

        // Окно отмены проверяем на сервере, а не только таймером в браузере (+1 с на задержку сети).
        if (DateTime.UtcNow - card.DeletedAt!.Value > UndoWindow + TimeSpan.FromSeconds(1))
            throw new BoardException("Время на отмену удаления истекло.");

        var siblings = await db.Cards
            .Where(c => c.ColumnId == card.ColumnId && c.DeletedAt == null)
            .OrderBy(c => c.Position)
            .ToListAsync();

        card.DeletedAt = null;
        card.UpdatedAt = DateTime.UtcNow;

        // Пока карточка была «удалена», на её позицию мог встать другой элемент.
        // Если позиции совпали — вставляем карточку перед ним и перенумеровываем колонку.
        if (siblings.Any(s => s.Position == card.Position))
        {
            var index = siblings.FindIndex(s => s.Position >= card.Position);
            var ordered = new List<Card>(siblings);
            ordered.Insert(index, card);
            Positions.Renumber(ordered, (c, pos) => c.Position = pos);
        }

        AddActivity(db, boardId, user, $"вернул(а) карточку «{card.Title}»");

        try
        {
            await db.SaveChangesAsync();
            _events.Raise(boardId);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Фоновая очистка успела удалить строку между чтением и сохранением.
            throw new BoardException("Карточку уже не вернуть: она удалена окончательно.");
        }
    }

    /// <summary>Последние события доски, новые сверху. Запрос идёт по индексу Activities(BoardId, CreatedAt).</summary>
    public async Task<List<ActivityView>> GetActivitiesAsync(int boardId, int userId, int take = 30)
    {
        await using var db = await _factory.CreateDbContextAsync();

        var isMember = await db.BoardMembers.AnyAsync(m => m.BoardId == boardId && m.UserId == userId);
        if (!isMember) return new List<ActivityView>();

        return await db.Activities.AsNoTracking()
            .Where(a => a.BoardId == boardId)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Take(take)
            .Select(a => new ActivityView(a.ActorNick, a.Message, a.CreatedAt))
            .ToListAsync();
    }

    // ================= Этап 8: рабочие роли участников =================

    /// <summary>Участник выбирает (или сбрасывает пустым значением) свою рабочую роль на этой доске.</summary>
    public async Task SetMyRoleAsync(int boardId, int userId, string? role)
    {
        var newRole = MemberRoles.Normalize(role);

        await using var db = await _factory.CreateDbContextAsync();
        var (_, user) = await RequireMemberAsync(db, boardId, userId);

        var member = await db.BoardMembers.FirstAsync(m => m.BoardId == boardId && m.UserId == userId);
        if (member.Role == newRole) return;   // ничего не поменялось

        member.Role = newRole;
        AddActivity(db, boardId, user,
            newRole is null ? "сбросил(а) рабочую роль" : $"выбрал(а) роль «{newRole}»");
        await db.SaveChangesAsync();
        _events.Raise(boardId);
    }
}
