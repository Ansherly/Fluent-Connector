using System;
using System.Text;

namespace Fluent_Connector.Helpers;

/// <summary>
/// Handles console output encoding conversion between GBK and UTF-8.
/// </summary>
public static class ConsoleEncoding
{
    private static string _detectedEncoding = "GBK";

    /// <summary>
    /// Converts console output byte array to string, auto-detecting encoding.
    /// </summary>
    public static string ToString(byte[] data)
    {
        if (data == null || data.Length == 0)
            return "";

        // Try GBK first
        try
        {
            Encoding gbk = Encoding.GetEncoding("GBK");
            var gbkStr = gbk.GetString(data);
            if (gbk.GetBytes(gbkStr).AsSpan().SequenceEqual(data.AsSpan()))
            {
                _detectedEncoding = "GBK";
                return gbkStr;
            }
        }
        catch { }

        // Try UTF-8
        try
        {
            var utf8Str = Encoding.UTF8.GetString(data);
            if (Encoding.UTF8.GetBytes(utf8Str).AsSpan().SequenceEqual(data.AsSpan()))
            {
                _detectedEncoding = "UTF-8";
                return utf8Str;
            }
        }
        catch { }

        // Fallback
        return Encoding.Default.GetString(data);
    }

    /// <summary>
    /// Converts a string to byte array in the detected console encoding.
    /// </summary>
    public static byte[] GetBytes(string str)
    {
        try
        {
            var enc = Encoding.GetEncoding(_detectedEncoding);
            return enc.GetBytes(str);
        }
        catch
        {
            return Encoding.UTF8.GetBytes(str);
        }
    }
}
