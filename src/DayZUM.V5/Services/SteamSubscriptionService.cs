using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record SteamSubscriptionResult(
    bool IsAvailable,
    IReadOnlyList<SteamSubscriptionItem> Items,
    int StateUncertainCount,
    string StatusMessage);

/// <summary>
/// Read-only Steamworks bridge for the current user's DayZ (App ID 221100) subscriptions.
/// It reads GetSubscribedItems and item state only; it never subscribes, downloads, updates,
/// unsubscribes, or marks Workshop items as played.
/// </summary>
public sealed class SteamSubscriptionService
{
    private const uint DayZAppId = 221100;
    private const uint ItemStateSubscribed = 1;
    private const uint ItemStateInstalled = 4;
    private const uint ItemStateNeedsUpdate = 8;
    private const uint ItemStateDownloading = 16;
    private const uint ItemStateDownloadPending = 32;
    private const uint LoadWithAlteredSearchPath = 0x00000008;
    private const uint MaxSubscriptions = 20000;
    private static readonly object InitializationGate = new();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LoadLibraryExW")]
    private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, EntryPoint = "GetProcAddress")]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "FreeLibrary")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr module);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool SteamApiInitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SteamApiShutdownDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SteamApiRunCallbacksDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr SteamInterfaceAccessorDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint SteamUtilsGetAppIdDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint SteamUgcGetNumSubscribedItemsDelegate(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool includeLocallyDisabled);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint SteamUgcGetSubscribedItemsDelegate(IntPtr self, IntPtr publishedFileIds, uint maxEntries, [MarshalAs(UnmanagedType.I1)] bool includeLocallyDisabled);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint SteamUgcGetItemStateDelegate(IntPtr self, ulong publishedFileId);

    public Task<SteamSubscriptionResult> ReadSubscriptionsAsync(
        string? clientExecutablePath,
        string runtimeDirectory,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadSubscriptions(clientExecutablePath, runtimeDirectory, cancellationToken), cancellationToken);

    private static SteamSubscriptionResult ReadSubscriptions(
        string? clientExecutablePath, string runtimeDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(clientExecutablePath) || !File.Exists(clientExecutablePath))
            return Unavailable("The DayZ client path is not configured. Local Workshop downloads remain visible.");
        if (!ProcessExists("steam"))
            return Unavailable("Open Steam and sign in, then refresh the Mod Library.");
        if (ProcessExists("DayZ_x64") || ProcessExists("DayZ"))
            return Unavailable("Close the DayZ game client before refreshing subscriptions. Local downloads remain visible.");

        string steamApiDllPath;
        try
        {
            var clientDirectory = Path.GetDirectoryName(Path.GetFullPath(clientExecutablePath));
            if (string.IsNullOrWhiteSpace(clientDirectory)) return Unavailable("The DayZ client folder could not be resolved.");
            steamApiDllPath = Path.Combine(clientDirectory, "steam_api64.dll");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return Unavailable("The DayZ client path is invalid. Local downloads remain visible."); }
        if (!File.Exists(steamApiDllPath))
            return Unavailable("The DayZ Steam component was not found. Check the configured DayZ client path.");

        lock (InitializationGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr module = IntPtr.Zero;
            IntPtr idsBuffer = IntPtr.Zero;
            var initialized = false;
            SteamApiShutdownDelegate? shutdown = null;
            var previousDirectory = Environment.CurrentDirectory;
            try
            {
                if (IntPtr.Size != 8) return Unavailable("The Steam Workshop reader requires the 64-bit manager.");
                Directory.CreateDirectory(runtimeDirectory);
                var appIdFile = Path.Combine(runtimeDirectory, "steam_appid.txt");
                if (File.Exists(appIdFile))
                {
                    var appIdInfo = new FileInfo(appIdFile);
                    if (appIdInfo.Length > 64 || !string.Equals(File.ReadAllText(appIdFile).Trim(), DayZAppId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
                        return Unavailable("The Steam App ID file in the manager data folder contains a different value. It was not changed.");
                }
                else
                {
                    File.WriteAllText(appIdFile, DayZAppId.ToString(System.Globalization.CultureInfo.InvariantCulture), Encoding.ASCII);
                }

                Environment.CurrentDirectory = Path.GetFullPath(runtimeDirectory);
                module = LoadLibraryEx(Path.GetFullPath(steamApiDllPath), IntPtr.Zero, LoadWithAlteredSearchPath);
                if (module == IntPtr.Zero)
                    return Unavailable("The DayZ Steam component could not be loaded. Local downloads remain visible.");

                var init = Bind<SteamApiInitDelegate>(module, "SteamAPI_Init");
                shutdown = Bind<SteamApiShutdownDelegate>(module, "SteamAPI_Shutdown");
                var runCallbacks = Bind<SteamApiRunCallbacksDelegate>(module, "SteamAPI_RunCallbacks");
                var ugcAccessorPointer = FindVersionedInterface(module, "SteamAPI_SteamUGC_v", out _);
                var utilsAccessorPointer = FindVersionedInterface(module, "SteamAPI_SteamUtils_v", out _);
                if (ugcAccessorPointer == IntPtr.Zero || utilsAccessorPointer == IntPtr.Zero)
                    return Unavailable("The installed DayZ Steam component does not expose the required Workshop interface.");

                var getCount = Bind<SteamUgcGetNumSubscribedItemsDelegate>(module, "SteamAPI_ISteamUGC_GetNumSubscribedItems");
                var getItems = Bind<SteamUgcGetSubscribedItemsDelegate>(module, "SteamAPI_ISteamUGC_GetSubscribedItems");
                var getItemState = Bind<SteamUgcGetItemStateDelegate>(module, "SteamAPI_ISteamUGC_GetItemState");
                var getAppId = Bind<SteamUtilsGetAppIdDelegate>(module, "SteamAPI_ISteamUtils_GetAppID");

                cancellationToken.ThrowIfCancellationRequested();
                if (!init())
                    return Unavailable("Steam could not provide the DayZ subscription list. Keep Steam open, signed in, and running under the same Windows user.");
                initialized = true;

                for (var i = 0; i < 5; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    runCallbacks();
                    Thread.Sleep(50);
                }

                var getUgc = Marshal.GetDelegateForFunctionPointer<SteamInterfaceAccessorDelegate>(ugcAccessorPointer);
                var getUtils = Marshal.GetDelegateForFunctionPointer<SteamInterfaceAccessorDelegate>(utilsAccessorPointer);
                var ugc = getUgc();
                var utils = getUtils();
                if (ugc == IntPtr.Zero || utils == IntPtr.Zero)
                    return Unavailable("Steam initialized, but its Workshop interface is unavailable.");
                if (getAppId(utils) != DayZAppId)
                    return Unavailable("Steam returned an unexpected application ID. No subscription entries were accepted.");

                ulong[] ids = Array.Empty<ulong>();
                var stableListRead = false;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (idsBuffer != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(idsBuffer);
                        idsBuffer = IntPtr.Zero;
                    }
                    var count = getCount(ugc, true);
                    if (count > MaxSubscriptions)
                        return Unavailable("Steam returned a subscription list larger than the safety limit.");
                    if (count == 0)
                    {
                        stableListRead = true;
                        break;
                    }
                    var countAsInt = checked((int)count);
                    var byteCount = checked(countAsInt * sizeof(ulong));
                    idsBuffer = Marshal.AllocHGlobal(byteCount);
                    var filled = getItems(ugc, idsBuffer, count, true);
                    if (filled == count)
                    {
                        ids = new ulong[countAsInt];
                        for (var i = 0; i < countAsInt; i++)
                            ids[i] = unchecked((ulong)Marshal.ReadInt64(idsBuffer, checked(i * sizeof(ulong))));
                        stableListRead = true;
                        break;
                    }
                    runCallbacks();
                    Thread.Sleep(100 * (attempt + 1));
                }
                if (!stableListRead)
                    return Unavailable("Steam's subscription list was changing during refresh. Try again after Steam settles.");

                var seen = new HashSet<ulong>();
                var items = new List<SteamSubscriptionItem>(ids.Length);
                var uncertainCount = 0;
                foreach (var id in ids)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (id is < 100000 or > 9999999999999999999UL || !seen.Add(id))
                        return Unavailable("Steam returned an invalid or duplicate Workshop ID. The list was not applied.");
                    var state = getItemState(ugc, id);
                    var isSubscribed = (state & ItemStateSubscribed) != 0;
                    if (!isSubscribed)
                    {
                        runCallbacks();
                        Thread.Sleep(75);
                        state = getItemState(ugc, id);
                        isSubscribed = (state & ItemStateSubscribed) != 0;
                    }
                    var uncertain = !isSubscribed;
                    if (uncertain) uncertainCount++;
                    items.Add(new SteamSubscriptionItem(
                        id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        (state & ItemStateInstalled) != 0,
                        (state & ItemStateNeedsUpdate) != 0,
                        (state & ItemStateDownloading) != 0,
                        (state & ItemStateDownloadPending) != 0,
                        uncertain));
                }
                return new SteamSubscriptionResult(true, items, uncertainCount,
                    $"Steam subscription list read successfully: {items.Count} DayZ Workshop item(s).");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException
                or BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException
                or SEHException or ArgumentException or OutOfMemoryException or OverflowException)
            {
                return Unavailable("Steam subscription reading failed safely. Local Workshop downloads remain visible.");
            }
            finally
            {
                if (initialized && shutdown is not null)
                {
                    try { shutdown(); } catch { }
                }
                if (idsBuffer != IntPtr.Zero)
                {
                    try { Marshal.FreeHGlobal(idsBuffer); } catch { }
                }
                if (module != IntPtr.Zero)
                {
                    try { FreeLibrary(module); } catch { }
                }
                try { Environment.CurrentDirectory = previousDirectory; } catch { }
            }
        }
    }

    private static bool ProcessExists(string processName)
    {
        try
        {
            var processes = Process.GetProcessesByName(processName);
            try { return processes.Length > 0; }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return true; }
    }

    private static IntPtr FindVersionedInterface(IntPtr module, string prefix, out int version)
    {
        for (var candidate = 99; candidate >= 1; candidate--)
        {
            var name = prefix + candidate.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
            var pointer = GetProcAddress(module, name);
            if (pointer == IntPtr.Zero) continue;
            version = candidate;
            return pointer;
        }
        version = 0;
        return IntPtr.Zero;
    }

    private static T Bind<T>(IntPtr module, string name) where T : Delegate
    {
        var pointer = GetProcAddress(module, name);
        if (pointer == IntPtr.Zero) throw new EntryPointNotFoundException(name);
        return Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    private static SteamSubscriptionResult Unavailable(string message) =>
        new(false, Array.Empty<SteamSubscriptionItem>(), 0, message);
}
