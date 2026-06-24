using Microsoft.UI.Xaml.Controls;
using System;
using System.Reflection;

namespace Fluent_Connector.Views;

public sealed partial class AboutDialog : ContentDialog
{
    public AboutDialog()
    {
        InitializeComponent();

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {ver?.ToString() ?? "1.0.0"}";
        OsText.Text = $"OS: {Environment.OSVersion}";
    }
}
