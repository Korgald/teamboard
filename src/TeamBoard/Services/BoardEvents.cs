using System.Collections.Concurrent;

namespace TeamBoard.Services;

public enum BoardEventKind
{
    /// <summary>Данные доски изменились — подписчикам нужно перечитать их из БД.</summary>
    DataChanged,
    /// <summary>Изменился список «кто онлайн» — достаточно перерисовать, БД не нужна.</summary>
    PresenceChanged,
}

/// <summary>
/// Внутрипроцессная шина событий: «на доске N что-то произошло».
/// Рассылка идёт ТОЛЬКО подписчикам этой доски, а не всем открытым вкладкам.
/// Сами обновления до браузера доставляет Blazor Server (SignalR-соединение circuit).
/// </summary>
public class BoardEvents
{
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<Guid, Func<BoardEventKind, Task>>> _subscribers = new();
    private readonly ILogger<BoardEvents> _log;

    public BoardEvents(ILogger<BoardEvents> log) => _log = log;

    /// <summary>Подписывает обработчик на события доски. Вызовите Dispose у результата, чтобы отписаться.</summary>
    public IDisposable Subscribe(int boardId, Func<BoardEventKind, Task> handler)
    {
        var id = Guid.NewGuid();
        var handlers = _subscribers.GetOrAdd(boardId, _ => new ConcurrentDictionary<Guid, Func<BoardEventKind, Task>>());
        handlers[id] = handler;

        return new Subscription(() =>
        {
            if (_subscribers.TryGetValue(boardId, out var h))
                h.TryRemove(id, out _);
        });
    }

    /// <summary>Сообщает подписчикам доски boardId о событии. Не ждёт обработчиков.</summary>
    public void Raise(int boardId, BoardEventKind kind = BoardEventKind.DataChanged)
    {
        if (!_subscribers.TryGetValue(boardId, out var handlers) || handlers.IsEmpty)
            return;

        _log.LogInformation("Событие {Kind} доски {BoardId}: получателей {Count}", kind, boardId, handlers.Count);

        foreach (var handler in handlers.Values)
            _ = InvokeSafeAsync(handler, kind);
    }

    private async Task InvokeSafeAsync(Func<BoardEventKind, Task> handler, BoardEventKind kind)
    {
        try
        {
            await handler(kind);
        }
        catch (Exception ex)
        {
            // Чаще всего вкладку закрыли прямо сейчас (компонент уже уничтожен). Для остальных это не помеха.
            _log.LogDebug(ex, "Обработчик события доски завершился с ошибкой");
        }
    }

    private sealed class Subscription : IDisposable
    {
        private Action? _dispose;
        public Subscription(Action dispose) => _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
