using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// print_settings.yaml 的 photo_corner 段解析：
/// 重点覆盖连续大写字段（margin_x_mm / margin_y_mm）与 UnderscoredNamingConvention 的对齐。
/// </summary>
public class PhotoCornerConfigParserTests
{
    [Fact]
    public void Parse_AllKeys_MapsEveryValue()
    {
        const string yaml = """
photo_corner:
  corner: BottomLeft
  width_mm: 35
  height_mm: 49
  margin_x_mm: 12
  margin_y_mm: 8
  fit_mode: contain
""";

        var options = PhotoCornerConfigParser.Parse(yaml);

        Assert.Equal(PhotoCornerConstants.BottomLeft, options.Corner);
        Assert.Equal(35f, options.WidthMm);
        Assert.Equal(49f, options.HeightMm);
        Assert.Equal(12f, options.MarginXMm);
        Assert.Equal(8f, options.MarginYMm);
        Assert.Equal(PhotoCornerConstants.FitContain, options.FitMode);
        Assert.False(options.IsCover);
        Assert.True(options.IsBottom);
        Assert.False(options.IsRight);
    }

    [Fact]
    public void Parse_MissingSection_ReturnsDefaults()
    {
        var options = PhotoCornerConfigParser.Parse("""
defaults:
  copies: 1
""");

        Assert.Equal(PhotoCornerConstants.DefaultCorner, options.Corner);
        Assert.Equal(PhotoCornerConstants.DefaultWidthMm, options.WidthMm);
        Assert.Equal(PhotoCornerConstants.DefaultHeightMm, options.HeightMm);
        Assert.Equal(PhotoCornerConstants.FitCover, options.FitMode);
    }

    [Fact]
    public void Parse_IllegalValues_NormalizeToDefaultsOrBounds()
    {
        var options = PhotoCornerConfigParser.Parse("""
photo_corner:
  corner: NotACorner
  width_mm: -5
  height_mm: 999
  margin_x_mm: -1
  margin_y_mm: 0
""");

        Assert.Equal(PhotoCornerConstants.DefaultCorner, options.Corner);
        Assert.Equal(PhotoCornerConstants.DefaultWidthMm, options.WidthMm);
        Assert.Equal(PhotoCornerConstants.MaxHeightMm, options.HeightMm);
        Assert.Equal(PhotoCornerConstants.DefaultMarginXMm, options.MarginXMm);
        Assert.Equal(0f, options.MarginYMm);
    }
}
