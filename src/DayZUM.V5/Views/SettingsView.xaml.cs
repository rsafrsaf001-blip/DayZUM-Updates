using System.Windows;
using System.Windows.Controls;
using DayZUM.V5.ViewModels;

namespace DayZUM.V5.Views;
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SettingsPageViewModel oldViewModel) oldViewModel.RconPasswordSaved -= OnRconPasswordSaved;
        if (e.NewValue is SettingsPageViewModel newViewModel) newViewModel.RconPasswordSaved += OnRconPasswordSaved;
    }

    private void OnRconPasswordSaved(object? sender, EventArgs e) => RconPasswordBox.Clear();

    private void RconPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel viewModel)
            viewModel.SetRconPassword(RconPasswordBox.Password);
    }
}
