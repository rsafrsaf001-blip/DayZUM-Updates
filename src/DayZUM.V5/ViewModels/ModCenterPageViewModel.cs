using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using DayZUM.V5.Localization;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class ModCenterPageViewModel : FeaturePageViewModel
{
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly ServerProcessService _server;
    private readonly WorkshopModManagementService _modManagement = new();
    private readonly ModInspectionService _inspection = new();
    private readonly ModDependencyEngine _dependencyEngine = new();
    private readonly WorkshopLibraryService _workshopLibrary = new();
    private readonly SteamSubscriptionService _steamSubscriptions = new();
    private readonly WorkshopPreviewImageService _previewImages = new();
    private int _libraryScanGeneration;
    private CancellationTokenSource? _previewLoadCts;
    private CancellationTokenSource? _libraryLoadCts;
    private string _status = "The library is loading your DayZ subscriptions and local downloads.";
    private string _order = "No order has been generated yet.";
    private string _workshopRoot = string.Empty;
    private string _searchText = string.Empty;
    private WorkshopLibraryItem? _selectedWorkshopItem;
    private bool _canProduceOrder;

    public ModCenterPageViewModel(AppSettings settings, ConfigurationService configuration, ServerProcessService server) : base(
        "Mod Library",
        "Browse DayZ Workshop subscriptions and local downloads, view Steam images, and manually manage the server mod loadout.",
        2, "Local Steam Workshop library")
    {
        _settings = settings;
        _configuration = configuration;
        _server = server;
        PropertyChangedEventManager.AddHandler(LocalizationManager.Instance, LocalizationChanged, nameof(LocalizationManager.Language));
        WorkshopCatalogView = new CollectionViewSource { Source = WorkshopItems }.View;
        WorkshopCatalogView.Filter = FilterWorkshopCatalogItem;
        ModLibraryView = new CollectionViewSource { Source = WorkshopItems }.View;
        ModLibraryView.Filter = FilterModLibraryItem;
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsBusy);
        DiscoverCommand = new AsyncRelayCommand(DiscoverAsync, () => !IsBusy);
        RefreshLibraryCommand = new AsyncRelayCommand(RefreshLibraryAsync, () => !IsBusy);
        AddToServerCommand = new AsyncRelayCommand(AddSelectedToServerAsync, () => CanAddSelectedMod);
        PauseModCommand = new AsyncRelayCommand(PauseSelectedModAsync, () => CanPauseSelectedMod);
        ResumeModCommand = new AsyncRelayCommand(ResumeSelectedModAsync, () => CanResumeSelectedMod);
        RemoveModCommand = new AsyncRelayCommand(RemoveSelectedModAsync, () => CanRemoveSelectedMod);
        _ = RefreshLibraryAsync();
    }

    public ObservableCollection<ModInspection> Mods { get; } = new();
    public ObservableCollection<WorkshopLibraryItem> WorkshopItems { get; } = new();
    public ObservableCollection<string> UnregisteredFolders { get; } = new();
    public ObservableCollection<ModFinding> Findings { get; } = new();
    public ICollectionView WorkshopCatalogView { get; }
    public ICollectionView ModLibraryView { get; }
    public ICommand ScanCommand { get; }
    public ICommand DiscoverCommand { get; }
    public ICommand RefreshLibraryCommand { get; }
    public ICommand AddToServerCommand { get; }
    public ICommand PauseModCommand { get; }
    public ICommand ResumeModCommand { get; }
    public ICommand RemoveModCommand { get; }
    public string Status { get => LocalizationManager.Instance.Translate(_status); private set => SetProperty(ref _status, value); }
    public string RecommendedOrder { get => LocalizationManager.Instance.Translate(_order); private set => SetProperty(ref _order, value); }
    public string WorkshopRoot { get => _workshopRoot; private set => SetProperty(ref _workshopRoot, value); }
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? string.Empty)) return;
            WorkshopCatalogView.Refresh();
            ModLibraryView.Refresh();
            if (SelectedWorkshopItem is not null && !FilterAnyVisibleWorkshopItem(SelectedWorkshopItem))
                SelectedWorkshopItem = null;
        }
    }
    public WorkshopLibraryItem? SelectedWorkshopItem
    {
        get => _selectedWorkshopItem;
        set
        {
            if (SetProperty(ref _selectedWorkshopItem, value))
            {
                OnPropertyChanged(nameof(SelectedWorkshopActionHint));
                RaiseManagementCommandStates();
            }
        }
    }
    public bool CanAddSelectedMod => !IsBusy && !IsServerRunning && SelectedWorkshopItem is { IsDownloaded: true, IsRegistered: false, IsDownloading: false, IsDownloadPending: false, NeedsUpdate: false };
    public bool CanPauseSelectedMod => !IsBusy && !IsServerRunning && SelectedWorkshopItem is { IsRegistered: true, IsActive: true };
    public bool CanResumeSelectedMod => !IsBusy && !IsServerRunning && SelectedWorkshopItem is { IsRegistered: true, IsActive: false };
    public bool CanRemoveSelectedMod => !IsBusy && !IsServerRunning && SelectedWorkshopItem is { IsRegistered: true };
    public string SelectedWorkshopActionHint => BuildSelectedWorkshopActionHint();
    public int WorkshopItemCount => WorkshopItems.Count;
    public int WorkshopCatalogCount => WorkshopItems.Count(x => !x.IsRegistered);
    public int ModLibraryCount => WorkshopItems.Count(x => x.IsRegistered);
    public int SubscribedWorkshopItemCount => WorkshopItems.Count(x => x.IsSubscribed);
    public int DownloadedWorkshopItemCount => WorkshopItems.Count(x => x.IsDownloaded);
    public int RegisteredWorkshopItemCount => WorkshopItems.Count(x => x.IsRegistered);
    public int ActiveCount => Mods.Count(m => m.IsActive);
    public int PausedCount => Mods.Count(m => !m.IsActive);
    public int BlockerCount => Findings.Count(f => f.Severity == "BLOCKER");
    public string WorkshopLibraryHint => LocalizationManager.Instance.Translate("S589");

    protected override void OnIsBusyChanged()
    {
        base.OnIsBusyChanged();
        (ScanCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DiscoverCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RefreshLibraryCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        RaiseManagementCommandStates();
    }

    public bool CanProduceOrder { get => _canProduceOrder; private set => SetProperty(ref _canProduceOrder, value); }

    private void LocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(RecommendedOrder));
        OnPropertyChanged(nameof(WorkshopLibraryHint));
        OnPropertyChanged(nameof(SelectedWorkshopActionHint));
    }

    public override void Dispose()
    {
        _libraryLoadCts?.Cancel();
        _libraryLoadCts?.Dispose();
        _libraryLoadCts = null;
        _previewLoadCts?.Cancel();
        _previewLoadCts?.Dispose();
        _previewLoadCts = null;
        Interlocked.Increment(ref _libraryScanGeneration);
        PropertyChangedEventManager.RemoveHandler(LocalizationManager.Instance, LocalizationChanged, nameof(LocalizationManager.Language));
        base.Dispose();
    }

    private bool FilterAnyVisibleWorkshopItem(WorkshopLibraryItem item) =>
        MatchesWorkshopSearch(item);

    private bool FilterWorkshopCatalogItem(object value) =>
        value is WorkshopLibraryItem item && !item.IsRegistered && MatchesWorkshopSearch(item);

    private bool FilterModLibraryItem(object value) =>
        value is WorkshopLibraryItem item && item.IsRegistered && MatchesWorkshopSearch(item);

    private bool MatchesWorkshopSearch(WorkshopLibraryItem item) =>
        string.IsNullOrWhiteSpace(SearchText)
        || item.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
        || item.WorkshopId.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
        || item.RegistrationState.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
        || item.LocalState.Contains(SearchText, StringComparison.OrdinalIgnoreCase);

    private async Task RefreshLibraryAsync()
    {
        var generation = Interlocked.Increment(ref _libraryScanGeneration);
        _libraryLoadCts?.Cancel();
        _libraryLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _libraryLoadCts = cts;
        var token = cts.Token;
        IsBusy = true;
        try
        {
            var clientExecutable = ResolveClientExecutablePath();
            var root = _workshopLibrary.ResolveWorkshopRoot(
                _settings.WorkshopDirectory, _settings.ServerExecutablePath, clientExecutable);
            WorkshopRoot = root ?? string.Empty;

            var activeIds = _settings.ActiveMods.Where(x => x is not null && IsWorkshopId(x.Id))
                .Select(x => x.Id.Trim()).ToHashSet(StringComparer.Ordinal);
            var registeredIds = _settings.ActiveMods.Concat(_settings.DisabledMods)
                .Where(x => x is not null && IsWorkshopId(x.Id))
                .Select(x => x.Id.Trim()).ToHashSet(StringComparer.Ordinal);

            // Read the signed-in Steam user's DayZ subscriptions and local files independently.
            // A missing local content folder must not hide subscribed items that are still downloading.
            var runtimeDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Almutairi", "DayZ Ultimate Manager V5", "SteamBridgeRuntime");
            var subscriptionTask = _steamSubscriptions.ReadSubscriptionsAsync(clientExecutable, runtimeDirectory, token);
            IReadOnlyList<WorkshopLibraryItem> localItems = Array.Empty<WorkshopLibraryItem>();
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                localItems = await _workshopLibrary.ScanLocalAsync(root, activeIds, registeredIds, token);

            var steam = await subscriptionTask;
            if (generation != Volatile.Read(ref _libraryScanGeneration)) return;
            IEnumerable<SteamSubscriptionItem> subscribedItems = steam.IsAvailable ? steam.Items : Array.Empty<SteamSubscriptionItem>();
            var merged = _workshopLibrary.MergeSubscribedItems(localItems, subscribedItems, activeIds, registeredIds);

            var selectedWorkshopId = SelectedWorkshopItem?.WorkshopId;
            WorkshopItems.Clear();
            foreach (var item in merged) WorkshopItems.Add(item);
            SelectedWorkshopItem = selectedWorkshopId is null
                ? null
                : WorkshopItems.FirstOrDefault(x => string.Equals(x.WorkshopId, selectedWorkshopId, StringComparison.Ordinal));
            NotifyWorkshopCounts();
            WorkshopCatalogView.Refresh();
            ModLibraryView.Refresh();

            if (WorkshopItems.Count == 0)
            {
                _status = BuildWorkshopStatus(steam, localItems.Count, registeredIds.Count);
                OnPropertyChanged(nameof(Status));
                return;
            }

            _status = BuildWorkshopLoadingStatus(steam, WorkshopItems.Count, localItems.Count);
            OnPropertyChanged(nameof(Status));

            var ids = WorkshopItems.Take(500).Select(x => x.WorkshopId).ToArray();
            var details = await _workshopLibrary.GetPublishedDetailsAsync(ids, token);
            if (generation != Volatile.Read(ref _libraryScanGeneration)) return;
            for (var index = 0; index < WorkshopItems.Count; index++)
            {
                var item = WorkshopItems[index];
                if (details.TryGetValue(item.WorkshopId, out var detail) && !string.IsNullOrWhiteSpace(detail.Title))
                    ReplaceWorkshopItem(index, item with { Name = detail.Title });
            }
            WorkshopCatalogView.Refresh();
            ModLibraryView.Refresh();

            var imageTasks = WorkshopItems.Take(160).Select(async item =>
            {
                if (!details.TryGetValue(item.WorkshopId, out var detail) || string.IsNullOrWhiteSpace(detail.PreviewUrl))
                    return (item.WorkshopId, Path: (string?)null);
                var path = await _previewImages.ResolvePreviewUrlAsync(item.WorkshopId, detail.PreviewUrl, token);
                return (item.WorkshopId, Path: path);
            }).ToArray();
            var images = await Task.WhenAll(imageTasks);
            if (generation != Volatile.Read(ref _libraryScanGeneration)) return;
            foreach (var image in images)
            {
                if (string.IsNullOrWhiteSpace(image.Path)) continue;
                var index = -1;
                for (var i = 0; i < WorkshopItems.Count; i++)
                    if (string.Equals(WorkshopItems[i].WorkshopId, image.WorkshopId, StringComparison.Ordinal)) { index = i; break; }
                if (index >= 0) ReplaceWorkshopItem(index, WorkshopItems[index] with { PreviewImagePath = image.Path! });
            }
            WorkshopCatalogView.Refresh();
            ModLibraryView.Refresh();
            NotifyWorkshopCounts();
            _status = BuildWorkshopStatus(steam, localItems.Count, registeredIds.Count);
            if (merged.Count >= 1000)
                _status += LocalizationManager.Instance.IsEnglish ? " The 1,000-item safety limit was reached." : " تم الوصول إلى حد الأمان البالغ 1000 مود.";
            OnPropertyChanged(nameof(Status));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException or System.Text.Json.JsonException or TaskCanceledException or ArgumentException)
        {
            _status = "The Workshop library could not be fully refreshed. Previously discovered items remain available.";
            OnPropertyChanged(nameof(Status));
        }
        finally
        {
            if (generation == Volatile.Read(ref _libraryScanGeneration)) IsBusy = false;
        }
    }

    private void ReplaceWorkshopItem(int index, WorkshopLibraryItem updated)
    {
        WorkshopItems[index] = updated;
        if (SelectedWorkshopItem is not null
            && string.Equals(SelectedWorkshopItem.WorkshopId, updated.WorkshopId, StringComparison.Ordinal))
            SelectedWorkshopItem = updated;
    }

    private void NotifyWorkshopCounts()
    {
        OnPropertyChanged(nameof(WorkshopItemCount));
        OnPropertyChanged(nameof(SubscribedWorkshopItemCount));
        OnPropertyChanged(nameof(DownloadedWorkshopItemCount));
        OnPropertyChanged(nameof(RegisteredWorkshopItemCount));
        OnPropertyChanged(nameof(WorkshopCatalogCount));
        OnPropertyChanged(nameof(ModLibraryCount));
    }

    private static string BuildWorkshopLoadingStatus(SteamSubscriptionResult steam, int total, int downloaded)
    {
        var language = LocalizationManager.Instance;
        return language.IsEnglish
            ? $"Found {total} Workshop item(s), including {steam.Items.Count} Steam subscription(s) and {downloaded} local download(s). Loading names and previews."
            : $"تم العثور على {total} مود، منها {steam.Items.Count} اشتراك Steam و{downloaded} تنزيل محلي. جارٍ تحميل الأسماء والصور.";
    }

    private static string BuildWorkshopStatus(
        SteamSubscriptionResult steam, int downloaded, int registered)
    {
        var language = LocalizationManager.Instance;
        if (!steam.IsAvailable)
        {
            return language.IsEnglish
                ? $"Steam subscriptions are unavailable. Showing {downloaded} local download(s). Keep Steam signed in, close DayZ, then refresh. Registered on server: {registered}."
                : $"اشتراكات Steam غير متاحة حالياً. المعروض {downloaded} تنزيل محلي. أبقِ Steam مفتوحاً ومسجّل الدخول، وأغلق DayZ ثم حدّث المكتبة. المسجل على السيرفر: {registered}.";
        }
        var summary = language.IsEnglish
            ? $"Library ready: {steam.Items.Count} subscribed · {downloaded} downloaded · {registered} registered on server."
            : $"المكتبة جاهزة: {steam.Items.Count} مشترك به · {downloaded} محمّل · {registered} مسجل على السيرفر.";
        if (steam.StateUncertainCount > 0)
            summary += language.IsEnglish
                ? $" {steam.StateUncertainCount} item(s) have a pending Steam state refresh."
                : $" حالة Steam التفصيلية تحتاج تحديثاً لـ {steam.StateUncertainCount} مود.";
        return summary;
    }

    private string ResolveClientExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_settings.ClientExecutablePath) && File.Exists(_settings.ClientExecutablePath))
            return _settings.ClientExecutablePath;
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.ServerExecutablePath)) return _settings.ClientExecutablePath;
            var serverDirectory = Path.GetDirectoryName(Path.GetFullPath(_settings.ServerExecutablePath));
            var commonDirectory = string.IsNullOrWhiteSpace(serverDirectory) ? null : Directory.GetParent(serverDirectory);
            var steamAppsDirectory = commonDirectory?.Parent;
            if (steamAppsDirectory is null || !string.Equals(steamAppsDirectory.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
                return _settings.ClientExecutablePath;
            var inferred = Path.Combine(steamAppsDirectory.FullName, "common", "DayZ", "DayZ_x64.exe");
            return File.Exists(inferred) ? inferred : _settings.ClientExecutablePath;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return _settings.ClientExecutablePath; }
    }

    private static bool IsWorkshopId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length is >= 6 and <= 20 && id.All(char.IsAsciiDigit);

    private async Task DiscoverAsync()
    {
        _previewLoadCts?.Cancel();
        _previewLoadCts?.Dispose();
        var previewLoadCts = new CancellationTokenSource();
        _previewLoadCts = previewLoadCts;
        IsBusy = true;
        try
        {
            var executable = _settings.ServerExecutablePath;
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            { Status = "Set the DayZServer_x64.exe path before discovering folders."; return; }
            var root = Path.GetDirectoryName(Path.GetFullPath(executable));
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            { Status = "Server folder not found."; return; }

            var registered = _settings.ActiveMods.Concat(_settings.DisabledMods)
                .Where(x => x is not null)
                .Select(x => x.Folder?.Trim() ?? string.Empty).Where(x => x.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var discovery = await Task.Run(() =>
            {
                var found = new List<string>(301);
                foreach (var path in Directory.EnumerateDirectories(root, "@*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
                }))
                {
                    if (registered.Contains(Path.GetFileName(path))) continue;
                    found.Add(path);
                    if (found.Count > 300) break;
                }
                var hasMore = found.Count > 300;
                return (Candidates: found.Take(300).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(), HasMore: hasMore);
            });

            var discovered = new List<string>(discovery.Candidates.Length);
            foreach (var path in discovery.Candidates)
            {
                var meta = Path.Combine(path, "meta.cpp");
                var id = "Unknown ID";
                if (File.Exists(meta))
                {
                    try
                    {
                        var info = new FileInfo(meta);
                        if (info.Length > 2 * 1024 * 1024) id = "Metadata exceeds 2 MB limit";
                        else
                        {
                            var text = await File.ReadAllTextAsync(meta, previewLoadCts.Token);
                            var match = System.Text.RegularExpressions.Regex.Match(text, @"(?is)\bpublishedid\s*=\s*""?(\d{6,})");
                            if (match.Success) id = match.Groups[1].Value;
                        }
                    }
                    catch (IOException) { id = "Could not read metadata"; }
                    catch (UnauthorizedAccessException) { id = "Read access denied"; }
                }
                discovered.Add($"{Path.GetFileName(path)} · {id}");
            }

            UnregisteredFolders.Clear();
            foreach (var item in discovered) UnregisteredFolders.Add(item);
            Status = $"Discovery complete: {discovered.Count} unregistered @ folders found against {registered.Count} known registrations. " +
                (discovery.HasMore ? "The 300-folder safety limit was reached; additional folders were not inspected. " : string.Empty) +
                "No registration was added or changed.";
        }
        catch (OperationCanceledException) when (previewLoadCts.IsCancellationRequested) { }
        catch (Exception) { Status = "Folder discovery could not be completed. Existing server registrations were not changed."; }
        finally { IsBusy = false; }
    }

    private async Task ScanAsync()
    {
        IsBusy = true;
        try { await ScanCoreAsync(); }
        finally { IsBusy = false; }
    }

    private async Task ScanCoreAsync()
    {
        try
        {
            var serverExecutable = _settings.ServerExecutablePath;
            if (string.IsNullOrWhiteSpace(serverExecutable) || !File.Exists(serverExecutable))
            { Status = "Set a valid DayZServer_x64.exe path in Settings before scanning mods."; return; }
            var serverRoot = Path.GetDirectoryName(Path.GetFullPath(serverExecutable));
            if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
            { Status = "Server folder not found; scan was not started."; return; }

            var scannedMods = new List<ModInspection>();
            var scannedFindings = new List<ModFinding>();
            var registrations = _settings.ActiveMods.Select(m => (Mod: m, IsActive: true))
                .Concat(_settings.DisabledMods.Select(m => (Mod: m, IsActive: false))).ToArray();

            foreach (var entry in registrations)
            {
                var registration = entry.Mod;
                if (registration is null)
                {
                    scannedFindings.Add(new("NULL_MOD_REGISTRATION", "WARNING", "Empty mod registration", "The mod list contains an empty entry.",
                        "This entry cannot be inspected.", "Review the imported V4 settings.", 0.99, "Null entry"));
                    continue;
                }

                var folder = registration.Folder?.Trim() ?? string.Empty;
                if (!PathSafety.IsSafeRelativeFolderName(folder))
                {
                    scannedFindings.Add(new("UNSAFE_MOD_FOLDER", entry.IsActive ? "BLOCKER" : "WARNING", "Unsafe mod folder path",
                        $"The folder value is not valid for mod {registration.Name}.", "The path may point outside the server directory.",
                        "Correct the registration manually after reviewing the path. No file was read or modified through this path.", 0.99,
                        $"Folder={folder}", WorkshopId: registration.Id));
                    continue;
                }

                var path = Path.GetFullPath(Path.Combine(serverRoot, folder));
                if (!WorkshopPathResolver.IsWithin(serverRoot, path))
                {
                    scannedFindings.Add(new("UNSAFE_MOD_FOLDER", entry.IsActive ? "BLOCKER" : "WARNING", "Unsafe mod folder path",
                        $"The resolved folder for {registration.Name} escaped the server directory.", "The path was blocked before inspection.",
                        "Correct the registration manually. No file was read or modified through this path.", 0.99, path, WorkshopId: registration.Id));
                    continue;
                }

                try
                {
                    var inspection = await _inspection.InspectAsync(path, registration.Id, entry.IsActive);
                    scannedMods.Add(inspection);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
                {
                    scannedFindings.Add(new("MOD_SCAN_IO_ERROR", entry.IsActive ? "BLOCKER" : "WARNING", "Mod inspection failed",
                        $"The local folder for {registration.Name} could not be fully inspected.", ex.Message,
                        "Check folder permissions and file availability, then repeat the read-only scan. No files were changed.",
                        0.95, path, path, registration.Id));
                }
            }

            var analysis = _dependencyEngine.Analyze(scannedMods.ToArray());
            scannedFindings.AddRange(analysis.Findings);
            Mods.Clear();
            Findings.Clear();
            foreach (var mod in scannedMods) Mods.Add(mod);
            foreach (var finding in scannedFindings) Findings.Add(finding);
            CanProduceOrder = analysis.CanProduceOrder;
            RecommendedOrder = analysis.CanProduceOrder && analysis.RecommendedActiveOrder.Count > 0
                ? string.Join("  →  ", analysis.RecommendedActiveOrder)
                : analysis.CanProduceOrder ? "No active mods need ordering." : "A safe order could not be established; review the blockers below.";
            OnPropertyChanged(nameof(ActiveCount));
            OnPropertyChanged(nameof(PausedCount));
            OnPropertyChanged(nameof(BlockerCount));
            Status = $"Local scan complete: {Mods.Count} registrations inspected, {Findings.Count} findings, including {BlockerCount} blockers. No server changes were made.";
        }
        catch (Exception ex)
        {
            // Keep a post-action inspection failure from being reported as if the preceding
            // Add/Pause/Resume/Remove transaction had failed after it already committed.
            NavigationDiagnostics.Write(ex, "Mod library inspection");
            Status = UserMessage("تعذر إكمال فحص المودات. بقيت تغييرات قائمة السيرفر كما تم حفظها.", "Mod inspection could not be completed. The saved server loadout was left unchanged.");
        }
    }

    private async Task AddSelectedToServerAsync()
    {
        var item = SelectedWorkshopItem;
        if (item is null) return;
        if (!ConfirmManagementAction(
                UserMessage("إضافة مود للسيرفر", "Add mod to server"),
                UserMessage($"إضافة {item.Name} إلى السيرفر؟\n\nسيتم نسخ الملفات المحلية إلى مجلد السيرفر والتحقق منها قبل التسجيل. لن يتغير اشتراك Steam أو مجلد Workshop. يجب أن يكون السيرفر متوقفاً.",
                    $"Add {item.Name} to the server?\n\nThe local Workshop files will be copied into the server folder and verified before registration. The Steam subscription and Workshop source will not change. The server must be stopped."))) return;
        IsBusy = true;
        try
        {
            var result = await _modManagement.AddToServerAsync(item, _settings, _configuration, _server, WorkshopRoot);
            RefreshWorkshopRegistrationStates(item.WorkshopId);
            await ScanCoreAsync();
            Status = result.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            NavigationDiagnostics.Write(ex, "Add Workshop mod");
            Status = UserMessage("لم تتم إضافة المود. لم يتغير اشتراك Steam.", "The mod was not added. The Steam subscription was not changed.");
        }
        finally { IsBusy = false; RaiseManagementCommandStates(); }
    }

    private async Task PauseSelectedModAsync()
    {
        var item = SelectedWorkshopItem;
        if (item is null) return;
        if (!ConfirmManagementAction(
                UserMessage("إيقاف المود مؤقتاً", "Pause mod"),
                UserMessage($"إيقاف {item.Name} مؤقتاً؟\n\nسيُزال من قائمة تشغيل السيرفر فقط. ستبقى ملفاته على السيرفر واشتراك Steam كما هما.",
                    $"Pause {item.Name}?\n\nIt will be removed from the server launch list only. Its server files and Steam subscription will remain unchanged."))) return;
        IsBusy = true;
        try
        {
            var result = await _modManagement.PauseAsync(item.WorkshopId, _settings, _configuration, _server);
            RefreshWorkshopRegistrationStates(item.WorkshopId);
            await ScanCoreAsync();
            Status = result.Message;
        }
        catch (Exception ex)
        {
            NavigationDiagnostics.Write(ex, "Pause Workshop mod");
            Status = UserMessage("لم يتم إيقاف المود. قائمة السيرفر لم تتغير.", "The mod was not paused. The server loadout was not changed.");
        }
        finally { IsBusy = false; RaiseManagementCommandStates(); }
    }

    private async Task ResumeSelectedModAsync()
    {
        var item = SelectedWorkshopItem;
        if (item is null) return;
        if (!ConfirmManagementAction(
                UserMessage("استئناف المود", "Resume mod"),
                UserMessage($"إعادة تفعيل {item.Name}؟\n\nسيُعاد إلى قائمة تشغيل السيرفر بعد التحقق من ملفاته واعتمادياته. يجب أن يكون السيرفر متوقفاً.",
                    $"Resume {item.Name}?\n\nIt will return to the server launch list after its files and dependencies are verified. The server must be stopped."))) return;
        IsBusy = true;
        try
        {
            var result = await _modManagement.ResumeAsync(item.WorkshopId, _settings, _configuration, _server);
            RefreshWorkshopRegistrationStates(item.WorkshopId);
            await ScanCoreAsync();
            Status = result.Message;
        }
        catch (Exception ex)
        {
            NavigationDiagnostics.Write(ex, "Resume Workshop mod");
            Status = UserMessage("لم يتم استئناف المود. قائمة السيرفر لم تتغير.", "The mod was not resumed. The server loadout was not changed.");
        }
        finally { IsBusy = false; RaiseManagementCommandStates(); }
    }

    private async Task RemoveSelectedModAsync()
    {
        var item = SelectedWorkshopItem;
        if (item is null) return;
        if (!ConfirmManagementAction(
                UserMessage("إزالة المود من السيرفر", "Remove mod from server"),
                UserMessage($"إزالة {item.Name} من السيرفر؟\n\nسيُحذف مجلد نسخة السيرفر بعد التحقق من هويته، وتُزال تسجيلاته. لن يُلغى اشتراك Steam ولن تُحذف نسخة Workshop أو مفاتيح السيرفر العامة. يجب أن يكون السيرفر متوقفاً.",
                    $"Remove {item.Name} from the server?\n\nIts server-side folder will be deleted only after its identity is verified, and its registrations will be removed. The Steam subscription, Workshop copy, and shared server keys will remain unchanged. The server must be stopped."))) return;
        IsBusy = true;
        try
        {
            var result = await _modManagement.RemoveFromServerAsync(item.WorkshopId, _settings, _configuration, _server);
            RefreshWorkshopRegistrationStates(item.WorkshopId);
            await ScanCoreAsync();
            Status = result.Message;
        }
        catch (Exception ex)
        {
            NavigationDiagnostics.Write(ex, "Remove Workshop mod");
            Status = UserMessage("لم تتم إزالة المود. لم يتغير اشتراك Steam.", "The mod was not removed. The Steam subscription was not changed.");
        }
        finally { IsBusy = false; RaiseManagementCommandStates(); }
    }

    private bool IsServerRunning
    {
        get
        {
            try { return _server.IsConfiguredServerProcessRunning(); }
            catch { return true; }
        }
    }

    private void RaiseManagementCommandStates()
    {
        OnPropertyChanged(nameof(CanAddSelectedMod));
        OnPropertyChanged(nameof(CanPauseSelectedMod));
        OnPropertyChanged(nameof(CanResumeSelectedMod));
        OnPropertyChanged(nameof(CanRemoveSelectedMod));
        OnPropertyChanged(nameof(SelectedWorkshopActionHint));
        (AddToServerCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (PauseModCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ResumeModCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RemoveModCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private string BuildSelectedWorkshopActionHint()
    {
        if (SelectedWorkshopItem is null)
            return UserMessage("اختر موداً من المكتبة لعرض إجراءات إدارته.", "Select a mod in the library to manage it.");
        if (IsServerRunning)
            return UserMessage("أوقف السيرفر بشكل طبيعي أولاً لتغيير قائمة المودات.", "Stop the server normally before changing its mod loadout.");
        if (SelectedWorkshopItem.IsRegistered && SelectedWorkshopItem.IsActive)
            return UserMessage("المود نشط على السيرفر. يمكنك إيقافه مؤقتاً أو إزالته.", "This mod is active on the server. You can pause it or remove it.");
        if (SelectedWorkshopItem.IsRegistered)
            return UserMessage("المود متوقف مؤقتاً. يمكنك استئنافه من ملفات السيرفر أو إزالته. لا يلزم تنزيل نسخة Workshop مجدداً للاستئناف.", "This mod is paused. You can resume it from the server copy or remove it. A current Workshop download is not required to resume.");
        if (!SelectedWorkshopItem.IsDownloaded)
            return UserMessage("ينتظر اكتمال تنزيل Steam قبل إضافة هذا المود.", "Wait for Steam to finish downloading this mod before adding it.");
        if (SelectedWorkshopItem.NeedsUpdate || SelectedWorkshopItem.IsDownloading || SelectedWorkshopItem.IsDownloadPending)
            return UserMessage("أكمل تحديث أو تنزيل المود في Steam قبل إضافته.", "Finish the Steam download or update before adding this mod.");
        return UserMessage("المود مكتشف فقط ولم يُضف إلى السيرفر. اختر Add عندما تقرر ذلك.", "This mod is discovered only and is not on the server. Choose Add when you decide.");
    }

    private void RefreshWorkshopRegistrationStates(string workshopId)
    {
        var activeIds = _settings.ActiveMods.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var registeredIds = _settings.ActiveMods.Concat(_settings.DisabledMods).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < WorkshopItems.Count; index++)
        {
            var item = WorkshopItems[index];
            if (!string.Equals(item.WorkshopId, workshopId, StringComparison.Ordinal)) continue;
            var updated = item with { IsActive = activeIds.Contains(workshopId), IsRegistered = registeredIds.Contains(workshopId) };
            WorkshopItems[index] = updated;
            SelectedWorkshopItem = updated;
            break;
        }
        NotifyWorkshopCounts();
        WorkshopCatalogView.Refresh();
        ModLibraryView.Refresh();
        RaiseManagementCommandStates();
    }

    private static bool ConfirmManagementAction(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static string UserMessage(string arabic, string english) => LocalizationManager.Instance.IsEnglish ? english : arabic;
}
