using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record InvestigatorObservation(DateTimeOffset Time, string Source, string Category, string Signature, string Evidence, string LikelyArea, string SuspectedMod);
public sealed record InvestigatorSignatureSummary(string Category, string Signature, int Count, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, string LatestEvidence, string LikelyArea);

/// <summary>Bounded live tail of local RPT/Script/BattlEye logs plus process-exit observation.</summary>
public sealed class AutomatedInvestigatorService : IDisposable
{
    private const int MaxObservedFiles = 80;
    private const int MaxReadBytesPerFilePerCycle = 64 * 1024;
    private const int MaxEvidenceLines = 1000;
    private const int MaxPendingLines = 2000;
    private const int MaxProcessedLinesPerCycle = 100;
    private const int MaxPendingLineChars = 8192;
    private readonly ServerProcessService _server;
    private readonly TimeMachineService _timeMachine;
    private readonly AppSettings _settings;
    private readonly ConcurrentDictionary<string, TailState> _tails = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _evidenceGate = new();
    private readonly Queue<InvestigatorObservation> _evidence = new();
    private readonly object _pendingGate = new();
    private readonly Queue<(string Source, string Line)> _pendingLines = new();
    private int _droppedPendingLines;
    private int _hasReadableLogFiles;
    private int _lastAnnouncedLogSourceState = -1;
    private CancellationTokenSource _lifetime = new();
    private Task? _loop;
    private int? _lastProcessId;
    private DateTimeOffset _runningSince;
    private bool _wasRunning;
    private bool _handlingExit;
    private bool _disposed;
    private string _status = "Not started";
    private string _lastError = string.Empty;
    private DateTimeOffset _lastCycle = DateTimeOffset.MinValue;

    public AutomatedInvestigatorService(ServerProcessService server, TimeMachineService timeMachine, AppSettings settings)
    {
        _server = server;
        _timeMachine = timeMachine;
        _settings = settings;
        var snapshot = server.GetServerSnapshot();
        _wasRunning = snapshot.Running;
        _lastProcessId = snapshot.Running ? snapshot.ProcessId : null;
        _runningSince = DateTimeOffset.Now;
        if (_settings.InvestigatorMonitoringEnabled) Start();
    }

    public event EventHandler<InvestigatorObservation>? ObservationAdded;
    public event EventHandler<string>? StatusChanged;
    public event EventHandler<string>? NotificationRequested;
    public string Status => _status;
    public string LastError => _lastError;
    public bool IsRunning => _loop is { IsCompleted: false };
    public DateTimeOffset LastCycle => _lastCycle;
    public bool HasReadableLogFiles => Volatile.Read(ref _hasReadableLogFiles) == 1;
    public IReadOnlyList<InvestigatorObservation> GetRecentEvidence(int take = 200)
    {
        lock (_evidenceGate) return _evidence.Reverse().Take(Math.Clamp(take, 1, MaxEvidenceLines)).ToArray();
    }
    public IReadOnlyList<InvestigatorSignatureSummary> GetSignatureSummaries(int take = 100)
    {
        lock (_evidenceGate)
            return _evidence.GroupBy(x => (x.Category, x.Signature))
                .Select(group => new InvestigatorSignatureSummary(group.Key.Category, group.Key.Signature, group.Count(),
                    group.Min(x => x.Time), group.Max(x => x.Time), group.OrderByDescending(x => x.Time).First().Evidence,
                    group.OrderByDescending(x => x.Time).First().LikelyArea))
                .OrderByDescending(x => x.Count).ThenByDescending(x => x.LastSeen)
                .Take(Math.Clamp(take, 1, 100)).ToArray();
    }
    public int CountRecentErrors(TimeSpan? window = null)
    {
        var since = DateTimeOffset.Now - (window ?? TimeSpan.FromMinutes(15));
        lock (_evidenceGate) return _evidence.Count(x => x.Time >= since);
    }

