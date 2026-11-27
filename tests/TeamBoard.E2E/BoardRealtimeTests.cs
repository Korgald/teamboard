using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace TeamBoard.E2E;

/// <summary>
/// Сценарий: регистрация → доска → карточка → второй пользователь (другой браузерный профиль)
/// вступает по коду → первый переносит карточку → второй видит перенос без обновления страницы.
/// Перенос в приложении сделан кнопками (◀ ▲ ▼ ▶), поэтому тест нажимает кнопку «В следующую колонку».
/// </summary>
public class BoardRealtimeTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public BoardRealtimeTests(AppFixture app) => _app = app;

    [Fact]
    public async Task Card_moved_by_one_user_appears_in_the_other_browser_without_reload()
    {
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var aliceNick = $"alice_{suffix}";
        var bobNick = $"bob_{suffix}";
        var title = $"Карточка {suffix}";

        await using var contextA = await _app.NewContextAsync();
        await using var contextB = await _app.NewContextAsync();
        var a = await contextA.NewPageAsync();
        var b = await contextB.NewPageAsync();

        // 1. Регистрация (вход по нику создаёт пользователя) и новая доска у первого пользователя.
        await LoginAsync(a, aliceNick);
        await a.GetByPlaceholder("Название доски").FillAsync("E2E-доска");
        await a.GetByRole(AriaRole.Button, new() { Name = "Создать", Exact = true }).ClickAsync();
        await a.WaitForURLAsync(new Regex(@"/board/\d+$"));

        // 2. Карточка в первой колонке.
        var firstColumn = a.Locator("section.tb-column").First;
        await firstColumn.GetByPlaceholder("Новая карточка").FillAsync(title);
        await firstColumn.GetByRole(AriaRole.Button, new() { Name = "+", Exact = true }).ClickAsync();
        await Expect(CardIn(a, 0, title)).ToBeVisibleAsync();

        // 3. Второй пользователь в другом браузерном профиле вступает по коду приглашения.
        await Expect(a.Locator("code")).ToBeVisibleAsync();
        var inviteCode = (await a.Locator("code").InnerTextAsync()).Trim();

        await LoginAsync(b, bobNick);
        await b.GetByPlaceholder("Код из 6 символов").FillAsync(inviteCode);
        await b.GetByRole(AriaRole.Button, new() { Name = "Вступить", Exact = true }).ClickAsync();
        await b.WaitForURLAsync(new Regex(@"/board/\d+$"));
        await Expect(CardIn(b, 0, title)).ToBeVisibleAsync();

        // 4. Первый переносит карточку в следующую колонку.
        await CardIn(a, 0, title).GetByTitle("В следующую колонку").ClickAsync();
        await Expect(CardIn(a, 1, title)).ToBeVisibleAsync();

        // 5. Второй видит это сам, без перезагрузки страницы (real-time).
        await Expect(CardIn(b, 1, title)).ToBeVisibleAsync();
        await Expect(CardIn(b, 0, title)).ToHaveCountAsync(0);

        // 6. История у второго пользователя тоже обновилась, а первый отмечен как «на доске».
        await Expect(b.Locator(".tb-history li", new() { HasText = "переместил(а) карточку" })).ToBeVisibleAsync();
        await Expect(b.Locator(".tb-chip.tb-online", new() { HasText = aliceNick })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Card_dragged_with_the_mouse_moves_to_another_column_for_both_users()
    {
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var title = $"Перетащить {suffix}";

        await using var contextA = await _app.NewContextAsync();
        await using var contextB = await _app.NewContextAsync();
        var a = await contextA.NewPageAsync();
        var b = await contextB.NewPageAsync();

        // Диагностика: консоль браузера и неудачные запросы попадут в текст ошибки, если тест упадёт.
        var browserLog = new List<string>();
        a.Console += (_, m) => { lock (browserLog) browserLog.Add($"[console.{m.Type}] {m.Text}"); };
        a.PageError += (_, error) => { lock (browserLog) browserLog.Add($"[pageerror] {error}"); };
        a.Response += (_, r) =>
        {
            if (r.Status >= 400) lock (browserLog) browserLog.Add($"[http {r.Status}] {r.Url}");
        };

        try
        {
            // Первый пользователь: доска и карточка в первой колонке.
            await LoginAsync(a, $"alice_{suffix}");
            await a.GetByPlaceholder("Название доски").FillAsync("E2E-перетаскивание");
            await a.GetByRole(AriaRole.Button, new() { Name = "Создать", Exact = true }).ClickAsync();
            await a.WaitForURLAsync(new Regex(@"/board/\d+$"));
            var firstColumn = a.Locator("section.tb-column").First;
            await firstColumn.GetByPlaceholder("Новая карточка").FillAsync(title);
            await firstColumn.GetByRole(AriaRole.Button, new() { Name = "+", Exact = true }).ClickAsync();
            await Expect(CardIn(a, 0, title)).ToBeVisibleAsync();

            // Второй пользователь вступает по коду.
            await Expect(a.Locator("code")).ToBeVisibleAsync();
            var inviteCode = (await a.Locator("code").InnerTextAsync()).Trim();
            await LoginAsync(b, $"bob_{suffix}");
            await b.GetByPlaceholder("Код из 6 символов").FillAsync(inviteCode);
            await b.GetByRole(AriaRole.Button, new() { Name = "Вступить", Exact = true }).ClickAsync();
            await b.WaitForURLAsync(new Regex(@"/board/\d+$"));
            await Expect(CardIn(b, 0, title)).ToBeVisibleAsync();

            // Перетаскиваем мышью за «ручку» ⠿ во вторую колонку. Движения плавные и в несколько шагов:
            // браузер начинает перетаскивание только после сдвига мыши и разрешает drop,
            // когда успел обработать хотя бы одно событие dragover над колонкой.
            var handle = (await CardIn(a, 0, title).Locator(".tb-handle").BoundingBoxAsync())!;
            var target = (await a.Locator("section.tb-column").Nth(1).BoundingBoxAsync())!;
            var startX = handle.X + handle.Width / 2;
            var startY = handle.Y + handle.Height / 2;
            var endX = target.X + target.Width / 2;
            var endY = target.Y + target.Height / 2;

            await a.Mouse.MoveAsync(startX, startY);
            await a.Mouse.DownAsync();
            await a.Mouse.MoveAsync(startX + 12, startY + 12, new() { Steps = 4 });   // начало перетаскивания
            await a.Mouse.MoveAsync(endX, endY, new() { Steps = 20 });                // плавно до колонки: набегают dragover
            await a.Mouse.MoveAsync(endX, endY + 3, new() { Steps = 2 });
            await a.Mouse.UpAsync();

            await Expect(CardIn(a, 1, title)).ToBeVisibleAsync();
            await Expect(CardIn(b, 1, title)).ToBeVisibleAsync();      // второй видит без обновления страницы
            await Expect(CardIn(b, 0, title)).ToHaveCountAsync(0);
        }
        catch (Exception ex)
        {
            string log;
            lock (browserLog) log = string.Join("\n", browserLog);
            throw new InvalidOperationException(
                $"{ex.Message}\n\n--- Консоль браузера первого пользователя ---\n{(log.Length == 0 ? "(пусто)" : log)}", ex);
        }
    }

    private async Task LoginAsync(IPage page, string nick)
    {
        await page.GotoAsync($"{_app.BaseUrl}/login");
        await page.Locator("#nick").FillAsync(nick);
        await page.GetByRole(AriaRole.Button, new() { Name = "Войти" }).ClickAsync();
        // Событие load не ждём: интерактивная страница Blazor готова, когда в ней появились элементы
        // (то есть соединение с сервером установлено) — это надёжнее и не зависает на загрузке ресурсов.
        await page.WaitForURLAsync(new Regex("/boards$"), new() { WaitUntil = WaitUntilState.Commit });
        await Expect(page.GetByPlaceholder("Название доски")).ToBeVisibleAsync();
    }

    private static ILocator CardIn(IPage page, int columnIndex, string title) =>
        page.Locator("section.tb-column").Nth(columnIndex)
            .Locator("article.tb-card", new() { HasText = title });
}
