using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Y2Kable;

public static class DigitalBreakup
{
    public static BitmapSource BuildFrame(BitmapSource snapshot)
    {
        var source = snapshot.Format == PixelFormats.Bgr32 ? snapshot
            : new FormatConvertedBitmap(snapshot, PixelFormats.Bgr32, null, 0);
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = width * 4;
        var original = new byte[stride * height];
        source.CopyPixels(original, stride, 0);
        var pixels = (byte[])original.Clone();
        var random = new Random(2400);
        var (tileWidth, tileHeight) = ViewerWaitEffects.TileSize(height);
        // Preserve islands of the frozen picture between rectangular blocks,
        // with occasional horizontal smearing like damaged digital video.
        for (var top = 0; top < height; top += tileHeight)
        for (var left = 0; left < width; left += tileWidth)
        {
            if (random.NextDouble() < .22) continue;
            var right = Math.Min(width, left + tileWidth);
            var bottom = Math.Min(height, top + tileHeight);
            var sampleX = Math.Clamp(left + random.Next(-tileHeight, tileHeight + 1), 0, width - 1);
            var sampleY = Math.Min(height - 1, top + tileHeight / 2);
            var sample = sampleY * stride + sampleX * 4;
            var smear = random.Next(5) == 0;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var input = smear ? sampleY * stride + Math.Max(0, x - tileWidth / 2) * 4 : sample;
                var output = y * stride + x * 4;
                pixels[output] = original[input];
                pixels[output + 1] = original[input + 1];
                pixels[output + 2] = original[input + 2];
            }
        }
        var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        picture.Freeze();
        return picture;
    }
}
