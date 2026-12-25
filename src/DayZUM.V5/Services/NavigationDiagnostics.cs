using System.IO;
using System.Text;

namespace DayZUM.V5.Services;

public static class NavigationDiagnostics
{
    public static string Write(Exception exception, string context)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DayZUltimateManagerV5", "Logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"navigation-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
            var text = $"DayZ Ultimate Manager V5 navigation failure{Environment.NewLine}" +
                       $"Time: {DateTimeOffset.Now:O}{Environment.NewLine}" +
                       $"Context: {context}{Environment.NewLine}" +
                       $"Executable: {Environment.ProcessPath ?? "unknown"}{Environment.NewLine}{Environment.NewLine}" +
                       exception;
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }
        catch (Exception logException)
        {
            return $"Could not write navigation log: {logException.Message}";
        }
    }
}
