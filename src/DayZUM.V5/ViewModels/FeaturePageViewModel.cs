using System.Windows.Input;
using DayZUM.V5.Services;
using DayZUM.V5.Models;
using DayZUM.V5.Localization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace DayZUM.V5.ViewModels;

public class FeaturePageViewModel : ObservableObject, IDisposable
{
    private readonly LocalIntelligenceService? _intelligence;
    private readonly string _operation;
    private readonly string _titleSource;
    private readonly string _descriptionSource;
    private readonly string _stateSource;
    private readonly string[] _pointsSource;
    private string _output = "Run this module to display actual local results.";
    private bool _isBusy;
    private string _knowledgeTitle = "";
    private string _knowledgeDetails = "";

    public FeaturePageViewModel(string title, string description, int phase, string state, IEnumerable<string>? points = null)
        : this(title, description, phase, state, points, null, "") { }

    public FeaturePageViewModel(string title, string description, int phase, string state, IEnumerable<string>? points, LocalIntelligenceService? intelligence, string operation)
    {
        _titleSource = title;
        _descriptionSource = description;
        Phase = phase;
        _stateSource = state;
        _pointsSource = (points ?? Array.Empty<string>()).ToArray();
        PropertyChangedEventManager.AddHandler(LocalizationManager.Instance, LocalizationChanged, nameof(LocalizationManager.Language));
        _intelligence = intelligence;
        _operation = operation;
        RunCommand = new AsyncRelayCommand(RunAsync, () => !IsBusy && _intelligence is not null);
        SaveKnowledgeCommand = new AsyncRelayCommand(SaveKnowledgeAsync, () => !IsBusy && _intelligence is not null && !string.IsNullOrWhiteSpace(KnowledgeTitle) && !string.IsNullOrWhiteSpace(KnowledgeDetails));
        PreLaunchCommand = new AsyncRelayCommand(async () => await RunNamedAsync(() => _intelligence!.RunPreLaunchCheckAsync()), () => !IsBusy && _intelligence is not null);
        ReportCommand = new AsyncRelayCommand(async () => await RunNamedAsync(() => _intelligence!.BuildOneClickReportAsync()), () => !IsBusy && _intelligence is not null);
        if (_operation == "twin") Output = _intelligence?.GetDigitalTwinSnapshot() ?? _output;
    }

    public string Title => LocalizationManager.Instance.Translate(_titleSource);
    public string Description => LocalizationManager.Instance.Translate(_descriptionSource);
    public int Phase { get; }
    public string PhaseText => $"Phase {Phase}";
    public string State => LocalizationManager.Instance.Translate(_stateSource);
    public IReadOnlyList<string> Points => _pointsSource.Select(LocalizationManager.Instance.Translate).ToArray();

