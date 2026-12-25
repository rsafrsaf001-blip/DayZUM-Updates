using System.Windows;
using DayZUM.V5.Services;
using DayZUM.V5.ViewModels;
using System.Windows.Threading;

namespace DayZUM.V5;

public partial class App : Application
{
    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += Application_DispatcherUnhandledException;
        if (e.Args.Length > 0 && string.Equals(e.Args[0], "--apply-update", StringComparison.OrdinalIgnoreCase))
        {
            try { await UpdateBootstrapper.RunAsync(e.Args); }
            catch (Exception ex)
            {
                try
                {
                    var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almutairi", "DayZ Ultimate Manager V5", "Updates");
                    System.IO.Directory.CreateDirectory(folder);
                    await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "update-helper-error.txt"), ex.GetBaseException().Message);
                }
                catch { }
            }
            Shutdown();
            return;
        }
        try
        {
            var configuration = new ConfigurationService();
            var settings = await configuration.LoadAsync();
            var server = new ServerProcessService(settings);
            var viewModel = new MainViewModel(settings, configuration, server);
            var window = new MainWindow { DataContext = viewModel };
            MainWindow = window;
            window.Show();
            if (!string.IsNullOrWhiteSpace(configuration.LastLoadWarning))
                MessageBox.Show(configuration.LastLoadWarning, "Settings warning", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            // Preserve the complete exception chain; the short MessageBox text alone
            // hides the inner XAML/Binding exception needed for a reliable diagnosis.
            string diagnosticPath;
            try
            {
                var logDirectory = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DayZUltimateManagerV5",
                    "Logs");
                System.IO.Directory.CreateDirectory(logDirectory);
                diagnosticPath = System.IO.Path.Combine(logDirectory, "startup-error.log");
                var report = $"DayZ Ultimate Manager V5 startup failure{Environment.NewLine}" +
                             $"Time: {DateTimeOffset.Now:O}{Environment.NewLine}" +
                             $"Executable: {Environment.ProcessPath ?? "unknown"}{Environment.NewLine}{Environment.NewLine}" +
                             ex;
                System.IO.File.WriteAllText(diagnosticPath, report, new System.Text.UTF8Encoding(false));
            }
            catch (Exception logException)
            {
                diagnosticPath = $"Could not write diagnostic log: {logException}";
            }

            var rootCause = ex.GetBaseException();
            MessageBox.Show(
                $"DayZ Ultimate Manager V5 could not start.\nRoot cause: {rootCause.Message}\n\nFull details were saved to: {diagnosticPath}",
                "Startup error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private void Application_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Navigation templates are loaded lazily by WPF. Contain a page-specific XAML/runtime
        // exception, write the full stack locally, and replace only the failed page with a safe view.
        var pageName = MainWindow?.DataContext is MainViewModel vm
            ? vm.CurrentPage?.GetType().Name ?? "Unknown page"
            : "Dispatcher";
        if (MainWindow?.DataContext is MainViewModel mainViewModel)
        {
            e.Handled = true;
            mainViewModel.ShowNavigationFailure(pageName, e.Exception);
            return;
        }
        NavigationDiagnostics.Write(e.Exception, pageName);
        e.Handled = false;
    }
}
