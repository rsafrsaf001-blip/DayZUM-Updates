using System.Collections.ObjectModel;

namespace DayZUM.V5.Models;

public sealed class AppSettings : ObservableObject
{
    private string _language = "en-US";
    private string _serverExecutablePath = "";
    private string _serverConfigFile = "serverDZ.cfg";
    private string _profilesDirectory = "";
    private string _workshopDirectory = "";
    private string _battleEyeDirectory = "";
    private string _clientExecutablePath = "";
    private string _clientArguments = "";
    private string _serverExtraArguments = "";
    private string _updateFeedUrl = DayZUM.V5.Services.UpdateService.DefaultFeedUrl;
    private const string LocalRconHost = "127.0.0.1";
    private string _rconHost = LocalRconHost;
    private int _serverPort = 2302;
    private int _rconPort = 2305;
    private int _gameLaunchDelaySeconds = 20;
    private int _rconRefreshIntervalSeconds = 10;
    private string _rconPasswordProtected = "";
    private bool _rconEnabled;
    private bool _autoMaintenanceEnabled;
    private string _dailyMaintenanceTime = "03:00";
    private string _lastDailyMaintenanceDate = string.Empty;
    private int _snapshotRetentionCount = 10;
    private bool _investigatorMonitoringEnabled = true;
    private bool _minimizeToTrayEnabled;
    private bool _toastNotificationsEnabled = true;

    public int SchemaVersion { get; set; } = 1;
    public string Language { get => _language; set => SetProperty(ref _language, value ?? "en-US"); }
    public string ServerExecutablePath { get => _serverExecutablePath; set => SetProperty(ref _serverExecutablePath, value ?? string.Empty); }
    public string ServerConfigFile { get => _serverConfigFile; set => SetProperty(ref _serverConfigFile, value ?? "serverDZ.cfg"); }
    public string ProfilesDirectory { get => _profilesDirectory; set => SetProperty(ref _profilesDirectory, value ?? string.Empty); }
    public string WorkshopDirectory { get => _workshopDirectory; set => SetProperty(ref _workshopDirectory, value ?? string.Empty); }
    public string BattleEyeDirectory { get => _battleEyeDirectory; set => SetProperty(ref _battleEyeDirectory, value ?? string.Empty); }
    public string ClientExecutablePath { get => _clientExecutablePath; set => SetProperty(ref _clientExecutablePath, value ?? string.Empty); }
    public string ClientArguments { get => _clientArguments; set => SetProperty(ref _clientArguments, value ?? string.Empty); }
    public string ServerExtraArguments { get => _serverExtraArguments; set => SetProperty(ref _serverExtraArguments, value ?? string.Empty); }
    public string UpdateFeedUrl { get => _updateFeedUrl; set => SetProperty(ref _updateFeedUrl, value ?? string.Empty); }
    // BattlEye RCon v2 is unencrypted; this build only supports loopback connections.
    // Canonicalizing in the model migrates older settings and imported profiles safely.
    public string RconHost { get => _rconHost; set => SetProperty(ref _rconHost, LocalRconHost); }
    public int ServerPort { get => _serverPort; set => SetProperty(ref _serverPort, Math.Clamp(value, 1, 65535)); }
    public int RconPort { get => _rconPort; set => SetProperty(ref _rconPort, Math.Clamp(value, 1, 65535)); }
    public int GameLaunchDelaySeconds { get => _gameLaunchDelaySeconds; set => SetProperty(ref _gameLaunchDelaySeconds, Math.Clamp(value, 0, 180)); }
    public int RconRefreshIntervalSeconds { get => _rconRefreshIntervalSeconds; set => SetProperty(ref _rconRefreshIntervalSeconds, Math.Clamp(value, 5, 60)); }
    public string RconPasswordProtected { get => _rconPasswordProtected; set => SetProperty(ref _rconPasswordProtected, value ?? string.Empty); }
    public bool RconEnabled { get => _rconEnabled; set => SetProperty(ref _rconEnabled, value); }
    public bool AutoMaintenanceEnabled { get => _autoMaintenanceEnabled; set => SetProperty(ref _autoMaintenanceEnabled, value); }
    public string DailyMaintenanceTime { get => _dailyMaintenanceTime; set => SetProperty(ref _dailyMaintenanceTime, string.IsNullOrWhiteSpace(value) ? "03:00" : value); }
    public string LastDailyMaintenanceDate { get => _lastDailyMaintenanceDate; set => SetProperty(ref _lastDailyMaintenanceDate, value ?? string.Empty); }
    public int SnapshotRetentionCount { get => _snapshotRetentionCount; set => SetProperty(ref _snapshotRetentionCount, Math.Clamp(value, 1, 50)); }
    public bool InvestigatorMonitoringEnabled { get => _investigatorMonitoringEnabled; set => SetProperty(ref _investigatorMonitoringEnabled, value); }
    public bool MinimizeToTrayEnabled { get => _minimizeToTrayEnabled; set => SetProperty(ref _minimizeToTrayEnabled, value); }
    public bool ToastNotificationsEnabled { get => _toastNotificationsEnabled; set => SetProperty(ref _toastNotificationsEnabled, value); }
    public ObservableCollection<ModRegistration> ActiveMods { get; set; } = new();
    public ObservableCollection<ModRegistration> DisabledMods { get; set; } = new();

