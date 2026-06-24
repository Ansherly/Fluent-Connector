using Microsoft.UI.Xaml.Controls;
using System;

namespace Fluent_Connector.Views;

public sealed partial class PortForwardingDialog : ContentDialog
{
    /// <summary>
    /// Parsed TCP port forwarding string (e.g. "127.0.0.1:9850-10.10.98.98:13389,...").
    /// </summary>
    public string TcpPortForwarding { get; private set; } = "";

    /// <summary>
    /// Parsed UDP port forwarding string.
    /// </summary>
    public string UdpPortForwarding { get; private set; } = "";

    public PortForwardingDialog(string currentTcp = "", string currentUdp = "")
    {
        this.InitializeComponent();

        // Pre-fill with existing rules
        var text = "";
        if (!string.IsNullOrEmpty(currentTcp))
        {
            foreach (var item in currentTcp.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split('-');
                if (parts.Length == 2)
                    text += $"TCP,{parts[0]},{parts[1]}\n";
            }
        }
        if (!string.IsNullOrEmpty(currentUdp))
        {
            foreach (var item in currentUdp.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split('-');
                if (parts.Length == 2)
                    text += $"UDP,{parts[0]},{parts[1]}\n";
            }
        }

        RuleTextBox.Text = text;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var tcpList = new System.Collections.Generic.List<string>();
        var udpList = new System.Collections.Generic.List<string>();

        var lines = RuleTextBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var parts = line.Trim().Split(',');
            if (parts.Length == 3)
            {
                var protocol = parts[0].Trim().ToUpper();
                var local = parts[1].Trim();
                var remote = parts[2].Trim();

                if (protocol == "TCP")
                    tcpList.Add($"{local}-{remote}");
                else if (protocol == "UDP")
                    udpList.Add($"{local}-{remote}");
            }
        }

        TcpPortForwarding = string.Join(",", tcpList);
        UdpPortForwarding = string.Join(",", udpList);
    }
}
