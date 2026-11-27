using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using TeamBoard.Components;
using TeamBoard.Data;
using TeamBoard.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// Фабрика контекстов: каждый запрос к БД получает свой короткий DbContext.
builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Default") ?? "Data Source=teamboard.db"));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "teamboard.auth";
        options.LoginPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddScoped<BoardService>();
builder.Services.AddHostedService<CardPurgeService>();   // очистка мягко удалённых карточек

// Real-time: шина событий и присутствие — по одному экземпляру на всё приложение.
builder.Services.AddSingleton<BoardEvents>();
builder.Services.AddSingleton<PresenceService>();

// Сколько сервер держит «оборванный» circuit (по умолчанию 3 минуты). От этого зависит,
// как быстро человек с пропавшей сетью исчезнет из списка «онлайн».
builder.Services.Configure<CircuitOptions>(o => o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(60));

var app = builder.Build();

// При запуске: миграции, WAL, seed. EF.IsDesignTime == true, когда код запускают
// инструменты `dotnet ef` — в этот момент трогать базу не нужно.
if (!EF.IsDesignTime)
{
    var factory = app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");   // режим хранится в самом файле БД
    await DbSeeder.SeedAsync(db);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

// HTTPS-редирект не включаем: приложение слушает http://localhost:5000,
// а TLS для публичного демо обеспечивает cloudflared.
app.UseStaticFiles(new StaticFileOptions
{
    // В разработке браузер каждый раз сверяется с сервером: после правки teamboard.css
    // не нужен Ctrl+F5. В рабочем режиме действует обычное кэширование.
    OnPrepareResponse = ctx =>
    {
        if (app.Environment.IsDevelopment())
            ctx.Context.Response.Headers.CacheControl = "no-cache";
    },
});
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapGet("/", () => Results.Redirect("/boards"));

// Выход — обычный HTTP-эндпоинт: cookie, как и при входе, меняется только вне интерактивного компонента.
app.MapPost("/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
}).DisableAntiforgery();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
