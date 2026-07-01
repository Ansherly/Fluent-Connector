using System;
using System.Security.Cryptography;
using System.Text;

namespace FluentConnector.Atrust.Auth;

/// <summary>
/// 加密工具类：RSA PKCS1v15、HMAC-SHA256 等。
/// 参考 Go 源码 client/atrust/auth/psw.go。
/// </summary>
public static class CryptoHelper
{
    /// <summary>
    /// RSA PKCS1v15 加密。
    /// 使用服务端下发的公钥（hex 编码 N 和 E）加密 password_antiReplayRand 消息。
    /// 参考 Go 源码 psw.go pswImpl()。
    /// </summary>
    /// <param name="plaintext">待加密明文。</param>
    /// <param name="hexModulus">公钥模数 N（十六进制字符串）。</param>
    /// <param name="hexExponent">公钥指数 E（十进制字符串）。</param>
    /// <returns>加密后的 hex 编码密文。</returns>
    public static string RsaEncryptPkcs1V15(string plaintext, string hexModulus, string hexExponent)
    {
        // 解析公钥参数
        // hexModulus 本身就是大端序（big-endian），直接转字节数组
        var modulusBytes = Convert.FromHexString(hexModulus);
        var e = int.Parse(hexExponent);

        // RSAParameters 要求 Modulus 和 Exponent 均为大端序（big-endian）
        // 参考 Go 源码: math/big.Int 原生使用大端序，直接传给 rsa.PublicKey
        var rsaParams = new RSAParameters
        {
            Modulus = modulusBytes,
            Exponent = ExponentToBigEndian(e)
        };

        using var rsa = RSA.Create();
        rsa.ImportParameters(rsaParams);

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = rsa.Encrypt(plainBytes, RSAEncryptionPadding.Pkcs1);

        return Convert.ToHexString(cipherBytes).ToLowerInvariant();
    }

    /// <summary>
    /// 将 int 指数转换为 RSAParameters 所需的大端序字节数组。
    /// 去除前导零但至少保留一个字节。
    /// </summary>
    private static byte[] ExponentToBigEndian(int exponent)
    {
        // Big-endian 4字节
        var bytes = new byte[4];
        bytes[0] = (byte)((exponent >> 24) & 0xFF);
        bytes[1] = (byte)((exponent >> 16) & 0xFF);
        bytes[2] = (byte)((exponent >> 8) & 0xFF);
        bytes[3] = (byte)(exponent & 0xFF);

        // 去除前导零（保留至少一个字节）
        int leadingZeros = 0;
        while (leadingZeros < bytes.Length - 1 && bytes[leadingZeros] == 0)
            leadingZeros++;

        return leadingZeros > 0 ? bytes[leadingZeros..] : bytes;
    }

    /// <summary>
    /// 计算 HMAC-SHA256 并返回大写 hex 编码字符串。
    /// 用于隧道认证中的 xRequestSig 计算。
    /// 参考 Go 源码 tcptunnel.go calcXRequestSig()。
    /// </summary>
    public static string HmacSha256Hex(string key, string data)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var dataBytes = Encoding.UTF8.GetBytes(data);

        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(dataBytes);
        return Convert.ToHexString(hash).ToUpperInvariant();
    }

    /// <summary>
    /// 计算字符串的 MD5 并返回大写 hex 编码。
    /// 用于生成 connectionId。
    /// </summary>
    public static string Md5Hex(string input)
    {
        var inputBytes = Encoding.UTF8.GetBytes(input);
        using var md5 = MD5.Create();
        var hash = md5.ComputeHash(inputBytes);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// 生成指定长度的随机十六进制字符串。
    /// </summary>
    public static string RandomHex(int length)
    {
        var bytes = RandomNumberGenerator.GetBytes(length);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// 生成设备 ID（32 位随机十六进制字符串）。
    /// </summary>
    public static string GenerateDeviceId() => RandomHex(16);
}
