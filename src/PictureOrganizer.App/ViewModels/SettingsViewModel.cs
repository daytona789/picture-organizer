using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Settings and maintenance view model (ADR 0026).
/// Exposes storage locations, database integrity checks, vacuum/optimization,
/// online catalog backups, and metadata export.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly IApplicationPaths _paths;
    private readonly ICatalogMaintenanceService _maintenance;
    private readonly ILocalVisionAssistant? _visionAssistant;
    private readonly Services.BitmapLruCache _textureCache;
    private bool _suppressModelSelectCallback;

    public SettingsViewModel(
        IApplicationPaths paths,
        ICatalogMaintenanceService maintenance,
        ILocalVisionAssistant? visionAssistant = null,
        Services.BitmapLruCache? textureCache = null)
        : base("Settings")
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _maintenance = maintenance ?? throw new ArgumentNullException(nameof(maintenance));
        _visionAssistant = visionAssistant;
        _textureCache = textureCache ?? Services.BitmapLruCache.Default;

        RootDirectory = _paths.RootDirectory;
        DataDirectory = _paths.DataDirectory;
        CacheDirectory = _paths.CacheDirectory;
        LogsDirectory = _paths.LogsDirectory;
        BackupsDirectory = _paths.BackupsDirectory;
        ExportsDirectory = _paths.ExportsDirectory;
        CatalogDatabasePath = _paths.CatalogDatabasePath;

        UpdateTextureCacheInfo();
        _ = LoadBackupsAsync();
        _ = RefreshVisionStatusAsync();
    }

    public string RootDirectory { get; }

    public string DataDirectory { get; }

    public string CacheDirectory { get; }

    public string LogsDirectory { get; }

    public string BackupsDirectory { get; }

    public string ExportsDirectory { get; }

    public string CatalogDatabasePath { get; }

    public ObservableCollection<BackupEntryViewModel> Backups { get; } = [];

    public ObservableCollection<string> VisionModels { get; } = [];

    [ObservableProperty]
    private bool _isVisionConnected;

    [ObservableProperty]
    private string _visionEndpoint = "http://127.0.0.1:1234";

    [ObservableProperty]
    private string _visionStatus = "LM Studio not checked yet.";

    [ObservableProperty]
    private string? _selectedVisionModel;

    [ObservableProperty]
    private string? _integrityStatus;

    [ObservableProperty]
    private string? _maintenanceStatus;

    [ObservableProperty]
    private string _textureCacheInfo = "Loading texture cache status…";

    [ObservableProperty]
    private bool _isBusy;

    public void UpdateTextureCacheInfo()
    {
        TextureCacheInfo = $"{_textureCache.Count:N0} textures in RAM ({_textureCache.EstimatedSizeMb:F1} MB · {_textureCache.HitRatio:P0} hit ratio)";
    }

    [RelayCommand]
    private void ClearTextureCache()
    {
        _textureCache.Clear();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        UpdateTextureCacheInfo();
        MaintenanceStatus = "Texture cache cleared and memory reclaimed.";
    }

    [RelayCommand]
    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch
        {
            // Shell launch failure is non-fatal
        }
    }

    [RelayCommand]
    private async Task CheckIntegrityAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        IntegrityStatus = "Checking database integrity…";

        try
        {
            var result = await _maintenance.CheckIntegrityAsync();
            if (result.IsHealthy)
            {
                IntegrityStatus = "✓ Database is healthy. No corruption detected.";
            }
            else
            {
                IntegrityStatus = $"⚠ Integrity issues found: {string.Join(", ", result.Messages)}";
            }
        }
        catch (Exception ex)
        {
            IntegrityStatus = $"Failed to check integrity: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task VacuumAndOptimizeAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        MaintenanceStatus = "Optimizing and vacuuming catalog database…";

        try
        {
            var result = await _maintenance.VacuumAndOptimizeAsync();
            var reclaimedMb = result.BytesReclaimed / (1024.0 * 1024.0);
            MaintenanceStatus = $"✓ Optimization complete in {result.DurationMs} ms. Reclaimed {reclaimedMb:F2} MB.";
        }
        catch (Exception ex)
        {
            MaintenanceStatus = $"Optimization failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        MaintenanceStatus = "Creating snapshot backup of catalog…";

        try
        {
            var result = await _maintenance.CreateBackupAsync();
            if (result.Succeeded && result.Backup is not null)
            {
                MaintenanceStatus = $"✓ Backup created: '{result.Backup.FileName}'.";
                await LoadBackupsAsync();
            }
            else
            {
                MaintenanceStatus = $"Backup failed: {result.Error}";
            }
        }
        catch (Exception ex)
        {
            MaintenanceStatus = $"Backup failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportMetadataAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        MaintenanceStatus = "Exporting catalog metadata to JSON…";

        try
        {
            var result = await _maintenance.ExportMetadataAsync();
            if (result.Succeeded && result.FilePath is not null)
            {
                MaintenanceStatus = $"✓ Exported {result.ItemCount} photo metadata records to '{Path.GetFileName(result.FilePath)}'.";
            }
            else
            {
                MaintenanceStatus = $"Export failed: {result.Error}";
            }
        }
        catch (Exception ex)
        {
            MaintenanceStatus = $"Export failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedVisionModelChanged(string? value)
    {
        if (_suppressModelSelectCallback || _visionAssistant is null || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        try
        {
            _visionAssistant.SelectModel(value);
            var info = _visionAssistant.Describe();
            ApplyVisionInfo(info);
        }
        catch (Exception ex)
        {
            VisionStatus = $"Could not select model: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RefreshVisionStatusAsync()
    {
        if (_visionAssistant is null)
        {
            IsVisionConnected = false;
            VisionStatus = "Local vision assistant not configured.";
            return;
        }

        try
        {
            var info = await Task.Run(() => _visionAssistant.Describe());
            if (!info.IsAvailable && info.ModelIds.Count > 0 && string.IsNullOrWhiteSpace(info.SelectedModelId))
            {
                var candidate = info.ModelIds.FirstOrDefault(m => !m.Contains("embed", StringComparison.OrdinalIgnoreCase)) ?? info.ModelIds[0];
                _visionAssistant.SelectModel(candidate);
                info = await Task.Run(() => _visionAssistant.Describe());
            }

            ApplyVisionInfo(info);
        }
        catch (Exception ex)
        {
            IsVisionConnected = false;
            VisionStatus = $"Failed to check LM Studio: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task StartVisionServerAsync()
    {
        if (_visionAssistant is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        VisionStatus = "Starting local LM Studio server…";
        try
        {
            var info = await Task.Run(() => _visionAssistant.TryStartServerAsync());
            ApplyVisionInfo(info);
        }
        catch (Exception ex)
        {
            IsVisionConnected = false;
            VisionStatus = $"Failed to start LM Studio server: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyVisionInfo(VisionServiceInfo info)
    {
        VisionEndpoint = info.EndpointBase;

        _suppressModelSelectCallback = true;
        try
        {
            VisionModels.Clear();
            foreach (var modelId in info.ModelIds)
            {
                VisionModels.Add(modelId);
            }

            if (info.SelectedModelId is not null && !VisionModels.Contains(info.SelectedModelId))
            {
                VisionModels.Add(info.SelectedModelId);
            }

            SelectedVisionModel = info.SelectedModelId;
        }
        finally
        {
            _suppressModelSelectCallback = false;
        }

        IsVisionConnected = info.IsAvailable;
        VisionStatus = info.IsAvailable
            ? $"✓ Connected to {info.EndpointBase} · Model: {info.SelectedModelId}"
            : info.UnavailableReason ?? "LM Studio is offline.";
    }

    [RelayCommand]
    public async Task LoadBackupsAsync()
    {
        try
        {
            var list = await _maintenance.GetBackupsAsync();
            Backups.Clear();
            foreach (var b in list)
            {
                Backups.Add(new BackupEntryViewModel(b));
            }
        }
        catch
        {
            // Backups listing failure is non-fatal
        }
    }
}

public sealed class BackupEntryViewModel
{
    public BackupEntryViewModel(BackupInfo source)
    {
        Source = source;
    }

    public BackupInfo Source { get; }

    public string FileName => Source.FileName;

    public string FilePath => Source.FilePath;

    public string FileSize => Source.FileSizeBytes >= 1024 * 1024
        ? $"{Source.FileSizeBytes / (1024.0 * 1024.0):F2} MB"
        : $"{Source.FileSizeBytes / 1024.0:F1} KB";

    public string CreatedAt => Source.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
