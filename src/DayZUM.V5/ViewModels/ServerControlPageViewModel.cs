using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DayZUM.V5.Models;
using DayZUM.V5.Localization;
using DayZUM.V5.Services;

namespace DayZUM.V5.ViewModels;

public sealed class ServerControlPageViewModel : FeaturePageViewModel
{
    private static readonly string[] KnownCommands =
    [
        "players", "bans", "admins", "version", "commands", "kick ", "ban ", "removeBan ",
        "say -1 ", "addBan ", "writeBans", "loadBans", "#lock", "#unlock", "#shutdown"
    ];

    private readonly ServerProcessService _server;
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly DesktopNotificationService? _notifications;
    private readonly DispatcherTimer _playersTimer;
    private readonly CancellationTokenSource _pageLifetime = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly SemaphoreSlim _settingsSaveGate = new(1, 1);
    private BattlEyeRconSession? _rconSession;
    private CancellationTokenSource? _startBothCancellation;
    private Task<ProcessActionResult>? _startBothOperation;
    private bool _isStarting;
    private bool _isStopping;
    private bool _rconOperationInProgress;
    private bool _refreshingPlayers;
    private bool _disposed;
    private string _operationStatus = "Ready. Verify paths and settings before starting.";
    private string _serverState = "—";
    private string _gameState = "—";
    private string _rconStatus = "Disconnected";
    private string _lastRconError = "";
    private string _playerRefreshStatus = "Players have not been queried yet.";
    private bool _isRefreshingPlayers;
    private string _broadcastMessage = "";
    private string _actionReason = "";
    private string _banDurationMinutes = "60";
    private string _rconCommandText = "";
    private int _pendingRefreshIntervalSeconds;
    private RconPlayer? _selectedPlayer;
    private RconBanEntry? _selectedBan;

    public ServerControlPageViewModel(
        ServerProcessService server,
        AppSettings settings,
        ConfigurationService configuration,
        DesktopNotificationService? notifications = null)
        : base(
            "Server & Live Command Center",
            "Live local BattlEye RCon, player administration and console. RCon is unencrypted and restricted to this PC.",
            1,
            "Live control available when local BattlEye RCon is configured",
            [
                "RCon sessions use loopback only, serialized commands, a four-second response timeout and protocol keep-alives.",
                "Player actions refresh the player list immediately before acting because BattlEye slot numbers are temporary.",
                "The server is never force-terminated. Stop is available only through a confirmed graceful shutdown path."
            ])
    {
        _server = server;
        _settings = settings;
        _configuration = configuration;
        _notifications = notifications;
        _pendingRefreshIntervalSeconds = settings.RconRefreshIntervalSeconds;

        RefreshIntervalOptions = new[] { 5, 10, 15, 30, 60 };
        CommandSuggestions = new ObservableCollection<string>(KnownCommands);
        Players = new ObservableCollection<RconPlayer>();
        Bans = new ObservableCollection<RconBanEntry>();
        ConsoleOutput = new ObservableCollection<string>();
        CommandHistory = new ObservableCollection<string>();

        StartServerCommand = new AsyncRelayCommand(StartServerAsync, () => !IsBusy);
        StartGameCommand = new AsyncRelayCommand(StartGameAsync, () => !IsBusy);
        StartBothCommand = new AsyncRelayCommand(StartBothAsync, () => !IsBusy);
        StopServerCommand = new AsyncRelayCommand(StopServerAsync, () => !_isStopping && (!IsBusy || _startBothCancellation is not null));
        RefreshCommand = new RelayCommand(parameter => { Refresh(); _ = RefreshPlayersAsync(); });
        RefreshPlayersCommand = new RelayCommand(_ => _ = RefreshPlayersAsync());
        LoadBansCommand = new AsyncRelayCommand(LoadBansAsync, () => CanUseRcon && !IsBusy);
        KickPlayerCommand = new AsyncRelayCommand(KickSelectedPlayerAsync, () => CanUseRcon && SelectedPlayer is not null && !string.IsNullOrWhiteSpace(SelectedPlayer.Guid) && !IsBusy);
        BanPlayerCommand = new AsyncRelayCommand(BanSelectedPlayerAsync, () => CanUseRcon && SelectedPlayer is not null && !string.IsNullOrWhiteSpace(SelectedPlayer.Guid) && !IsBusy);
        UnbanCommand = new AsyncRelayCommand(UnbanSelectedBanAsync, () => CanUseRcon && SelectedBan is not null && !IsBusy);
        BroadcastCommand = new AsyncRelayCommand(BroadcastAsync, () => CanUseRcon && !string.IsNullOrWhiteSpace(BroadcastMessage) && !IsBusy);
        SendConsoleCommand = new AsyncRelayCommand(SendConsoleCommandAsync, () => CanUseRcon && !string.IsNullOrWhiteSpace(RconCommandText) && !IsBusy);
        SaveRefreshIntervalCommand = new AsyncRelayCommand(SaveRefreshIntervalAsync, () => !IsBusy && RefreshIntervalOptions.Contains(PendingRefreshIntervalSeconds));

        _playersTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(_settings.RconRefreshIntervalSeconds)
        };
        _playersTimer.Tick += PlayersTimer_Tick;
        _playersTimer.Start();

