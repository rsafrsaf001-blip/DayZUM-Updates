using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.ComponentModel;
using System.Windows.Threading;
using DayZUM.V5.ViewModels;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace DayZUM.V5;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += MainWindow_DataContextChanged;
    }

    private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldViewModel)
            oldViewModel.PropertyChanged -= ViewModel_PropertyChanged;

        _viewModel = e.NewValue as MainViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            _viewModel.DesktopNotifications.AttachTray(this, () => Application.Current.Shutdown());
            QueuePageValidation();
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentPage))
            QueuePageValidation();
    }

    private void QueuePageValidation()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            try
            {
                PageHost.ApplyTemplate();
                PageHost.UpdateLayout();
            }
            catch (Exception ex)
            {
                var pageName = _viewModel?.CurrentPage?.GetType().Name ?? "Unknown page";
                _viewModel?.ShowNavigationFailure(pageName, ex);
            }
        }));
    }


    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideInteractiveControl(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2)
        {
            MaximizeRestore_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        // Restore a maximized window beneath the pointer before invoking the native caption drag.
        if (WindowState == WindowState.Maximized)
        {
            var pointerInWindow = e.GetPosition(this);
            var pointerPixels = PointToScreen(pointerInWindow);
            var source = PresentationSource.FromVisual(this);
            var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var pointer = fromDevice.Transform(pointerPixels);
            var ratio = ActualWidth <= 0 ? 0.5 : Math.Clamp(pointerInWindow.X / ActualWidth, 0.05, 0.95);
            var restore = RestoreBounds;
            WindowState = WindowState.Normal;
            Width = restore.Width > 0 ? restore.Width : Math.Min(1500, SystemParameters.WorkArea.Width);
            Height = restore.Height > 0 ? restore.Height : Math.Min(900, SystemParameters.WorkArea.Height);
            Left = pointer.X - Width * ratio;
            Top = pointer.Y - Math.Clamp(pointerInWindow.Y, 8, 46);
            var work = SystemParameters.WorkArea;
            Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width));
            Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - 70));
        }

        try
        {
            e.Handled = true;
            ReleaseCapture();
            SendMessage(new WindowInteropHelper(this).Handle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        }
        catch (InvalidOperationException)
        {
            // Ignore pointer-capture changes during a window-state transition.
        }
    }

    private static bool IsInsideInteractiveControl(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is ButtonBase or TextBoxBase or Selector or PasswordBox or RangeBase) return true;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _viewModel?.Settings.MinimizeToTrayEnabled == true && _viewModel.DesktopNotifications.TrayAvailable)
        {
            Hide();
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        if (DataContext is IDisposable disposable) disposable.Dispose();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ReturnToOverview_Click(object sender, RoutedEventArgs e) => _viewModel?.NavigateTo("dashboard");
}
