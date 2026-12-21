using System.Security.Cryptography;
using System.Text;

namespace WebVpnHome.Core;

/// <summary>
/// wengine host token used in the VLESS WebSocket path:
/// lowercase hex(key) + lowercase hex(AES-128-CFB(host, key, iv=key)), key = "wrdvpnisthebest!".
/// CFB is the full-block (CFB128) variant with no padding, matching Java "AES/CFB/NoPadding".
/// </summary>
public static class WebVpnHostToken
{
    public static string Compute(string? host)
    {
        var key = Encoding.UTF8.GetBytes(WebVpnConstants.HostTokenKey);
        var plain = Encoding.UTF8.GetBytes(host ?? "");
        var encrypted = AesCfb128(key, key, plain);
        return HexLower(key) + HexLower(encrypted);
    }

    private static string HexLower(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    private static byte[] AesCfb128(byte[] key, byte[] iv, byte[] plain)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;

        var output = new byte[plain.Length];
        var feedback = new byte[16];
        Array.Copy(iv, feedback, 16);

        var offset = 0;
        while (offset < plain.Length)
        {
            var keystream = aes.EncryptEcb(feedback, PaddingMode.None);
            var blockLen = Math.Min(16, plain.Length - offset);
            for (var i = 0; i < blockLen; i++)
            {
                output[offset + i] = (byte)(plain[offset + i] ^ keystream[i]);
            }

            if (blockLen == 16)
            {
                Array.Copy(output, offset, feedback, 0, 16);
            }

            offset += blockLen;
        }

        return output;
    }
}
