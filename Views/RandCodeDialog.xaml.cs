using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using Windows.Storage.Streams;

namespace Fluent_Connector.Views;

public sealed partial class RandCodeDialog : ContentDialog
{
    /// <summary>
    /// Returns the verification code text entered by the user.
    /// </summary>
    public string? Code { get; private set; }

    public RandCodeDialog(byte[] imageData)
    {
        this.InitializeComponent();

        // Load image
        using var ms = new InMemoryRandomAccessStream();
        ms.AsStream().Write(imageData, 0, imageData.Length);
        ms.Seek(0);

        var bitmap = new BitmapImage();
        bitmap.SetSource(ms);
        CaptchaImage.Source = bitmap;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        Code = CodeTextBox.Text;
    }
}
