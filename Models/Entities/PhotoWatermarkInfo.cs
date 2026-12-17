using System.Globalization;

namespace NewCosmos.Models.Entities;

/// <summary>
/// 照片水印上下文（2026-11-15 立；2026-12 三改，仅「入户排查 / 公示核查」类别在保存时烧进图片）。
/// 采集/插入端只提供拍摄时刻与已知姓名/身份证；**地址、村屯坐标（区划坐标列/高德在线定位回写的
/// 固定地理编码值）、时间（公示核查=最近有公示业务的公示截止时间）、当天天气**由
/// <c>ArchivePhotoService.FillWatermarkContextAsync</c> 按批一次补齐。
/// 地址只取户主档案，不兜底单位；IsResolved = 已补齐，逐张保存不再查库。
/// </summary>
public sealed record PhotoWatermarkInfo(
    DateTime CapturedAt,
    double? Latitude = null,
    double? Longitude = null,
    string PersonName = "",
    string IdCard = "",
    string Address = "",
    bool IsResolved = false,
    string? WeatherText = null,
    DateTime? PublicityDeadline = null)
{
    /// <summary>
    /// 左下角信息条文本行（缺项自动省略，行序固定，2026-12 三改版式定稿）：
    /// ① 经度：…°；② 纬度：…°（村屯坐标取不到时两行都不出）；
    /// ③ 地址：…；
    /// ④ 时间：yyyy年M月d日 HH时mm分ss秒（公示核查 = 最近有公示业务的**公示截止时间**，
    ///    止日只有日期、按工时补稳定时分秒；其余/取不到回退档案时间轴时间 + 记录创建时分，
    ///    见 ArchivePhotoService）；
    /// ⑤ 天气：…（水印显示日期当天，取不到时不出该行）；
    /// ⑥ 备注：姓名，身份证号，分类（缺失项跳过，全空不出该行）。
    /// </summary>
    public IReadOnlyList<string> BuildInfoLines(string categoryName)
    {
        var lines = new List<string>(6);

        if (Latitude.HasValue && Longitude.HasValue)
        {
            var lat = Latitude.Value.ToString("0.00000", CultureInfo.InvariantCulture);
            var lng = Longitude.Value.ToString("0.00000", CultureInfo.InvariantCulture);
            lines.Add($"经度：{lng}°");
            lines.Add($"纬度：{lat}°");
        }

        var address = Address?.Trim() ?? string.Empty;
        if (address.Length > 0)
            lines.Add($"地址：{address}");

        // 时间一律带时分秒：公示核查 = 最近有公示业务的公示截止时间（工时补秒），其余 = 档案时间轴时间
        var timeValue = PublicityDeadline ?? CapturedAt;
        lines.Add($"时间：{timeValue.ToString("yyyy'年'M'月'd'日' HH'时'mm'分'ss'秒'", CultureInfo.InvariantCulture)}");

        var weather = WeatherText?.Trim() ?? string.Empty;
        if (weather.Length > 0)
            lines.Add(weather);

        var remark = new List<string>(3);
        var name = PersonName?.Trim() ?? string.Empty;
        if (name.Length > 0) remark.Add(name);
        var idCard = IdCard?.Trim() ?? string.Empty;
        if (idCard.Length > 0) remark.Add(idCard);
        var category = categoryName?.Trim() ?? string.Empty;
        if (category.Length > 0) remark.Add(category);
        if (remark.Count > 0)
            lines.Add($"备注：{string.Join("，", remark)}");

        return lines;
    }
}
