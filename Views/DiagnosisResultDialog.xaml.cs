using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using Windows.Storage.Streams;
using QRCoder;

namespace Fluent_Connector.Views;

/// <summary>
/// 网络诊断结果对话框，显示诊断信息并支持 QR 码导出。
/// </summary>
public sealed partial class DiagnosisResultDialog : ContentDialog
{
    private readonly string _resultText;

    public DiagnosisResultDialog(string resultText)
    {
        InitializeComponent();
        _resultText = resultText;
        RawText.Text = resultText;

        var lines = resultText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var items = new List<ResultItem>();
        foreach (var line in lines)
        {
            if (line.Contains("正常") || line.Contains("成功"))
                items.Add(new ResultItem("✅", line));
            else if (line.Contains("异常") || line.Contains("失败") || line.Contains("不可用"))
                items.Add(new ResultItem("❌", line));
            else
                items.Add(new ResultItem("ℹ️", line));
        }
        ResultList.ItemsSource = items;
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
        pkg.SetText(_resultText);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        CopyButton.Content = "已复制";
    }

    private void GenerateQrButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var qrGen = new QRCodeGenerator();
            var qrData = qrGen.CreateQrCode(_resultText, QRCodeGenerator.ECCLevel.Q);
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
