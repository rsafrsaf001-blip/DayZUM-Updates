namespace DayZUM.V5.ViewModels;

public sealed class NavigationErrorPageViewModel
{
    public NavigationErrorPageViewModel(string pageName, Exception exception, string logPath)
    {
        PageName = pageName;
        Message = exception.GetBaseException().Message;
        Details = exception.ToString();
        LogPath = logPath;
    }

    public string Title => "This section could not be opened";
    public string PageName { get; }
    public string Message { get; }
    public string Details { get; }
    public string LogPath { get; }
}
