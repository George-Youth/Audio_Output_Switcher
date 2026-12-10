using System.Globalization;
using System.Windows.Data;

namespace AudioSwitcher;

internal sealed class CompactWorkArea : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width && width < 420;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
