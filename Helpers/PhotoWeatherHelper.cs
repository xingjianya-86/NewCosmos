using System.Globalization;
using System.Text.Json;
using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 照片水印天气（Open-Meteo，免费无需密钥）：纯 URL 组装 / 响应解析 / WMO 代码中文化（可单测）；
/// 网络 IO 与缓存由 <c>ArchivePhotoService.LookupWeatherAsync</c> 负责。
/// 口径：按水印显示日期（公示截止日期 / 入户调查日）取**当天**日天气；未来 16 天以外无可靠预报、更早日期走历史接口。
/// </summary>
public static class PhotoWeatherHelper
{
    /// <summary>天气预报可取的历史回看天数（Open-Meteo 约 92 天）。</summary>
    public const int ForecastPastDays = 90;

    /// <summary>天气预报可取的天数上限（含今天）。</summary>
    public const int ForecastFutureDays = 15;

    /// <summary>
    /// 组装日天气 URL：近 90 天~未来 15 天走 forecast，更早走 archive；
    /// 未来 15 天之外返回 null（无可靠预报，水印省略天气行）。
    /// </summary>
    public static string? BuildDailyUrl(double latitude, double longitude, DateTime date, DateTime today)
    {
        var d = date.Date;
        var t = today.Date;

        string baseUrl;
        if (d > t.AddDays(ForecastFutureDays))
        {
            return null;
        }
        else if (d < t.AddDays(-ForecastPastDays))
        {
            baseUrl = PhotoWatermarkConstants.WeatherArchiveApiUrl;
        }
        else
        {
            baseUrl = PhotoWatermarkConstants.WeatherForecastApiUrl;
        }

        var lat = latitude.ToString("0.####", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("0.####", CultureInfo.InvariantCulture);
        var day = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return $"{baseUrl}?latitude={lat}&longitude={lng}"
               + "&daily=weather_code,temperature_2m_max,temperature_2m_min"
               + $"&timezone=Asia%2FShanghai&start_date={day}&end_date={day}";
    }

    /// <summary>解析日天气响应（按日期取数组下标）：无数据/格式异常返回 null，不抛。</summary>
    public static WeatherDaily? ParseDailyResponse(string? json, DateTime date)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("daily", out var daily) ||
                daily.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryGetArray(daily, "time", out var times) ||
                !TryGetArray(daily, "weather_code", out var codes) ||
                !TryGetArray(daily, "temperature_2m_max", out var maxes) ||
                !TryGetArray(daily, "temperature_2m_min", out var mins))
            {
                return null;
            }

            var wanted = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var index = -1;
            var i = 0;
            foreach (var el in times.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String &&
                    string.Equals(el.GetString(), wanted, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
                i++;
            }

            if (index < 0) return null;
            if (codes.GetArrayLength() <= index || maxes.GetArrayLength() <= index || mins.GetArrayLength() <= index)
                return null;

            var codeEl = codes[index];
            var maxEl = maxes[index];
            var minEl = mins[index];
            if (codeEl.ValueKind != JsonValueKind.Number ||
                maxEl.ValueKind != JsonValueKind.Number ||
                minEl.ValueKind != JsonValueKind.Number)
            {
                return null;
            }

            var min = minEl.GetDouble();
            var max = maxEl.GetDouble();
            if (min > max) (min, max) = (max, min);

            return new WeatherDaily(codeEl.GetInt32(), min, max);
        }
        catch (JsonException ex)
        {
            Serilog.Log.Debug(ex, "[PhotoWeatherHelper] 天气响应解析失败，水印省略天气行");
            return null;
        }
    }

    /// <summary>WMO 天气代码 → 中文描述。</summary>
    public static string DescribeWeatherCode(int code) => code switch
    {
        0 => "晴",
        1 => "晴间多云",
        2 => "多云",
        3 => "阴",
        45 or 48 => "雾",
        51 or 53 or 55 => "毛毛雨",
        56 or 57 => "冻毛毛雨",
        61 => "小雨",
        63 => "中雨",
        65 => "大雨",
        66 or 67 => "冻雨",
        71 => "小雪",
        73 => "中雪",
        75 => "大雪",
        77 => "雪粒",
        80 => "小阵雨",
        81 => "阵雨",
        82 => "强阵雨",
        85 => "小阵雪",
        86 => "大阵雪",
        95 => "雷阵雨",
        96 or 99 => "雷阵雨伴冰雹",
        _ => "未知"
    };

    /// <summary>格式化为水印行（整数温度）：<c>天气：多云 2~10℃</c>；最高最低相同则只写一个温度。</summary>
    public static string FormatLine(WeatherDaily daily)
    {
        var min = (int)Math.Round(daily.MinCelsius, MidpointRounding.AwayFromZero);
        var max = (int)Math.Round(daily.MaxCelsius, MidpointRounding.AwayFromZero);
        var temperature = min == max ? $"{min}℃" : $"{min}~{max}℃";
        return $"天气：{DescribeWeatherCode(daily.Code)} {temperature}";
    }

    private static bool TryGetArray(JsonElement element, string name, out JsonElement array)
    {
        if (element.TryGetProperty(name, out array) && array.ValueKind == JsonValueKind.Array)
            return true;

        array = default;
        return false;
    }
}

/// <summary>单日天气（WMO 代码 + 最低/最高摄氏度）。</summary>
public readonly record struct WeatherDaily(int Code, double MinCelsius, double MaxCelsius);
