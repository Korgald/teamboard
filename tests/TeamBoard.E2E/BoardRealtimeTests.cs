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

    private async Task LoginAsync(IPage page, string nick)
    {
        await page.GotoAsync($"{_app.BaseUrl}/login");
        await page.Locator("#nick").FillAsync(nick);
        await page.GetByRole(AriaRole.Button, new() { Name = "Войти" }).ClickAsync();
        await page.WaitForURLAsync(new Regex("/boards$"));
    }

    private static ILocator CardIn(IPage page, int columnIndex, string title) =>
        page.Locator("section.tb-column").Nth(columnIndex)
            .Locator("article.tb-card", new() { HasText = title });
}
