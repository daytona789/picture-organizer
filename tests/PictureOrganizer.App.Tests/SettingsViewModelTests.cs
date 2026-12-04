using PictureOrganizer.App.ViewModels;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class SettingsViewModelTests
{
    private readonly FakeApplicationPaths _paths = new();
    private readonly FakeCatalogMaintenanceService _maintenance = new();

    private SettingsViewModel CreateViewModel() => new(_paths, _maintenance);

    [Fact]
    public void SettingsViewModel_initializes_paths()
    {
        var vm = CreateViewModel();

        Assert.Equal(_paths.RootDirectory, vm.RootDirectory);
        Assert.Equal(_paths.DataDirectory, vm.DataDirectory);
        Assert.Equal(_paths.CacheDirectory, vm.CacheDirectory);
        Assert.Equal(_paths.LogsDirectory, vm.LogsDirectory);
        Assert.Equal(_paths.BackupsDirectory, vm.BackupsDirectory);
        Assert.Equal(_paths.ExportsDirectory, vm.ExportsDirectory);
        Assert.Equal(_paths.CatalogDatabasePath, vm.CatalogDatabasePath);
    }

    [Fact]
    public async Task CheckIntegrityCommand_runs_and_updates_status()
    {
        var vm = CreateViewModel();

        await vm.CheckIntegrityCommand.ExecuteAsync(null);

        Assert.Equal(1, _maintenance.IntegrityCalls);
        Assert.NotNull(vm.IntegrityStatus);
        Assert.Contains("healthy", vm.IntegrityStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VacuumAndOptimizeCommand_runs_and_updates_status()
    {
        var vm = CreateViewModel();

        await vm.VacuumAndOptimizeCommand.ExecuteAsync(null);

        Assert.Equal(1, _maintenance.VacuumCalls);
        Assert.NotNull(vm.MaintenanceStatus);
        Assert.Contains("Reclaimed", vm.MaintenanceStatus);
    }

    [Fact]
    public async Task CreateBackupCommand_creates_backup_and_updates_list()
    {
        var vm = CreateViewModel();

        await vm.CreateBackupCommand.ExecuteAsync(null);

        Assert.Equal(1, _maintenance.BackupCalls);
        Assert.Single(vm.Backups);
        Assert.Equal("backup.db", vm.Backups[0].FileName);
        Assert.Contains("Backup created", vm.MaintenanceStatus);
    }

    [Fact]
    public async Task ExportMetadataCommand_runs_and_reports_count()
    {
        var vm = CreateViewModel();

        await vm.ExportMetadataCommand.ExecuteAsync(null);

        Assert.Equal(1, _maintenance.ExportCalls);
        Assert.NotNull(vm.MaintenanceStatus);
        Assert.Contains("Exported 10 photo metadata records", vm.MaintenanceStatus);
    }

    [Fact]
    public async Task StartVisionServerCommand_connects_and_populates_models()
    {
        var fakeVision = new FakeVisionAssistant();
        var vm = new SettingsViewModel(_paths, _maintenance, fakeVision);

        await vm.StartVisionServerCommand.ExecuteAsync(null);

        Assert.True(vm.IsVisionConnected);
        Assert.Equal("qwen2.5-vl-3b-instruct", vm.SelectedVisionModel);
        Assert.Contains("Connected", vm.VisionStatus);
    }

    [Fact]
    public void ClearTextureCacheCommand_clears_cache_and_updates_status()
    {
        var cache = new PictureOrganizer.App.Services.BitmapLruCache(maxCapacity: 10);
        var vm = new SettingsViewModel(_paths, _maintenance, textureCache: cache);

        Assert.Contains("0 textures in RAM", vm.TextureCacheInfo);

        vm.ClearTextureCacheCommand.Execute(null);

        Assert.Contains("Texture cache cleared", vm.MaintenanceStatus);
        Assert.Contains("0 textures in RAM", vm.TextureCacheInfo);
    }

    private sealed class FakeVisionAssistant : Core.Abstractions.ILocalVisionAssistant
    {
        private bool _started;
        private string? _selectedModel;

        public Core.Abstractions.VisionServiceInfo Describe()
        {
            if (!_started)
            {
                return Core.Abstractions.VisionServiceInfo.Missing("http://127.0.0.1:1234", "Offline");
            }

            return new Core.Abstractions.VisionServiceInfo(
                _selectedModel is not null,
                "http://127.0.0.1:1234",
                ["qwen2.5-vl-3b-instruct"],
                _selectedModel,
                _selectedModel is null ? "Select model" : null);
        }

        public void SelectModel(string modelId) => _selectedModel = modelId;

        public Task<Core.Abstractions.VisionAnalysisResult> AnalyzeImageAsync(string imagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Core.Abstractions.VisionAnalysisResult.Fail("Not implemented"));

        public Task<Core.Abstractions.VisionServiceInfo> TryStartServerAsync(CancellationToken cancellationToken = default)
        {
            _started = true;
            _selectedModel ??= "qwen2.5-vl-3b-instruct";
            return Task.FromResult(Describe());
        }
    }
}
