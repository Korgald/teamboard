using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TeamBoard.Data;
using TeamBoard.Services;

namespace TeamBoard.Tests;

public record CardRow(int Id, string Title, int Position);

/// <summary>
/// Изолированная среда для одного теста: своя база SQLite в памяти + настоящий BoardService.
/// Соединение держим открытым, иначе база в памяти исчезнет вместе с ним.
/// </summary>
public sealed class TestEnv : IDisposable
{
    private readonly SqliteConnection _connection;

    public IDbContextFactory<AppDbContext> Factory { get; }
    public BoardEvents Events { get; }
    public BoardService Service { get; }

    public TestEnv()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        Factory = new SharedConnectionFactory(_connection);
        using (var db = Factory.CreateDbContext())
            db.Database.EnsureCreated();

        Events = new BoardEvents(NullLogger<BoardEvents>.Instance);
        Service = new BoardService(Factory, Events);
    }

    public async Task<int> AddUserAsync(string nick)
    {
        await using var db = Factory.CreateDbContext();
        var user = new User { Nick = nick };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>Создаёт пользователя-владельца и доску; возвращает Id владельца, доски и трёх колонок.</summary>
    public async Task<(int OwnerId, int BoardId, int[] Columns)> CreateBoardAsync(string ownerNick = "alice")
    {
        var owner = await AddUserAsync(ownerNick);
        var boardId = await Service.CreateBoardAsync(owner, "Тестовая доска");
        var view = await Service.GetBoardAsync(boardId, owner);
        return (owner, boardId, view!.Columns.Select(c => c.Id).ToArray());
    }

    /// <summary>Добавляет участника напрямую в БД (в обход вступления по коду).</summary>
    public async Task AddMemberAsync(int boardId, int userId)
    {
        await using var db = Factory.CreateDbContext();
        db.BoardMembers.Add(new BoardMember { BoardId = boardId, UserId = userId });
        await db.SaveChangesAsync();
    }

    public async Task AddCardsAsync(int boardId, int userId, int columnId, params string[] titles)
    {
        foreach (var title in titles)
            await Service.AddCardAsync(boardId, userId, columnId, title);
    }

    /// <summary>Карточки колонки (без мягко удалённых) в порядке Position — прямо из БД.</summary>
    public async Task<List<CardRow>> CardsAsync(int columnId)
    {
        await using var db = Factory.CreateDbContext();
        return await db.Cards.AsNoTracking()
            .Where(c => c.ColumnId == columnId && c.DeletedAt == null)
            .OrderBy(c => c.Position)
            .Select(c => new CardRow(c.Id, c.Title, c.Position))
            .ToListAsync();
    }

    public async Task<int> ActivityCountAsync(int boardId)
    {
        await using var db = Factory.CreateDbContext();
        return await db.Activities.CountAsync(a => a.BoardId == boardId);
    }

    public void Dispose() => _connection.Dispose();

    private sealed class SharedConnectionFactory : IDbContextFactory<AppDbContext>
    {
        private readonly SqliteConnection _connection;
        public SharedConnectionFactory(SqliteConnection connection) => _connection = connection;

        public AppDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
    }
}
