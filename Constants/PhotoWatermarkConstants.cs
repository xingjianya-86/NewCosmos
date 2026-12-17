namespace NewCosmos.Constants;

/// <summary>
/// 照片水印常量（2026-11-15 立；2026-12 三改定稿）：仅「入户排查 / 公示核查」类别在保存时把水印烧进图片，
/// 版式 = 左下角信息条（经度： / 纬度： / 地址： / 时间： / 天气： / 备注：姓名，身份证号，分类）
/// + 图片中央单行水印（现场拍照，半透明白字无描边）。
/// 坐标口径：不取设备 GPS，按**所在村屯查询信息**取区划坐标列；缺坐标用高德地理编码
/// （Key 来自 network.ini 的 AmapKey 或环境变量 NC_AMAP_KEY；未配置时回退 Nominatim）在线定位并回写。
/// 时间口径：公示核查 → 最近有公示业务的**公示截止时间**（止日只有日期，按工时 9~17 点补稳定时分秒）；
/// 入户排查 → 入户调查日 + 记录创建时分，取不到回退采集时刻。
/// 天气口径：水印显示日期（时间行日期）当天，按村屯坐标查 Open-Meteo。
/// 字号与边距全部按图片尺寸比例（各分辨率观感一致），阈值集中在本文件单点维护。
/// </summary>
public static class PhotoWatermarkConstants
{
    /// <summary>中央水印（单行）。</summary>
    public const string CenterLineTop = "现场拍照";

    // ── 村屯在线地理编码（区划表坐标缺失时回写；有坐标后不再联网） ──

    /// <summary>高德地理编码端点（Web 服务 API；Key 来自配置/环境变量，不入库）。</summary>
    public const string AmapGeocodeApiUrl = "https://restapi.amap.com/v3/geocode/geo";

    /// <summary>高德 Web 服务 Key 的环境变量名（桌面端可配；Android 读 network.ini 的 AmapKey）。</summary>
    public const string AmapKeyEnvironmentVariable = "NC_AMAP_KEY";

    /// <summary>单次高德地理编码超时（秒）：超时/断网只省略或降级坐标，不阻断保存。</summary>
    public const double AmapGeocodeTimeoutSeconds = 8;

    /// <summary>地理编码服务端点（Nominatim / OpenStreetMap，未配置高德 Key 时的回退）。</summary>
    public const string GeocodeApiUrl = "https://nominatim.openstreetmap.org/search";

    /// <summary>地理编码请求 User-Agent（Nominatim 使用政策要求可识别的 UA）。</summary>
    public const string GeocodeUserAgent = "NewCosmos-PhotoWatermark/1.0";

    /// <summary>单次 Nominatim 地理编码超时（秒）：超时/断网仅省略水印经纬度行，不阻断保存。</summary>
    public const double GeocodeTimeoutSeconds = 8;

    // ── 天气（Open-Meteo，免费无需密钥；按水印日期取当天日天气） ──

    /// <summary>天气预报端点（今天前后约 92 天 / +16 天）。</summary>
    public const string WeatherForecastApiUrl = "https://api.open-meteo.com/v1/forecast";

    /// <summary>天气历史端点（更早的历史日期；ERA5/IFS 再分析）。</summary>
    public const string WeatherArchiveApiUrl = "https://archive-api.open-meteo.com/v1/archive";

    /// <summary>单次天气查询超时（秒）：超时/无数据只省略天气行，不阻断保存。</summary>
    public const double WeatherTimeoutSeconds = 6;

    /// <summary>信息条字号 = min(宽,高) × 该比例。</summary>
    public const double InfoTextRatio = 0.030;

    /// <summary>信息条字号下限（小图保护）。</summary>
    public const float InfoMinFontSize = 12f;

    /// <summary>信息条距图片左/下边缘比例（相对 min(宽,高)）。</summary>
    public const double InfoMarginRatio = 0.025;

    /// <summary>中央水印字号 = 宽 × 该比例。</summary>
    public const double CenterTextRatio = 0.11;

    /// <summary>中央水印不透明度（0~1；无描边，浅色底观感偏淡时可调高）。</summary>
    public const float CenterAlpha = 0.55f;

    /// <summary>信息条背景色 ARGB（半透明黑，白字可读）。</summary>
    public const uint InfoBarBackArgb = 0xA6000000;

    /// <summary>中文优先字体族（Windows 微软雅黑 / Android Noto 等；匹配不到自动按字符兜底，防豆腐块）。</summary>
    public static readonly string[] PreferredFontFamilies =
    {
        "Microsoft YaHei",
        "微软雅黑",
        "SimHei",
        "Noto Sans CJK SC",
        "PingFang SC",
        "sans-serif",
    };
}
