using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class EconomyPageViewModel : FeaturePageViewModel
{
    private readonly AppSettings _settings;
    private readonly ServerProcessService _server;
    private readonly EconomyService _economy;
    private string _databaseDirectory = string.Empty;
    private string _nominalPercent = "100";
    private string _minimumPercent = "100";
    private string _eventNominalPercent = "100";
    private string _globalValuePercent = "100";
    private string _status = "Scan the local mission economy folder to begin.";
    private string _simulationSummary = "No economy data has been scanned yet.";
    private bool _isScanning;

    public EconomyPageViewModel(AppSettings settings, ServerProcessService server, EconomyService economy)
        : base("Economy Control Center", "Inspect and tune DayZ Central Economy values locally. Changes are written only after validation and only while the server is stopped.",
            1, "Local economy editor")
    {
        _settings = settings;
        _server = server;
        _economy = economy;
        var configPath = ResolveConfigPath(settings);
        _databaseDirectory = economy.FindDatabaseDirectory(settings.ServerExecutablePath, configPath) ?? string.Empty;
        Types = new ObservableCollection<EconomyTypeEntry>();
        Events = new ObservableCollection<EconomyEventEntry>();
        Globals = new ObservableCollection<EconomyGlobalEntry>();
        Warnings = new ObservableCollection<string>();
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsBusy);
        ApplyPercentagesCommand = new RelayCommand(_ => ApplyPercentages(), _ => Types.Count > 0 && !ServerRunning);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => HasChanges && !ServerRunning && !IsBusy);
    }

    public ObservableCollection<EconomyTypeEntry> Types { get; }
    public ObservableCollection<EconomyEventEntry> Events { get; }
    public ObservableCollection<EconomyGlobalEntry> Globals { get; }
    public ObservableCollection<string> Warnings { get; }
    public ICommand ScanCommand { get; }
    public ICommand ApplyPercentagesCommand { get; }
    public ICommand SaveCommand { get; }
    public string DatabaseDirectory { get => _databaseDirectory; set => SetProperty(ref _databaseDirectory, value ?? string.Empty); }
    public string NominalPercent { get => _nominalPercent; set => SetProperty(ref _nominalPercent, value ?? string.Empty); }
    public string MinimumPercent { get => _minimumPercent; set => SetProperty(ref _minimumPercent, value ?? string.Empty); }
    public string EventNominalPercent { get => _eventNominalPercent; set => SetProperty(ref _eventNominalPercent, value ?? string.Empty); }
    public string GlobalValuePercent { get => _globalValuePercent; set => SetProperty(ref _globalValuePercent, value ?? string.Empty); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string SimulationSummary { get => _simulationSummary; private set => SetProperty(ref _simulationSummary, value); }
    public bool ServerRunning => _server.GetServerSnapshot().Running;
    public bool IsReadOnly => ServerRunning || IsBusy;
    public bool IsScanning { get => _isScanning; private set => SetProperty(ref _isScanning, value); }
    public bool HasChanges => Types.Any(x => x.IsModified) || Events.Any(x => x.IsModified) || Globals.Any(x => x.IsModified);
    public long TotalNominal => Types.Sum(x => (long)x.Nominal);
    public int ModifiedCount => Types.Count(x => x.IsModified) + Events.Count(x => x.IsModified) + Globals.Count(x => x.IsModified);

    protected override void OnIsBusyChanged()
    {
        base.OnIsBusyChanged();
        OnPropertyChanged(nameof(IsReadOnly));
    }

    public void RefreshServerState()
    {
        OnPropertyChanged(nameof(ServerRunning));
        OnPropertyChanged(nameof(IsReadOnly));
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ApplyPercentagesCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private async Task ScanAsync()
    {
        IsBusy = true;
        IsScanning = true;
        try
        {
            var path = DatabaseDirectory.Trim();
            var result = await Task.Run(() => _economy.Scan(path));
            Types.Clear(); Events.Clear(); Globals.Clear(); Warnings.Clear();
            foreach (var item in result.Types) { item.PropertyChanged += Entry_PropertyChanged; Types.Add(item); }
            foreach (var item in result.Events) { item.PropertyChanged += Entry_PropertyChanged; Events.Add(item); }
            foreach (var item in result.Globals) { item.PropertyChanged += Entry_PropertyChanged; Globals.Add(item); }
            foreach (var warning in result.Warnings) Warnings.Add(warning);
            Status = $"Scanned {result.XmlFilesScanned} XML files · {Types.Count:N0} item definitions · {Events.Count:N0} events · {Globals.Count:N0} global values.";
            RefreshSimulationSummary();
            RaiseState();
        }
        catch (Exception ex)
        {
            Status = "The economy scan could not be completed. No files were changed. " + SafeError(ex);
        }
        finally { IsScanning = false; IsBusy = false; }
    }

    private void ApplyPercentages()
    {
        if (ServerRunning) { Status = "Stop the server before editing economy values."; return; }
        if (!TryPercent(NominalPercent, out var nominal) || !TryPercent(MinimumPercent, out var minimum) ||
            !TryPercent(EventNominalPercent, out var eventsPercent) || !TryPercent(GlobalValuePercent, out var globalsPercent))
        { Status = "Enter percentages between 0 and 1000."; return; }

        foreach (var item in Types)
        {
            item.Nominal = Scale(item.OriginalNominal, nominal);
            item.Minimum = Scale(item.OriginalMinimum, minimum);
        }
        foreach (var item in Events) item.Nominal = Scale(item.OriginalNominal, eventsPercent);
        foreach (var item in Globals) item.Value = Math.Clamp(item.OriginalValue * globalsPercent / 100m, 0m, 1_000_000m);
        var before = Types.Sum(x => (long)x.OriginalNominal);
        var after = TotalNominal;
        var delta = before == 0 ? 0 : (after - before) * 100d / before;
        var eventsBefore = Events.Sum(x => (long)x.OriginalNominal);
        var eventsAfter = Events.Sum(x => (long)x.Nominal);
        var globalsChanged = Globals.Count(x => x.IsModified);
        SimulationSummary = $"Preview only · loot nominal {before:N0} → {after:N0} ({delta:+0.0;-0.0;0.0}%) · event nominal {eventsBefore:N0} → {eventsAfter:N0} · {globalsChanged:N0} of {Globals.Count:N0} global values changed. No file has been written.";
        Status = $"Preview prepared for {Types.Count:N0} item definitions. Select Save Changes to apply it.";
        RaiseState();
    }

    private async Task SaveAsync()
    {
        if (ServerRunning) { Status = "The server is running. Stop it before applying economy changes."; return; }
        if (!HasChanges) { Status = "There are no economy changes to save."; return; }
        var answer = MessageBox.Show(
            $"Apply {ModifiedCount:N0} validated economy change(s) to the selected mission files?\n\nThe server must remain stopped. The manager will validate XML and stage all changed files before replacing them. No persistent backup is created.",
            "Apply DayZ economy changes", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            if (_server.GetServerSnapshot().Running)
                throw new InvalidOperationException("The server started before the economy save began. No economy files were written.");
            var typeSnapshot = Types.ToArray();
            var eventSnapshot = Events.ToArray();
            var globalSnapshot = Globals.ToArray();
            await Task.Run(() => _economy.SaveChanges(typeSnapshot, eventSnapshot, globalSnapshot));
            Status = "Economy changes were written and XML was saved. Run Scan again to verify the stored values.";
            await ScanAsync();
        }
        catch (Exception ex)
        {
            Status = "Economy changes were not fully applied. The manager attempted an in-memory rollback for any replaced files. " + SafeError(ex);
        }
        finally { IsBusy = false; RaiseState(); }
    }

    private void Entry_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RefreshSimulationSummary();
        RaiseState();
    }

    private void RefreshSimulationSummary()
    {
        SimulationSummary = $"Loot nominal target: {TotalNominal:N0} across {Types.Count:N0} item definitions. Events: {Events.Count(x => x.Active):N0} active / {Events.Count:N0} total, {Events.Sum(x => (long)x.Nominal):N0} nominal targets. Globals: {Globals.Count:N0} configured variables. These are XML settings, not live-world counts or guaranteed spawn rates.";
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(ModifiedCount));
        OnPropertyChanged(nameof(TotalNominal));
        OnPropertyChanged(nameof(ServerRunning));
        (SaveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ApplyPercentagesCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private static string ResolveConfigPath(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.ServerConfigFile)) return string.Empty;
        if (Path.IsPathRooted(settings.ServerConfigFile)) return settings.ServerConfigFile;
        var root = Path.GetDirectoryName(settings.ServerExecutablePath) ?? string.Empty;
        return Path.Combine(root, settings.ServerConfigFile);
    }

    private static bool TryPercent(string value, out decimal percentage) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out percentage) && percentage is >= 0 and <= 1000;

    private static int Scale(int value, decimal percentage) =>
        (int)Math.Clamp(decimal.Round(value * percentage / 100m, 0, MidpointRounding.AwayFromZero), 0, int.MaxValue);

    private static string SafeError(Exception exception) => exception is IOException or UnauthorizedAccessException or InvalidDataException
        ? exception.Message
        : "A local file or configuration check failed. Review the selected mission folder and try again.";
}
