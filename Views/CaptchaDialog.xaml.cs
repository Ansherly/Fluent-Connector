using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace Fluent_Connector.Views;

public sealed partial class CaptchaDialog : ContentDialog
{
    private readonly List<Point> _clickPoints = new();
    private int _origWidth;
    private int _origHeight;
    private double _scaleX = 1.0;
    private double _scaleY = 1.0;
    private double _displayWidth;
    private double _displayHeight;

    /// <summary>
    /// Returns the JSON string with click coordinates for the captcha.
    /// </summary>
    public string? ResultJson { get; private set; }

    public CaptchaDialog(byte[] imageData)
    {
        this.InitializeComponent();

        LoadImage(imageData);
    }

    private void LoadImage(byte[] imageData)
    {
        using var ms = new MemoryStream(imageData);
        using var ras = ms.AsRandomAccessStream();

        var bitmap = new BitmapImage();
        bitmap.SetSource(ras);

        _origWidth = bitmap.PixelWidth;
        _origHeight = bitmap.PixelHeight;

        // Calculate display size maintaining aspect ratio
        const double maxWidth = 800;
        const double maxHeight = 400;
        double ratio = Math.Min(maxWidth / _origWidth, maxHeight / _origHeight);
        _displayWidth = _origWidth * ratio;
        _displayHeight = _origHeight * ratio;

        _scaleX = _origWidth / _displayWidth;
        _scaleY = _origHeight / _displayHeight;

        CaptchaImage.Source = bitmap;
        CaptchaImage.Width = _displayWidth;
        CaptchaImage.Height = _displayHeight;

        MarkerCanvas.Width = _displayWidth;
        MarkerCanvas.Height = _displayHeight;
    }

    private void MarkerCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(MarkerCanvas).Position;

        // Convert display coordinates back to original image coordinates
        int origX = (int)(pos.X * _scaleX);
        int origY = (int)(pos.Y * _scaleY);
        _clickPoints.Add(new Point(origX, origY));

        // Draw a red dot on the canvas
        var ellipse = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = new SolidColorBrush(Microsoft.UI.Colors.Red),
            Opacity = 0.8,
            Tag = _clickPoints.Count
        };

        Canvas.SetLeft(ellipse, pos.X - 6);
        Canvas.SetTop(ellipse, pos.Y - 6);
        MarkerCanvas.Children.Add(ellipse);

        // Add click number label
        var label = new TextBlock
        {
            Text = _clickPoints.Count.ToString(),
            FontSize = 10,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Canvas.SetLeft(label, pos.X - 4);
        Canvas.SetTop(label, pos.Y - 6);
        MarkerCanvas.Children.Add(label);

        ClickCountText.Text = $"点击图片上的文字（已点击：{_clickPoints.Count}）";
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var coordinates = new List<List<int>>();
        foreach (var pt in _clickPoints)
        {
            coordinates.Add(new List<int> { (int)pt.X, (int)pt.Y });
        }

        var result = new Dictionary<string, object>
        {
            ["coordinates"] = coordinates,
            ["width"] = _origWidth,
            ["height"] = _origHeight
        };

        ResultJson = JsonSerializer.Serialize(result);
    }
}
