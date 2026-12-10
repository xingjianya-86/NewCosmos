using NewCosmos.Constants;
using NewCosmos.Models.Options;
using Xunit;

namespace NewCosmos.Tests.Models.Options;

/// <summary>
/// 照片「特殊位置」配置：默认值、非法值回退、四角坐标反推（毫米）。
/// 两种渲染端（Word 点 / GDI+ 1/100 英寸）都只做单位换算，位置口径在这里单点验证。
/// </summary>
public class PhotoCornerOptionsTests
{
    [Fact]
    public void Defaults_AreTopRightA4WithGivenSizeAndMargins()
    {
        var options = new PhotoCornerOptions();

        Assert.Equal(PhotoCornerConstants.TopRight, options.Corner);
        Assert.Equal(28f, options.WidthMm);
        Assert.Equal(30f, options.HeightMm);
        Assert.Equal(8f, options.MarginXMm);
        Assert.Equal(35f, options.MarginYMm);
        Assert.Equal(PhotoCornerConstants.FitCover, options.FitMode);
        Assert.True(options.IsRight);
        Assert.False(options.IsBottom);
        Assert.True(options.IsCover);
    }

    [Theory]
    [InlineData("contain", PhotoCornerConstants.FitContain)]
    [InlineData("COVER", PhotoCornerConstants.FitCover)]
    [InlineData("bad-value", PhotoCornerConstants.FitCover)]
    [InlineData(null, PhotoCornerConstants.FitCover)]
    public void Normalize_FitMode_AllowsContainOtherwiseCover(string? fitMode, string expected)
    {
        var options = new PhotoCornerOptions { FitMode = fitMode! };

        options.Normalize();

        Assert.Equal(expected, options.FitMode);
        Assert.Equal(expected == PhotoCornerConstants.FitCover, options.IsCover);
    }

    [Theory]
    [InlineData("topleft", PhotoCornerConstants.TopLeft)]
    [InlineData(" TOPRIGHT ", PhotoCornerConstants.TopRight)]
    [InlineData("BottomLeft", PhotoCornerConstants.BottomLeft)]
    [InlineData("bottomright", PhotoCornerConstants.BottomRight)]
    [InlineData("bad-value", PhotoCornerConstants.DefaultCorner)]
    [InlineData("", PhotoCornerConstants.DefaultCorner)]
    [InlineData(null, PhotoCornerConstants.DefaultCorner)]
    public void Normalize_InvalidCorner_FallsBackToDefault(string? corner, string expected)
    {
        var options = new PhotoCornerOptions { Corner = corner! };

        options.Normalize();

        Assert.Equal(expected, options.Corner);
    }

    [Fact]
    public void Normalize_ClampsSizeAndAllowsZeroMargin()
    {
        var options = new PhotoCornerOptions
        {
            WidthMm = 999f,
            HeightMm = -1f,
            MarginXMm = 0f,
            MarginYMm = -5f
        };

        options.Normalize();

        Assert.Equal(PhotoCornerConstants.MaxWidthMm, options.WidthMm);
        Assert.Equal(PhotoCornerConstants.DefaultHeightMm, options.HeightMm);
        Assert.Equal(0f, options.MarginXMm);
        Assert.Equal(PhotoCornerConstants.DefaultMarginYMm, options.MarginYMm);
    }

    [Theory]
    [InlineData(PhotoCornerConstants.TopLeft, 8f, 35f)]
    [InlineData(PhotoCornerConstants.TopRight, 174f, 35f)]
    [InlineData(PhotoCornerConstants.BottomLeft, 8f, 232f)]
    [InlineData(PhotoCornerConstants.BottomRight, 174f, 232f)]
    public void GetOffsetMm_A4Page_ReturnsConfiguredCorner(string corner, float expectedLeft, float expectedTop)
    {
        var options = new PhotoCornerOptions
        {
            Corner = corner,
            WidthMm = 28f,
            HeightMm = 30f,
            MarginXMm = 8f,
            MarginYMm = 35f
        };

        var (left, top) = options.GetOffsetMm(210f, 297f);

        Assert.Equal(expectedLeft, left, precision: 2);
        Assert.Equal(expectedTop, top, precision: 2);
    }

    [Fact]
    public void GetOffsetMm_PhotoLargerThanPage_DoesNotGoNegative()
    {
        var options = new PhotoCornerOptions
        {
            Corner = PhotoCornerConstants.BottomRight,
            WidthMm = 120f,
            HeightMm = 160f,
            MarginXMm = 10f,
            MarginYMm = 10f
        };

        var (left, top) = options.GetOffsetMm(100f, 120f);

        Assert.Equal(0f, left);
        Assert.Equal(0f, top);
    }
}
