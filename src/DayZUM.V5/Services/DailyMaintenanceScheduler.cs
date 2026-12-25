using System.Globalization;
using System.Windows.Threading;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Runs the V4-style daily integrity review once per day while the manager is open. It never restarts the server or changes mod/server files.</summary>
public sealed class DailyMaintenanceScheduler : IDisposable
{
    private readonly AppSettings _settings;
    private readonly ConfigurationService _configuration;
    private readonly LocalIntelligenceService _intelligence;
    private readonly DispatcherTimer _timer;
    private bool _isRunning;
    private bool _disposed;
    private string _lastAttemptDate = string.Empty;

    public DailyMaintenanceScheduler(AppSettings settings, ConfigurationService configuration, LocalIntelligenceService intelligence)
    {
        _settings = settings;
        _configuration = configuration;
        _intelligence = intelligence;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += OnTick;
        _timer.Start();
        _ = RunIfDueAsync();
    }

    private async void OnTick(object? sender, EventArgs e) => await RunIfDueAsync();

    private async Task RunIfDueAsync()
    {
        if (_disposed || _isRunning || !_settings.AutoMaintenanceEnabled) return;
        if (!TimeOnly.TryParse(_settings.DailyMaintenanceTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var runAt)) return;
        var today = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (string.Equals(_settings.LastDailyMaintenanceDate, today, StringComparison.Ordinal)) return;
        if (string.Equals(_lastAttemptDate, today, StringComparison.Ordinal)) return;
        if (TimeOnly.FromDateTime(DateTime.Now) < runAt) return;

        _lastAttemptDate = today;
        _isRunning = true;
        try
        {
            var report = await _intelligence.RunDailyMaintenanceCheckAsync();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayZ Ultimate Manager V5", "Reports");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"Daily_Maintenance_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            await File.WriteAllTextAsync(path, report + Environment.NewLine + Environment.NewLine + "Scheduled execution: in-app daily review; read-only.", new System.Text.UTF8Encoding(false));
            var candidate = _settings.Clone();
            candidate.LastDailyMaintenanceDate = today;
            await _configuration.SaveAsync(candidate);
            _settings.CopyFrom(candidate);
        }
        catch (Exception ex)
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayZ Ultimate Manager V5", "Reports");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"Daily_Maintenance_ERROR_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                await File.WriteAllTextAsync(path, $"Scheduled maintenance failed safely.{Environment.NewLine}{ex}", new System.Text.UTF8Encoding(false));
                // Failure is reported but not marked as a successful run. The in-memory
                // attempt guard prevents a report storm; the manager may retry next launch.
            }
            catch { /* A failed report must not crash the UI dispatcher. */ }
        }
        finally { _isRunning = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
