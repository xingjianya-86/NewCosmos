using System.Globalization;
using System.Text;
using System.Text.Json;
using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 高德地理编码（Web 服务 API，2026-12 水印三改）：纯 URL 组装与响应解析（可单测）；
/// 网络 IO 与坐标列回写在 <c>ArchivePhotoService</c> 内。
/// <para>
/// Key 优先取调用方传入的配置值（network.ini 的 AmapKey），其次环境变量
/// <see cref="PhotoWatermarkConstants.AmapKeyEnvironmentVariable"/>；仓库内不保存真值。
/// 未配置时调用方回退 Nominatim。高德返回 **GCJ-02** 坐标（国内地图坐标系），水印按原值展示。
/// </para>
/// </summary>
public static class AmapGeocoder
{
    /// <summary>解析 Key：配置值优先，其次环境变量；空串 = 未配置。</summary>
    public static string ResolveKey(string? configuredKey = null)
    {
        var fromConfig = configuredKey?.Trim();
        if (!string.IsNullOrEmpty(fromConfig)) return fromConfig;

        return Environment
            .GetEnvironmentVariable(PhotoWatermarkConstants.AmapKeyEnvironmentVariable)?
            .Trim() ?? string.Empty;
    }

    /// <summary>拼接地址（县 + 镇 + 村，空级跳过；中国地址不加分隔符）。</summary>
    public static string BuildAddress(string? county, string? town, string? village)
    {
        var sb = new StringBuilder();
        foreach (var part in new[] { county, town, village })
        {
            var value = part?.Trim();
            if (!string.IsNullOrEmpty(value)) sb.Append(value);
        }

        return sb.ToString();
    }

    /// <summary>组装地理编码 URL：address 必填，city 用于同名地址的行政区限定。</summary>
    public static string BuildGeocodeUrl(string address, string? city, string key)
    {
        var sb = new StringBuilder(PhotoWatermarkConstants.AmapGeocodeApiUrl);
        sb.Append("?address=").Append(Uri.EscapeDataString(address.Trim()));
        sb.Append("&output=json");
        var cityText = city?.Trim();
        if (!string.IsNullOrEmpty(cityText))
            sb.Append("&city=").Append(Uri.EscapeDataString(cityText));
        sb.Append("&key=").Append(Uri.EscapeDataString(key.Trim()));
        return sb.ToString();
    }

    /// <summary>
    /// 解析地理编码响应（status=1 且 geocodes 非空，取首条 location="经度,纬度"）：
    /// 无结果/Key 无效/格式异常返回 null，不抛。
    /// </summary>
    public static AmapGeocodeHit? ParseGeocodeResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (ReadString(root, "status") != "1") return null;
            if (!root.TryGetProperty("geocodes", out var geocodes) || geocodes.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var el in geocodes.EnumerateArray())
            {
                var location = ReadString(el, "location");
                var sep = location.IndexOf(',');
                if (sep <= 0) continue;

                if (!double.TryParse(location[..sep], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng) ||
                    !double.TryParse(location[(sep + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat))
                {
                    continue;
                }

                return new AmapGeocodeHit(
                    lng,
                    lat,
                    ReadString(el, "level"),
                    ReadString(el, "formatted_address"));
            }

            return null;
        }
        catch (JsonException ex)
        {
            Serilog.Log.Debug(ex, "[AmapGeocoder] 地理编码响应解析失败，水印省略坐标");
            return null;
        }
    }

    /// <summary>
    /// 是否命中村级精度：先校验格式化地址落在**同县同镇**（防止「镇直第一居民委员会」这类
    /// 通用名被高德匹配到外省同名地名的错误坐标），再看 level 为村庄/社区/住宅区，
    /// 或格式化地址已包含村名。只有村级命中才允许回写区划坐标列——乡镇/区县中心坐标回写会污染
    /// 村屯固定坐标口径。
    /// </summary>
    public static bool IsVillageLevel(
        AmapGeocodeHit hit, string? village, string? county = null, string? town = null)
    {
        var countyText = county?.Trim() ?? string.Empty;
        if (countyText.Length > 0 && !hit.FormattedAddress.Contains(countyText, StringComparison.Ordinal))
            return false;

        var townText = town?.Trim() ?? string.Empty;
        if (townText.Length > 0 && !hit.FormattedAddress.Contains(townText, StringComparison.Ordinal))
            return false;

        var name = village?.Trim() ?? string.Empty;
        if (name.Length > 0 && hit.FormattedAddress.Contains(name, StringComparison.Ordinal))
            return true;

        return hit.Level is "村庄" or "社区" or "住宅区";
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return string.Empty;

        return value.GetString()?.Trim() ?? string.Empty;
    }
}

/// <summary>高德地理编码命中结果（经度、纬度均为高德 GCJ-02 坐标系）。</summary>
public readonly record struct AmapGeocodeHit(
    double Longitude,
    double Latitude,
    string Level,
    string FormattedAddress);
