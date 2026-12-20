using System.Globalization;
using System.Windows.Data;

namespace Y2Kable;

public sealed class VolumeBarWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double level || values[1] is not double width)
            return 0d;

        return Math.Max(0, width - 2) * Math.Clamp(level, 0, 100) / 100d;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
