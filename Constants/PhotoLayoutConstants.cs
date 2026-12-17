namespace NewCosmos.Constants;

/// <summary>
/// 照片打印版式常量（手机照片远程打印到 PC 时，控制照片在纸上的占位/缩放）。
/// 尺寸单位为 Word COM 的「点」（point, 1/72 英寸）；A4 ≈ 595×842 点。
/// 版式相对固定，集中在此维护；后续扩展直接加常量并补 <see cref="GetBox"/> 即可。
/// </summary>
public static class PhotoLayoutConstants
{
    /// <summary>整页：照片等比缩放到接近一页（留标准页边距）。</summary>
    public const string FULL_PAGE = "FULL_PAGE";

    /// <summary>半页：照片等比缩放到约半页高（一张纸可放两张）。</summary>
    public const string HALF_PAGE = "HALF_PAGE";

    /// <summary>证件原寸：缩放到身份证实际尺寸（85.6×54mm ≈ 242×153 点），用于证件核验留痕。</summary>
    public const string ID_CARD = "ID_CARD";

    /// <summary>特殊位置（仅本人照片/证件照）：按配置的纸张角落、尺寸、边距打印，不与整页/半页并列在 <see cref="All"/>。</summary>
    public const string CORNER = "CORNER";

    /// <summary>「特殊位置」选项文案；是否出现由调用方按照片类别决定（全部为本人照片/证件照）。</summary>
    public const string CornerChoiceText = "特殊位置（证件照）";

    /// <summary>全部常规版式（供 Picker 绑定；特殊位置只在本人照片/证件照场景按需追加）。</summary>
    public static readonly (string Code, string Name)[] All =
    {
        (FULL_PAGE, "整页"),
        (HALF_PAGE, "半页"),
        (ID_CARD, "证件原寸"),
    };

    /// <summary>「按默认」选项文案（逐张按类别：证件原寸/整页），三端推送打印 ActionSheet 共用首项。</summary>
    public const string DefaultChoiceText = "按默认（证件原寸/整页）";

    /// <summary>
    /// 推送打印选版式 ActionSheet 的选项组（按默认 + 常规版式）。
    /// <paramref name="allowCorner"/> = true 时追加「特殊位置（证件照）」；仅在选中照片全部为
    /// 本人照片/证件照时由调用方传入，避免在身份证/户口本等类别出现无意义选项。
    /// </summary>
    public static string[] BuildChoiceButtons(bool allowCorner = false) =>
        new[] { DefaultChoiceText }
            .Concat(All.Select(a => a.Name))
            .Concat(allowCorner ? new[] { CornerChoiceText } : Array.Empty<string>())
            .ToArray();

    /// <summary>ActionSheet 选项名 → 版式代码；「按默认」/未知选项返回 null（调用方按类别取默认版式）。</summary>
    public static string? FromDisplayName(string? choice) => choice switch
    {
        "整页" => FULL_PAGE,
        "半页" => HALF_PAGE,
        "证件原寸" => ID_CARD,
        CornerChoiceText => CORNER,
        _ => null
    };

    /// <summary>类别 → 打印默认版式：身份证证件原寸，其余整页（查询页/采集页/补传页同一口径）。</summary>
    public static string DefaultForCategory(string? category) =>
        category == PhotoCategoryConstants.ID_CARD ? ID_CARD : FULL_PAGE;

    /// <summary>版式代码 → 中文显示名。</summary>
    public static string GetDisplayName(string? layout) => layout switch
    {
        FULL_PAGE => "整页",
        HALF_PAGE => "半页",
        ID_CARD => "证件原寸",
        CORNER => CornerChoiceText,
        _ => "整页"
    };

    /// <summary>是否「特殊位置」版式（大小写不敏感，兼容队列里的历史/手工值）。</summary>
    public static bool IsCorner(string? layout) =>
        string.Equals(layout?.Trim(), CORNER, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 规整版式代码：空值原样返回（由调用方按类别取默认）；四档常规/特殊版式返回
    /// <see cref="All"/> 或 <see cref="CORNER"/> 的标准大写代码；未知值返回 false。
    /// </summary>
    public static bool TryNormalizeLayout(string? layout, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(layout))
            return true;

        var value = layout.Trim();
        if (IsCorner(value))
        {
            normalized = CORNER;
            return true;
        }

        foreach (var item in All)
        {
            if (string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase))
            {
                normalized = item.Code;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 取版式的「等比缩放包围盒」（宽×高，单位点）。照片在不放大的前提下缩放到装得下该盒。
    /// 未知版式回落到整页，保证任何取值都能打印出图（不因版式写错而空白）。
    /// 特殊位置的最终尺寸/坐标由配置决定，这里只给默认 28×30mm 兜底。
    /// </summary>
    public static (float MaxWidth, float MaxHeight) GetBox(string? layout) => layout switch
    {
        HALF_PAGE => (480f, 350f),
        ID_CARD => (242f, 153f),
        CORNER => (79.37f, 85.04f),
        _ => (480f, 700f),
    };
}
