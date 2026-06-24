using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.Storage;
using System.IO;
using Windows.System;
using Fluent_Connector.ViewModels;

namespace Fluent_Connector.Pages;

public sealed partial class MainPage : Page
{
    public MainViewModel ViewModel { get; } = new(
        App.SettingsService,
        App.ZjuConnectService,
        App.WebLoginService,
        App.L2tpService,
        App.ProxyService,
        App.NetworkDetectorService
    );

    public MainPage()
    {
        this.InitializeComponent();

        // Init version text
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version: {ver?.ToString() ?? "1.0.0"}\n{Environment.OSVersion}";

        // Scroll log to bottom when new entries added
        ViewModel.LogEntries.CollectionChanged += (_, _) =>
        {
            if (LogListView != null && LogListView.Items.Count > 0)
            {
                // AppendLog now dispatches to UI thread, but be safe
                if (DispatcherQueue.HasThreadAccess)
                    LogListView.ScrollIntoView(LogListView.Items[^1]);
                else
                    DispatcherQueue.TryEnqueue(() =>
                        LogListView.ScrollIntoView(LogListView.Items[^1]));
            }
        };

        // Update InfoBar when connected state changes
        ViewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ViewModel.IsConnected):
                    UpdateStatusBar();
                    break;
                case nameof(ViewModel.ConnectButtonText):
                    ConnectButton.Content = ViewModel.ConnectButtonText;
                    break;
                case nameof(ViewModel.ProxyButtonText):
                    ProxyButton.Content = ViewModel.ProxyButtonText;
                    break;
                case nameof(ViewModel.ShowInterfaceSelector):
                    InterfaceComboBox.Visibility = ViewModel.ShowInterfaceSelector ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(ViewModel.ShowTunOption):
                    TunModeCheckBox.Visibility = ViewModel.ShowTunOption ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(ViewModel.StatusText):
                    UpdateStatusBar();
                    break;
            }

            if (e.PropertyName == nameof(ViewModel.ShowInterfaceSelector) && ViewModel.ShowInterfaceSelector)
            {
                RefreshInterfaces();
            }
        };

        // Wire up dialog requests
        // All these events can fire from background threads (process output callbacks),
        // so we dispatch to the UI thread before creating any ContentDialog.
        ViewModel.SmsCodeRequested += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var code = await ShowSmsCodeDialog();
                if (!string.IsNullOrEmpty(code))
                    ViewModel.SendRvnInput(code);
            });
        };

        ViewModel.GraphCheckCodeRequested += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var data = await ReadGraphCodeFileAsync();
                if (data != null)
                {
                    var dialog = new Views.CaptchaDialog(data);
                    dialog.XamlRoot = XamlRoot;
                    var result = await dialog.ShowAsync();
                    if (result == ContentDialogResult.Primary && dialog.ResultJson != null)
                        ViewModel.SendRvnInput(dialog.ResultJson);
                }
            });
        };

        ViewModel.RandCodeRequested += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var data = await ReadGraphCodeFileAsync();
                if (data != null)
                {
                    var dialog = new Views.RandCodeDialog(data);
                    dialog.XamlRoot = XamlRoot;
                    var result = await dialog.ShowAsync();
                    if (result == ContentDialogResult.Primary && dialog.Code != null)
                        ViewModel.SendRvnInput(dialog.Code);
                }
            });
        };

        // Wire up Phase 5 events (also fire from background threads)
        ViewModel.DiagnosisCompleted += (_, result) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var dialog = new Views.DiagnosisResultDialog(result);
                dialog.XamlRoot = XamlRoot;
                await dialog.ShowAsync();
            });
        };

        ViewModel.UpdateAvailable += (_, info) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var dialog = new ContentDialog
                {
                    Title = "发现新版本",
                    Content = new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            new TextBlock { Text = $"当前版本：{info.CurrentVersion}", FontSize = 13 },
                            new TextBlock { Text = $"最新版本：{info.LatestVersion}", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                            new TextBlock { Text = info.ReleaseNotes, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8, MaxHeight = 120 },
                        }
                    },
                    PrimaryButtonText = "下载",
                    CloseButtonText = "忽略",
                    XamlRoot = XamlRoot
                };
                var result = await dialog.ShowAsync();
                if (result == ContentDialogResult.Primary)
                {
                    var uri = new Uri(info.DownloadUrl);
                    await Windows.System.Launcher.LaunchUriAsync(uri);
                }
            });
        };

        ViewModel.AboutRequested += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var dialog = new Views.AboutDialog();
                dialog.XamlRoot = XamlRoot;
                await dialog.ShowAsync();
            });
        };

        // Initial log
        ViewModel.AppendLog($"Fluent Connector v{ver?.ToString() ?? "1.0.0"}", showTime: false);
        ViewModel.AppendLog($"OS: {Environment.OSVersion}", showTime: false);

        // Set initial mode to match UI
        UpdateStatusBar();
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleConnectionCommand.Execute(null);
    }

    private void ProxyButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleProxyCommand.Execute(null);
    }

    private void DiagnosisButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.RunNetworkDiagnosisCommand.Execute(null);
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CheckForUpdatesCommand.Execute(null);
    }

    private void AddRouteButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.AddStaticRouteCommand.Execute(null);
    }

    private void DelRouteButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.DeleteStaticRoutesCommand.Execute(null);
    }

    private void CreateL2tpButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CreateL2tpEntryCommand.Execute(null);
    }

    private async void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowAboutCommand.Execute(null);
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearLogCommand.Execute(null);
    }

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeComboBox.SelectedItem is ComboBoxItem item)
        {
            ViewModel.SelectedMode = (item.Tag?.ToString()) switch
            {
                "RVPN" => Models.ConnectionMode.RVPN,
                "WebLogin" => Models.ConnectionMode.WebLogin,
                "L2TP" => Models.ConnectionMode.L2TP,
                _ => Models.ConnectionMode.RVPN
            };
        }
    }

    private void RefreshInterfaces()
    {
        InterfaceComboBox.Items.Clear();
        InterfaceComboBox.Items.Add(new ComboBoxItem { Content = "默认", Tag = "" });

        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Ethernet &&
                ni.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211) continue;
            var ipProps = ni.GetIPProperties();
            var ip = ipProps.UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            if (ip != null)
            {
                InterfaceComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"{ni.Name} ({ip.Address})",
                    Tag = ip.Address.ToString()
                });
            }
        }

        InterfaceComboBox.SelectedIndex = 0;
    }

    private async void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeChoices.Add("日志文件", new[] { ".log" });
        picker.SuggestedFileName = $"log_{DateTime.Now:yyyyMMdd_HHmmss}.log";

        // WinUI 3 requires a window handle
        if (App.MainAppWindow != null)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        }

        var file = await picker.PickSaveFileAsync();
        if (file != null)
        {
            try
            {
                using var stream = await file.OpenStreamForWriteAsync();
                using var writer = new StreamWriter(stream);
                foreach (var line in ViewModel.LogEntries)
                    await writer.WriteLineAsync(line);
            }
            catch (Exception ex)
            {
                ViewModel.AppendLog($"导出日志失败：{ex.Message}");
            }
        }
    }

    private void UpdateStatusBar()
    {
        StatusInfoBar.Title = ViewModel.IsConnected ? "已连接" : "未连接";
        StatusInfoBar.Severity = ViewModel.IsConnected
            ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success
            : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational;
    }

    private async System.Threading.Tasks.Task<string?> ShowSmsCodeDialog()
    {
        var dialog = new ContentDialog
        {
            Title = "短信验证码",
            Content = new TextBox
            {
                PlaceholderText = "请输入短信验证码",
                Margin = new Thickness(0, 8, 0, 0)
            },
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            XamlRoot = this.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && dialog.Content is TextBox tb)
            return tb.Text;

        return null;
    }

    private async System.Threading.Tasks.Task<byte[]?> ReadGraphCodeFileAsync()
    {
        try
        {
            var configPath = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
            var filePath = System.IO.Path.Combine(configPath, "graph_code.jpg");
            if (System.IO.File.Exists(filePath))
            {
                return await System.IO.File.ReadAllBytesAsync(filePath);
            }
        }
        catch { }
        return null;
    }
}
