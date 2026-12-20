using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;

namespace Y2Kable;

public static class PlayerFrameCapture
{
    // Called on the playback queue's worker, before Stop. Capture the decoded
    // picture, never desktop coordinates or a monitor's GDI backing surface.
    public static BitmapSource? TryCapture(MediaPlayer player, bool cropFourThree)
    {
        string? path = null;
        try
        {
            if (player.State is not (VLCState.Playing or VLCState.Paused)) return null;
            var folder = Path.Combine(Path.GetTempPath(), "Y2Kable-frames");
            Directory.CreateDirectory(folder);
            path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
            // VLC 3 bounds its wait for a frame to 500ms. Width-only preserves
            // the displayed aspect, including anamorphic SD material.
            if (!player.TakeSnapshot(0, path, 640, 0) || !File.Exists(path)) return null;
            BitmapSource frame;
            using (var stream = File.OpenRead(path))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                frame = bitmap;
            }
            // Some video outputs snapshot before display cropping. Apply only
            // the existing user-selected crop, and never crop an already 4:3 frame.
            if (cropFourThree && (double)frame.PixelWidth / frame.PixelHeight > 4d / 3d + .02)
            {
                var width = Math.Min(frame.PixelWidth, (int)Math.Round(frame.PixelHeight * 4d / 3d));
                frame = new CroppedBitmap(frame, new Int32Rect((frame.PixelWidth - width) / 2, 0, width, frame.PixelHeight));
                frame.Freeze();
            }
            return frame;
        }
        catch { return null; } // A cosmetic failure cannot prevent a channel change.
        finally
        {
            if (path is not null)
                try { File.Delete(path); } catch { }
        }
    }
}
