using System.Collections.Concurrent;

namespace TeamBoard.Services;

public record PresenceUser(int UserId, string Nick, string Color);

/// <summary>
/// Кто сейчас смотрит доску. Хранится только в памяти: boardId → (вкладка → пользователь).
/// Вкладка = экземпляр компонента Board; Guid живёт, пока вкладка открыта на этой доске.
/// </summary>
public class PresenceService
{
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<Guid, PresenceUser>> _boards = new();
    private readonly BoardEvents _events;

    public PresenceService(BoardEvents events) => _events = events;

    public void Join(int boardId, Guid connectionId, PresenceUser user)
    {
        _boards.GetOrAdd(boardId, _ => new ConcurrentDictionary<Guid, PresenceUser>())[connectionId] = user;
        _events.Raise(boardId, BoardEventKind.PresenceChanged);
    }

    public void Leave(int boardId, Guid connectionId)
    {
        if (_boards.TryGetValue(boardId, out var users) && users.TryRemove(connectionId, out _))
            _events.Raise(boardId, BoardEventKind.PresenceChanged);
    }

    /// <summary>Пользователи онлайн; человек с двумя вкладками в списке один раз.</summary>
    public IReadOnlyList<PresenceUser> GetOnline(int boardId) =>
        _boards.TryGetValue(boardId, out var users)
            ? users.Values
                .GroupBy(u => u.UserId)
                .Select(g => g.First())
                .OrderBy(u => u.Nick, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : Array.Empty<PresenceUser>();
}
