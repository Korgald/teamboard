using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Playwright;
using Xunit;

namespace TeamBoard.E2E;

/// <summary>
/// Поднимает НАСТОЯЩЕЕ приложение (dotnet run) на свободном порту с чистой временной базой
/// и запускает Chromium. Один экземпляр на тестовый класс.
/// Чтобы видеть браузер: $env:E2E_HEADED = "1" перед запуском тестов.
/// </summary>
public sealed class AppFixture : IAsyncLifetime
{
    private readonly StringBuilder _output = new();
    private Process? _process;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string _dbPath = "";

    public string BaseUrl { get; private set; } = "";

    public async Task InitializeAsync()
    {
        // Только Chromium. Если он уже скачан, команда отрабатывает за секунды.
        var exitCode = Microsoft.Playwright.Program.Main(new[] { "install", "chromium" });
        if (exitCode != 0)
            throw new InvalidOperationException($"Не удалось установить Chromium для Playwright (код {exitCode}). Проверьте интернет.");

        var projectDir = Path.Combine(FindRepoRoot(), "src", "TeamBoard");
        BaseUrl = $"http://localhost:{GetFreePort()}";
        _dbPath = Path.Combine(Path.GetTempPath(), $"teamboard-e2e-{Guid.NewGuid():N}.db");

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "run", "--no-build", "--no-launch-profile", "--project", projectDir, "--urls", BaseUrl })
            psi.ArgumentList.Add(arg);
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        psi.Environment["ConnectionStrings__Default"] = $"Data Source={_dbPath}";   // чистая база, не ваша рабочая

        _process = new Process { StartInfo = psi };
        _process.OutputDataReceived += (_, e) => Append(e.Data);
        _process.ErrorDataReceived += (_, e) => Append(e.Data);
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        await WaitUntilReadyAsync();

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = Environment.GetEnvironmentVariable("E2E_HEADED") != "1",
        });
        Assertions.SetDefaultExpectTimeout(10_000);
    }

    /// <summary>Отдельный «браузерный профиль»: у каждого контекста свои cookie, то есть свой пользователь.</summary>
    public Task<IBrowserContext> NewContextAsync() => _browser!.NewContextAsync();

    public async Task DisposeAsync()
    {
        if (_browser is not null) await _browser.CloseAsync();
        _playwright?.Dispose();

        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(_dbPath + suffix); } catch { /* временный файл, не страшно */ }
        }
    }

    private async Task WaitUntilReadyAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(90);

        while (DateTime.UtcNow < deadline)
        {
            if (_process!.HasExited)
                throw new InvalidOperationException($"Приложение завершилось при старте.\n{Output()}");

            try
            {
                var response = await http.GetAsync($"{BaseUrl}/login");
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { /* ещё не слушает */ }
            catch (TaskCanceledException) { /* таймаут запроса */ }

            await Task.Delay(500);
        }
        throw new TimeoutException($"Приложение не ответило за 90 секунд.\n{Output()}");
    }

    private void Append(string? line)
    {
        if (line is null) return;
        lock (_output) _output.AppendLine(line);
    }

    private string Output()
    {
        lock (_output) return _output.ToString();
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "TeamBoard", "TeamBoard.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Не найден корень репозитория (src/TeamBoard/TeamBoard.csproj).");
    }
}
