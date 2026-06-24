using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;
using Fluent_Connector.Views;
using Fluent_Connector.ViewModels;

namespace Fluent_Connector.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = new(App.SettingsService);

    public SettingsPage()
    {
        this.InitializeComponent();
    }

    private void OnSelectorBarSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var selected = sender.SelectedItem;
        var index = selected != null ? sender.Items.IndexOf(selected) : 0;
        GeneralSection.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        RvpnSection.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        L2tpSection.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        WebLoginSection.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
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

    private async void PortForwardingButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Views.PortForwardingDialog(
            ViewModel.TcpPortForwarding,
            ViewModel.UdpPortForwarding);
        dialog.XamlRoot = this.XamlRoot;

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.TcpPortForwarding = dialog.TcpPortForwarding;
            ViewModel.UdpPortForwarding = dialog.UdpPortForwarding;
        }
    }
}
