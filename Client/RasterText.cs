using System.Windows;
using System.Windows.Media;

namespace Y2Kable;

public sealed class RasterText : FrameworkElement
{
    private const int Columns = 5;
    private const int Rows = 7;

    private static readonly IReadOnlyDictionary<char, string[]> Glyphs = new Dictionary<char, string[]>
    {
        ['A'] = ["01110","10001","10001","11111","10001","10001","10001"],
        ['B'] = ["11110","10001","10001","11110","10001","10001","11110"],
        ['C'] = ["01111","10000","10000","10000","10000","10000","01111"],
        ['D'] = ["11110","10001","10001","10001","10001","10001","11110"],
        ['E'] = ["11111","10000","10000","11110","10000","10000","11111"],
        ['F'] = ["11111","10000","10000","11110","10000","10000","10000"],
        ['G'] = ["01111","10000","10000","10111","10001","10001","01111"],
        ['H'] = ["10001","10001","10001","11111","10001","10001","10001"],
        ['I'] = ["11111","00100","00100","00100","00100","00100","11111"],
        ['J'] = ["00111","00010","00010","00010","10010","10010","01100"],
        ['K'] = ["10001","10010","10100","11000","10100","10010","10001"],
        ['L'] = ["10000","10000","10000","10000","10000","10000","11111"],
        ['M'] = ["10001","11011","10101","10101","10001","10001","10001"],
        ['N'] = ["10001","11001","10101","10011","10001","10001","10001"],
        ['O'] = ["01110","10001","10001","10001","10001","10001","01110"],
        ['P'] = ["11110","10001","10001","11110","10000","10000","10000"],
        ['Q'] = ["01110","10001","10001","10001","10101","10010","01101"],
        ['R'] = ["11110","10001","10001","11110","10100","10010","10001"],
        ['S'] = ["01111","10000","10000","01110","00001","00001","11110"],
        ['T'] = ["11111","00100","00100","00100","00100","00100","00100"],
        ['U'] = ["10001","10001","10001","10001","10001","10001","01110"],
        ['V'] = ["10001","10001","10001","10001","10001","01010","00100"],
        ['W'] = ["10001","10001","10001","10101","10101","10101","01010"],
        ['X'] = ["10001","10001","01010","00100","01010","10001","10001"],
        ['Y'] = ["10001","10001","01010","00100","00100","00100","00100"],
        ['Z'] = ["11111","00001","00010","00100","01000","10000","11111"],
        ['0'] = ["01110","10001","10011","10101","11001","10001","01110"],
        ['1'] = ["00100","01100","00100","00100","00100","00100","01110"],
        ['2'] = ["01110","10001","00001","00010","00100","01000","11111"],
        ['3'] = ["11110","00001","00001","01110","00001","00001","11110"],
        ['4'] = ["00010","00110","01010","10010","11111","00010","00010"],
        ['5'] = ["11111","10000","10000","11110","00001","00001","11110"],
        ['6'] = ["01110","10000","10000","11110","10001","10001","01110"],
        ['7'] = ["11111","00001","00010","00100","01000","01000","01000"],
        ['8'] = ["01110","10001","10001","01110","10001","10001","01110"],
        ['9'] = ["01110","10001","10001","01111","00001","00001","01110"],
        ['-'] = ["00000","00000","00000","11111","00000","00000","00000"],
        [' '] = ["00000","00000","00000","00000","00000","00000","00000"]
    };

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(RasterText),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(RasterText),
        new FrameworkPropertyMetadata(42d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(RasterText),
        new FrameworkPropertyMetadata(Brushes.LimeGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private double Cell => FontSize / Rows;
    private double GlyphWidth => Columns * Cell;
    private double Advance => GlyphWidth + Cell * 0.85;

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Max(0, Text.Length * Advance - Cell * 0.85), FontSize);

    protected override void OnRender(DrawingContext drawingContext)
    {
        var cell = Cell;
        // Slight overlap prevents anti-aliasing seams and turns the raster cells
        // into the continuous strokes used by old television OSD generators.
        var overlap = Math.Max(0.35, cell * 0.045);
        var x = 0d;

        foreach (var character in Text.ToUpperInvariant())
        {
            var glyph = Glyphs.TryGetValue(character, out var found) ? found : Glyphs[' '];
            for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                if (glyph[row][column] != '1') continue;
                drawingContext.DrawRectangle(
                    Foreground,
                    null,
                    new Rect(x + column * cell - overlap, row * cell - overlap,
                             cell + overlap * 2, cell + overlap * 2));
            }
            x += Advance;
        }
    }
}
