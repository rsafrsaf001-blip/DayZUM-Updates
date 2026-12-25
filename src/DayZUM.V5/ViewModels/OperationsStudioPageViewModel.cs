using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed record OperationsModule(string Key, string Title, string Glyph, string Description, string State, bool IsSelected = false);

public sealed class OperationsStudioPageViewModel : ObservableObject
{
    private readonly LocalIntelligenceService _intelligence;
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly ServerProcessService _server;
    private readonly ModProfileService _profiles = new();
    private readonly ModInspectionService _modInspection = new();
    private readonly ModDependencyEngine _dependencyEngine = new();
    private OperationsModule _selectedModule;
    private string _output = "Select a tool, then run its local inspection.";
    private bool _isBusy;
    private string _knowledgeTitle = string.Empty;
    private string _knowledgeDetails = string.Empty;
    private string _profileName = string.Empty;
    private string? _selectedProfileName;
    private string _profileStatus = "Profiles are local loadout snapshots. Saving or deleting a profile never changes mod files.";

    public OperationsStudioPageViewModel(LocalIntelligenceService intelligence, AppSettings settings, ConfigurationService configuration, ServerProcessService server)
    {
        _intelligence = intelligence;
        _settings = settings;
        _configuration = configuration;
        _server = server;
        Modules = new ObservableCollection<OperationsModule>
        {
            new("twin", "Digital Twin", "◇", "A connected snapshot of the server, client, paths, and registered resources.", "LOCAL SNAPSHOT", true),
            new("simulator", "Smart Simulator", "⧉", "Static XML/configuration inspection with explicit limits; no live game simulation.", "STATIC ANALYSIS"),
            new("performance", "Performance & Sessions", "▥", "Process memory/PID snapshot and an RPT/LOG file timeline.", "LOCAL TELEMETRY"),
            new("configuration", "Configuration Studio", "⚙", "Read-only serverDZ.cfg and profile XML audit.", "READ ONLY"),
            new("automation", "Automation Center", "⟳", "Review restart-loop protections and current automation safety scope.", "SAFETY REVIEW"),
            new("knowledge", "Knowledge Center", "▤", "Read and save verified local diagnostic notes.", "LOCAL KNOWLEDGE"),
            new("investigation", "Deep Investigation", "⌕", "Analyze recent RPT/LOG files and show evidence-linked findings.", "LOCAL LOG ANALYSIS"),
            new("conflicts", "Mod Conflict Map", "⇄", "Inspect registered mod metadata, declared dependencies, cycles, and likely overlaps.", "READ-ONLY AUDIT"),
            new("workshop", "Smart Update Control", "⇧", "V4 update-control benefit: compare local Workshop and server folders using SHA-256. Preview only; no download, install, or overwrite.", "PREVIEW ONLY"),
            new("health", "Health Predictor", "◉", "Evidence-based readiness index from configured paths, active mod folders, and known RPT/LOG signals. Not an uptime probability.", "RULE-BASED INDEX"),
            new("prelaunch", "Server Health & Readiness", "✓", "Pre-launch checks for executable/config/profile/Workshop paths and XML readiness; not a crash forecast.", "READINESS CHECK"),
            new("daily", "Daily Maintenance", "◷", "V4-style daily integrity review at a configured local time while the manager is open, plus an immediate manual check. Read-only; no restart or file repairs.", "IN-APP SCHEDULE · READ ONLY"),
            new("modintel", "Mod Intelligence Database", "⌗", "Update a local JSON index of registered mod metadata, declared dependencies and PBO path/size fingerprints; no external feed.", "LOCAL FINGERPRINTS"),
            new("support", "One-Click Support Package", "▣", "Create a local ZIP with a diagnostic report and optional redacted serverDZ.cfg. Logs/player data and raw manager settings are excluded.", "SANITIZED LOCAL ZIP"),
            new("profiles", "Mod Loadout Profiles", "▤", "Save and apply named active/paused mod registration sets with server-stopped safeguards.", "LOCAL PROFILES")
        };
        _selectedModule = Modules[0];
        SelectModuleCommand = new RelayCommand(SelectModule);
        RunSelectedCommand = new AsyncRelayCommand(RunSelectedAsync, () => !IsBusy);
        PreLaunchCommand = new AsyncRelayCommand(async () => Output = await _intelligence.RunPreLaunchCheckAsync(), () => !IsBusy);
        ReportCommand = new AsyncRelayCommand(CreateSupportPackageAsync, () => !IsBusy);
        ToggleDailyMaintenanceCommand = new AsyncRelayCommand(ToggleDailyMaintenanceAsync, () => !IsBusy);
        SaveKnowledgeCommand = new AsyncRelayCommand(SaveKnowledgeAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(KnowledgeTitle) && !string.IsNullOrWhiteSpace(KnowledgeDetails));
        SaveProfileCommand = new AsyncRelayCommand(SaveProfileAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(ProfileName));
        ApplyProfileCommand = new AsyncRelayCommand(ApplyProfileAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedProfileName));
        DeleteProfileCommand = new AsyncRelayCommand(DeleteProfileAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedProfileName));
        RefreshProfilesCommand = new RelayCommand(_ => RefreshProfiles());
        RefreshProfiles();
    }

    public string Title => "Operations Studio";
    public string Description => "Fifteen practical tools restored inside the classic V4 navigation, so the main menu stays compact without losing their purpose.";
    public ObservableCollection<OperationsModule> Modules { get; }
    public ObservableCollection<string> ProfileNames { get; } = new();
    public OperationsModule SelectedModule { get => _selectedModule; private set { if (SetProperty(ref _selectedModule, value)) { OnPropertyChanged(nameof(IsKnowledgeModule)); OnPropertyChanged(nameof(IsProfilesModule)); OnPropertyChanged(nameof(IsDailyMaintenanceModule)); OnPropertyChanged(nameof(DailyMaintenanceStatus)); OnPropertyChanged(nameof(DailyMaintenanceButtonText)); OnPropertyChanged(nameof(SelectedTitle)); OnPropertyChanged(nameof(SelectedDescription)); } } }
    public string SelectedTitle => SelectedModule.Title;
    public string SelectedDescription => SelectedModule.Description;
    public bool IsKnowledgeModule => SelectedModule.Key == "knowledge";
    public bool IsProfilesModule => SelectedModule.Key == "profiles";
    public bool IsDailyMaintenanceModule => SelectedModule.Key == "daily";
    public bool IsDailyMaintenanceEnabled => _settings.AutoMaintenanceEnabled;
    public string DailyMaintenanceButtonText => _settings.AutoMaintenanceEnabled ? "DISABLE DAILY MAINTENANCE" : "ENABLE DAILY MAINTENANCE";
    public string DailyMaintenanceStatus => _settings.AutoMaintenanceEnabled
        ? $"Scheduled at {_settings.DailyMaintenanceTime} while the manager is open. Last run: {(_settings.LastDailyMaintenanceDate is { Length: > 0 } d ? d : "not yet run")}."
        : "The daily schedule is disabled. Manual checks remain available.";
    public ICommand SelectModuleCommand { get; }
    public ICommand RunSelectedCommand { get; }
    public ICommand PreLaunchCommand { get; }
    public ICommand ToggleDailyMaintenanceCommand { get; }
    public ICommand ReportCommand { get; }
    public ICommand SaveKnowledgeCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand ApplyProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }
    public ICommand RefreshProfilesCommand { get; }
    public string Output { get => _output; private set => SetProperty(ref _output, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCommandStates(); } }
    public string KnowledgeTitle { get => _knowledgeTitle; set { if (SetProperty(ref _knowledgeTitle, value)) (SaveKnowledgeCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); } }
    public string KnowledgeDetails { get => _knowledgeDetails; set { if (SetProperty(ref _knowledgeDetails, value)) (SaveKnowledgeCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); } }
    public string ProfileName { get => _profileName; set { if (SetProperty(ref _profileName, value)) (SaveProfileCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); } }
    public string? SelectedProfileName { get => _selectedProfileName; set { if (SetProperty(ref _selectedProfileName, value)) { OnPropertyChanged(nameof(HasSelectedProfile)); (ApplyProfileCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); (DeleteProfileCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); } } }
    public bool HasSelectedProfile => !string.IsNullOrWhiteSpace(SelectedProfileName);
    public string ProfileStatus { get => _profileStatus; private set => SetProperty(ref _profileStatus, value); }

    private void RaiseCommandStates()
    {
        foreach (var command in new[] { RunSelectedCommand, PreLaunchCommand, ReportCommand, ToggleDailyMaintenanceCommand, SaveKnowledgeCommand, SaveProfileCommand, ApplyProfileCommand, DeleteProfileCommand })
            (command as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void SelectModule(object? parameter)
    {
        if (parameter is not OperationsModule module) return;
        var index = Modules.ToList().FindIndex(x => x.Key == module.Key);
        if (index < 0) return;
        for (var i = 0; i < Modules.Count; i++)
        {
            var selected = i == index;
            if (Modules[i].IsSelected != selected) Modules[i] = Modules[i] with { IsSelected = selected };
        }
        SelectedModule = Modules[index];
        Output = $"{module.Title} selected. {module.Description}";
        if (IsProfilesModule) RefreshProfiles();
    }

    private async Task ToggleDailyMaintenanceAsync()
    {
        var enable = !_settings.AutoMaintenanceEnabled;
        if (enable)
        {
            var answer = MessageBox.Show(
                "Enable a daily read-only integrity review at 03:00 while DayZ Ultimate Manager is open?\n\nIt checks configured paths, configuration, mod dependencies and automation safety. It does not stop/restart DayZ, download/update mods, repair files, or run while the manager is closed.",
                "Enable Daily Maintenance", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }

        var candidate = _settings.Clone();
        candidate.AutoMaintenanceEnabled = enable;
        if (enable) candidate.DailyMaintenanceTime = "03:00";
        try
        {
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            _server.UpdateSettings(_settings);
            OnPropertyChanged(nameof(IsDailyMaintenanceEnabled));
            OnPropertyChanged(nameof(DailyMaintenanceButtonText));
            OnPropertyChanged(nameof(DailyMaintenanceStatus));
            Output = DailyMaintenanceStatus + Environment.NewLine + "No server, mod, Workshop, or key files were changed.";
        }
        catch (Exception ex)
        {
            Output = "Daily Maintenance settings could not be saved. The previous in-memory settings were retained. " + ex.Message;
        }
    }

    private async Task CreateSupportPackageAsync()
    {
        var answer = MessageBox.Show(
            "Create a support ZIP on this PC? It contains a diagnostic report and, when available, a redacted serverDZ.cfg. Password assignments are redacted. Player/RPT logs, keys, mod files, and raw settings are excluded. Nothing is uploaded.",
            "Create Sanitized Support Package", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) { Output = "Support package creation cancelled. No files were collected."; return; }
        IsBusy = true;
        try { Output = await _intelligence.BuildOneClickSupportPackageAsync(); }
        catch (Exception ex) { Output = "Support package creation failed safely: " + ex.Message; }
        finally { IsBusy = false; }
    }

    private async Task RunSelectedAsync()
    {
        IsBusy = true;
        try
        {
            Output = SelectedModule.Key switch
            {
                "twin" => _intelligence.GetDigitalTwinSnapshot(),
                "simulator" => await _intelligence.RunSimulatorAsync(),
                "performance" => await _intelligence.GetPerformanceSnapshotAsync() + Environment.NewLine + Environment.NewLine + await _intelligence.GetSessionTimelineAsync(),
                "configuration" => await _intelligence.RunConfigurationAuditAsync(),
                "automation" => await _intelligence.RunAutomationSafetyAuditAsync(),
                "knowledge" => await _intelligence.ReadKnowledgeSummaryAsync(),
                "investigation" => await _intelligence.RunInvestigationAsync(),
                "conflicts" => await _intelligence.RunModDependencyAuditAsync(),
                "workshop" => await _intelligence.RunWorkshopUpdatePreviewAsync(),
                "health" => await _intelligence.RunHealthPredictorAsync(),
                "daily" => await _intelligence.RunDailyMaintenanceCheckAsync() + Environment.NewLine + Environment.NewLine + DailyMaintenanceStatus,
                "modintel" => await _intelligence.UpdateModIntelligenceDatabaseAsync(),
                "prelaunch" => await _intelligence.RunPreLaunchCheckAsync(),
                "support" => "Use CREATE SUPPORT ZIP. A consent prompt will appear before any support data is collected.",
                "profiles" => RefreshAndDescribeProfiles(),
                _ => "No operation is available for this module."
            };
        }
        finally { IsBusy = false; }
    }

    private string RefreshAndDescribeProfiles()
    {
        RefreshProfiles();
        return ProfileNames.Count == 0
            ? "No saved loadout profiles exist yet. Enter a profile name and use Save Profile."
            : "Saved profiles:\n" + string.Join(Environment.NewLine, ProfileNames) + "\nApplying a profile requires the server to be stopped and explicit confirmation.";
    }

    private async Task SaveKnowledgeAsync()
    {
        IsBusy = true;
        try
        {
            Output = await _intelligence.SaveKnowledgeAsync(KnowledgeTitle, KnowledgeDetails);
            KnowledgeTitle = string.Empty;
            KnowledgeDetails = string.Empty;
            Output += Environment.NewLine + Environment.NewLine + await _intelligence.ReadKnowledgeSummaryAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task SaveProfileAsync()
    {
        IsBusy = true;
        try
        {
            var name = ProfileName.Trim();
            if (_profiles.Exists(name))
            {
                var answer = MessageBox.Show($"Replace the saved profile '{name}'? This changes only the profile JSON, not any mod or server file.", "Replace mod profile", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes) return;
            }
            ProfileStatus = _profiles.Save(name, _settings);
            ProfileName = string.Empty;
            RefreshProfiles();
            SelectedProfileName = name;
            Output = ProfileStatus;
            await Task.Yield();
        }
        catch (Exception ex) { ProfileStatus = "Profile save failed: " + ex.Message; Output = ProfileStatus; }
        finally { IsBusy = false; }
    }

    private async Task ApplyProfileAsync()
    {
        IsBusy = true;
        try
        {
            if (_server.GetServerSnapshot().Running)
            {
                ProfileStatus = "Stop the DayZ server before applying a loadout profile. No registrations were changed.";
                Output = ProfileStatus;
                return;
            }
            var name = SelectedProfileName ?? string.Empty;
            var profile = _profiles.Load(name);
            var current = _settings.ActiveMods.Select(x => (Mod: x, Enabled: true))
                .Concat(_settings.DisabledMods.Select(x => (Mod: x, Enabled: false))).ToArray();
            if (current.Any(x => x.Mod is null || string.IsNullOrWhiteSpace(x.Mod.Id)))
                throw new InvalidOperationException("Current settings contain an empty or invalid mod registration. Resolve it in Mod Library before applying a profile.");
            var duplicateIds = current.GroupBy(x => x.Mod.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
            if (duplicateIds.Length > 0)
                throw new InvalidOperationException("Current settings contain duplicate Workshop IDs: " + string.Join(", ", duplicateIds) + ". Resolve those registrations before applying a profile.");
            var currentById = current.ToDictionary(x => x.Mod.Id, x => new[] { x }, StringComparer.OrdinalIgnoreCase);

            var profileById = profile.Mods.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in profile.Mods)
            {
                if (!currentById.TryGetValue(entry.Id, out var matches))
                    throw new InvalidOperationException($"Profile requires mod {entry.Name} [{entry.Id}], which is not currently registered. No changes were made.");
                if (!string.Equals(matches[0].Mod.Folder, entry.Folder, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Folder registration for Workshop ID {entry.Id} changed since this profile was saved. Review it manually; no changes were made.");
            }

            var newActive = new List<ModRegistration>();
            var newDisabled = new List<ModRegistration>();
            foreach (var item in current)
            {
                var enabled = profileById.TryGetValue(item.Mod.Id, out var entry) ? entry.Enabled : item.Enabled;
                (enabled ? newActive : newDisabled).Add(item.Mod);
            }

            var executable = _settings.ServerExecutablePath;
            if (newActive.Count > 0 && (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)))
                throw new InvalidOperationException("Configure a valid server executable before applying an active mod profile.");
            if (newActive.Count > 0)
            {
                var serverRoot = Path.GetDirectoryName(Path.GetFullPath(executable))!;
                var inspections = new List<ModInspection>();
                foreach (var mod in newActive)
                {
                    if (!PathSafety.IsSafeRelativeFolderName(mod.Folder))
                        throw new InvalidOperationException($"Unsafe folder name for {mod.Name}; no changes were made.");
                    inspections.Add(await _modInspection.InspectAsync(Path.Combine(serverRoot, mod.Folder), mod.Id, true));
                }
                var audit = _dependencyEngine.Analyze(inspections);
                var blockers = audit.Findings.Where(x => x.Severity == "BLOCKER").ToArray();
                if (blockers.Length > 0)
                    throw new InvalidOperationException($"Profile apply blocked by {blockers.Length} dependency/inspection blocker(s). Review Mod Library first; no changes were made.");
            }

            var summary = $"Apply profile '{name}'?\n\nActive mods: {newActive.Count}\nPaused mods: {newDisabled.Count}\n\nThe server must remain stopped. No mod files will be copied, downloaded, deleted, or moved. Settings will be saved using the single rolling previous-version file.";
            if (MessageBox.Show(summary, "Confirm mod loadout profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            { ProfileStatus = "Profile apply cancelled. No changes were made."; return; }

            var candidate = _settings.Clone();
            candidate.ActiveMods = new ObservableCollection<ModRegistration>(newActive.Select(x => x.Clone()));
            candidate.DisabledMods = new ObservableCollection<ModRegistration>(newDisabled.Select(x => x.Clone()));
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
            _server.UpdateSettings(_settings);
            ProfileStatus = $"Profile '{name}' applied. Active={newActive.Count}, paused={newDisabled.Count}. Restart the manager's views if another page was already open.";
            Output = ProfileStatus;
        }
        catch (Exception ex) { ProfileStatus = "Profile apply failed: " + ex.Message; Output = ProfileStatus; }
        finally { IsBusy = false; }
    }

    private async Task DeleteProfileAsync()
    {
        IsBusy = true;
        try
        {
            var name = SelectedProfileName ?? string.Empty;
            if (MessageBox.Show($"Delete the local profile '{name}'? This does not remove or change any installed mod.", "Delete mod profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _profiles.Delete(name);
            ProfileStatus = $"Profile '{name}' deleted. No mod files were changed.";
            RefreshProfiles();
            Output = ProfileStatus;
            await Task.Yield();
        }
        catch (Exception ex) { ProfileStatus = "Profile delete failed: " + ex.Message; Output = ProfileStatus; }
        finally { IsBusy = false; }
    }

    private void RefreshProfiles()
    {
        var selected = SelectedProfileName;
        ProfileNames.Clear();
        foreach (var name in _profiles.GetProfileNames()) ProfileNames.Add(name);
        SelectedProfileName = selected is not null && ProfileNames.Contains(selected) ? selected : ProfileNames.FirstOrDefault();
    }
}
