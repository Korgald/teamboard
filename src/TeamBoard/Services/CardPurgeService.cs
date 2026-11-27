using Microsoft.EntityFrameworkCore;
using TeamBoard.Data;

namespace TeamBoard.Services;

/// <summary>
/// Фоновая очистка: раз в UndoWindow физически удаляет карточки, которые были
/// мягко удалены (DeletedAt) дольше UndoWindow назад. Это один SQL-запрос DELETE,
/// карточки в память не загружаются.
/// </summary>
public class CardPurgeService : BackgroundService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ILogger<CardPurgeService> _log;

    public CardPurgeService(IDbContextFactory<AppDbContext> factory, ILogger<CardPurgeService> log)
    {
        _factory = factory;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(BoardService.UndoWindow);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var db = await _factory.CreateDbContextAsync(stoppingToken);
                    var cutoff = DateTime.UtcNow - BoardService.UndoWindow;
                    var removed = await db.Cards
                        .Where(c => c.DeletedAt != null && c.DeletedAt < cutoff)
                        .ExecuteDeleteAsync(stoppingToken);
                    if (removed > 0)
                        _log.LogInformation("Очистка: окончательно удалено карточек — {Count}", removed);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Сбой одной итерации не должен останавливать очистку.
                    _log.LogError(ex, "Ошибка очистки удалённых карточек");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // штатная остановка приложения
        }
    }
}