    public void Start()
    {
        if (_disposed || IsRunning) return;
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new CancellationTokenSource(); }
        _settings.InvestigatorMonitoringEnabled = true;
        _loop = Task.Run(() => RunAsync(_lifetime.Token));
        SetStatus("Live log and process monitoring is running.");
    }

    public async Task StopAsync()
    {
        _settings.InvestigatorMonitoringEnabled = false;
        if (_loop is null) { SetStatus("Monitoring is stopped."); return; }
        _lifetime.Cancel();
        try { await _loop; } catch (OperationCanceledException) { }
        SetStatus("Monitoring is stopped.");
    }

    private async Task RunAsync(CancellationToken token)
    {
        SetStatus("Monitoring profiles and BattlEye log folders; no server files are modified.");
        while (!token.IsCancellationRequested)
        {
            try
            {
                await PollLogsAsync(token);
                ProcessPendingLines(MaxProcessedLinesPerCycle);
                await PollProcessAsync(token);
                _lastCycle = DateTimeOffset.Now;
                _lastError = string.Empty;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _lastError = ex.GetType().Name;
                SetStatus("Investigator cycle encountered a recoverable local I/O error. Monitoring will retry.");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    private async Task PollLogsAsync(CancellationToken token)
    {
        var roots = new[] { _settings.ProfilesDirectory, _settings.BattleEyeDirectory }
            .Where(x => !string.IsNullOrWhiteSpace(x) && Directory.Exists(x))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var files = new List<string>();
        foreach (var root in roots)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline };
            foreach (var pattern in new[] { "*.RPT", "*.log", "*script*.txt", "*battleye*.txt" })
            {
                try
                {
                    files.AddRange(Directory.EnumerateFiles(root, pattern, options).Take(MaxObservedFiles - files.Count));
                    if (files.Count >= MaxObservedFiles) break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (files.Count >= MaxObservedFiles) break;
        }

        var distinctFiles = files.Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxObservedFiles).ToArray();
        Volatile.Write(ref _hasReadableLogFiles, distinctFiles.Length > 0 ? 1 : 0);
        var readableFiles = 0;
        foreach (var path in distinctFiles)
        {
            token.ThrowIfCancellationRequested();
            try { await ReadNewLinesAsync(path, token); readableFiles++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var logState = readableFiles > 0 ? 1 : 0;
        Volatile.Write(ref _hasReadableLogFiles, logState);
        if (Interlocked.Exchange(ref _lastAnnouncedLogSourceState, logState) != logState)
            SetStatus(logState == 1
                ? $"Live log monitoring has {readableFiles} readable RPT/Script/BattlEye source file(s)."
                : "Process monitoring is active, but no readable RPT/Script/BattlEye log files are available. Configure the Profiles and BattlEye paths to enable log investigation.");
        var active = new HashSet<string>(distinctFiles, StringComparer.OrdinalIgnoreCase);
        foreach (var old in _tails.Keys.Where(x => !active.Contains(x)).ToArray()) _tails.TryRemove(old, out _);
    }

    private async Task ReadNewLinesAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 32 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var state = _tails.GetOrAdd(path, _ => new TailState());
        if (stream.Length < state.Offset || state.CreationUtc != File.GetCreationTimeUtc(path))
        {
            state.Offset = Math.Max(0, stream.Length - MaxReadBytesPerFilePerCycle);
            state.Pending = string.Empty;
            state.PendingTruncated = false;
        }
        state.CreationUtc = File.GetCreationTimeUtc(path);
        if (stream.Length <= state.Offset) return;
        if (stream.Length - state.Offset > MaxReadBytesPerFilePerCycle)
        {
            state.Offset = stream.Length - MaxReadBytesPerFilePerCycle;
            state.Pending = string.Empty;
            state.PendingTruncated = false;
        }
        stream.Position = state.Offset;
        var buffer = new byte[(int)Math.Min(MaxReadBytesPerFilePerCycle, stream.Length - stream.Position)];
        var read = await stream.ReadAsync(buffer, token);
        state.Offset = stream.Position;
        if (read == 0) return;
        var text = state.Pending + Encoding.UTF8.GetString(buffer, 0, read);
        CryptographicOperations.ZeroMemory(buffer);
        var lines = text.Split('\n');
        var hasPartial = !text.EndsWith('\n');
        var completeCount = lines.Length - (hasPartial ? 1 : 0);
        var prefixWasTruncated = state.PendingTruncated;
        for (var i = 0; i < completeCount; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (prefixWasTruncated && i == 0) line = "[line prefix truncated] " + line;
            EnqueuePendingLine(Path.GetFileName(path), line);
        }
        if (hasPartial)
        {
            state.Pending = lines[^1];
            state.PendingTruncated = completeCount == 0 && prefixWasTruncated;
            if (state.Pending.Length > MaxPendingLineChars)
            {
                state.Pending = state.Pending[^MaxPendingLineChars..];
                state.PendingTruncated = true;
            }
        }
        else
        {
            state.Pending = string.Empty;
            state.PendingTruncated = false;
        }
    }

    private void EnqueuePendingLine(string source, string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_pendingGate)
        {
            if (_pendingLines.Count >= MaxPendingLines) { Interlocked.Increment(ref _droppedPendingLines); return; }
            _pendingLines.Enqueue((source, line));
        }
    }

    private void ProcessPendingLines(int budget)
    {
        for (var i = 0; i < budget; i++)
        {
            (string Source, string Line) entry;
            lock (_pendingGate)
            {
                if (_pendingLines.Count == 0) break;
                entry = _pendingLines.Dequeue();
            }
            var classified = InvestigatorRules.Classify(entry.Line);
            if (classified is null) continue;
            var safe = classified.SafeLine;
            if (_server.ContainsRconCredential(entry.Line) || _server.ContainsRconCredential(safe)) safe = "[sensitive log line suppressed]";
            var suspectedMod = IdentifySuspectedMod(entry.Line);
            var observation = new InvestigatorObservation(DateTimeOffset.Now, entry.Source, classified.Category, classified.Signature, safe, classified.LikelyArea, suspectedMod);
            lock (_evidenceGate)
            {
                _evidence.Enqueue(observation);
                while (_evidence.Count > MaxEvidenceLines) _evidence.Dequeue();
            }
            try { ObservationAdded?.Invoke(this, observation); } catch { }
        }
        if (_droppedPendingLines > 0)
        {
            var count = Interlocked.Exchange(ref _droppedPendingLines, 0);
            SetStatus($"Monitoring is active; {count} log line(s) were dropped because the bounded processing queue reached its safety limit.");
        }
    }

    private string IdentifySuspectedMod(string rawLine)
    {
        // A mod is only named when its registered folder is literally present in the log line.
        // This is a candidate for review, never a root-cause verdict.
        foreach (var registration in _settings.ActiveMods.Concat(_settings.DisabledMods))
        {
            var folder = registration?.Folder?.Trim();
            if (string.IsNullOrWhiteSpace(folder) || folder.Length < 3) continue;
            if (rawLine.IndexOf(folder, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var name = string.IsNullOrWhiteSpace(registration?.Name) ? folder : registration.Name.Trim();
            return $"{name} ({folder}) — candidate only; this exact registered folder appears in the log line.";
        }
        return "None identified — this log line does not explicitly reference a registered mod folder.";
    }

    private async Task PollProcessAsync(CancellationToken token)
    {
        var snapshot = _server.GetServerSnapshot();
        if (snapshot.Running)
        {
            if (!_wasRunning || _lastProcessId != snapshot.ProcessId)
            {
                _lastProcessId = snapshot.ProcessId;
                _wasRunning = true;
                _runningSince = DateTimeOffset.Now;
                SetStatus($"Monitoring DayZ server process {snapshot.ProcessId}.");
            }
            return;
        }

        if (!_wasRunning || _lastProcessId is null || _handlingExit) return;
        var exitedId = _lastProcessId.Value;
        _lastProcessId = null;
        _wasRunning = false;
        if (_server.ConsumeGracefulExit(exitedId))
        {
            SetStatus($"Server process {exitedId} exited after a confirmed graceful BattlEye shutdown. No crash was recorded.");
            return;
        }

        _handlingExit = true;
        try
        {
            var evidence = GetRecentEvidence(100).Select(x => $"{x.Time:O} [{x.Category}] [{x.Source}] {x.Evidence}").ToArray();
            var snapshotResult = await _timeMachine.CreateSnapshotAsync(_settings, "crash", evidence, token);
            var status = snapshotResult.Success
                ? $"Unexpected DayZ process exit detected (PID {exitedId}). Crash snapshot: {Path.GetFileName(snapshotResult.SnapshotPath)}."
                : $"Unexpected DayZ process exit detected (PID {exitedId}). Crash snapshot failed: {snapshotResult.Message}";
            SetStatus(status);
            try { NotificationRequested?.Invoke(this, status); } catch { }

            SetStatus(status + " The manager will not restart the server automatically; review the evidence and start it manually when ready.");

        }
        finally { _handlingExit = false; }
    }

    private void SetStatus(string value)
    {
        _status = value;
        try { StatusChanged?.Invoke(this, value); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _lifetime.Dispose();
    }

    private sealed class TailState { public long Offset; public DateTime CreationUtc = DateTime.MinValue; public string Pending = string.Empty; public bool PendingTruncated; }
}
