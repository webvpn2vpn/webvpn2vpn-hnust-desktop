using Avalonia.Media.Imaging;
using QRCoder;

namespace WebVpnHome.Desktop.Ui;

/// <summary>Offline QR code generation (QRCoder, bundled; no network/CDN).</summary>
public static class QrCodeService
{
    public static byte[] CreatePng(string text, int pixelsPerModule = 10)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new ArgumentException("二维码内容不能为空", nameof(text));
        }

        using var generator = new QRCodeGenerator();
        var level = text.Length > 260 ? QRCodeGenerator.ECCLevel.L : QRCodeGenerator.ECCLevel.M;
        using var data = generator.CreateQrCode(text, level);
        var png = new PngByteQRCode(data);
        return png.GetGraphic(pixelsPerModule);
    }

    public static Bitmap CreateBitmap(string text, int pixelsPerModule = 10)
    {
        var bytes = CreatePng(text, pixelsPerModule);
        using var stream = new MemoryStream(bytes);
        return new Bitmap(stream);
    }
}
