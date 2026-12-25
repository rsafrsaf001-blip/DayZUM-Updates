using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record ProcessActionResult(bool Success, string Message, int? ProcessId = null);
public sealed record ProcessSnapshot(bool Running, int? ProcessId, string ExecutablePath, long WorkingSetBytes);

public sealed class ServerProcessService
{
    private readonly BattlEyeRconClient _rcon = new();
    private readonly ConcurrentDictionary<int, byte> _gracefulExitProcessIds = new();
    private AppSettings _settings;
    private volatile bool _rconConnected;
    private string _lastRconError = string.Empty;

    public ServerProcessService(AppSettings settings) => _settings = settings;
    public void UpdateSettings(AppSettings settings) => _settings = settings;

    public bool IsRconConfigured => _settings.RconEnabled && !string.IsNullOrWhiteSpace(_settings.RconPasswordProtected);
    public bool IsRconConnected => _rconConnected;
    public string LastRconError => _lastRconError;
    public void ReportRconStatus(bool connected, string? error = null) { _rconConnected = connected; _lastRconError = connected ? string.Empty : error ?? _lastRconError; }
    public bool ConsumeGracefulExit(int processId) => _gracefulExitProcessIds.TryRemove(processId, out _);

    public async Task<BattlEyeRconSession> ConnectRconSessionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsRconConfigured)
            throw new InvalidOperationException("BattlEye RCon is disabled or its password has not been saved. Enable it in Settings first.");
        if (_settings.RconPort == _settings.ServerPort)
            throw new InvalidOperationException("The BattlEye RCon port must differ from the DayZ game server port.");

        string password;
        try { password = DpapiSecretProtector.Unprotect(_settings.RconPasswordProtected); }
        catch { throw new InvalidOperationException("The saved RCon credential could not be decrypted for the current Windows user."); }

        try { return await _rcon.ConnectAsync("127.0.0.1", _settings.RconPort, password, cancellationToken); }
        finally { password = string.Empty; }
    }

    public bool ContainsRconCredential(string text)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(_settings.RconPasswordProtected)) return false;
        try
        {
            var password = DpapiSecretProtector.Unprotect(_settings.RconPasswordProtected);
            try { return password.Length > 0 && text.Contains(password, StringComparison.Ordinal); }
            finally { password = string.Empty; }
        }
        catch { return false; }
    }

    public Task<ProcessActionResult> StartServerAsync(CancellationToken cancellationToken = default) =>
        StartProcessAsync(isServer: true, cancellationToken);

    public Task<ProcessActionResult> StartGameAsync(CancellationToken cancellationToken = default) =>
        StartProcessAsync(isServer: false, cancellationToken);

    public async Task<ProcessActionResult> StartBothAsync(CancellationToken cancellationToken = default)
    {
        var server = await StartServerAsync(cancellationToken);
        if (!server.Success) return server;
        var delay = TimeSpan.FromSeconds(_settings.GameLaunchDelaySeconds);
        if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
        var game = await StartGameAsync(cancellationToken);
        if (!game.Success)
            return new(false, $"The server started, but the game could not be launched: {game.Message}", server.ProcessId);
        return new(true, $"The server and game were started. The game delay ({delay.TotalSeconds:0} seconds) does not prove server readiness or successful connectivity.", server.ProcessId);
    }

    public async Task<ProcessActionResult> StopServerGracefullyAsync(CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeExecutablePath(_settings.ServerExecutablePath, out _))
            return new(false, "Configure a valid DayZServer_x64.exe path before requesting a graceful shutdown. No process was touched.");
        using var process = FindMatchingProcess(_settings.ServerExecutablePath, "DayZServer_x64");
        if (process is null) return new(true, "No DayZ server process matching the configured executable path is currently running.");
        if (!_settings.RconEnabled || string.IsNullOrWhiteSpace(_settings.RconPasswordProtected))
            return new(false, "Graceful shutdown is unavailable: BattlEye RCon is disabled or its credentials are not saved. The process was not killed.", process.Id);
        if (_settings.RconPort == _settings.ServerPort)
            return new(false, "Graceful shutdown is unavailable: the BattlEye RCon port must differ from the DayZ game server port. The process was not killed.", process.Id);

        string password;
        try { password = DpapiSecretProtector.Unprotect(_settings.RconPasswordProtected); }
        catch { return new(false, "Could not decrypt the saved RCon credential for this Windows user. The process was not killed.", process.Id); }

        RconCommandResult result;
        try { result = await _rcon.SendCommandAsync("127.0.0.1", _settings.RconPort, password, "#shutdown", cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Preserve explicit user/application cancellation as cancellation.
            throw;
        }
        catch (OperationCanceledException)
        {
            // BattlEyeRconClient has an internal four-second timeout. Report it as a
            // failed graceful-shutdown attempt, not as a silent user cancellation.
            return new(false, "BattlEye RCon did not respond within 4 seconds. The server process was not killed; verify that BattlEye RCon is enabled and the local port/password are correct.", process.Id);
        }
        catch (TimeoutException)
        {
            return new(false, "BattlEye RCon login timed out after 4 seconds. The server process was not killed; verify the local RCon port and BattlEye configuration.", process.Id);
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "BattlEye RCon rejected the saved credential. The server process was not killed.", process.Id);
        }
        catch (SocketException)
        {
            return new(false, "The local BattlEye RCon UDP endpoint is unavailable. The server process was not killed.", process.Id);
        }
        catch { return new(false, "Could not connect to local BattlEye RCon. The server process was not killed; verify the local port and saved credential.", process.Id); }
        finally { password = string.Empty; }

        if (!result.Success) return new(false, result.Message + " The process was not killed.", process.Id);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { process.Refresh(); if (process.HasExited) { _gracefulExitProcessIds[process.Id] = 0; return new(true, "The server received the RCon shutdown command and exited.", process.Id); } }
            catch (InvalidOperationException) { _gracefulExitProcessIds[process.Id] = 0; return new(true, "The server process has exited.", process.Id); }
            await Task.Delay(500, cancellationToken);
        }
        return new(false, "The #shutdown command was acknowledged by RCon, but the process was still running after 25 seconds. No forced termination was attempted.", process.Id);
    }

    public ProcessSnapshot GetServerSnapshot()
    {
        using var process = FindMatchingProcess(_settings.ServerExecutablePath, "DayZServer_x64");
        return Snapshot(process);
    }

    /// <summary>Conservative guard: the configured server process, or an unidentifiable server process, blocks mod/config mutations.</summary>
    public bool IsConfiguredServerProcessRunning()
    {
        if (!TryNormalizeExecutablePath(_settings.ServerExecutablePath, out var expectedPath)) return true;
        var running = false;
        foreach (var process in Process.GetProcessesByName("DayZServer_x64"))
        {
            try
            {
                process.Refresh();
                if (process.HasExited) continue;
                var actualPath = TryGetExecutablePath(process);
                if (actualPath is null || string.Equals(Path.GetFullPath(actualPath), expectedPath, StringComparison.OrdinalIgnoreCase))
                    running = true;
            }
            catch { running = true; }
            finally { process.Dispose(); }
        }
        return running;
    }

    public ProcessSnapshot GetGameSnapshot()
    {
        using var process = FindMatchingProcess(_settings.ClientExecutablePath, "DayZ_x64");
        return Snapshot(process);
    }

    private async Task<ProcessActionResult> StartProcessAsync(bool isServer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var executable = isServer ? _settings.ServerExecutablePath : _settings.ClientExecutablePath;
        var expectedName = isServer ? "DayZServer_x64" : "DayZ_x64";
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            return new(false, isServer ? "Set the correct DayZServer_x64.exe path in Settings." : "Set the correct DayZ_x64.exe path in Settings.");

        using var existing = FindAnyProcessByName(expectedName);
        if (existing is not null)
        {
            var existingPath = TryGetExecutablePath(existing) ?? "Unknown path";
            var intended = Path.GetFullPath(executable);
            if (!string.Equals(existingPath, intended, StringComparison.OrdinalIgnoreCase))
                return new(false, $"An {expectedName} process is already running from another path ({existingPath}). Launch was stopped to prevent a duplicate process.", existing.Id);
            return new(true, isServer ? "The server is already running." : "The game is already running.", existing.Id);
        }

        var workingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable));
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            return new(false, "The executable working directory does not exist.");

        var startInfo = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(executable),
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = false
        };

        try
        {
            if (isServer) BuildServerArguments(startInfo);
            else AddParsedArguments(startInfo, _settings.ClientArguments);
        }
        catch (Exception ex) { return new(false, "Invalid launch arguments: " + ex.Message); }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return new(false, "Windows did not return a process handle.");
            var processId = process.Id;
            await Task.Delay(250, cancellationToken);
            try { process.Refresh(); if (process.HasExited) return new(false, $"The process exited immediately after launch. ExitCode={process.ExitCode}", processId); }
            catch (InvalidOperationException) { return new(false, "Could not verify the process state after launch."); }
            return new(true, isServer ? "The server process was started. This does not prove that the world is ready or players can connect." : "The game process was started. This does not prove a successful server connection.", processId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, "Process launch failed: " + ex.Message); }
    }

    private void BuildServerArguments(ProcessStartInfo info)
    {
        if (!string.IsNullOrWhiteSpace(_settings.ServerConfigFile)) info.ArgumentList.Add("-config=" + _settings.ServerConfigFile);
        info.ArgumentList.Add("-port=" + _settings.ServerPort);
        var serverRoot = Path.GetDirectoryName(Path.GetFullPath(_settings.ServerExecutablePath))!;
        if (!string.IsNullOrWhiteSpace(_settings.ProfilesDirectory)) info.ArgumentList.Add("-profiles=" + ResolveServerPath(serverRoot, _settings.ProfilesDirectory));
        if (!string.IsNullOrWhiteSpace(_settings.BattleEyeDirectory)) info.ArgumentList.Add("-BEpath=" + ResolveServerPath(serverRoot, _settings.BattleEyeDirectory));

        var activeFolders = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in _settings.ActiveMods)
        {
            var id = mod.Id?.Trim() ?? "";
            var folder = mod.Folder?.Trim() ?? "";
            if (id.Length < 6 || id.Any(c => c is < '0' or > '9'))
                throw new FormatException($"Invalid Workshop ID in mod registration: {mod.Name}.");
            if (!IsSafeFolder(folder))
                throw new FormatException($"Unsafe mod folder name: {folder}.");
            var launchFolder = folder.StartsWith('@') ? folder : "@" + folder;
            if (!seenIds.Add(id) || !seenFolders.Add(launchFolder))
                throw new FormatException($"Duplicate mod registration: {mod.Name} [{id}].");
            if (!Directory.Exists(Path.Combine(serverRoot, launchFolder)))
                throw new DirectoryNotFoundException($"The active mod folder does not exist inside the server directory: {launchFolder}. Launch was stopped. Correct the registration first.");
            activeFolders.Add(launchFolder);
        }
        if (activeFolders.Count > 0) info.ArgumentList.Add("-mod=" + string.Join(";", activeFolders));
        AddParsedArguments(info, _settings.ServerExtraArguments, rejectManagedSwitches: true);
    }

    private static void AddParsedArguments(ProcessStartInfo info, string raw, bool rejectManagedSwitches = false)
    {
        foreach (var arg in SplitWindowsArguments(raw))
        {
            if (rejectManagedSwitches)
            {
                var switchName = arg.Split('=', 2)[0];
                if (switchName.Equals("-config", StringComparison.OrdinalIgnoreCase)
                    || switchName.Equals("-port", StringComparison.OrdinalIgnoreCase)
                    || switchName.Equals("-profiles", StringComparison.OrdinalIgnoreCase)
                    || switchName.Equals("-BEpath", StringComparison.OrdinalIgnoreCase)
                    || switchName.Equals("-mod", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException($"Do not place {switchName} in additional arguments. The application manages this switch from Settings to avoid duplicates and conflicts.");
            }
            info.ArgumentList.Add(arg);
        }
    }

    // Windows CRT-compatible tokenization for ordinary command-line argument strings.
    private static IReadOnlyList<string> SplitWindowsArguments(string raw)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return args;
        var current = new System.Text.StringBuilder();
        var quoted = false;
        var i = 0;
        while (i < raw.Length)
        {
            var slashCount = 0;
            while (i < raw.Length && raw[i] == '\\') { slashCount++; i++; }

            if (i < raw.Length && raw[i] == '"')
            {
                current.Append('\\', slashCount / 2);
                if (slashCount % 2 == 1) current.Append('"');
                else quoted = !quoted;
                i++;
                continue;
            }

            current.Append('\\', slashCount);
            if (i >= raw.Length) break;
            var c = raw[i++];
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { args.Add(current.ToString()); current.Clear(); }
            }
            else current.Append(c);
        }
        if (quoted) throw new FormatException("An unclosed double quote was found in the launch arguments.");
        if (current.Length > 0) args.Add(current.ToString());
        return args;
    }

    private static string ResolveServerPath(string serverRoot, string configuredPath) =>
        Path.GetFullPath(Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(serverRoot, configuredPath));

    private static bool IsSafeFolder(string folder) => PathSafety.IsSafeRelativeFolderName(folder);

    private static Process? FindMatchingProcess(string? configuredPath, string processName)
    {
        if (!TryNormalizeExecutablePath(configuredPath, out var expected)) return null;
        Process? match = null;
        foreach (var process in Process.GetProcessesByName(processName))
        {
            var keep = false;
            try
            {
                var actual = TryGetExecutablePath(process);
                if (match is null && actual is not null && string.Equals(Path.GetFullPath(actual), expected, StringComparison.OrdinalIgnoreCase))
                {
                    match = process;
                    keep = true;
                }
            }
            catch { }
            finally { if (!keep) process.Dispose(); }
        }
        return match;
    }

    private static bool TryNormalizeExecutablePath(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            normalized = Path.GetFullPath(path.Trim());
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static Process? FindAnyProcessByName(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        if (processes.Length == 0) return null;
        for (var i = 1; i < processes.Length; i++) processes[i].Dispose();
        return processes[0];
    }

    private static string? TryGetExecutablePath(Process? process)
    {
        if (process is null) return null;
        try { return process.MainModule?.FileName; } catch { return null; }
    }

    private static ProcessSnapshot Snapshot(Process? process)
    {
        if (process is null) return new(false, null, "", 0);
        try
        {
            process.Refresh();
            return new(!process.HasExited, process.Id, TryGetExecutablePath(process) ?? "", process.WorkingSet64);
        }
        catch { return new(false, process.Id, "", 0); }
        finally { process.Dispose(); }
    }
}