        Refresh();
        _ = RefreshPlayersAsync();
    }

    public ObservableCollection<RconPlayer> Players { get; }
    public ObservableCollection<RconBanEntry> Bans { get; }
    public ObservableCollection<string> ConsoleOutput { get; }
    public ObservableCollection<string> CommandHistory { get; }
    public ObservableCollection<string> CommandSuggestions { get; }
    public IReadOnlyList<int> RefreshIntervalOptions { get; }

    public string OperationStatus { get => LocalizationManager.Instance.Translate(_operationStatus); private set => SetProperty(ref _operationStatus, value); }
    public string ServerState { get => LocalizationManager.Instance.Translate(_serverState); private set => SetProperty(ref _serverState, value); }
    public string GameState { get => LocalizationManager.Instance.Translate(_gameState); private set => SetProperty(ref _gameState, value); }
    public string RconStatus { get => _rconStatus; private set { if (SetProperty(ref _rconStatus, value)) { _server.ReportRconStatus(string.Equals(value, "Connected", StringComparison.OrdinalIgnoreCase), _lastRconError); RaiseRconCommandStates(); } } }
    public string LastRconError { get => _lastRconError; private set { if (SetProperty(ref _lastRconError, value)) _server.ReportRconStatus(CanUseRcon, value); } }
    public string PlayerRefreshStatus { get => _playerRefreshStatus; private set => SetProperty(ref _playerRefreshStatus, value); }
    public bool IsRefreshingPlayers { get => _isRefreshingPlayers; private set => SetProperty(ref _isRefreshingPlayers, value); }
    public int PlayerCount => Players.Count;

    public RconPlayer? SelectedPlayer
    {
        get => _selectedPlayer;
        set
        {
            if (SetProperty(ref _selectedPlayer, value)) RaiseRconCommandStates();
        }
    }

    public RconBanEntry? SelectedBan
    {
        get => _selectedBan;
        set
        {
            if (SetProperty(ref _selectedBan, value)) RaiseRconCommandStates();
        }
    }

    public string BroadcastMessage
    {
        get => _broadcastMessage;
        set { if (SetProperty(ref _broadcastMessage, value)) RaiseRconCommandStates(); }
    }

    public string ActionReason { get => _actionReason; set => SetProperty(ref _actionReason, value ?? string.Empty); }
    public string BanDurationMinutes { get => _banDurationMinutes; set => SetProperty(ref _banDurationMinutes, value ?? string.Empty); }
    public string RconCommandText
    {
        get => _rconCommandText;
        set { if (SetProperty(ref _rconCommandText, value ?? string.Empty)) RaiseRconCommandStates(); }
    }
    public int PendingRefreshIntervalSeconds
    {
        get => _pendingRefreshIntervalSeconds;
        set { if (SetProperty(ref _pendingRefreshIntervalSeconds, value)) (SaveRefreshIntervalCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged(); }
    }

    public ICommand StartServerCommand { get; }
    public ICommand StartGameCommand { get; }
    public ICommand StartBothCommand { get; }
    public ICommand StopServerCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand RefreshPlayersCommand { get; }
    public ICommand LoadBansCommand { get; }
    public ICommand KickPlayerCommand { get; }
    public ICommand BanPlayerCommand { get; }
    public ICommand UnbanCommand { get; }
    public ICommand BroadcastCommand { get; }
    public ICommand SendConsoleCommand { get; }
    public ICommand SaveRefreshIntervalCommand { get; }

    private bool CanUseRcon => _rconSession?.IsConnected == true && string.Equals(RconStatus, "Connected", StringComparison.OrdinalIgnoreCase);

    protected override void OnIsBusyChanged()
    {
        base.OnIsBusyChanged();
        (StartServerCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StartGameCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StartBothCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StopServerCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        RaiseRconCommandStates();
        (SaveRefreshIntervalCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseRconCommandStates()
    {
        (LoadBansCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (KickPlayerCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (BanPlayerCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (UnbanCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (BroadcastCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (SendConsoleCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void PlayersTimer_Tick(object? sender, EventArgs e) => _ = RefreshPlayersAsync();

    public void Refresh()
    {
        if (_disposed) return;
        try
        {
            var server = _server.GetServerSnapshot();
            var game = _server.GetGameSnapshot();
            ServerState = server.Running ? $"Running · PID {server.ProcessId} · {server.WorkingSetBytes / 1024d / 1024d:N0} MB" : "Stopped";
            GameState = game.Running ? $"Running · PID {game.ProcessId}" : "Stopped";
        }
        catch (Exception ex)
        {
            OperationStatus = "Could not refresh process status: " + ex.Message;
        }
    }

    private async Task RefreshPlayersAsync()
    {
        if (_disposed || _refreshingPlayers || _rconOperationInProgress || _isStarting || _isStopping) return;
        _refreshingPlayers = true;
        IsRefreshingPlayers = true;
        try
        {
            var server = _server.GetServerSnapshot();
            if (!server.Running)
            {
                await CloseRconSessionAsync();
                Players.Clear();
                SelectedPlayer = null;
                Bans.Clear();
                SelectedBan = null;
                OnPropertyChanged(nameof(PlayerCount));
                RconStatus = _server.IsRconConfigured ? "Server stopped" : "Disabled";
                LastRconError = _server.IsRconConfigured ? "The configured DayZ server process is not running." : "Enable local BattlEye RCon and save its password in Settings.";
                PlayerRefreshStatus = "No live player list is available while the server is stopped.";
                return;
            }
            if (!_server.IsRconConfigured)
            {
                await CloseRconSessionAsync();
                Players.Clear();
                SelectedPlayer = null;
                Bans.Clear();
                SelectedBan = null;
                OnPropertyChanged(nameof(PlayerCount));
                RconStatus = "Disabled";
                LastRconError = "Enable local BattlEye RCon and save its password in Settings.";
                PlayerRefreshStatus = "RCon is disabled; no player query was sent and stale player rows were cleared.";
                return;
            }

            var session = await EnsureRconSessionAsync(_pageLifetime.Token);
            if (session is null) return;
            var result = await session.SendCommandAsync("players", _pageLifetime.Token);
            if (!result.Success)
            {
                await HandleRconFailureAsync(result.Message);
                return;
            }

            var parsed = BattlEyeRconParser.ParsePlayers(result.Response);
            if (BattlEyeRconParser.HasUnrecognizedPlayerRows(result.Response)
                || parsed.Count == 0 && !LooksLikeEmptyPlayerList(result.Response))
            {
                AddConsoleLine("RCON", "Player response contained one or more unrecognized player rows. Raw response is shown below.");
                AddConsoleLine("SERVER", result.Response);
                PlayerRefreshStatus = "RCon responded, but the player list format was not recognized. Previous rows were retained.";
                return;
            }

            Players.Clear();
            foreach (var player in parsed) Players.Add(SanitizePlayer(player));
            OnPropertyChanged(nameof(PlayerCount));
            RconStatus = "Connected";
            LastRconError = string.Empty;
            PlayerRefreshStatus = $"Updated {parsed.Count} player row(s) at {DateTimeOffset.Now:HH:mm:ss}.";
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await HandleRconFailureAsync(SafeRconError(ex));
        }
        finally
        {
            _refreshingPlayers = false;
            IsRefreshingPlayers = false;
        }
    }

    private static bool LooksLikeEmptyPlayerList(string response) =>
        BattlEyeRconParser.IsExplicitlyEmptyPlayerList(response);

    private async Task<BattlEyeRconSession?> EnsureRconSessionAsync(CancellationToken cancellationToken)
    {
        if (_rconSession?.IsConnected == true) return _rconSession;
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (_rconSession?.IsConnected == true) return _rconSession;
            await CloseRconSessionCoreAsync();
            try
            {
                var session = await _server.ConnectRconSessionAsync(cancellationToken);
                if (_disposed)
                {
                    await session.DisposeAsync();
                    return null;
                }
                _rconSession = session;
                session.ServerMessageReceived += RconSession_ServerMessageReceived;
                session.ConnectionLost += RconSession_ConnectionLost;
                RconStatus = "Connected";
                LastRconError = string.Empty;
                AddConsoleLine("SYSTEM", "Local BattlEye RCon session connected.");
                return session;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var message = SafeRconError(ex);
                RconStatus = "Disconnected";
                LastRconError = message;
                PlayerRefreshStatus = "RCon connection failed. Verify the local BattlEye RCon port, server configuration and saved password.";
                AddConsoleLine("ERROR", message);
                return null;
            }
        }
        finally { _sessionGate.Release(); }
    }

    private async Task CloseRconSessionAsync()
    {
        await _sessionGate.WaitAsync();
        try { await CloseRconSessionCoreAsync(); }
        finally { _sessionGate.Release(); }
    }

    private async Task CloseRconSessionCoreAsync()
    {
        var session = _rconSession;
        _rconSession = null;
        if (session is null) return;
        session.ServerMessageReceived -= RconSession_ServerMessageReceived;
        session.ConnectionLost -= RconSession_ConnectionLost;
        await session.DisposeAsync();
    }

    private async Task HandleRconFailureAsync(string message)
    {
        RconStatus = "Disconnected";
        LastRconError = message;
        PlayerRefreshStatus = "RCon query failed. The next refresh will attempt a new local session.";
        AddConsoleLine("ERROR", message);
        _notifications?.Show("BattlEye RCon disconnected", message);
        try { await CloseRconSessionAsync(); } catch { }
    }

    private void RconSession_ServerMessageReceived(object? sender, string message) => DispatchToUi(() => AddConsoleLine("SERVER", SanitizeConsoleText(message)));

    private void RconSession_ConnectionLost(object? sender, string message) => DispatchToUi(() =>
    {
        RconStatus = "Disconnected";
        LastRconError = message;
        PlayerRefreshStatus = "RCon session ended. The next refresh will reconnect if the server is still running.";
        // Notify with a fixed safe message; never surface raw server/transport text in notifications.
        _notifications?.Show("BattlEye RCon disconnected", "The local RCon session was lost. The next refresh will attempt a safe reconnect.");
        RaiseRconCommandStates();
    });

    private static string SafeRconError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "BattlEye RCon rejected the saved credentials.",
        TimeoutException => "BattlEye RCon did not respond within the four-second connection timeout.",
        System.Net.Sockets.SocketException => "The local BattlEye RCon UDP endpoint is unavailable.",
        InvalidOperationException => ex.Message,
        _ => "BattlEye RCon connection failed. Verify the local port and server state."
    };

    private void DispatchToUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (_disposed) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!_disposed) action(); }));
    }

    private async Task LoadBansAsync()
    {
        await RunRconOperationAsync(async session =>
        {
            var result = await session.SendCommandAsync("bans", _pageLifetime.Token);
            if (!result.Success) { await HandleRconFailureAsync(result.Message); return; }
            var parsed = BattlEyeRconParser.ParseBans(result.Response);
            Bans.Clear();
            foreach (var ban in parsed) Bans.Add(SanitizeBan(ban));
            SelectedBan = null;
            AddConsoleLine("ACK", parsed.Count == 0 ? "BattlEye returned the ban-list response; no indexed ban rows were recognized." : $"Parsed {parsed.Count} ban row(s) from the BattlEye response.");
            if (!string.IsNullOrWhiteSpace(result.Response)) AddConsoleLine("SERVER", result.Response);
        });
    }

    private async Task KickSelectedPlayerAsync()
    {
        var selected = SelectedPlayer;
        if (selected is null) return;
        if (string.IsNullOrWhiteSpace(selected.Guid)) { AddConsoleLine("SAFEGUARD", "Kick is disabled until BattlEye provides a verified GUID for this player row."); return; }
        if (!ConfirmDangerousAction($"Kick player '{selected.Name}' (slot {selected.Slot})?\n\nThe player will be disconnected and may rejoin.\n\nContinue?", "Confirm player kick")) return;
        await RunRconOperationAsync(async session =>
        {
            var current = await ResolveFreshPlayerAsync(session, selected);
            if (current is null) { AddConsoleLine("SAFEGUARD", "The selected player changed or left. No kick command was sent."); return; }
            var reason = string.Empty;
            if (!string.IsNullOrWhiteSpace(ActionReason) && !TryValidateReason(ActionReason, out reason))
            { AddConsoleLine("ERROR", "Reason must be single-line ASCII, at most 80 characters, and must not contain credentials."); return; }
            var command = string.IsNullOrWhiteSpace(reason) ? $"kick {current.Slot}" : $"kick {current.Slot} {reason}";
            if (await SendActionCommandAsync(session, command))
                await RefreshPlayersAfterActionAsync(session);
        });
    }

    private async Task BanSelectedPlayerAsync()
    {
        var selected = SelectedPlayer;
        if (selected is null) return;
        if (string.IsNullOrWhiteSpace(selected.Guid)) { AddConsoleLine("SAFEGUARD", "Ban is disabled until BattlEye provides a verified GUID for this player row."); return; }
        if (!int.TryParse(BanDurationMinutes, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes is < 0 or > 525600)
        {
            AddConsoleLine("ERROR", "Ban duration must be a whole number from 0 (permanent) to 525600 minutes.");
            return;
        }
        var duration = minutes == 0 ? "PERMANENT" : $"{minutes} minute(s)";
        if (!ConfirmDangerousAction($"Ban player '{selected.Name}' (slot {selected.Slot}) for {duration}?\n\nBattlEye bans the player's BE GUID. This is a high-impact action.\n\nContinue?", "Confirm player ban")) return;
        await RunRconOperationAsync(async session =>
        {
            var current = await ResolveFreshPlayerAsync(session, selected);
            if (current is null) { AddConsoleLine("SAFEGUARD", "The selected player changed or left. No ban command was sent."); return; }
            var reason = string.Empty;
            if (!string.IsNullOrWhiteSpace(ActionReason) && !TryValidateReason(ActionReason, out reason))
            { AddConsoleLine("ERROR", "Reason must be single-line ASCII, at most 80 characters, and must not contain credentials."); return; }
            var command = $"ban {current.Slot} {minutes}" + (string.IsNullOrWhiteSpace(reason) ? string.Empty : " " + reason);
            if (await SendActionCommandAsync(session, command))
            {
                await RefreshPlayersAfterActionAsync(session);
                await LoadBansWithSessionAsync(session);
            }
        });
    }

    private async Task UnbanSelectedBanAsync()
    {
        var selected = SelectedBan;
        if (selected is null) return;
        if (!ConfirmDangerousAction($"Remove BattlEye ban #{selected.Index}?\n\n{selected.Details}\n\nContinue?", "Confirm unban")) return;
        await RunRconOperationAsync(async session =>
        {
            var fresh = await session.SendCommandAsync("bans", _pageLifetime.Token);
            if (!fresh.Success) { await HandleRconFailureAsync(fresh.Message); return; }
            var current = BattlEyeRconParser.ParseBans(fresh.Response).FirstOrDefault(x =>
                x.Index == selected.Index
                && string.Equals(SanitizeConsoleText(x.Identity), selected.Identity, StringComparison.Ordinal)
                && (string.IsNullOrWhiteSpace(selected.Identity)
                    ? string.Equals(SanitizeConsoleText(x.Details), selected.Details, StringComparison.Ordinal)
                    : true));
            if (current is null) { AddConsoleLine("SAFEGUARD", "The ban list changed since selection. No unban command was sent; reload the list."); return; }
            if (await SendActionCommandAsync(session, $"removeBan {current.Index}"))
                await LoadBansWithSessionAsync(session);
        });
    }

    private async Task BroadcastAsync()
    {
        var message = BroadcastMessage.Trim();
        if (!TryValidateMessage(message, 160, out message))
        {
            AddConsoleLine("ERROR", "Broadcast must be single-line ASCII, at most 160 characters, and must not contain credentials.");
            return;
        }
        if (!ConfirmDangerousAction($"Broadcast this message to every connected player?\n\n{message}\n\nContinue?", "Confirm global broadcast")) return;
        await RunRconOperationAsync(async session =>
        {
            if (await SendActionCommandAsync(session, "say -1 " + message))
                BroadcastMessage = string.Empty;
        });
    }

    private async Task SendConsoleCommandAsync()
    {
        var command = RconCommandText.Trim();
        if (!ValidateConsoleCommand(command, out var validationMessage))
        {
            AddConsoleLine("BLOCKED", validationMessage);
            return;
        }
        if (IsDangerousCommand(command)
            && !ConfirmDangerousAction($"This RCon command can affect players or stop the server:\n\n{command}\n\nContinue?", "Confirm dangerous RCon command"))
            return;

        await RunRconOperationAsync(async session =>
        {
            if (await SendActionCommandAsync(session, command))
            {
                AddCommandHistory(command);
                RconCommandText = string.Empty;
            }
        });
    }

    private async Task SaveRefreshIntervalAsync()
    {
        if (!RefreshIntervalOptions.Contains(PendingRefreshIntervalSeconds)) return;
        await _settingsSaveGate.WaitAsync(_pageLifetime.Token);
        IsBusy = true;
        try
        {
            var candidate = _settings.Clone();
            candidate.RconRefreshIntervalSeconds = PendingRefreshIntervalSeconds;
            await _configuration.SaveAsync(candidate, _pageLifetime.Token);
            _settings.RconRefreshIntervalSeconds = candidate.RconRefreshIntervalSeconds;
            _playersTimer.Interval = TimeSpan.FromSeconds(_settings.RconRefreshIntervalSeconds);
            PlayerRefreshStatus = $"Automatic player refresh saved: every {_settings.RconRefreshIntervalSeconds} seconds.";
            AddConsoleLine("SYSTEM", PlayerRefreshStatus);
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested) { }
        catch (Exception ex) { PlayerRefreshStatus = "Refresh interval was not saved: " + ex.Message; }
        finally
        {
            UpdateBusyState();
            _settingsSaveGate.Release();
        }
    }

    private async Task RunRconOperationAsync(Func<BattlEyeRconSession, Task> operation)
    {
        if (IsBusy || _rconOperationInProgress || _disposed) return;
        _rconOperationInProgress = true;
        IsBusy = true;
        try
        {
            var session = await EnsureRconSessionAsync(_pageLifetime.Token);
            if (session is null) return;
            await operation(session);
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var safe = SafeRconError(ex);
            OperationStatus = safe;
            AddConsoleLine("ERROR", safe);
            await HandleRconFailureAsync(safe);
        }
        finally
        {
            _rconOperationInProgress = false;
            UpdateBusyState();
        }
    }

    private RconPlayer SanitizePlayer(RconPlayer player) => player with
    {
        Name = SanitizeConsoleText(player.Name),
        Guid = SanitizeConsoleText(player.Guid),
        Ping = SanitizeConsoleText(player.Ping),
        IpAddress = SanitizeConsoleText(player.IpAddress),
        Details = string.Empty
    };

    private RconBanEntry SanitizeBan(RconBanEntry ban) => new(
        ban.Index,
        SanitizeConsoleText(ban.Identity),
        SanitizeConsoleText(ban.Details));

    private async Task<RconPlayer?> ResolveFreshPlayerAsync(BattlEyeRconSession session, RconPlayer selected)
    {
        var result = await session.SendCommandAsync("players", _pageLifetime.Token);
        if (!result.Success)
        {
            await HandleRconFailureAsync(result.Message);
            return null;
        }
        if (string.IsNullOrWhiteSpace(selected.Guid))
        {
            AddConsoleLine("SAFEGUARD", "The selected row has no BattlEye GUID. No moderation command was sent.");
            return null;
        }
        var current = BattlEyeRconParser.ParsePlayers(result.Response).FirstOrDefault(player =>
            player.Slot == selected.Slot
            && string.Equals(SanitizeConsoleText(player.Name), selected.Name, StringComparison.Ordinal)
            && string.Equals(player.Guid, selected.Guid, StringComparison.OrdinalIgnoreCase));
        if (current is null) PlayerRefreshStatus = "The player list changed. Refresh and select the intended player again.";
        return current is null ? null : SanitizePlayer(current);
    }

    private async Task RefreshPlayersAfterActionAsync(BattlEyeRconSession session)
    {
        var result = await session.SendCommandAsync("players", _pageLifetime.Token);
        if (!result.Success) { await HandleRconFailureAsync(result.Message); return; }
        var parsed = BattlEyeRconParser.ParsePlayers(result.Response);
        if (BattlEyeRconParser.HasUnrecognizedPlayerRows(result.Response)
            || parsed.Count == 0 && !LooksLikeEmptyPlayerList(result.Response))
        {
            AddConsoleLine("RCON", "Player response after the action contained one or more unrecognized rows. Raw response is shown below.");
            AddConsoleLine("SERVER", result.Response);
            PlayerRefreshStatus = "The updated player response was not recognized. Previous rows were retained.";
            return;
        }

        Players.Clear();
        foreach (var player in parsed) Players.Add(SanitizePlayer(player));
        OnPropertyChanged(nameof(PlayerCount));
        PlayerRefreshStatus = $"Updated after action: {parsed.Count} player row(s).";
    }

    private async Task LoadBansWithSessionAsync(BattlEyeRconSession session)
    {
        var result = await session.SendCommandAsync("bans", _pageLifetime.Token);
        if (!result.Success) { await HandleRconFailureAsync(result.Message); return; }
        Bans.Clear();
        foreach (var ban in BattlEyeRconParser.ParseBans(result.Response)) Bans.Add(SanitizeBan(ban));
        SelectedBan = null;
        if (!string.IsNullOrWhiteSpace(result.Response)) AddConsoleLine("SERVER", result.Response);
    }

    private async Task<bool> SendActionCommandAsync(BattlEyeRconSession session, string command)
    {
        if (!ValidateConsoleCommand(command, out var validationMessage))
        {
            AddConsoleLine("BLOCKED", validationMessage);
            return false;
        }
        _pageLifetime.Token.ThrowIfCancellationRequested();
        AddConsoleLine("SEND", command);
        var result = await session.SendCommandAsync(command, _pageLifetime.Token);
        if (!result.Success)
        {
            AddConsoleLine("ERROR", result.Message);
            await HandleRconFailureAsync(result.Message);
            return false;
        }
        AddConsoleLine("RCON", string.IsNullOrWhiteSpace(result.Response)
            ? "BattlEye RCon returned no textual result. Command execution and in-game effect are unknown."
            : result.Response);
        return true;
    }

    private bool ValidateConsoleCommand(string command, out string message)
    {
        message = string.Empty;
        if (string.IsNullOrWhiteSpace(command)) { message = "Enter a command first."; return false; }
        if (command.Length > 240 || command.Any(c => c < 0x20 || c > 0x7E))
        { message = "Commands must be single-line ASCII and no longer than 240 characters."; return false; }
        var commandName = command.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (commandName.Equals("#restart", StringComparison.OrdinalIgnoreCase))
        { message = "The restart command is disabled in this manager. Use the explicit Stop and Start controls instead."; return false; }
        if (ContainsCredentialCommand(command) || _server.ContainsRconCredential(command))
        { message = "Authentication and password commands or credential text are blocked. Nothing was sent, logged, or added to history."; return false; }
        return true;
    }

    private bool ContainsCredentialCommand(string command) =>
        Regex.IsMatch(command, @"(?i)(^|\s)(#?login|auth|rconpassword|passwordadmin|password)(\s|$)")
        || command.Contains("RConPassword", StringComparison.OrdinalIgnoreCase)
        || command.Contains("passwordAdmin", StringComparison.OrdinalIgnoreCase);

    private bool IsDangerousCommand(string command)
    {
        var trimmed = command.Trim();
        var first = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (first.Equals("kick", StringComparison.OrdinalIgnoreCase)
            || first.Equals("ban", StringComparison.OrdinalIgnoreCase)
            || first.Equals("addBan", StringComparison.OrdinalIgnoreCase)
            || first.Equals("removeBan", StringComparison.OrdinalIgnoreCase)
            || first.Equals("writeBans", StringComparison.OrdinalIgnoreCase)
            || first.Equals("loadBans", StringComparison.OrdinalIgnoreCase)
            || first.Equals("#shutdown", StringComparison.OrdinalIgnoreCase)
            || first.Equals("#lock", StringComparison.OrdinalIgnoreCase)
            || first.Equals("#unlock", StringComparison.OrdinalIgnoreCase)) return true;
        return first.Equals("say", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(trimmed, @"(?i)^say\s+-1\s+");
    }

    private bool TryValidateReason(string reason, out string safeReason) => TryValidateMessage(reason, 80, out safeReason);

    private bool TryValidateMessage(string value, int maxLength, out string safeValue)
    {
        safeValue = (value ?? string.Empty).Trim();
        if (safeValue.Length == 0) return false;
        if (safeValue.Length > maxLength || safeValue.Any(c => c < 0x20 || c > 0x7E)) return false;
        if (ContainsCredentialCommand(safeValue) || _server.ContainsRconCredential(safeValue)) return false;
        return true;
    }

    private static bool ConfirmDangerousAction(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void AddCommandHistory(string command)
    {
        if (ContainsCredentialCommand(command) || _server.ContainsRconCredential(command)) return;
        CommandHistory.Insert(0, command.Length > 240 ? command[..240] : command);
        while (CommandHistory.Count > 40) CommandHistory.RemoveAt(CommandHistory.Count - 1);
    }

    private string SanitizeConsoleText(string text)
    {
        var safe = text ?? string.Empty;
        safe = Regex.Replace(safe, @"(?im)(RConPassword|passwordAdmin|password|login)\s*[:=]?\s*\S+", "$1 [REDACTED]");
        if (_server.ContainsRconCredential(safe))
        {
            // The exact protected credential is never copied into a transcript or history.
            safe = "[REDACTED: RCon credential text was suppressed]";
        }
        return safe.Length > 4000 ? safe[..4000] + " …[truncated]" : safe;
    }

    private void AddConsoleLine(string category, string text)
    {
        var safe = SanitizeConsoleText(text);
        if (string.IsNullOrWhiteSpace(safe)) safe = "(empty response)";
        ConsoleOutput.Add($"{DateTimeOffset.Now:HH:mm:ss} [{category}] {safe}");
        while (ConsoleOutput.Count > 250) ConsoleOutput.RemoveAt(0);
    }

    private void UpdateBusyState() => IsBusy = _isStarting || _isStopping || _rconOperationInProgress;

    private async Task StartServerAsync()
    {
        if (IsBusy) return;
        _isStarting = true;
        UpdateBusyState();
        try { SetStatus(await _server.StartServerAsync(_pageLifetime.Token)); }
        finally { _isStarting = false; UpdateBusyState(); }
    }

    private async Task StartGameAsync()
    {
        if (IsBusy) return;
        _isStarting = true;
        UpdateBusyState();
        try { SetStatus(await _server.StartGameAsync(_pageLifetime.Token)); }
        finally { _isStarting = false; UpdateBusyState(); }
    }

    private async Task StartBothAsync()
    {
        if (IsBusy) return;
        _startBothCancellation = CancellationTokenSource.CreateLinkedTokenSource(_pageLifetime.Token);
        _isStarting = true;
        UpdateBusyState();
        OperationStatus = "Starting the server; the game will launch after the configured delay. Stop Server can cancel the pending game launch.";
        var operation = _server.StartBothAsync(_startBothCancellation.Token);
        _startBothOperation = operation;
        try { SetStatus(await operation); }
        catch (OperationCanceledException)
        {
            OperationStatus = "Combined startup was cancelled. The server was not force-terminated; use Stop Server if you also want a graceful shutdown.";
            Refresh();
        }
        finally
        {
            _startBothOperation = null;
            _startBothCancellation.Dispose();
            _startBothCancellation = null;
            _isStarting = false;
            UpdateBusyState();
        }
    }

    private async Task StopServerAsync()
    {
        if (_isStopping) return;
        _isStopping = true;
        _startBothCancellation?.Cancel();
        UpdateBusyState();
        try
        {
            var pendingStart = _startBothOperation;
            if (pendingStart is not null)
            {
                try { await pendingStart; }
                catch (OperationCanceledException) { }
            }
            SetStatus(await _server.StopServerGracefullyAsync(_pageLifetime.Token));
            if (!_server.GetServerSnapshot().Running) await CloseRconSessionAsync();
        }
        finally
        {
            _isStopping = false;
            UpdateBusyState();
        }
    }

    private void SetStatus(ProcessActionResult result)
    {
        OperationStatus = result.Message;
        Refresh();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playersTimer.Stop();
        _playersTimer.Tick -= PlayersTimer_Tick;
        _startBothCancellation?.Cancel();
        _pageLifetime.Cancel();
        var session = _rconSession;
        _rconSession = null;
        if (session is not null)
        {
            session.ServerMessageReceived -= RconSession_ServerMessageReceived;
            session.ConnectionLost -= RconSession_ConnectionLost;
            _ = session.DisposeAsync();
        }
        base.Dispose();
    }
}
