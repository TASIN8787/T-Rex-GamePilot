using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class InfrastructureSmokeTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void WindowsAppPaths_RejectsPathTraversalAndAbsoluteSubPaths()
    {
        var paths = new WindowsAppPaths(_tempRoot);

        var traversal = paths.ResolveSafeSubPath(paths.ExportsDirectory, "..\\..\\escape.json");
        var absolute = paths.ResolveSafeSubPath(paths.ExportsDirectory, @"C:\Windows\System32\cmd.exe");
        var valid = paths.ResolveSafeSubPath(paths.ExportsDirectory, "report-2026.json");

        Assert.True(traversal.IsFailure);
        Assert.Equal("PATH_TRAVERSAL_BLOCKED", traversal.Error?.Code);

        Assert.True(absolute.IsFailure);
        Assert.Equal("PATH_ROOTED_NOT_ALLOWED", absolute.Error?.Code);

        Assert.True(valid.IsSuccess);
        Assert.StartsWith(paths.ExportsDirectory, valid.Value, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DependencyInjection_ComposesCoreAndInfrastructureCleanly()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Information));
        services.AddGamePilotCoreAndInfrastructure(_tempRoot);

        using var provider = services.BuildServiceProvider();

        var paths = provider.GetRequiredService<IAppPaths>();
        var catalog = provider.GetRequiredService<INavigationCatalog>();
        var db = provider.GetRequiredService<ILocalDatabaseService>();
        var store = provider.GetRequiredService<ISettingsStore>();
        var logger = provider.GetRequiredService<ILogger<InfrastructureSmokeTests>>();

        paths.EnsureDirectoriesExist();
        var init = await db.InitializeAsync();
        Assert.True(init.IsSuccess);
        logger.LogInformation("Smoke test log entry.");

        var loaded = await store.LoadAsync();
        Assert.Equal(NavigationRoute.Overview, loaded.StartupRoute);

        var updated = loaded with { PollingIntervalMs = 1_000 };
        var saved = await store.SaveAsync(updated);
        Assert.True(saved.IsSuccess);
        Assert.Equal(1_000, (await store.LoadAsync()).PollingIntervalMs);
        Assert.Equal(13, catalog.AllItems.Count);
        Assert.True(Directory.EnumerateFiles(paths.LogsDirectory, "gamepilot-*.log").Any());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
