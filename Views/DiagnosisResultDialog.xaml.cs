using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Windows.Storage.Streams;
using Fluent_Connector.Models;
using QRCoder;

namespace Fluent_Connector.Views;

public sealed partial class DiagnosisResultDialog : ContentDialog
{
    private readonly NetworkDetectResult _result;
    private readonly string _rawText;

    public DiagnosisResultDialog(NetworkDetectResult result)
    {
        InitializeComponent();

        _result = result;
        _rawText = FormatRawText(result);
        RawText.Text = _rawText;

        var items = new List<ResultItem>
        {
            new(StatusIcon(result.IsDefaultDnsAvailable), $"默认 DNS 解析：{(result.IsDefaultDnsAvailable ? "正常" : "失败")}"),
            new(StatusIcon(result.IsZjuNet), $"ZJU 网络：{(result.IsZjuNet ? "已连接" : "未连接")}"),
            new(StatusIcon(result.IsZjuDnsCorrect), $"ZJU 内网 DNS：{(result.IsZjuDnsCorrect ? "正常" : "异常")}"),
        };

        if (result.IsZjuWlan)
            items.Add(new ResultItem("📶", "ZJUWLAN：已连接"));
        if (result.IsZjuWlanSecure)
            items.Add(new ResultItem("📶", "ZJUWLAN-Secure：已连接"));
        if (result.IsZjuLan)
            items.Add(new ResultItem("🔌", $"ZJU 有线网：已连接 (网关 {result.ZjuLanGateway})"));
        if (!result.IsZjuWlan && !result.IsZjuWlanSecure && !result.IsZjuLan)
            items.Add(new ResultItem("❌", "ZJU 无线/有线：未检测到"));

        items.Add(new(StatusIcon(result.IsInternetAvailable), $"互联网连接：{(result.IsInternetAvailable ? "正常" : "不可用")}"));
        items.Add(new(result.IsProxyEnabled ? "⚠️" : "✅", $"系统代理：{(result.IsProxyEnabled ? "已启用" : "未启用")}"));

        // Summary verdict
        var allOk = result.IsDefaultDnsAvailable && result.IsZjuNet && result.IsInternetAvailable;
        items.Add(new(allOk ? "✅" : "⚠️", allOk
            ? "网络环境正常，可以连接 VPN"
            : "部分检测项异常，可能影响 VPN 连接"));

        ResultList.ItemsSource = items;
    }

    private static string StatusIcon(bool ok) => ok ? "✅" : "❌";

    private static string FormatRawText(NetworkDetectResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Fluent Connector 网络诊断报告 ===");
        sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"系统：{Environment.OSVersion}");
        sb.AppendLine();
        sb.AppendLine($"默认 DNS 解析：{(r.IsDefaultDnsAvailable ? "正常" : "失败")}");
        sb.AppendLine($"ZJU 校园网：{(r.IsZjuNet ? "是" : "否")}");
        sb.AppendLine($"ZJU 内网 DNS：{(r.IsZjuDnsCorrect ? "正常" : "异常")}");
        sb.AppendLine($"ZJUWLAN：{(r.IsZjuWlan ? "是" : "否")}");
        sb.AppendLine($"ZJUWLAN-Secure：{(r.IsZjuWlanSecure ? "是" : "否")}");
        sb.AppendLine($"ZJU 有线网：{(r.IsZjuLan ? $"是 (网关 {r.ZjuLanGateway})" : "否")}");
        sb.AppendLine($"互联网连接：{(r.IsInternetAvailable ? "正常" : "不可用")}");
        sb.AppendLine($"系统代理：{(r.IsProxyEnabled ? "已启用" : "未启用")}");
        return sb.ToString();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
        pkg.SetText(_rawText);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        CopyButton.Content = "已复制";
    }

    private void GenerateQrButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var qrGen = new QRCodeGenerator();
            var qrData = qrGen.CreateQrCode(_rawText, QRCodeGenerator.ECCLevel.Q);
            using var bitmap = new PngByteQRCode(qrData);

            var bytes = bitmap.GetGraphic(4, [0, 0, 0, 255], [255, 255, 255, 255]);

            var image = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            using var ras = ms.AsRandomAccessStream();
            image.SetSource(ras);

            QrImage.Source = image;
            QrBorder.Visibility = Visibility.Visible;
            GenerateQrButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            GenerateQrButton.Content = $"生成失败: {ex.Message}";
        }
    }
}

internal record ResultItem(string Icon, string Text);
