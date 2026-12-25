using DayZUM.V5.Localization;

namespace DayZUM.V5.Models;

/// <summary>A DayZ Workshop item whose content exists in the local Steam library.</summary>
public sealed record WorkshopLibraryItem(
    string WorkshopId,
    string Name,
    string FolderPath,
    string LocalStateKey,
    bool IsRegistered,
    bool IsActive,
    int PboCount,
    string PreviewImagePath,
    bool IsSubscribed = false,
    bool IsDownloaded = true,
    bool IsDownloading = false,
    bool IsDownloadPending = false,
    bool NeedsUpdate = false,
    bool SteamStateUncertain = false)
{
    public string PboCountDisplay => IsDownloaded
        ? PboCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : "—";

    public string LocalState => LocalizationManager.Instance.Translate(
        !IsSubscribed ? LocalStateKey : SteamStateUncertain ? "S614" : IsDownloading || IsDownloadPending ? "S612" : NeedsUpdate ? "S613" : IsDownloaded ? "S607" : "S608");
    public string RegistrationState => LocalizationManager.Instance.Translate(
        IsRegistered && !IsDownloaded ? "S609" : IsActive ? "S603" : IsRegistered ? "S604" : "S605");
}

public sealed record WorkshopPublishedDetails(string WorkshopId, string Title, string PreviewUrl);

public sealed record SteamSubscriptionItem(
    string WorkshopId,
    bool IsInstalled,
    bool NeedsUpdate,
    bool IsDownloading,
    bool IsDownloadPending,
    bool StateUncertain);
