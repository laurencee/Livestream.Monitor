using System;
using System.IO;
using Livestream.Monitor.Direct2D.Native;
using Xunit;

namespace Livestream.Monitor.Tests.Direct2D;

public class WicFactoryShould
{
    private const int BytesPerPixel = 4;

    [Fact]
    public void FitADecodedImageInsideTheAreaWithoutStretchingIt()
    {
        const int SourceWidth = 40;
        const int SourceHeight = 30;
        const int AreaWidth = 160;
        const int AreaHeight = 90;
        const int Stride = AreaWidth * BytesPerPixel;
        var pixels = new byte[AreaHeight * Stride];

        const uint MultiThreaded = 0;
        var initialization = Win32.CoInitializeEx(0, MultiThreaded);
        try
        {
            using var factory = WicFactory.Create();
            var encoded = CreateOpaqueBitmap(SourceWidth, SourceHeight);
            factory.DecodeScaled(encoded, WicFactory.PixelFormat32BppPbgra, AreaWidth, AreaHeight, Stride, pixels);
        }
        finally
        {
            if (initialization >= 0) Win32.CoUninitialize();
        }

        // The image fills the area's height and is centred, leaving the sides empty.
        const int FittedWidth = AreaHeight * SourceWidth / SourceHeight;
        const int Left = (AreaWidth - FittedWidth) / 2;
        Assert.Equal(0, Alpha(Left - 1));
        Assert.Equal(byte.MaxValue, Alpha(Left));
        Assert.Equal(byte.MaxValue, Alpha(Left + FittedWidth - 1));
        Assert.Equal(0, Alpha(Left + FittedWidth));

        byte Alpha(int x) => pixels[AreaHeight / 2 * Stride + x * BytesPerPixel + 3];
    }

    // An uncompressed 32-bit BMP whose pixels are all opaque white.
    private static byte[] CreateOpaqueBitmap(int width, int height)
    {
        const int FileHeaderSize = 14;
        const int InfoHeaderSize = 40;
        const int HeaderSize = FileHeaderSize + InfoHeaderSize;
        const short BitsPerPixel = BytesPerPixel * 8;
        var pixelBytes = width * height * BytesPerPixel;
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write("BM"u8);
        writer.Write(HeaderSize + pixelBytes);
        writer.Write(0);
        writer.Write(HeaderSize);
        writer.Write(InfoHeaderSize);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write(BitsPerPixel);

        // No compression; the image size, resolution and palette counts are left to their defaults.
        const int ZeroedInfoFields = 6;
        for (var i = 0; i < ZeroedInfoFields; i++) writer.Write(0);

        var white = new byte[pixelBytes];
        Array.Fill(white, byte.MaxValue);
        writer.Write(white);
        return stream.ToArray();
    }
}
