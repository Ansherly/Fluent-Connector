using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Fluent_Connector.ViewModels;

namespace Fluent_Connector.Pages;

/// <summary>
/// 设置页面。当前仅包含 RVPN (aTrust) 模式相关设置。
/// </summary>
public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = new(App.SettingsService);

    public SettingsPage()
    {
        this.InitializeComponent();
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SaveSettingsCommand.Execute(null);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
            Frame.GoBack();
    }
}
