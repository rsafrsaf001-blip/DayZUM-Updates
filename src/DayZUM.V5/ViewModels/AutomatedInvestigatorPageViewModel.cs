using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class AutomatedInvestigatorPageViewModel : ObservableObject, IDisposable
{
    private readonly AutomatedInvestigatorService _investigator;
    private readonly TimeMachineService _timeMachine;
    private readonly ServerProcessService _server;
    private readonly ConfigurationService _configuration;
    private readonly AppSettings _settings;
    private readonly DesktopNotificationService _notifications;
    private readonly SafeRepairService _repairService = new();
    private readonly DispatcherTimer _healthTimer;
    private string _status;
    private int? _healthScore;
    private string _healthSummary = "Health score has not been calculated.";
    private string _repairSummary = "Run a safe repair check to see whether the manager can fix a known issue automatically.";
    private bool _monitoringEnabled;
    private bool _minimizeToTrayEnabled;
    private bool _toastNotificationsEnabled;
    private bool _isBusy;
    private bool _disposed;

    public AutomatedInvestigatorPageViewModel(AutomatedInvestigatorService investigator, TimeMachineService timeMachine,
        ServerProcessService server, ConfigurationService configuration, AppSettings settings, DesktopNotificationService notifications)
    {
        _investigator = investigator;
        _timeMachine = timeMachine;
        _server = server;
        _configuration = configuration;
        _settings = settings;
        _notifications = notifications;
        _status = investigator.Status;
        _monitoringEnabled = settings.InvestigatorMonitoringEnabled;
        _minimizeToTrayEnabled = settings.MinimizeToTrayEnabled;
        _toastNotificationsEnabled = settings.ToastNotificationsEnabled;
        Observations = new ObservableCollection<InvestigatorObservation>();
        SimpleFindings = new ObservableCollection<InvestigatorSummary>();
        HealthFactors = new ObservableCollection<HealthFactor>();
        SignatureSummaries = new ObservableCollection<InvestigatorSignatureSummary>();
        foreach (var item in investigator.GetRecentEvidence(250).Reverse()) { Observations.Add(item); AddSimpleFinding(item); }
        investigator.ObservationAdded += Investigator_ObservationAdded;
        investigator.StatusChanged += Investigator_StatusChanged;
        SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync, () => !IsBusy);
        RepairSafeIssuesCommand = new AsyncRelayCommand(RepairSafeIssuesAsync, () => !IsBusy);
        RefreshHealthCommand = new RelayCommand(_ => RefreshHealth());
        ToggleMonitoringCommand = new AsyncRelayCommand(ToggleMonitoringAsync, () => !IsBusy);
        _healthTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _healthTimer.Tick += HealthTimer_Tick;
        _healthTimer.Start();
        RefreshHealth();
    }

    public ObservableCollection<InvestigatorObservation> Observations { get; }
    public ObservableCollection<InvestigatorSummary> SimpleFindings { get; }
    public ObservableCollection<HealthFactor> HealthFactors { get; }
    public ObservableCollection<InvestigatorSignatureSummary> SignatureSummaries { get; }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool MonitoringEnabled { get => _monitoringEnabled; set => SetProperty(ref _monitoringEnabled, value); }
    public bool MinimizeToTrayEnabled { get => _minimizeToTrayEnabled; set => SetProperty(ref _minimizeToTrayEnabled, value); }
    public bool ToastNotificationsEnabled { get => _toastNotificationsEnabled; set => SetProperty(ref _toastNotificationsEnabled, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) { (SaveSettingsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); (ToggleMonitoringCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); (RepairSafeIssuesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); } } }
    public int? HealthScore { get => _healthScore; private set => SetProperty(ref _healthScore, value); }
    public string HealthScoreText => HealthScore is null ? "UNKNOWN" : HealthScore.Value.ToString(CultureInfo.InvariantCulture) + "/100";
    public string HealthSummary { get => _healthSummary; private set => SetProperty(ref _healthSummary, value); }
    public string RepairSummary { get => _repairSummary; private set => SetProperty(ref _repairSummary, value); }
    public int RecentErrorCount => _investigator.CountRecentErrors();
    public string RecentErrorCountText => $"Errors in last 15 min: {RecentErrorCount}";
    public string LastCycleText => _investigator.LastCycle == DateTimeOffset.MinValue ? "No monitor cycle completed yet." : $"Last cycle: {_investigator.LastCycle:HH:mm:ss}";
    public ICommand SaveSettingsCommand { get; }
    public ICommand RepairSafeIssuesCommand { get; }
    public ICommand RefreshHealthCommand { get; }
    public ICommand ToggleMonitoringCommand { get; }

    private async Task RepairSafeIssuesAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _repairService.RepairSafeIssuesAsync(_settings, _configuration, _server);
            RepairSummary = result.Message +
                (result.Repairs.Count > 0 ? " " + string.Join(" ", result.Repairs) : string.Empty) +
                (result.ReviewItems.Count > 0 ? " " + string.Join(" ", result.ReviewItems) : string.Empty);
            Status = result.Message;
            RefreshHealth();
        }
        catch (Exception ex)
        {
            RepairSummary = "No automatic change was applied. The manager could not verify a safe repair.";
            Status = SafeError(ex);
        }
        finally { IsBusy = false; }
    }

    private void AddSimpleFinding(InvestigatorObservation observation)
    {
        var category = observation.Category?.Trim().ToUpperInvariant() ?? string.Empty;
        var (title, message) = category switch
        {
            "ERROR" or "BLOCKER" => ("Possible problem detected", "A server or game log contains an error signal. The root cause is not confirmed."),
            "WARNING" => ("Warning detected", "A log entry needs review. This signal alone does not prove a server failure."),
            "BATTLEYE" => ("Connection security event", "A BattlEye-related event was recorded. The event may affect a player connection."),
            _ => ("Server activity recorded", "The manager recorded a noteworthy event from a local log.")
        };
        if (!string.IsNullOrWhiteSpace(observation.SuspectedMod) && !observation.SuspectedMod.StartsWith("None identified", StringComparison.OrdinalIgnoreCase))
            message = "A registered mod folder appears in the same log entry. It is only a review candidate, not a confirmed cause.";
        SimpleFindings.Insert(0, new InvestigatorSummary(observation.Time, category, title, message));
        while (SimpleFindings.Count > 40) SimpleFindings.RemoveAt(SimpleFindings.Count - 1);
    }

    private async Task SaveSettingsAsync()
    {
        IsBusy = true;
        try
        {
            var candidate = _settings.Clone();
            candidate.InvestigatorMonitoringEnabled = MonitoringEnabled;
            candidate.MinimizeToTrayEnabled = MinimizeToTrayEnabled;
            candidate.ToastNotificationsEnabled = ToastNotificationsEnabled;
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            _server.UpdateSettings(_settings);
            _notifications.RefreshVisibility();
            if (MonitoringEnabled) _investigator.Start(); else await _investigator.StopAsync();
            Status = "Investigator and desktop preferences were saved. Unexpected exits are recorded; the manager does not restart the server.";
            RefreshHealth();
        }
        catch (Exception ex) { Status = "Settings could not be saved: " + SafeError(ex); }
        finally { IsBusy = false; }
    }

    private async Task ToggleMonitoringAsync()
    {
        IsBusy = true;
        try
        {
            var candidate = _settings.Clone();
            candidate.InvestigatorMonitoringEnabled = MonitoringEnabled;
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            _server.UpdateSettings(_settings);
            if (MonitoringEnabled) _investigator.Start(); else await _investigator.StopAsync();
            Status = _investigator.Status + " The monitoring preference was saved.";
            RefreshHealth();
        }
        catch (Exception ex) { Status = "Monitoring preference could not be saved: " + SafeError(ex); }
        finally { IsBusy = false; }
    }

    private void RefreshHealth()
    {
        if (_disposed) return;
        try
        {
            var snapshot = _server.GetServerSnapshot();
            var hasSnapshot = _timeMachine.GetSnapshots().Any(x => string.Equals(x.Status, "Complete", StringComparison.OrdinalIgnoreCase));
            var result = HealthScoreService.Calculate(snapshot, !string.IsNullOrWhiteSpace(_settings.ServerExecutablePath),
                _server.IsRconConfigured, _server.IsRconConnected, MonitoringEnabled, _investigator.IsRunning,
                _investigator.CountRecentErrors(), hasSnapshot, _investigator.HasReadableLogFiles);
            HealthScore = result.Score;
            OnPropertyChanged(nameof(HealthScoreText));
            HealthSummary = result.Summary;
            HealthFactors.Clear();
            foreach (var factor in result.Factors) HealthFactors.Add(factor);
            OnPropertyChanged(nameof(RecentErrorCount));
            OnPropertyChanged(nameof(RecentErrorCountText));
            OnPropertyChanged(nameof(LastCycleText));
            SignatureSummaries.Clear();
            foreach (var summary in _investigator.GetSignatureSummaries(100)) SignatureSummaries.Add(summary);
            Status = _investigator.Status;
        }
        catch (Exception ex) { Status = "Health indicators could not be refreshed: " + SafeError(ex); }
    }

    private void HealthTimer_Tick(object? sender, EventArgs e) => RefreshHealth();

    private void Investigator_ObservationAdded(object? sender, InvestigatorObservation observation)
    {
        Dispatch(() =>
        {
            Observations.Insert(0, observation);
            AddSimpleFinding(observation);
            while (Observations.Count > 250) Observations.RemoveAt(Observations.Count - 1);
            OnPropertyChanged(nameof(RecentErrorCount));
            OnPropertyChanged(nameof(RecentErrorCountText));
            SignatureSummaries.Clear();
            foreach (var summary in _investigator.GetSignatureSummaries(100)) SignatureSummaries.Add(summary);
        });
    }

    private void Investigator_StatusChanged(object? sender, string value) => Dispatch(() => { Status = value; RefreshHealth(); });
    private void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || _disposed) return;
        if (dispatcher.CheckAccess()) action(); else dispatcher.BeginInvoke(DispatcherPriority.Background, action);
    }

    private static string SafeError(Exception ex) => ex is UnauthorizedAccessException ? "Access was denied." : ex is IOException ? "A local file operation failed." : "The operation could not be completed.";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _healthTimer.Stop();
        _healthTimer.Tick -= HealthTimer_Tick;
        _investigator.ObservationAdded -= Investigator_ObservationAdded;
        _investigator.StatusChanged -= Investigator_StatusChanged;
    }
}
