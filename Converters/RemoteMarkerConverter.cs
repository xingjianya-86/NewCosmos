namespace NewCosmos.Converters;

/// <summary>
/// 异地协助标记码 → 界面文案（HukouMovedOut → 「户籍迁出」，其余原样）。
/// 无标记返回空串，配合空文本让标签自然占位为零宽度。
/// </summary>
public class RemoteMarkerConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        return value switch
        {
            null => string.Empty,
            string marker when string.IsNullOrWhiteSpace(marker) => string.Empty,
            string marker => NewCosmos.Constants.RemoteAssistanceConstants.MarkerDisplay(marker) ?? marker,
            _ => string.Empty
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
