using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class TimeMachinePageViewModel : ObservableObject
{
    private readonly TimeMachineService _timeMachine;
    private readonly SafeModeService _safeMode;
    private readonly ConfigurationService _configuration;
    private readonly AppSettings _settings;
    private readonly ServerProcessService _server;
    private readonly DesktopNotificationService _notifications;
    private SnapshotSummary? _selectedSnapshot;
    private string _comparisonSnapshotFolder = string.Empty;
    private bool _comparisonCanRestore;
    private string _comparisonSummary = "Select a snapshot and compare it before restoring.";
    private string _reason = "manual";
    private string _retentionCount;
    private string _status = "No snapshot operation has been performed in this session.";
    private bool _isBusy;

    public TimeMachinePageViewModel(TimeMachineService timeMachine, SafeModeService safeMode, ConfigurationService configuration,
        AppSettings settings, ServerProcessService server, DesktopNotificationService notifications)
    {
        _timeMachine = timeMachine;
        _safeMode = safeMode;
        _configuration = configuration;
        _settings = settings;
        _server = server;
        _notifications = notifications;
        _retentionCount = settings.SnapshotRetentionCount.ToString(CultureInfo.InvariantCulture);
        Snapshots = new ObservableCollection<SnapshotSummary>();
        ComparisonRows = new ObservableCollection<SnapshotComparisonRow>();
        CreateSnapshotCommand = new AsyncRelayCommand(CreateSnapshotAsync, () => !IsBusy);
        RestoreSnapshotCommand = new AsyncRelayCommand(RestoreSnapshotAsync, () => !IsBusy && SelectedSnapshot is not null && HasComparison);
        CompareSnapshotCommand = new AsyncRelayCommand(CompareSnapshotAsync, () => !IsBusy && SelectedSnapshot is not null);
        RefreshCommand = new RelayCommand(_ => Refresh());
        OpenFolderCommand = new RelayCommand(_ => OpenFolder());
        MarkLastKnownGoodCommand = new AsyncRelayCommand(MarkLastKnownGoodAsync, () => !IsBusy);
        RestoreLastKnownGoodCommand = new AsyncRelayCommand(RestoreLastKnownGoodAsync, () => !IsBusy && _safeMode.HasLastKnownGood);
        ApplySafeBaselineCommand = new AsyncRelayCommand(ApplySafeBaselineAsync, () => !IsBusy);
        SaveRetentionCommand = new AsyncRelayCommand(SaveRetentionAsync, () => !IsBusy);
        Refresh();
    }

    public ObservableCollection<SnapshotSummary> Snapshots { get; }
    public ObservableCollection<SnapshotComparisonRow> ComparisonRows { get; }
    public string ComparisonSummary { get => _comparisonSummary; private set => SetProperty(ref _comparisonSummary, value); }
    public bool HasComparison => _comparisonCanRestore && SelectedSnapshot is not null && string.Equals(_comparisonSnapshotFolder, SelectedSnapshot.FolderName, StringComparison.OrdinalIgnoreCase);
    public string SnapshotRoot => _timeMachine.SnapshotRoot;
    public string Reason { get => _reason; set => SetProperty(ref _reason, value ?? string.Empty); }
    public string RetentionCount { get => _retentionCount; set => SetProperty(ref _retentionCount, value ?? string.Empty); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCommands(); } }
    public SnapshotSummary? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set
        {
            if (!SetProperty(ref _selectedSnapshot, value)) return;
            _comparisonSnapshotFolder = string.Empty;
            _comparisonCanRestore = false;
            ComparisonRows.Clear();
            ComparisonSummary = "Selection changed. Compare this snapshot before restoring.";
            OnPropertyChanged(nameof(HasComparison));
            RaiseCommands();
        }
    }
    public bool HasLastKnownGood => _safeMode.HasLastKnownGood;
    public string LastKnownGoodPath => _safeMode.LastKnownGoodPath;
    public ICommand CreateSnapshotCommand { get; }
    public ICommand RestoreSnapshotCommand { get; }
    public ICommand CompareSnapshotCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand MarkLastKnownGoodCommand { get; }
    public ICommand RestoreLastKnownGoodCommand { get; }
    public ICommand ApplySafeBaselineCommand { get; }
    public ICommand SaveRetentionCommand { get; }

    private void RaiseCommands()
    {
        foreach (var command in new[] { CreateSnapshotCommand, RestoreSnapshotCommand, CompareSnapshotCommand, MarkLastKnownGoodCommand, RestoreLastKnownGoodCommand, ApplySafeBaselineCommand, SaveRetentionCommand })
            (command as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void Refresh()
    {
        Snapshots.Clear();
        foreach (var snapshot in _timeMachine.GetSnapshots()) Snapshots.Add(snapshot);
        OnPropertyChanged(nameof(HasLastKnownGood));
        OnPropertyChanged(nameof(LastKnownGoodPath));
        if (SelectedSnapshot is not null && !Snapshots.Any(x => x.FolderName == SelectedSnapshot.FolderName)) SelectedSnapshot = null;
        Status = Snapshots.Count == 0 ? "No Time Machine snapshots exist yet." : $"Found {Snapshots.Count} snapshot(s). Partial snapshots are marked and list skipped files in their manifest.";
        RaiseCommands();
    }

    private async Task CreateSnapshotAsync()
    {
        IsBusy = true;
        try
        {
            var reason = string.IsNullOrWhiteSpace(Reason) ? "manual" : Reason;
            var result = await _timeMachine.CreateSnapshotAsync(_settings, reason);
            Status = result.Message;
            RefreshSnapshotsOnly();
            if (result.Success) _notifications.Show(result.IsPartial ? "Time Machine partial snapshot" : "Time Machine snapshot created",
                result.IsPartial ? "Some files were skipped. Review the snapshot manifest before relying on it." : (string.IsNullOrWhiteSpace(result.SnapshotPath) ? "Snapshot created." : Path.GetFileName(result.SnapshotPath)));
        }
        catch (Exception ex) { Status = "Snapshot creation failed: " + SafeUiError(ex); }
        finally { IsBusy = false; }
    }


    private async Task CompareSnapshotAsync()
    {
        var selected = SelectedSnapshot;
        if (selected is null) return;
        IsBusy = true;
        try
        {
            ComparisonRows.Clear();
            _comparisonSnapshotFolder = string.Empty;
            _comparisonCanRestore = false;
            OnPropertyChanged(nameof(HasComparison));
            var result = await _timeMachine.CompareSnapshotAsync(_settings, selected.FolderName);
            ComparisonSummary = result.Message;
            if (!result.Success) return;
            foreach (var row in result.Rows) ComparisonRows.Add(row);
            _comparisonSnapshotFolder = selected.FolderName;
            _comparisonCanRestore = result.Unavailable == 0 && string.Equals(selected.Status, "Complete", StringComparison.OrdinalIgnoreCase);
            if (!_comparisonCanRestore) ComparisonSummary += selected.Status != "Complete" ? " Restore is disabled because this snapshot is partial." : " Restore is disabled until all comparison targets are available.";
            OnPropertyChanged(nameof(HasComparison));
            RaiseCommands();
        }
        catch (Exception ex) { ComparisonSummary = "Snapshot comparison failed: " + SafeUiError(ex); }
        finally { IsBusy = false; }
    }

    private async Task RestoreSnapshotAsync()
    {
        var selected = SelectedSnapshot;
        if (selected is null) return;
        if (!HasComparison) { Status = "Compare the selected snapshot with current files before restoring."; return; }

        IsBusy = true;
        try
        {
            // Recompute immediately before confirmation so a stale preview cannot authorize a later state.
            var comparison = await _timeMachine.CompareSnapshotAsync(_settings, selected.FolderName);
            if (!comparison.Success || comparison.Unavailable > 0 || !string.Equals(selected.Status, "Complete", StringComparison.OrdinalIgnoreCase))
            {
                Status = comparison.Message + " Restore remains disabled until every target can be compared.";
                return;
            }
            ComparisonRows.Clear();
            foreach (var row in comparison.Rows) ComparisonRows.Add(row);
            ComparisonSummary = comparison.Message;
            _comparisonSnapshotFolder = selected.FolderName;
            _comparisonCanRestore = true;
            OnPropertyChanged(nameof(HasComparison));

            if (_server.GetServerSnapshot().Running)
            {
                Status = "Restore is blocked while the DayZ server is running. Stop it gracefully first.";
                return;
            }
            var answer = MessageBox.Show(
                $"Restore snapshot '{selected.FolderName}'?\n\n{selected.FileCount} files · {selected.TotalBytes / 1024d / 1024d:N1} MiB\nStatus: {selected.Status}\n\nLatest comparison: {comparison.Changed} changed, {comparison.Missing} missing, {comparison.Unavailable} unavailable.\n\nA complete pre-restore snapshot is required. If replacement fails, the manager attempts rollback. New files not present in the snapshot will not be deleted. Continue?",
                "Confirm Time Machine restore", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            { Status = "Restore cancelled; no server files were changed."; return; }

            var result = await _timeMachine.RestoreSnapshotAsync(_settings, selected.FolderName);
            if (!result.Success) { Status = result.Message; return; }
            var restoredSettings = await _configuration.LoadAsync();
            _settings.CopyFrom(restoredSettings);
            _server.UpdateSettings(_settings);
            Status = result.Message + " Manager settings were reloaded into this session.";
            _notifications.Show("Time Machine restore completed", "Server files were restored from the selected snapshot.");
            RefreshSnapshotsOnly();
        }
        catch (Exception ex) { Status = "Restore needs attention: " + SafeUiError(ex) + " Review the pre-restore snapshot before retrying."; }
        finally { IsBusy = false; }
    }

    private async Task MarkLastKnownGoodAsync()
    {
        if (_safeMode.HasLastKnownGood && MessageBox.Show("Replace the existing single Last Known Good checkpoint with the current settings? The old checkpoint will be overwritten.", "Confirm Last Known Good replacement", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        { Status = "Last Known Good replacement cancelled; the existing checkpoint was retained."; return; }
        IsBusy = true;
        try
        {
            var running = _server.GetServerSnapshot().Running;
            await _safeMode.MarkLastKnownGoodAsync(_settings, running);
            Status = running
                ? "Current manager settings were marked as Last Known Good while the configured DayZ server was running. This is a user-confirmed checkpoint, not an automatic health guarantee."
                : "Current manager settings were marked as Last Known Good while the configured DayZ server was stopped. This is a user-confirmed checkpoint, not an automatic health guarantee.";
            OnPropertyChanged(nameof(HasLastKnownGood));
        }
        catch (Exception ex) { Status = "Could not mark Last Known Good: " + SafeUiError(ex); }
        finally { IsBusy = false; }
    }

    private async Task RestoreLastKnownGoodAsync()
    {
        if (_server.GetServerSnapshot().Running) { Status = "Safe Mode changes are blocked while the server is running."; return; }
        IsBusy = true;
        try
        {
            var candidate = await _safeMode.LoadLastKnownGoodAsync();
            if (candidate is null) { Status = "No Last Known Good settings file exists."; return; }
            var preview = SafeModeService.BuildPreview(_settings, candidate, "LAST KNOWN GOOD — REVIEW CHANGES");
            if (MessageBox.Show(preview + "\n\nApply these settings?", "Confirm Last Known Good restore", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            { Status = "Last Known Good restore cancelled; current settings were not changed."; return; }
            await _safeMode.ApplyAsync(_settings, candidate, _configuration, _server);
            Status = "Last Known Good settings were saved and applied. Server snapshot policy remains separate from manager settings.";
        }
        catch (Exception ex) { Status = "Last Known Good restore failed safely: " + SafeUiError(ex); }
        finally { IsBusy = false; }
    }

    private async Task ApplySafeBaselineAsync()
    {
        if (_server.GetServerSnapshot().Running) { Status = "Safe Mode changes are blocked while the server is running."; return; }
        IsBusy = true;
        try
        {
            var candidate = _safeMode.BuildSafeBaseline(_settings);
            var preview = SafeModeService.BuildPreview(_settings, candidate, "SAFE BASELINE — REVIEW CHANGES");
            if (MessageBox.Show(preview + "\n\nThe baseline disables RCon, automatic maintenance and active mod registrations. Server paths and core ports are retained. Apply?",
                "Confirm Safe Mode baseline", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            { Status = "Safe Mode baseline cancelled; current settings were not changed."; return; }
            await _safeMode.ApplyAsync(_settings, candidate, _configuration, _server);
            Status = "Safe Mode baseline applied. Active mods and automatic actions are disabled; no server files were changed.";
        }
        catch (Exception ex) { Status = "Safe Mode could not be applied: " + SafeUiError(ex); }
        finally { IsBusy = false; }
    }

    private async Task SaveRetentionAsync()
    {
        if (!int.TryParse(RetentionCount, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value is < 1 or > 50)
        { Status = "Snapshot retention must be a whole number from 1 to 50."; return; }
        IsBusy = true;
        try
        {
            var candidate = _settings.Clone();
            candidate.SnapshotRetentionCount = value;
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            _server.UpdateSettings(_settings);
            Status = $"Snapshot retention saved: {value} snapshots. Old snapshots are removed only after a new snapshot succeeds.";
        }
        catch (Exception ex) { Status = "Retention setting could not be saved: " + SafeUiError(ex); }
        finally { IsBusy = false; }
    }

    private void RefreshSnapshotsOnly()
    {
        Snapshots.Clear();
        foreach (var snapshot in _timeMachine.GetSnapshots()) Snapshots.Add(snapshot);
        OnPropertyChanged(nameof(HasLastKnownGood));
        RaiseCommands();
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(SnapshotRoot);
            Process.Start(new ProcessStartInfo { FileName = SnapshotRoot, UseShellExecute = true });
        }
        catch (Exception ex) { Status = "Could not open Snapshots folder: " + SafeUiError(ex); }
    }

    private static string SafeUiError(Exception ex) => ex is UnauthorizedAccessException ? "Access was denied." : ex is IOException ? "A file operation failed." : "The operation could not be completed.";
}
