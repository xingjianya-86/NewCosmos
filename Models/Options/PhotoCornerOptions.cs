using NewCosmos.Constants;

namespace NewCosmos.Models.Options;

/// <summary>
/// 照片「特殊位置」打印配置（config/print_settings.yaml 的 photo_corner 段）。
/// 仅用于本人照片/证件照版式：把照片按固定角落、固定毫米尺寸打到纸上。
/// 配置缺失或非法时回退 <see cref="PhotoCornerConstants"/> 默认值，不阻断打印。
/// </summary>
public sealed class PhotoCornerOptions
{
    /// <summary>角标：TopLeft / TopRight / BottomLeft / BottomRight（大小写不敏感）。</summary>
    public string Corner { get; set; } = PhotoCornerConstants.DefaultCorner;

    /// <summary>照片框宽度（毫米）。一寸 25、二寸 35。</summary>
    public float WidthMm { get; set; } = PhotoCornerConstants.DefaultWidthMm;

    /// <summary>照片框高度（毫米）。一寸 35、二寸 49。</summary>
    public float HeightMm { get; set; } = PhotoCornerConstants.DefaultHeightMm;

    /// <summary>距纸张左/右边缘（毫米）。</summary>
    public float MarginXMm { get; set; } = PhotoCornerConstants.DefaultMarginXMm;

    /// <summary>距纸张上/下边缘（毫米）。</summary>
    public float MarginYMm { get; set; } = PhotoCornerConstants.DefaultMarginYMm;

    /// <summary>装入方式：cover=等比缩放后居中裁剪填满；contain=完整不裁剪（可能小于框）。</summary>
    public string FitMode { get; set; } = PhotoCornerConstants.DefaultFitMode;

    public bool IsRight => PhotoCornerConstants.IsRight(Corner);

    public bool IsBottom => PhotoCornerConstants.IsBottom(Corner);

    /// <summary>是否裁剪填满（默认 true：打印尺寸严格等于配置宽高）。</summary>
    public bool IsCover => string.Equals(FitMode, PhotoCornerConstants.FitCover, StringComparison.OrdinalIgnoreCase);

    /// <summary>非法值回退默认/钳制到合法区间（与 ConfigService 其他配置一致：不因配置错误阻断业务）。</summary>
    public void Normalize()
    {
        Corner = PhotoCornerConstants.NormalizeCorner(Corner);
        FitMode = string.Equals(FitMode, PhotoCornerConstants.FitContain, StringComparison.OrdinalIgnoreCase)
            ? PhotoCornerConstants.FitContain
            : PhotoCornerConstants.FitCover;
        WidthMm = ClampPositive(WidthMm, PhotoCornerConstants.MinWidthMm, PhotoCornerConstants.MaxWidthMm,
            PhotoCornerConstants.DefaultWidthMm);
        HeightMm = ClampPositive(HeightMm, PhotoCornerConstants.MinHeightMm, PhotoCornerConstants.MaxHeightMm,
            PhotoCornerConstants.DefaultHeightMm);
        MarginXMm = ClampMargin(MarginXMm, PhotoCornerConstants.MaxMarginMm, PhotoCornerConstants.DefaultMarginXMm);
        MarginYMm = ClampMargin(MarginYMm, PhotoCornerConstants.MaxMarginMm, PhotoCornerConstants.DefaultMarginYMm);
    }

    /// <summary>
    /// 照片框左上角距纸张左/上边缘的距离（毫米）。右/下角按纸张尺寸反推，
    /// 调用方只需再按 <see cref="WidthMm"/> / <see cref="HeightMm"/> 绘制。
    /// 纸张小于配置尺寸时回退 0，保证不产生负坐标。
    /// </summary>
    public (float LeftMm, float TopMm) GetOffsetMm(float pageWidthMm, float pageHeightMm)
    {
        var left = IsRight ? pageWidthMm - MarginXMm - WidthMm : MarginXMm;
        var top = IsBottom ? pageHeightMm - MarginYMm - HeightMm : MarginYMm;
        return (Math.Max(left, 0f), Math.Max(top, 0f));
    }

    private static float ClampPositive(float value, float min, float max, float fallback)
    {
        if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
            return fallback;
        return Math.Clamp(value, min, max);
    }

    private static float ClampMargin(float value, float max, float fallback)
    {
        if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
            return fallback;
        return Math.Clamp(value, PhotoCornerConstants.MinMarginMm, max);
    }
}
