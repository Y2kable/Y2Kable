using System.Windows;
using System.Windows.Controls;

namespace Y2Kable;

// Keep short titles vertically centered, but give wrapped titles the full tile height.
public sealed class GuideProgramCell : Border
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is TextBlock title)
        {
            title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var singleLineHeight = title.DesiredSize.Height;
            var textWidth = Math.Max(0, constraint.Width - Padding.Left - Padding.Right
                - BorderThickness.Left - BorderThickness.Right);
            title.Measure(new Size(textWidth, double.PositiveInfinity));
            title.VerticalAlignment = title.DesiredSize.Height > singleLineHeight + 0.5
                ? VerticalAlignment.Top
                : VerticalAlignment.Center;
        }
        return base.MeasureOverride(constraint);
    }
}