    private void LocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(PhaseText));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Points));
        OnPropertyChanged(nameof(Output));
        // These notifications target properties declared by derived page view models.
        // Use property-name strings because the base class cannot use nameof() for members
        // that are only declared by its derived classes. WPF still receives the correct
        // PropertyChanged notifications on the actual derived view-model instance.
        OnPropertyChanged("ServerStatus");
        OnPropertyChanged("GameStatus");
        OnPropertyChanged("OperationStatus");
        OnPropertyChanged("ServerState");
        OnPropertyChanged("GameState");
    }

    public virtual void Dispose() => PropertyChangedEventManager.RemoveHandler(LocalizationManager.Instance, LocalizationChanged, nameof(LocalizationManager.Language));

    public ICommand RunCommand { get; }
    public ICommand SaveKnowledgeCommand { get; }
    public ICommand PreLaunchCommand { get; }
    public ICommand ReportCommand { get; }
    public bool IsKnowledgePage => _operation == "knowledge";
    public string KnowledgeTitle { get => _knowledgeTitle; set { if (SetProperty(ref _knowledgeTitle, value)) ((AsyncRelayCommand)SaveKnowledgeCommand).RaiseCanExecuteChanged(); } }
    public string KnowledgeDetails { get => _knowledgeDetails; set { if (SetProperty(ref _knowledgeDetails, value)) ((AsyncRelayCommand)SaveKnowledgeCommand).RaiseCanExecuteChanged(); } }
    public string Output { get => LocalizationManager.Instance.Translate(_output); private set => SetProperty(ref _output, value); }
    public bool IsBusy
    {
        get => _isBusy;
        protected set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            OnIsBusyChanged();
        }
    }

    protected virtual void OnIsBusyChanged() => RaiseFeatureCommandStates();

    private void RaiseFeatureCommandStates()
    {
        (RunCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (SaveKnowledgeCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (PreLaunchCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ReportCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private async Task RunAsync()
    {
        if (_intelligence is null) return;
        IsBusy = true;
        try
        {
            Output = _operation switch
            {
                "twin" => _intelligence.GetDigitalTwinSnapshot(),
                "simulator" => await _intelligence.RunSimulatorAsync(),
                "investigation" => await _intelligence.RunInvestigationAsync(),
                "performance" => await _intelligence.GetPerformanceSnapshotAsync() + Environment.NewLine + Environment.NewLine + await _intelligence.GetSessionTimelineAsync(),
                "knowledge" => await _intelligence.ReadKnowledgeSummaryAsync(),
                "configuration" => await _intelligence.RunConfigurationAuditAsync(),
                "automation" => await _intelligence.RunAutomationSafetyAuditAsync(),
                "prelaunch" => await _intelligence.RunPreLaunchCheckAsync(),
                "report" => await _intelligence.BuildOneClickReportAsync(),
                "ai" => "Cloud AI is disconnected: no provider or API key is configured. No data was sent and no paid API call was made.",
                _ => "No local operation is connected to this module yet."
            };
        }
        finally { IsBusy = false; }
    }

    private async Task RunNamedAsync(Func<Task<string>> action)
    {
        IsBusy = true;
        try { Output = await action(); }
        finally { IsBusy = false; }
    }

    private async Task SaveKnowledgeAsync()
    {
        if (_intelligence is null) return;
        IsBusy = true;
        try
        {
            Output = await _intelligence.SaveKnowledgeAsync(KnowledgeTitle, KnowledgeDetails);
            KnowledgeTitle = ""; KnowledgeDetails = "";
            Output += Environment.NewLine + Environment.NewLine + await _intelligence.ReadKnowledgeSummaryAsync();
        }
        finally { IsBusy = false; }
    }
}

public sealed class DashboardPageViewModel : FeaturePageViewModel
{
    private readonly ServerProcessService _server;
    public DashboardPageViewModel(ServerProcessService server) : base(
        "Overview",
        "DayZ Ultimate Manager V5 status overview. The items below distinguish operational features from items still in development.",
        1, "Core under development",
        ["Manage one server instance.", "Server process status is separate from game launch and connectivity.", "No fix is reported as successful before verification."])
    {
        _server = server;
        Refresh();
    }

    private string _serverStatus = "Not set";
    private string _gameStatus = "Not set";
    private string _serverMemory = "—";
    private int _serverAvailabilityPercent;
    public string ServerStatus { get => LocalizationManager.Instance.Translate(_serverStatus); private set => SetProperty(ref _serverStatus, value); }
    public string GameStatus { get => LocalizationManager.Instance.Translate(_gameStatus); private set => SetProperty(ref _gameStatus, value); }
    public string ServerMemory { get => _serverMemory; private set => SetProperty(ref _serverMemory, value); }
    public int ServerAvailabilityPercent { get => _serverAvailabilityPercent; private set { if (SetProperty(ref _serverAvailabilityPercent, value)) OnPropertyChanged(nameof(ServerAvailabilityArc)); } }
    public string ServerAvailabilityLabel => LocalizationManager.Instance.Translate(ServerAvailabilityPercent == 100 ? "RUNNING" : "STOPPED");
    public Geometry ServerAvailabilityArc => BuildArc(ServerAvailabilityPercent);

    public void Refresh()
    {
        var server = _server.GetServerSnapshot();
        var game = _server.GetGameSnapshot();
        ServerStatus = server.Running ? $"Running · PID {server.ProcessId}" : "Stopped";
        GameStatus = game.Running ? $"Running · PID {game.ProcessId}" : "Stopped";
        ServerMemory = server.Running ? $"{server.WorkingSetBytes / 1024d / 1024d:N0} MB" : "—";
        ServerAvailabilityPercent = server.Running ? 100 : 0;
        OnPropertyChanged(nameof(ServerAvailabilityLabel));
    }

    private static Geometry BuildArc(int percent)
    {
        if (percent <= 0) return Geometry.Empty;
        const double center = 86;
        const double radius = 72;
        var angle = -90d + Math.Min(359.95d, Math.Clamp(percent, 0, 100) * 3.6d);
        var radians = angle * Math.PI / 180d;
        var end = new Point(center + radius * Math.Cos(radians), center + radius * Math.Sin(radians));
        var figure = new PathFigure { StartPoint = new Point(center, center - radius), IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, percent > 50, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}
