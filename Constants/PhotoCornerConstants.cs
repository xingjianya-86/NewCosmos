namespace NewCosmos.Constants;

/// <summary>
/// 照片「特殊位置」打印常量（仅本人照片/证件照）：纸张角落、照片物理尺寸、距纸边距离。
/// 尺寸与边距统一用毫米，渲染端（Word 点 / GDI+ 1/100 英寸）自行换算。
/// </summary>
public static class PhotoCornerConstants
{
    public const string TopLeft = "TopLeft";
    public const string TopRight = "TopRight";
    public const string BottomLeft = "BottomLeft";
    public const string BottomRight = "BottomRight";

    /// <summary>默认右上角（A4 竖版）。</summary>
    public const string DefaultCorner = TopRight;

    /// <summary>A4 竖版纸张尺寸（毫米），特殊位置模式强制以此定位。</summary>
    public const float PaperWidthMm = 210f;
    public const float PaperHeightMm = 297f;

    /// <summary>默认一寸照 28×30mm（2026-12-10 按现场量尺口径，不按标准 25×35）。</summary>
    public const float DefaultWidthMm = 28f;
    public const float DefaultHeightMm = 30f;

    /// <summary>默认距纸张上边 35mm、距右边 8mm（照片上/右边缘）。</summary>
    public const float DefaultMarginXMm = 8f;
    public const float DefaultMarginYMm = 35f;

    /// <summary>照片装入目标框的方式：cover=等比缩放后居中裁剪填满；contain=完整不裁剪（可能小于框）。</summary>
    public const string FitCover = "cover";
    public const string FitContain = "contain";
    public const string DefaultFitMode = FitCover;

    /// <summary>合法范围：过小会贴边/裁切，过大则可能超出纸张。</summary>
    public const float MinWidthMm = 10f;
    public const float MaxWidthMm = 120f;
    public const float MinHeightMm = 10f;
    public const float MaxHeightMm = 160f;
    public const float MinMarginMm = 0f;
    public const float MaxMarginMm = 50f;

    /// <summary>四角是否为右/下侧（渲染时用于把照片贴齐纸张对应边）。</summary>
    public static bool IsRight(string? corner) =>
        string.Equals(corner?.Trim(), TopRight, StringComparison.OrdinalIgnoreCase)
        || string.Equals(corner?.Trim(), BottomRight, StringComparison.OrdinalIgnoreCase);

    public static bool IsBottom(string? corner) =>
        string.Equals(corner?.Trim(), BottomLeft, StringComparison.OrdinalIgnoreCase)
        || string.Equals(corner?.Trim(), BottomRight, StringComparison.OrdinalIgnoreCase);

    /// <summary>规范化角标：大小写/空白容错；未知值回退默认。</summary>
    public static string NormalizeCorner(string? corner) => corner?.Trim().ToLowerInvariant() switch
    {
        "topleft" => TopLeft,
        "topright" => TopRight,
        "bottomleft" => BottomLeft,
        "bottomright" => BottomRight,
        _ => DefaultCorner
    };
}
