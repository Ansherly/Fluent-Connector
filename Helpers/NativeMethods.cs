using System;
using System.Runtime.InteropServices;

namespace Fluent_Connector.Helpers;

/// <summary>
/// P/Invoke declarations for Windows system APIs used by the application.
/// </summary>
internal static class NativeMethods
{
    // --- WinINET Proxy API ---
    private const int INTERNET_OPTION_PER_CONNECTION_OPTION = 75;
    private const int INTERNET_PER_CONN_FLAGS = 1;
    private const int INTERNET_PER_CONN_PROXY_SERVER = 2;
    private const int INTERNET_PER_CONN_PROXY_BYPASS = 3;
    private const int PROXY_TYPE_DIRECT = 1;
    private const int PROXY_TYPE_PROXY = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct INTERNET_PER_CONN_OPTION
    {
        public int dwOption;
        public ValueUnion Value;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    private struct ValueUnion
    {
        [FieldOffset(0)] public int dwValue;
        [FieldOffset(0)] public IntPtr pszValue;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct INTERNET_PER_CONN_OPTION_LIST
    {
        public int dwSize;
        public IntPtr pszConnection;
        public int dwOptionCount;
        public int dwOptionError;
        public IntPtr pOptions;
    }

    [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool InternetSetOption(
        IntPtr hInternet,
        int dwOption,
        IntPtr lpBuffer,
        int dwBufferLength);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RasEnumEntries(
        IntPtr reserved,
        IntPtr lpszPhonebook,
        IntPtr lprasentryname,
        ref int lpcb,
        ref int lpcEntries);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RASENTRYNAME
    {
        public int dwSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
        public string szEntryName;
        public int dwFlags;
        public string szPhonebookPath;
    }

    // --- ICMP API ---
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern IntPtr IcmpCreateFile();

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int IcmpSendEcho(
        IntPtr IcmpHandle,
        uint DestinationAddress,
        IntPtr RequestData,
        short RequestSize,
        IntPtr RequestOptions,
        IntPtr ReplyBuffer,
        int ReplySize,
        int Timeout);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern bool IcmpCloseHandle(IntPtr IcmpHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct ICMP_ECHO_REPLY
    {
        public uint Address;
        public uint Status;
        public int RoundTripTime;
        public short DataSize;
        public short Reserved;
        public IntPtr Data;
        public IP_OPTION_INFORMATION Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IP_OPTION_INFORMATION
    {
        public byte Ttl;
        public byte Tos;
        public byte Flags;
        public byte OptionsSize;
        public IntPtr OptionsData;
    }

    private const uint IP_SUCCESS = 0;
    private const int ERROR_BUFFER_TOO_SMALL = 603;

    /// <summary>
    /// Sets or clears the system-wide proxy configuration.
    /// </summary>
    public static void SetProxyForAllConnections(string proxyServer, string bypass)
    {
        var options = new[] { new INTERNET_PER_CONN_OPTION(), new INTERNET_PER_CONN_OPTION(), new INTERNET_PER_CONN_OPTION() };
        var optionSize = Marshal.SizeOf<INTERNET_PER_CONN_OPTION>();

        options[0].dwOption = INTERNET_PER_CONN_FLAGS;
        options[0].Value = new ValueUnion { dwValue = string.IsNullOrEmpty(proxyServer) ? PROXY_TYPE_DIRECT : PROXY_TYPE_DIRECT | PROXY_TYPE_PROXY };

        options[1].dwOption = INTERNET_PER_CONN_PROXY_SERVER;
        var proxyServerPtr = Marshal.StringToHGlobalUni(proxyServer);
        options[1].Value = new ValueUnion { pszValue = proxyServerPtr };

        options[2].dwOption = INTERNET_PER_CONN_PROXY_BYPASS;
        var bypassPtr = Marshal.StringToHGlobalUni(bypass);
        options[2].Value = new ValueUnion { pszValue = bypassPtr };

        var optionsPtr = Marshal.AllocHGlobal(optionSize * 3);
        for (int i = 0; i < 3; i++)
            Marshal.StructureToPtr(options[i], optionsPtr + i * optionSize, false);

        var list = new INTERNET_PER_CONN_OPTION_LIST
        {
            dwSize = Marshal.SizeOf<INTERNET_PER_CONN_OPTION_LIST>(),
            pszConnection = IntPtr.Zero,
            dwOptionCount = 3,
            dwOptionError = 0,
            pOptions = optionsPtr
        };

        var listPtr = Marshal.AllocHGlobal(Marshal.SizeOf(list));
        Marshal.StructureToPtr(list, listPtr, false);

        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_PER_CONNECTION_OPTION, listPtr, Marshal.SizeOf(list));

        // Apply to all RAS connections
        var cb = 0;
        var entries = 0;
        var result = RasEnumEntries(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref cb, ref entries);

        if (result == ERROR_BUFFER_TOO_SMALL && entries > 0)
        {
            var entrySize = Marshal.SizeOf<RASENTRYNAME>();
            var buffer = Marshal.AllocHGlobal(cb);
            Marshal.WriteInt32(buffer, entrySize);
            result = RasEnumEntries(IntPtr.Zero, IntPtr.Zero, buffer, ref cb, ref entries);

            if (result == 0)
            {
                for (int i = 0; i < entries; i++)
                {
                    var entry = Marshal.PtrToStructure<RASENTRYNAME>(buffer + i * entrySize);
                    list.pszConnection = Marshal.StringToHGlobalUni(entry.szEntryName);
                    Marshal.StructureToPtr(list, listPtr, false);
                    InternetSetOption(IntPtr.Zero, INTERNET_OPTION_PER_CONNECTION_OPTION, listPtr, Marshal.SizeOf(list));
                    Marshal.FreeHGlobal(list.pszConnection);
                }
            }
            Marshal.FreeHGlobal(buffer);
        }

        Marshal.FreeHGlobal(listPtr);
        Marshal.FreeHGlobal(optionsPtr);
        Marshal.FreeHGlobal(proxyServerPtr);
        Marshal.FreeHGlobal(bypassPtr);
    }

    /// <summary>
    /// Sends an ICMP echo request (ping) to the specified IPv4 address.
    /// </summary>
    public static bool SendIcmpEcho(uint destinationIpv4, int timeoutMs = 1000)
    {
        var handle = IcmpCreateFile();
        if (handle == IntPtr.Zero)
            return false;

        var sendData = System.Text.Encoding.ASCII.GetBytes("abcdefghijklmnopqrstuvwabcdefghi");
        var dataPtr = Marshal.AllocHGlobal(sendData.Length);
        Marshal.Copy(sendData, 0, dataPtr, sendData.Length);

        var replySize = Marshal.SizeOf<ICMP_ECHO_REPLY>() + sendData.Length + 8;
        var replyPtr = Marshal.AllocHGlobal(replySize);

        var result = IcmpSendEcho(handle, destinationIpv4, dataPtr, (short)sendData.Length,
            IntPtr.Zero, replyPtr, replySize, timeoutMs);

        IcmpCloseHandle(handle);
        Marshal.FreeHGlobal(dataPtr);

        if (result == 0)
        {
            Marshal.FreeHGlobal(replyPtr);
            return false;
        }

        var reply = Marshal.PtrToStructure<ICMP_ECHO_REPLY>(replyPtr);
        Marshal.FreeHGlobal(replyPtr);
        return reply.Status == IP_SUCCESS;
    }

    // --- Shell Execute (Admin) ---
    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr ShellExecute(
        IntPtr hwnd,
        string lpOperation,
        string lpFile,
        string lpParameters,
        string lpDirectory,
        int nShowCmd);

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    /// <summary>
    /// Runs a command with administrator privileges (UAC prompt).
    /// Returns true if the process was started successfully.
    /// </summary>
    public static bool RunAsAdmin(string file, string args)
    {
        var result = ShellExecute(IntPtr.Zero, "runas", file, args, "", SW_HIDE);
        return result.ToInt64() > 32;
    }
}
