using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class UpdatePageViewModel : FeaturePageViewModel
{
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly UpdateService _updates;
    private string _feedUrl;
    private string _status = "The update channel must be configured before the manager can check for releases.";
    private string _latestVersion = "Not checked";
    private string _releaseNotes = "No release information is available yet.";
    private UpdateManifest? _manifest;
    private string _verifiedPackagePath = string.Empty;

    public UpdatePageViewModel(AppSettings settings, ConfigurationService configuration, UpdateService updates)
        : base("Update Center", "Check HTTPS releases, verify their SHA-256 package, and install the manager update without replacing server files.",
            1, "Verified self-update")
    {
        _settings = settings;
        _configuration = configuration;
        _updates = updates;
        _feedUrl = settings.UpdateFeedUrl;
        SaveFeedCommand = new AsyncRelayCommand(SaveFeedAsync, () => !IsBusy);
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !IsBusy && UpdateService.IsValidFeedUrl(FeedUrl));
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => !IsBusy && HasUpdate);
    }

    public string CurrentVersion => UpdateService.CurrentVersion;
    public string FeedUrl { get => _feedUrl; set { if (SetProperty(ref _feedUrl, value ?? string.Empty)) (CheckCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string LatestVersion { get => _latestVersion; private set => SetProperty(ref _latestVersion, value); }
    public string ReleaseNotes { get => _releaseNotes; private set => SetProperty(ref _releaseNotes, value); }
    public bool HasUpdate => _manifest is not null && Version.TryParse(_manifest.Version, out var latest) && latest > Version.Parse(CurrentVersion);
    public ICommand SaveFeedCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand InstallCommand { get; }

    private async Task SaveFeedAsync()
    {
        if (!string.IsNullOrWhiteSpace(FeedUrl) && !UpdateService.IsValidFeedUrl(FeedUrl))
        { Status = "The update source must be a valid HTTPS URL."; return; }
        IsBusy = true;
        try
        {
            var candidate = _settings.Clone();
            candidate.UpdateFeedUrl = FeedUrl.Trim();
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            Status = string.IsNullOrWhiteSpace(FeedUrl) ? "Update source cleared. Automatic release checks are disabled." : "Update source saved.";
        }
        catch (Exception ex) { Status = ex is IOException or UnauthorizedAccessException ? "The update source could not be saved. Check settings file access." : "The update source could not be saved."; }
        finally { IsBusy = false; }
    }

    private async Task CheckAsync()
    {
        IsBusy = true;
        _verifiedPackagePath = string.Empty;
        _manifest = null;
        OnPropertyChanged(nameof(HasUpdate));
        (InstallCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        try
        {
            var result = await _updates.CheckAsync(FeedUrl);
            Status = result.Message;
            if (result.Success && result.Manifest is not null)
            {
                _manifest = result.Manifest;
                LatestVersion = result.Manifest.Version;
                ReleaseNotes = result.Manifest.ReleaseNotes ?? string.Empty;
                OnPropertyChanged(nameof(HasUpdate));
                (InstallCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
        catch (Exception ex) { Status = ex is HttpRequestException ? "The update server could not be reached." : "The update check could not be completed."; }
        finally { IsBusy = false; }
    }

    private async Task InstallAsync()
    {
        if (_manifest is null || !HasUpdate) return;
        var answer = MessageBox.Show(
            $"Download and install DayZ Ultimate Manager V{_manifest.Version}?\n\nThe package will be checked against its published SHA-256 hash. The manager will close briefly. DayZ server files and world storage are not included in this update.",
            "Install manager update", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            _verifiedPackagePath = await _updates.DownloadVerifiedPackageAsync(_manifest);
            var installResult = await Task.Run(() =>
            {
                var success = _updates.StartInstall(_verifiedPackagePath, out var installMessage);
                return (success, installMessage);
            });
            if (!installResult.success)
            {
                Status = installResult.installMessage;
                return;
            }
            Status = installResult.installMessage;
            Application.Current?.Shutdown();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Status = ex is InvalidDataException ? ex.Message : "The update could not be downloaded or verified. The current version remains installed.";
        }
        finally { IsBusy = false; }
    }

    protected override void OnIsBusyChanged()
    {
        base.OnIsBusyChanged();
        (SaveFeedCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (CheckCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (InstallCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }
}