    public void NormalizeAfterLoad()
    {
        if (SchemaVersion <= 0) SchemaVersion = 1;
        Language = string.Equals(Language, "ar-SA", StringComparison.OrdinalIgnoreCase) || string.Equals(Language, "ar", StringComparison.OrdinalIgnoreCase) ? "ar-SA" : "en-US";
        if (string.IsNullOrWhiteSpace(UpdateFeedUrl)) UpdateFeedUrl = DayZUM.V5.Services.UpdateService.DefaultFeedUrl;
        if (!Uri.TryCreate(UpdateFeedUrl, UriKind.Absolute, out var updateUri) || updateUri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(updateUri.UserInfo))
            UpdateFeedUrl = DayZUM.V5.Services.UpdateService.DefaultFeedUrl;
        ServerConfigFile = string.IsNullOrWhiteSpace(ServerConfigFile) ? "serverDZ.cfg" : ServerConfigFile;
        RconHost = LocalRconHost;
        RconRefreshIntervalSeconds = Math.Clamp(RconRefreshIntervalSeconds, 5, 60);
        DailyMaintenanceTime = string.IsNullOrWhiteSpace(DailyMaintenanceTime) ? "03:00" : DailyMaintenanceTime;
        SnapshotRetentionCount = Math.Clamp(SnapshotRetentionCount, 1, 50);
        ActiveMods = NormalizeMods(ActiveMods);
        DisabledMods = NormalizeMods(DisabledMods);
    }

    public AppSettings Clone()
    {
        var clone = new AppSettings
        {
            SchemaVersion = SchemaVersion,
            Language = Language,
            ServerExecutablePath = ServerExecutablePath,
            ServerConfigFile = ServerConfigFile,
            ProfilesDirectory = ProfilesDirectory,
            WorkshopDirectory = WorkshopDirectory,
            BattleEyeDirectory = BattleEyeDirectory,
            ClientExecutablePath = ClientExecutablePath,
            ClientArguments = ClientArguments,
            ServerExtraArguments = ServerExtraArguments,
            UpdateFeedUrl = UpdateFeedUrl,
            RconHost = RconHost,
            ServerPort = ServerPort,
            RconPort = RconPort,
            GameLaunchDelaySeconds = GameLaunchDelaySeconds,
            RconRefreshIntervalSeconds = RconRefreshIntervalSeconds,
            RconPasswordProtected = RconPasswordProtected,
            RconEnabled = RconEnabled,
            AutoMaintenanceEnabled = AutoMaintenanceEnabled,
            DailyMaintenanceTime = DailyMaintenanceTime,
            LastDailyMaintenanceDate = LastDailyMaintenanceDate,
            SnapshotRetentionCount = SnapshotRetentionCount,
            InvestigatorMonitoringEnabled = InvestigatorMonitoringEnabled,
            MinimizeToTrayEnabled = MinimizeToTrayEnabled,
            ToastNotificationsEnabled = ToastNotificationsEnabled,
            ActiveMods = new ObservableCollection<ModRegistration>(NormalizeMods(ActiveMods).Select(x => x.Clone())),
            DisabledMods = new ObservableCollection<ModRegistration>(NormalizeMods(DisabledMods).Select(x => x.Clone()))
        };
        return clone;
    }

    public void CopyFrom(AppSettings source)
    {
        ArgumentNullException.ThrowIfNull(source);
        source.NormalizeAfterLoad();
        SchemaVersion = source.SchemaVersion;
        Language = source.Language;
        ServerExecutablePath = source.ServerExecutablePath;
        ServerConfigFile = source.ServerConfigFile;
        ProfilesDirectory = source.ProfilesDirectory;
        WorkshopDirectory = source.WorkshopDirectory;
        BattleEyeDirectory = source.BattleEyeDirectory;
        ClientExecutablePath = source.ClientExecutablePath;
        ClientArguments = source.ClientArguments;
        ServerExtraArguments = source.ServerExtraArguments;
        UpdateFeedUrl = source.UpdateFeedUrl;
        RconHost = source.RconHost;
        ServerPort = source.ServerPort;
        RconPort = source.RconPort;
        GameLaunchDelaySeconds = source.GameLaunchDelaySeconds;
        RconRefreshIntervalSeconds = source.RconRefreshIntervalSeconds;
        RconPasswordProtected = source.RconPasswordProtected;
        RconEnabled = source.RconEnabled;
        AutoMaintenanceEnabled = source.AutoMaintenanceEnabled;
        DailyMaintenanceTime = source.DailyMaintenanceTime;
        LastDailyMaintenanceDate = source.LastDailyMaintenanceDate;
        SnapshotRetentionCount = source.SnapshotRetentionCount;
        InvestigatorMonitoringEnabled = source.InvestigatorMonitoringEnabled;
        MinimizeToTrayEnabled = source.MinimizeToTrayEnabled;
        ToastNotificationsEnabled = source.ToastNotificationsEnabled;
        ActiveMods = new ObservableCollection<ModRegistration>(source.ActiveMods.Select(x => x.Clone()));
        DisabledMods = new ObservableCollection<ModRegistration>(source.DisabledMods.Select(x => x.Clone()));
    }

    private static ObservableCollection<ModRegistration> NormalizeMods(ObservableCollection<ModRegistration>? source)
    {
        var result = new ObservableCollection<ModRegistration>();
        if (source is null) return result;
        foreach (var mod in source)
        {
            if (mod is null) continue;
            mod.NormalizeAfterLoad();
            result.Add(mod);
        }
        return result;
    }
}

public sealed class ModRegistration
{
    private string _id = string.Empty;
    private string _name = string.Empty;
    private string _folder = string.Empty;

    public string Id { get => _id; set => _id = value ?? string.Empty; }
    public string Name { get => _name; set => _name = value ?? string.Empty; }
    public string Folder { get => _folder; set => _folder = value ?? string.Empty; }

    public void NormalizeAfterLoad()
    {
        _id ??= string.Empty;
        _name ??= string.Empty;
        _folder ??= string.Empty;
    }

    public ModRegistration Clone() => new() { Id = Id, Name = Name, Folder = Folder };
}
