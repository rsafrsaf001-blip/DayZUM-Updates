using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using DayZUM.V5.Models;
using DayZUM.V5.Localization;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class SettingsPageViewModel : FeaturePageViewModel
{
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly ServerProcessService _server;
    private string _serverExecutablePath;
    private string _clientExecutablePath;
    private string _serverConfigFile;
    private string _profilesDirectory;
    private string _workshopDirectory;
    private string _battleEyeDirectory;
    private string _serverExtraArguments;
    private string _clientArguments;
    private string _rconHost;
    private string _serverPort;
    private string _rconPort;
    private string _gameLaunchDelaySeconds;
    private bool _rconEnabled;
    private string _language;
    private string _rconPasswordPlain = "";
    private string _message = "Change the paths, then save. This page does not modify DayZ files.";

    public SettingsPageViewModel(AppSettings settings, ConfigurationService configuration, ServerProcessService server)
        : base("Settings & Security", "Executable paths, launch arguments, and local-only RCon settings. The RCon password is protected with DPAPI for the current Windows user.", 1, "In progress")
    {
        _settings = settings; _configuration = configuration; _server = server;
        _serverExecutablePath = settings.ServerExecutablePath;
        _clientExecutablePath = settings.ClientExecutablePath;
        _serverConfigFile = settings.ServerConfigFile;
        _profilesDirectory = settings.ProfilesDirectory;
        _workshopDirectory = settings.WorkshopDirectory;
        _battleEyeDirectory = settings.BattleEyeDirectory;
        _serverExtraArguments = settings.ServerExtraArguments;
        _clientArguments = settings.ClientArguments;
        _rconHost = settings.RconHost;
        _serverPort = settings.ServerPort.ToString(CultureInfo.InvariantCulture);
        _rconPort = settings.RconPort.ToString(CultureInfo.InvariantCulture);
        _gameLaunchDelaySeconds = settings.GameLaunchDelaySeconds.ToString(CultureInfo.InvariantCulture);
        _rconEnabled = settings.RconEnabled;
        _language = string.IsNullOrWhiteSpace(settings.Language) ? "en-US" : settings.Language;
        LocalizationManager.Instance.SetLanguage(_language);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        ImportV4Command = new AsyncRelayCommand(ImportV4Async);
    }

    public string ServerExecutablePath { get => _serverExecutablePath; set => SetProperty(ref _serverExecutablePath, value ?? string.Empty); }
    public string ClientExecutablePath { get => _clientExecutablePath; set => SetProperty(ref _clientExecutablePath, value ?? string.Empty); }
    public string ServerConfigFile { get => _serverConfigFile; set => SetProperty(ref _serverConfigFile, value ?? string.Empty); }
    public string ProfilesDirectory { get => _profilesDirectory; set => SetProperty(ref _profilesDirectory, value ?? string.Empty); }
    public string WorkshopDirectory { get => _workshopDirectory; set => SetProperty(ref _workshopDirectory, value ?? string.Empty); }
    public string BattleEyeDirectory { get => _battleEyeDirectory; set => SetProperty(ref _battleEyeDirectory, value ?? string.Empty); }
    public string ServerExtraArguments { get => _serverExtraArguments; set => SetProperty(ref _serverExtraArguments, value ?? string.Empty); }
    public string ClientArguments { get => _clientArguments; set => SetProperty(ref _clientArguments, value ?? string.Empty); }
    public string RconHost { get => _rconHost; set => SetProperty(ref _rconHost, value ?? string.Empty); }
    public string ServerPort { get => _serverPort; set => SetProperty(ref _serverPort, value ?? string.Empty); }
    public string RconPort { get => _rconPort; set => SetProperty(ref _rconPort, value ?? string.Empty); }
    public string GameLaunchDelaySeconds { get => _gameLaunchDelaySeconds; set => SetProperty(ref _gameLaunchDelaySeconds, value ?? string.Empty); }
    public bool RconEnabled { get => _rconEnabled; set => SetProperty(ref _rconEnabled, value); }
    public string Language { get => _language; set { if (SetProperty(ref _language, value ?? "en-US")) LocalizationManager.Instance.SetLanguage(_language); } }
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public ICommand SaveCommand { get; }
    public ICommand ImportV4Command { get; }
    public event EventHandler? RconPasswordSaved;
    public void SetRconPassword(string value) => _rconPasswordPlain = value ?? string.Empty;

    private async Task SaveAsync()
    {
        if (!string.IsNullOrWhiteSpace(ServerExecutablePath) && !File.Exists(ServerExecutablePath))
        { Message = "DayZServer_x64.exe was not found. Settings were not saved."; return; }
        if (!string.IsNullOrWhiteSpace(ClientExecutablePath) && !File.Exists(ClientExecutablePath))
        { Message = "DayZ_x64.exe was not found. Settings were not saved."; return; }
        if (!TryParseRange(ServerPort, 1, 65535, out var serverPort))
        { Message = "Server port must be a whole number between 1 and 65535. Settings were not saved."; return; }
        if (!TryParseRange(RconPort, 1, 65535, out var rconPort))
        { Message = "RCon port must be a whole number between 1 and 65535. Settings were not saved."; return; }
        if (!TryParseRange(GameLaunchDelaySeconds, 0, 180, out var delay))
        { Message = "Game launch delay must be a whole number between 0 and 180 seconds. Settings were not saved."; return; }
        if (!string.Equals(RconHost.Trim(), "127.0.0.1", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(RconHost.Trim(), "localhost", StringComparison.OrdinalIgnoreCase))
        { Message = "RCon is restricted to this PC. Use 127.0.0.1; remote RCon is not supported in this build."; return; }
        if (!string.IsNullOrEmpty(_rconPasswordPlain)
            && (Encoding.ASCII.GetByteCount(_rconPasswordPlain) > 32 || _rconPasswordPlain.Any(c => c < 0x21 || c > 0x7E)))
        { Message = "BattlEye RCon passwords must use printable ASCII without spaces and be at most 32 bytes."; return; }

        var candidate = _settings.Clone();
        candidate.ServerExecutablePath = ServerExecutablePath.Trim();
        candidate.ClientExecutablePath = ClientExecutablePath.Trim();
        candidate.ServerConfigFile = ServerConfigFile.Trim();
        candidate.ProfilesDirectory = ProfilesDirectory.Trim();
        candidate.WorkshopDirectory = WorkshopDirectory.Trim();
        candidate.BattleEyeDirectory = BattleEyeDirectory.Trim();
        candidate.ServerExtraArguments = ServerExtraArguments;
        candidate.ClientArguments = ClientArguments;
        candidate.RconHost = "127.0.0.1";
        candidate.ServerPort = serverPort;
        candidate.RconPort = rconPort;
        candidate.GameLaunchDelaySeconds = delay;
        candidate.RconEnabled = RconEnabled;
        candidate.Language = Language;
        if (!string.IsNullOrEmpty(_rconPasswordPlain))
            candidate.RconPasswordProtected = DpapiSecretProtector.Protect(_rconPasswordPlain);
        if (candidate.RconEnabled && string.IsNullOrWhiteSpace(candidate.RconPasswordProtected))
        { Message = "RCon cannot be enabled until a valid password is saved."; return; }

        try
        {
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            LocalizationManager.Instance.SetLanguage(_settings.Language);
            _server.UpdateSettings(_settings);
            if (!string.IsNullOrEmpty(_rconPasswordPlain))
            {
                _rconPasswordPlain = string.Empty;
                RconPasswordSaved?.Invoke(this, EventArgs.Empty);
            }
            ServerPort = _settings.ServerPort.ToString(CultureInfo.InvariantCulture);
            RconPort = _settings.RconPort.ToString(CultureInfo.InvariantCulture);
            GameLaunchDelaySeconds = _settings.GameLaunchDelaySeconds.ToString(CultureInfo.InvariantCulture);
            Message = "Settings saved successfully.";
        }
        catch (Exception ex)
        {
            Message = "Settings could not be saved. No in-memory settings were committed. Details: " + ex.Message;
        }
    }

    private async Task ImportV4Async()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select V4 manager.config.json",
            Filter = "V4 manager.config.json|manager.config.json|JSON files (*.json)|*.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) { Message = "V4 import cancelled. No settings were changed."; return; }

        try
        {
            var candidate = _settings.Clone();
            var result = await LegacyV4Importer.ImportAsync(dialog.FileName, candidate);
            if (!result.Success) { Message = result.Message; return; }
            var answer = MessageBox.Show(
                $"Import settings from:\n{dialog.FileName}\n\nActive mods: {result.ActiveMods}\nPaused mods: {result.PausedMods}\n\nThe imported paths and registrations will replace the current manager settings after saving. No mod or server files will be changed. Continue?",
                "Confirm V4 settings import", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) { Message = "V4 import cancelled. Current settings were preserved."; return; }
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            _server.UpdateSettings(_settings);
            ServerExecutablePath = _settings.ServerExecutablePath;
            ClientExecutablePath = _settings.ClientExecutablePath;
            ServerConfigFile = _settings.ServerConfigFile;
            ProfilesDirectory = _settings.ProfilesDirectory;
            WorkshopDirectory = _settings.WorkshopDirectory;
            BattleEyeDirectory = _settings.BattleEyeDirectory;
            ServerPort = _settings.ServerPort.ToString(CultureInfo.InvariantCulture);
            Message = result.Message + " The imported settings were saved. Review paths before starting the server.";
        }
        catch (Exception ex) { Message = "V4 import failed safely. Current settings were preserved. Details: " + ex.Message; }
    }

    private static bool TryParseRange(string value, int minimum, int maximum, out int parsed) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= minimum && parsed <= maximum;
}
