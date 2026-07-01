using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Windows.Storage;
using System.IO;
using Fluent_Connector.ViewModels;

namespace Fluent_Connector.Pages;

/// <summary>
/// 主页。提供 RVPN (aTrust) 连接控制、日志查看和辅助功能。
/// </summary>
public sealed partial class MainPage : Page
{
    public MainViewModel ViewModel { get; } = new(
        App.SettingsService,
        App.ProxyService,
        App.AtrustService
    );

    public MainPage()
    {
        this.InitializeComponent();

        // 版本信息
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version: {ver?.ToString() ?? "1.0.0"}\n{Environment.OSVersion}";

        // 日志自动滚动
        ViewModel.LogEntries.CollectionChanged += (_, _) =>
        {
            if (LogListView != null && LogListView.Items.Count > 0)
            {
                if (DispatcherQueue.HasThreadAccess)
                    LogListView.ScrollIntoView(LogListView.Items[^1]);
                else
                    DispatcherQueue.TryEnqueue(() =>
                        LogListView.ScrollIntoView(LogListView.Items[^1]));
            }
        };

        // 更新按钮文本
        ViewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ViewModel.ConnectButtonText):
                    ConnectButton.Content = ViewModel.ConnectButtonText;
                    break;
                case nameof(ViewModel.ProxyButtonText):
                    ProxyButton.Content = ViewModel.ProxyButtonText;
                    break;
                case nameof(ViewModel.IsConnected):
                    UpdateStatusBar();
                    break;
                case nameof(ViewModel.StatusText):
                    UpdateStatusBar();
                    break;
            }
        };

        // 需要图形验证码时弹出 CaptchaDialog
        ViewModel.CaptchaRequested += async (imageData, tcs) =>
        {
            try
            {
                var dialog = new Views.CaptchaDialog(imageData);
                dialog.XamlRoot = XamlRoot;
                var result = await dialog.ShowAsync();
                tcs.TrySetResult(result == ContentDialogResult.Primary && dialog.ResultJson != null
                    ? dialog.ResultJson : "");
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        };

        // 需要短信验证码时弹出输入框
        ViewModel.SmsCodeRequested += tcs =>
        {
            var textBox = new TextBox
            {
                PlaceholderText = "请输入短信验证码",
                Margin = new Thickness(0, 8, 0, 0)
            };
            var dialog = new ContentDialog
            {
                Title = "短信验证码",
                Content = textBox,
                PrimaryButtonText = "确定",
                CloseButtonText = "取消",
                XamlRoot = XamlRoot
            };

            dialog.ShowAsync().AsTask().ContinueWith(t =>
            {
                tcs.TrySetResult(t.Result == ContentDialogResult.Primary ? textBox.Text : "");
            }, TaskContinuationOptions.ExecuteSynchronously);
        };

        // 网络诊断结果对话框
        ViewModel.DiagnosisCompleted += (_, result) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var dialog = new Views.DiagnosisResultDialog(result);
                dialog.XamlRoot = XamlRoot;
                await dialog.ShowAsync();
            });
        };

        // 更新可用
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
                            new TextBlock { Text = $"当前版本: {info.CurrentVersion}", FontSize = 13 },
                            new TextBlock { Text = $"最新版本: {info.LatestVersion}", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                            new TextBlock { Text = info.ReleaseNotes, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8, MaxHeight = 120 },
                        }
                    },
                    PrimaryButtonText = "下载",
                    CloseButtonText = "忽略",
                    XamlRoot = XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    var uri = new Uri(info.DownloadUrl);
                    await Windows.System.Launcher.LaunchUriAsync(uri);
                }
            });
        };

        // 关于对话框
        ViewModel.AboutRequested += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                var dialog = new Views.AboutDialog();
                dialog.XamlRoot = XamlRoot;
                await dialog.ShowAsync();
            });
        };

        // 初始日志
        ViewModel.AppendLog($"Fluent Connector v{ver?.ToString() ?? "1.0.0"}", false);
        ViewModel.AppendLog($"OS: {Environment.OSVersion}", false);

        UpdateStatusBar();
    }

    // ===== 按钮事件 =====

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        _ = ViewModel.ToggleConnectionCommand.ExecuteAsync(null);
    }

    private void ProxyButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleProxyCommand.Execute(null);
    }

    private void DiagnosisButton_Click(object sender, RoutedEventArgs e)
    {
        _ = ViewModel.RunNetworkDiagnosisCommand.ExecuteAsync(null);
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        _ = ViewModel.CheckForUpdatesCommand.ExecuteAsync(null);
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowAboutCommand.Execute(null);
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearLogCommand.Execute(null);
    }

    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        var text = string.Join("\n", ViewModel.LogEntries);
        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
        pkg.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        CopyLogButton.Content = "已复制";
        _ = Task.Delay(2000).ContinueWith(_ =>
        {
            DispatcherQueue.TryEnqueue(() => CopyLogButton.Content = "复制日志");
        });
    }

    // ===== 日志导出 =====

    private async void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeChoices.Add("日志文件", new[] { ".log" });
        picker.SuggestedFileName = $"log_{DateTime.Now:yyyyMMdd_HHmmss}.log";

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
                ViewModel.AppendLog($"导出日志失败: {ex.Message}");
            }
        }
    }

    // ===== 辅助方法 =====

    private void UpdateStatusBar()
    {
        var status = ViewModel.StatusText;
        StatusInfoBar.Title = string.IsNullOrEmpty(status) || status == "未连接"
            ? "就绪"
            : status;
        StatusInfoBar.Severity = ViewModel.IsConnected
            ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success
            : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational;
    }

    private async Task<string?> ShowSmsCodeDialog()
    {
        var textBox = new TextBox
        {
            PlaceholderText = "请输入短信验证码",
            Margin = new Thickness(0, 8, 0, 0)
        };

        var dialog = new ContentDialog
        {
            Title = "短信验证码",
            Content = textBox,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? textBox.Text : null;
    }
}
