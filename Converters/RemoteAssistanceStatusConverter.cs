using NewCosmos.Constants;

namespace NewCosmos.Converters;

/// <summary>
/// 异地协助状态码 → 中文标签（办理中 / 已办结）。
/// 列表行状态徽标用；未知/空值原样返回，避免把状态码直接打到界面上。
/// </summary>
public class RemoteAssistanceStatusConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        return value switch
        {
            string status when status == ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT => "办理中",
            string status when status == ApplicationStatusCodes.REMOTE_ASSISTANCE_COMPLETED => "已办结",
            string status => status,
            _ => "—"
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
