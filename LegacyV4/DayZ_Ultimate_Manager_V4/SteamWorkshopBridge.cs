using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.ComponentModel;

public sealed class DayZSteamWorkshopItem
{
    public string Id { get; set; }
    public uint State { get; set; }
    // True when the ID was returned by GetSubscribedItems. This is separate from
    // the per-item EItemState::Subscribed flag, which can briefly disagree.
    public bool IsListedInSubscribedItems { get; set; }
    public bool IsSubscribed { get; set; }
    public bool IsInstalled { get; set; }
    public bool NeedsUpdate { get; set; }
    public bool IsDownloading { get; set; }
    public bool IsDownloadPending { get; set; }
    public bool IsLocallyDisabledUnknown { get; set; }
    public string InstallPath { get; set; }
    public ulong SizeOnDisk { get; set; }
    public uint InstallTimestamp { get; set; }
    public bool InstallInfoAvailable { get; set; }
}

public sealed class DayZSteamWorkshopSnapshot
{
    public bool Success { get; set; }
    public string Error { get; set; }
    public uint AppId { get; set; }
    public int UGCInterfaceVersion { get; set; }
    public int UtilsInterfaceVersion { get; set; }
    public int Count { get; set; }
    public int StateUncertainCount { get; set; }
    public List<DayZSteamWorkshopItem> Items { get; set; }

    public DayZSteamWorkshopSnapshot()
    {
        Success = false;
        Error = String.Empty;
        Items = new List<DayZSteamWorkshopItem>();
    }
}

