using System.Windows;
using System.Windows.Input;

namespace Y2Kable;

internal enum PlaybackKeyAction { None, Rewind, Live, Pause }

internal static class RemoteKeyboard
{
    // Match produced characters, not the unshifted physical keys (also supports other layouts).
    public static PlaybackKeyAction Symbol(string text) => text switch
    {
        "<" => PlaybackKeyAction.Rewind,
        ">" => PlaybackKeyAction.Live,
        "?" => PlaybackKeyAction.Pause,
        _ => PlaybackKeyAction.None
    };

    public static int Move(int current, Key key, IReadOnlyList<Point> positions)
    {
        var origin = positions[current];
        var target = current;
        var best = double.PositiveInfinity;
        for (var i = 0; i < positions.Count; i++)
        {
            var dx = positions[i].X - origin.X;
            var dy = positions[i].Y - origin.Y;
            var forward = key switch { Key.Left => -dx, Key.Right => dx, Key.Up => -dy, Key.Down => dy, _ => 0 };
            if (forward <= 0) continue;
            var lateral = key is Key.Left or Key.Right ? Math.Abs(dy) : Math.Abs(dx);
            var score = lateral * 100 + forward;
            if (score < best) { best = score; target = i; }
        }
        return target;
    }
}
