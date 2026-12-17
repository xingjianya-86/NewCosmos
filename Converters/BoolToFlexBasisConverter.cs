using System.Globalization;
using Microsoft.Maui.Layouts;

namespace NewCosmos.Converters;

/// <summary>Windows 8 磁贴宽度：false=半宽，true=整行宽。</summary>
public class BoolToFlexBasisConverter : IValueConverter
{
    public static readonly BoolToFlexBasisConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? new FlexBasis(0.98f, true) : new FlexBasis(0.47f, true);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