public static class DayZSteamWorkshopBridge
{
    private const uint ItemStateSubscribed = 1;
    private const uint ItemStateInstalled = 4;
    private const uint ItemStateNeedsUpdate = 8;
    private const uint ItemStateDownloading = 16;
    private const uint ItemStateDownloadPending = 32;
    private const uint LoadWithAlteredSearchPath = 0x00000008;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LoadLibraryExW")]
    private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, EntryPoint = "GetProcAddress")]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "FreeLibrary")]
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

    private static IntPtr FindVersionedInterface(IntPtr module, string prefix, out int version)
    {
        for (int i = 99; i >= 1; i--)
        {
            string name = prefix + i.ToString("D3");
            IntPtr pointer = GetProcAddress(module, name);
            if (pointer != IntPtr.Zero)
            {
                version = i;
                return pointer;
            }
        }
        version = 0;
        return IntPtr.Zero;
    }

    private static Delegate Bind(IntPtr module, string name, Type delegateType)
    {
        IntPtr pointer = GetProcAddress(module, name);
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("Required Steamworks export is missing: " + name);
        return Marshal.GetDelegateForFunctionPointer(pointer, delegateType);
    }

    public static DayZSteamWorkshopSnapshot ReadSubscriptions(string steamApiDllPath, string runtimeDirectory, uint expectedAppId)
    {
        DayZSteamWorkshopSnapshot result = new DayZSteamWorkshopSnapshot();
        IntPtr module = IntPtr.Zero;
        IntPtr idsBuffer = IntPtr.Zero;
        bool initialized = false;
        SteamApiShutdownDelegate shutdown = null;
        string previousDirectory = Environment.CurrentDirectory;

        try
        {
            if (IntPtr.Size != 8)
                throw new InvalidOperationException("The manager must run in 64-bit PowerShell to use DayZ's 64-bit Steam API library.");
            if (String.IsNullOrWhiteSpace(steamApiDllPath) || !File.Exists(steamApiDllPath))
                throw new FileNotFoundException("DayZ client steam_api64.dll was not found.", steamApiDllPath);

            Directory.CreateDirectory(runtimeDirectory);
            string appIdFile = Path.Combine(runtimeDirectory, "steam_appid.txt");
            if (File.Exists(appIdFile))
            {
                string existingAppId = File.ReadAllText(appIdFile).Trim();
                if (existingAppId != expectedAppId.ToString())
                    throw new InvalidOperationException("The Steam bridge appid file contains a different App ID. It was not overwritten: " + appIdFile);
            }
            else
            {
                File.WriteAllText(appIdFile, expectedAppId.ToString(), Encoding.ASCII);
            }

            Environment.CurrentDirectory = runtimeDirectory;
            module = LoadLibraryEx(Path.GetFullPath(steamApiDllPath), IntPtr.Zero, LoadWithAlteredSearchPath);
            if (module == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not load DayZ's steam_api64.dll.");

            SteamApiInitDelegate init = (SteamApiInitDelegate)Bind(module, "SteamAPI_Init", typeof(SteamApiInitDelegate));
            shutdown = (SteamApiShutdownDelegate)Bind(module, "SteamAPI_Shutdown", typeof(SteamApiShutdownDelegate));
            SteamApiRunCallbacksDelegate runCallbacks = (SteamApiRunCallbacksDelegate)Bind(module, "SteamAPI_RunCallbacks", typeof(SteamApiRunCallbacksDelegate));

            int ugcVersion;
            IntPtr ugcAccessorPointer = FindVersionedInterface(module, "SteamAPI_SteamUGC_v", out ugcVersion);
            if (ugcAccessorPointer == IntPtr.Zero)
                throw new InvalidOperationException("No compatible SteamUGC interface accessor was exported by DayZ's Steam API library.");

            int utilsVersion;
            IntPtr utilsAccessorPointer = FindVersionedInterface(module, "SteamAPI_SteamUtils_v", out utilsVersion);
            if (utilsAccessorPointer == IntPtr.Zero)
                throw new InvalidOperationException("No compatible SteamUtils interface accessor was exported by DayZ's Steam API library.");

            SteamUgcGetNumSubscribedItemsDelegate getCount = (SteamUgcGetNumSubscribedItemsDelegate)Bind(module, "SteamAPI_ISteamUGC_GetNumSubscribedItems", typeof(SteamUgcGetNumSubscribedItemsDelegate));
            SteamUgcGetSubscribedItemsDelegate getItems = (SteamUgcGetSubscribedItemsDelegate)Bind(module, "SteamAPI_ISteamUGC_GetSubscribedItems", typeof(SteamUgcGetSubscribedItemsDelegate));
            SteamUgcGetItemStateDelegate getItemState = (SteamUgcGetItemStateDelegate)Bind(module, "SteamAPI_ISteamUGC_GetItemState", typeof(SteamUgcGetItemStateDelegate));
            SteamUtilsGetAppIdDelegate getAppId = (SteamUtilsGetAppIdDelegate)Bind(module, "SteamAPI_ISteamUtils_GetAppID", typeof(SteamUtilsGetAppIdDelegate));

            if (!init())
                throw new InvalidOperationException("SteamAPI_Init failed. Keep Steam open and signed in, run this manager as the same Windows user and privilege level as Steam, and close DayZ while connecting.");
            initialized = true;

            for (int i = 0; i < 5; i++)
            {
                runCallbacks();
                Thread.Sleep(50);
            }

            SteamInterfaceAccessorDelegate getUgcInterface = (SteamInterfaceAccessorDelegate)Marshal.GetDelegateForFunctionPointer(ugcAccessorPointer, typeof(SteamInterfaceAccessorDelegate));
            SteamInterfaceAccessorDelegate getUtilsInterface = (SteamInterfaceAccessorDelegate)Marshal.GetDelegateForFunctionPointer(utilsAccessorPointer, typeof(SteamInterfaceAccessorDelegate));
            IntPtr ugc = getUgcInterface();
            IntPtr utils = getUtilsInterface();
            if (ugc == IntPtr.Zero || utils == IntPtr.Zero)
                throw new InvalidOperationException("Steamworks initialized but a required client interface was unavailable.");

            uint appId = getAppId(utils);
            result.AppId = appId;
            result.UGCInterfaceVersion = ugcVersion;
            result.UtilsInterfaceVersion = utilsVersion;
            if (appId != expectedAppId)
                throw new InvalidOperationException("Steam API returned App ID " + appId + ", expected DayZ Workshop App ID " + expectedAppId + ". No subscription results will be used.");

            // Include locally disabled entries so the report reflects the complete list.
            // Steam can update subscriptions while this snapshot is being read, so retry a
            // changing count/list pair instead of failing on the first race.
            uint count = 0;
            ulong[] ids = new ulong[0];
            bool stableListRead = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (idsBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(idsBuffer);
                    idsBuffer = IntPtr.Zero;
                }

                count = getCount(ugc, true);
                if (count > 20000)
                    throw new InvalidOperationException("Steam returned an unexpected subscription count above the safety limit.");

                if (count == 0)
                {
                    ids = new ulong[0];
                    stableListRead = true;
                    break;
                }

                int bufferBytes = checked((int)count * sizeof(ulong));
                idsBuffer = Marshal.AllocHGlobal(bufferBytes);
                if (idsBuffer == IntPtr.Zero)
                    throw new OutOfMemoryException("Could not allocate memory for the Steam subscription list.");

                uint filled = getItems(ugc, idsBuffer, count, true);
                if (filled == count)
                {
                    ids = new ulong[(int)count];
                    for (int i = 0; i < (int)count; i++)
                        ids[i] = unchecked((ulong)Marshal.ReadInt64(idsBuffer, i * sizeof(ulong)));
                    stableListRead = true;
                    break;
                }

                runCallbacks();
                Thread.Sleep(100 * (attempt + 1));
            }
            if (!stableListRead)
                throw new InvalidOperationException("Steam's subscription list kept changing during three read attempts. No local registrations or server files were changed; run the scan again after Steam settles.");

            HashSet<ulong> seen = new HashSet<ulong>();
            for (int i = 0; i < ids.Length; i++)
            {
                ulong id = ids[i];
                if (id == 0 || !seen.Add(id))
                    throw new InvalidOperationException("Steam returned an empty or duplicate Workshop ID. Scan aborted.");

                uint state = getItemState(ugc, id);
                bool subscribed = (state & ItemStateSubscribed) != 0;
                if (!subscribed)
                {
                    // A single item may be locally disabled or its item-level state may
                    // not have caught up with the list snapshot. Pump callbacks and retry
                    // once; if it still disagrees, keep the row but mark it unsafe for Add
                    // or Update. One inconsistent item must never discard every other mod.
                    runCallbacks();
                    Thread.Sleep(75);
                    state = getItemState(ugc, id);
                    subscribed = (state & ItemStateSubscribed) != 0;
                }
                bool stateUncertain = !subscribed;

                DayZSteamWorkshopItem item = new DayZSteamWorkshopItem();
                item.Id = id.ToString();
                item.State = state;
                item.IsListedInSubscribedItems = true;
                item.IsSubscribed = subscribed;
                item.IsLocallyDisabledUnknown = stateUncertain;
                item.IsInstalled = (state & ItemStateInstalled) != 0;
                item.NeedsUpdate = (state & ItemStateNeedsUpdate) != 0;
                item.IsDownloading = (state & ItemStateDownloading) != 0;
                item.IsDownloadPending = (state & ItemStateDownloadPending) != 0;
                // Deliberately do not call GetItemInstallInfo here: Valve documents that
                // it marks the item as Used/Played. The manager remains read-only and
                // resolves the installed folder from the configured Workshop root in PowerShell.
                item.InstallPath = String.Empty;
                item.InstallInfoAvailable = false;
                item.SizeOnDisk = 0;
                item.InstallTimestamp = 0;

                result.Items.Add(item);
                if (stateUncertain)
                    result.StateUncertainCount++;
            }

            result.Count = result.Items.Count;
            result.Success = true;
            result.Error = String.Empty;
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.GetType().Name + ": " + ex.Message;
            result.Items.Clear();
            result.Count = 0;
            return result;
        }
        finally
        {
            if (initialized && shutdown != null)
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
