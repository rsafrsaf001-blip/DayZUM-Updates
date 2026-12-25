using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Controls.Primitives;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Win32 Shell_NotifyIcon tray and notification balloons; no extra UI package is required.</summary>
public sealed class DesktopNotificationService : IDisposable
{
    private const int WmApp = 0x8000;
    private const int TrayCallbackMessage = WmApp + 0x51;
    private const int WmLButtonDoubleClick = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private static readonly IntPtr IdiApplication = new(32512);
    private readonly AppSettings _settings;
    private Window? _window;
    private HwndSource? _source;
    private Action? _exit;
    private ContextMenu? _menu;
    private NotifyIconData _data;
    private bool _added;
    private bool _hooked;
    private IntPtr _appIconHandle;
    private bool _ownsIconHandle;
    private bool _disposed;

    public DesktopNotificationService(AppSettings settings) => _settings = settings;

    public void AttachTray(Window window, Action exitApplication)
    {
        if (_disposed) return;
        _window = window;
        _exit = exitApplication;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source ??= HwndSource.FromHwnd(handle);
        if (_source is not null && !_hooked) { _source.AddHook(WindowMessageHook); _hooked = true; }
        RefreshVisibility();
    }


    private void AddTrayIcon()
    {
        if (_disposed || _added || _window is null) return;
        _appIconHandle = !string.IsNullOrWhiteSpace(Environment.ProcessPath) ? ExtractIcon(IntPtr.Zero, Environment.ProcessPath!, 0) : IntPtr.Zero;
        _ownsIconHandle = _appIconHandle != IntPtr.Zero;
        if (_appIconHandle == IntPtr.Zero) _appIconHandle = LoadIcon(IntPtr.Zero, IdiApplication); // shared system icon; never DestroyIcon.
        var handle = new WindowInteropHelper(_window).EnsureHandle();
        _data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(),
            WindowHandle = handle,
            Id = 1,
            Flags = NifMessage | NifIcon | NifTip,
            CallbackMessage = TrayCallbackMessage,
            IconHandle = _appIconHandle,
            ToolTip = "DayZ Ultimate Manager V5"
        };
        _added = Shell_NotifyIcon(NimAdd, ref _data);
        if (_added) _menu = BuildContextMenu();
        else if (_ownsIconHandle && _appIconHandle != IntPtr.Zero) { DestroyIcon(_appIconHandle); _appIconHandle = IntPtr.Zero; _ownsIconHandle = false; }
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open DayZ Ultimate Manager" };
        open.Click += (_, _) => RestoreWindow();
        var exit = new MenuItem { Header = "Exit" };
        exit.Click += (_, _) => _exit?.Invoke();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    public void RefreshVisibility()
    {
        if (_disposed) return;
        var shouldExist = _settings.MinimizeToTrayEnabled || _settings.ToastNotificationsEnabled;
        if (shouldExist && !_added && _window is not null) AddTrayIcon();
        else if (!shouldExist && _added) RemoveTrayIcon();
    }

    public bool MinimizeToTrayEnabled => _settings.MinimizeToTrayEnabled;
    public bool TrayAvailable => _added && !_disposed;

    public void Show(string title, string message)
    {
        if (_disposed || !_settings.ToastNotificationsEnabled) return;
        if (_window is not null && !_window.Dispatcher.CheckAccess())
        {
            var safeTitle = Limit(title, 63);
            var safeMessage = Limit(message, 255);
            if (!_window.Dispatcher.HasShutdownStarted)
                _window.Dispatcher.BeginInvoke(new Action(() => Show(safeTitle, safeMessage)));
            return;
        }
        if (!_added) return;
        _data.Flags = NifInfo;
        _data.InfoTitle = Limit(title, 63);
        _data.Info = Limit(message, 255);
        _data.InfoFlags = NiifInfo;
        _data.TimeoutOrVersion = 3500;
        Shell_NotifyIcon(NimModify, ref _data);
        _data.Flags = NifMessage | NifIcon | NifTip;
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != TrayCallbackMessage) return IntPtr.Zero;
        var code = unchecked((int)lParam.ToInt64());
        if (code == WmLButtonDoubleClick) { RestoreWindow(); handled = true; }
        else if (code == WmRButtonUp) { ShowContextMenu(); handled = true; }
        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_menu is null || _window is null) return;
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_window is null || _menu is null) return;
            _menu.PlacementTarget = _window;
            _menu.Placement = PlacementMode.MousePoint;
            _menu.IsOpen = true;
        }));
    }

    private void RestoreWindow()
    {
        if (_window is null) return;
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_window is null) return;
            _window.Show();
            _window.WindowState = WindowState.Normal;
            _window.Activate();
        }));
    }

    private void RemoveTrayIcon()
    {
        if (!_added) return;
        Shell_NotifyIcon(NimDelete, ref _data);
        _added = false;
    }

    private static string Limit(string? value, int length)
    {
        var safe = string.IsNullOrWhiteSpace(value) ? "DayZ Ultimate Manager V5" : value.Trim();
        return safe.Length <= length ? safe : safe[..length];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveTrayIcon();
        if (_source is not null && _hooked) _source.RemoveHook(WindowMessageHook);
        if (_ownsIconHandle && _appIconHandle != IntPtr.Zero) DestroyIcon(_appIconHandle);
        _appIconHandle = IntPtr.Zero;
        _ownsIconHandle = false;
        _source = null;
        _hooked = false;
        _menu?.Items.Clear();
        _menu = null;
        _window = null;
        _exit = null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconW")]
    private static extern IntPtr ExtractIcon(IntPtr instance, string fileName, uint index);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr WindowHandle;
        public uint Id;
        public uint Flags;
        public int CallbackMessage;
        public IntPtr IconHandle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? ToolTip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? InfoTitle;
        public uint InfoFlags;
        public Guid ItemGuid;
        public IntPtr BalloonIcon;
    }
}
