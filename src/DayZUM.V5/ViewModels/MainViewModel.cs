using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using DayZUM.V5.Models;
using DayZUM.V5.Localization;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private object _currentPage;
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly ServerProcessService _server;
    private readonly LocalIntelligenceService _intelligence;
    private readonly DailyMaintenanceScheduler _dailyMaintenanceScheduler;
    private readonly TimeMachineService _timeMachineService;
    private readonly SafeModeService _safeModeService;
    private readonly AutomatedInvestigatorService _investigatorService;
    private readonly DesktopNotificationService _desktopNotifications;
    private readonly EconomyService _economyService;
    private readonly UpdateService _updateService;
    private bool? _lastServerRunning;
    private bool? _lastGameRunning;
    private readonly DispatcherTimer _statusTimer;

    public MainViewModel(AppSettings settings, ConfigurationService configuration, ServerProcessService server)
    {
        _settings = settings;
        _configuration = configuration;
        _server = server;
        _intelligence = new LocalIntelligenceService(settings, server);
        _dailyMaintenanceScheduler = new DailyMaintenanceScheduler(settings, configuration, _intelligence);
        _economyService = new EconomyService(() => _server.GetServerSnapshot().Running);
        _updateService = new UpdateService();
        _timeMachineService = new TimeMachineService(configuration.SettingsPath, serverRunning: () => _server.GetServerSnapshot().Running);
        _safeModeService = new SafeModeService();
        _desktopNotifications = new DesktopNotificationService(settings);
        _investigatorService = new AutomatedInvestigatorService(server, _timeMachineService, settings);
        _investigatorService.NotificationRequested += Investigator_NotificationRequested;
        var initialServer = server.GetServerSnapshot();
        var initialGame = server.GetGameSnapshot();
        _lastServerRunning = initialServer.Running;
        _lastGameRunning = initialGame.Running;
        LocalizationManager.Instance.SetLanguage(settings.Language);
        LocalizationManager.Instance.PropertyChanged += Localization_PropertyChanged;

        NavigationItems = new ObservableCollection<NavigationItem>();
        NavigationView = new ListCollectionView(NavigationItems);
        NavigationView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavigationItem.Group)));
        RefreshNavigation();

        NavigateCommand = new RelayCommand(Navigate);
        OpenServerControlCommand = new RelayCommand(_ => NavigateTo("server"));
        OpenModLibraryCommand = new RelayCommand(_ => NavigateTo("mods"));
        AboutCommand = new RelayCommand(_ => MessageBox.Show(
            "DayZ Ultimate Manager V5\nClassic Command Center\nLocal-first DayZ server and mod diagnostics.\n\nHigh-risk actions require explicit approval. Mod profile apply requires a stopped server.\n\n© Al-Mutairi — All rights reserved.",
            "About DayZ Ultimate Manager V5", MessageBoxButton.OK, MessageBoxImage.Information));
        _currentPage = CreatePage("dashboard");
        _statusTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _statusTimer.Tick += RefreshCurrentStatusPage;
        _statusTimer.Start();
        if (UpdateService.IsValidFeedUrl(_settings.UpdateFeedUrl)) _ = CheckForUpdatesOnStartupAsync();
    }

    public ObservableCollection<NavigationItem> NavigationItems { get; }
    public ICollectionView NavigationView { get; }
    public ICommand NavigateCommand { get; }
    public ICommand OpenServerControlCommand { get; }
    public ICommand OpenModLibraryCommand { get; }
    public ICommand AboutCommand { get; }
    public object CurrentPage { get => _currentPage; private set => SetProperty(ref _currentPage, value); }
    public void Dispose()
    {
        _statusTimer.Stop();
        _statusTimer.Tick -= RefreshCurrentStatusPage;
        if (CurrentPage is IDisposable pageDisposable) pageDisposable.Dispose();
        _dailyMaintenanceScheduler.Dispose();
        LocalizationManager.Instance.PropertyChanged -= Localization_PropertyChanged;
        _investigatorService.NotificationRequested -= Investigator_NotificationRequested;
        _investigatorService.Dispose();
        _desktopNotifications.Dispose();
    }

    private void RefreshCurrentStatusPage(object? sender, EventArgs e)
    {
        try
        {
            var server = _server.GetServerSnapshot();
            var game = _server.GetGameSnapshot();
            if (_lastServerRunning.HasValue && _lastServerRunning.Value != server.Running)
                _desktopNotifications.Show("DayZ server status", server.Running ? "The configured DayZ server process started." : "The configured DayZ server process stopped.");
            if (_lastGameRunning.HasValue && _lastGameRunning.Value != game.Running)
                _desktopNotifications.Show("DayZ client status", game.Running ? "The DayZ client process started." : "The DayZ client process stopped.");
            _lastServerRunning = server.Running;
            _lastGameRunning = game.Running;
        }
        catch { /* Status polling must never interrupt the UI dispatcher. */ }
        switch (CurrentPage)
        {
            case DashboardPageViewModel dashboard: dashboard.Refresh(); break;
            case ServerControlPageViewModel serverControl: serverControl.Refresh(); break;
        }
    }

    public AppSettings Settings => _settings;
    public DesktopNotificationService DesktopNotifications => _desktopNotifications;
    public string ProductName => "DayZ Ultimate Manager V5";
    public string Rights => "© Al-Mutairi — All rights reserved";
    public string BuildLabel => LocalizationManager.Instance.IsEnglish ? "V5 · INTEGRATED EDITION" : "V5 · الإصدار المتكامل";
    public FlowDirection UiFlowDirection => LocalizationManager.Instance.FlowDirection;

    private void Investigator_NotificationRequested(object? sender, string message) => _desktopNotifications.Show("DayZ Investigator", message);

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            var result = await _updateService.CheckAsync(_settings.UpdateFeedUrl);
            if (result.Success && result.UpdateAvailable)
                _desktopNotifications.Show("DayZ Ultimate Manager update", "A verified manager update is available. Open Update Center to review it.");
        }
        catch { /* Update checks never interrupt server management or app startup. */ }
    }

    private void RefreshNavigation()
    {
        var selected = NavigationItems.FirstOrDefault(x => x.IsSelected)?.Key ?? "dashboard";
        NavigationItems.Clear();
        string T(string value) => LocalizationManager.Instance.Translate(value);
        NavigationItems.Add(new("dashboard", T("Overview"), "◈", T("CONTROL CENTER"), T("Server status and activity"), true));
        NavigationItems.Add(new("server", T("Server Control"), "◉", T("CONTROL CENTER"), T("Start, stop, players and console")));
        NavigationItems.Add(new("mods", T("Mod Library"), "▦", T("CONTROL CENTER"), T("Mod images, checks and dependencies")));
        NavigationItems.Add(new("economy", T("Economy Center"), "◫", T("CONTROL CENTER"), T("Loot, events and global values")));
        NavigationItems.Add(new("updates", T("Update Center"), "⟳", T("CONTROL CENTER"), T("Verified program updates")));
        NavigationItems.Add(new("investigator", T("Diagnostics"), "⌕", T("CONTROL CENTER"), T("Simple findings and safe repairs")));
        NavigationItems.Add(new("timemachine", T("Time Machine"), "◷", T("CONTROL CENTER"), T("Server snapshots and Safe Mode")));
        NavigationItems.Add(new("settings", T("Settings"), "⚙", T("CONTROL CENTER"), T("Paths, language and security")));
        SetSelected(selected);
    }

    private void Localization_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(LocalizationManager.Language), StringComparison.Ordinal)) return;
        OnPropertyChanged(nameof(UiFlowDirection));
        OnPropertyChanged(nameof(BuildLabel));
        RefreshNavigation();
    }

    private void Navigate(object? parameter)
    {
        var key = parameter switch
        {
            string value => value,
            NavigationItem item => item.Key,
            _ => string.Empty
        };
        NavigateTo(key);
    }

    public void NavigateTo(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        // Build the target page before changing selection/current content. If a page constructor
        // fails, the current working page remains available and a diagnostic view is shown.
        try
        {
            var nextPage = CreatePage(key);
            SetSelected(key);
            var previousPage = CurrentPage;
            CurrentPage = nextPage;
            if (previousPage is IDisposable disposable) disposable.Dispose();
        }
        catch (Exception ex)
        {
            ShowNavigationFailure(key, ex);
        }
    }

    public void ShowNavigationFailure(string pageName, Exception exception)
    {
        var logPath = NavigationDiagnostics.Write(exception, pageName);
        var previousPage = CurrentPage;
        CurrentPage = new NavigationErrorPageViewModel(pageName, exception, logPath);
        if (previousPage is IDisposable disposable) disposable.Dispose();
    }

    private void SetSelected(string key)
    {
        foreach (var item in NavigationItems)
            item.IsSelected = string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase);
    }

    private object CreatePage(string key) => key switch
    {
        "dashboard" => new DashboardPageViewModel(_server),
        "server" => new ServerControlPageViewModel(_server, _settings, _configuration, _desktopNotifications),
        "mods" => new ModCenterPageViewModel(_settings, _configuration, _server),
        "economy" => new EconomyPageViewModel(_settings, _server, _economyService),
        "updates" => new UpdatePageViewModel(_settings, _configuration, _updateService),
        "ai" => new FeaturePageViewModel(
            "AI Advisor",
            "Evidence-first local investigation for DayZ logs. Cloud AI stays disconnected until a provider and API key are configured with your explicit approval.",
            3, "Local analysis available · Cloud AI not connected",
            ["Analyze recent RPT and LOG files locally.", "Run a pre-launch check and build a sanitized report.", "No server data is sent to a cloud provider.", "No paid API calls are made."],
            _intelligence, "investigation"),
        "operations" => new OperationsStudioPageViewModel(_intelligence, _settings, _configuration, _server),
        "timemachine" => new TimeMachinePageViewModel(_timeMachineService, _safeModeService, _configuration, _settings, _server, _desktopNotifications),
        "investigator" => new AutomatedInvestigatorPageViewModel(_investigatorService, _timeMachineService, _server, _configuration, _settings, _desktopNotifications),
        "settings" => new SettingsPageViewModel(_settings, _configuration, _server),
        _ => new DashboardPageViewModel(_server)
    };
}
