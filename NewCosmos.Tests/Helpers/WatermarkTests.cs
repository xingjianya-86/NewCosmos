using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 水印上下文测试（2026-11-15 立；2026-12 三改定稿）：
/// 信息条固定行序（经度/纬度/地址/时间/天气/备注）、时间带时分秒与缺项省略。
/// </summary>
public class WatermarkTests
{
    // ── PhotoWatermarkInfo.BuildInfoLines ──────────────────────────

    [Fact]
    public void BuildInfoLines_完整上下文_固定行序()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 11, 15, 14, 30, 45),
            Latitude: 45.12345,
            Longitude: 126.54321,
            PersonName: "张三",
            IdCard: "231025198001014929",
            Address: "林口县柳树镇复兴村村民委员会",
            WeatherText: "天气：多云 2~10℃");

        var lines = info.BuildInfoLines("入户排查");

        Assert.Equal(6, lines.Count);
        Assert.Equal("经度：126.54321°", lines[0]);
        Assert.Equal("纬度：45.12345°", lines[1]);
        Assert.Equal("地址：林口县柳树镇复兴村村民委员会", lines[2]);
        Assert.Equal("时间：2026年11月15日 14时30分45秒", lines[3]);
        Assert.Equal("天气：多云 2~10℃", lines[4]);
        Assert.Equal("备注：张三，231025198001014929，入户排查", lines[5]);
    }

    [Fact]
    public void BuildInfoLines_公示核查_时间行写公示截止时间()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 11, 15, 14, 30, 0),
            Latitude: 45.12345,
            Longitude: 126.54321,
            PersonName: "张三",
            IdCard: "231025198001014929",
            Address: "林口县柳树镇复兴村村民委员会",
            PublicityDeadline: new DateTime(2026, 12, 10, 9, 15, 30));

        var lines = info.BuildInfoLines("公示/核查照片");

        Assert.Equal(5, lines.Count);
        Assert.Equal("时间：2026年12月10日 09时15分30秒", lines[3]);
        // 标签只有「时间：」，不再出现「公示截止」字样
        Assert.DoesNotContain(lines, l => l.Contains("公示截止", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildInfoLines_无坐标无地址_省略对应行()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 11, 15, 8, 5, 7),
            PersonName: "李四",
            IdCard: "123456789012345678",
            Address: "");

        var lines = info.BuildInfoLines("公示/核查照片");

        Assert.Equal(2, lines.Count);
        Assert.Equal("时间：2026年11月15日 08时05分07秒", lines[0]);
        Assert.Equal("备注：李四，123456789012345678，公示/核查照片", lines[1]);
        Assert.DoesNotContain(lines, l => l.StartsWith("经度：", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("纬度：", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildInfoLines_缺姓名身份证_备注只留分类()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 1, 2, 3, 4, 5),
            PersonName: "",
            IdCard: "",
            Address: "");

        var lines = info.BuildInfoLines("入户排查");

        Assert.Equal(2, lines.Count);
        Assert.Equal("时间：2026年1月2日 03时04分05秒", lines[0]);
        Assert.Equal("备注：入户排查", lines[1]);
    }

    [Fact]
    public void BuildInfoLines_仅有姓名_备注保留姓名与分类()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 11, 15, 9, 0, 0),
            PersonName: "王五",
            IdCard: "");

        var lines = info.BuildInfoLines("入户排查");

        Assert.Equal("备注：王五，入户排查", lines[1]);
    }

    [Fact]
    public void BuildInfoLines_坐标只取村级值_经纬分开两行()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 11, 15, 14, 30, 0),
            Latitude: 44.892901,
            Longitude: 130.022539);

        var lines = info.BuildInfoLines("公示/核查照片");

        Assert.Equal("经度：130.02254°", lines[0]);
        Assert.Equal("纬度：44.89290°", lines[1]);
        Assert.DoesNotContain(lines, l => l.Contains("北纬", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("东经", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildInfoLines_天气行_位于地址时间与备注之间()
    {
        var info = new PhotoWatermarkInfo(
            CapturedAt: new DateTime(2026, 11, 15, 14, 30, 0),
            Latitude: 45.1,
            Longitude: 126.5,
            PersonName: "张三",
            IdCard: "231025198001014929",
            Address: "林口县柳树镇复兴村村民委员会",
            WeatherText: "天气：多云 2~10℃");

        var lines = info.BuildInfoLines("入户排查");

        Assert.Equal(6, lines.Count);
        Assert.Equal("天气：多云 2~10℃", lines[4]);
        Assert.StartsWith("备注：", lines[5]);
    }

    // ── 需水印类别集合（PhotoCategoryConstants） ────────────────────

    [Theory]
    [InlineData(PhotoCategoryConstants.HOUSEHOLD_INSPECTION, true)]
    [InlineData(PhotoCategoryConstants.PUBLICITY_CHECK, true)]
    [InlineData(PhotoCategoryConstants.ID_CARD, false)]
    [InlineData(PhotoCategoryConstants.HOUSEHOLD_REGISTER, false)]
    [InlineData(PhotoCategoryConstants.OTHER_CERT, false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void RequiresWatermark_OnlyHomeVisitAndPublicityCheck(string? category, bool expected)
    {
        Assert.Equal(expected, PhotoCategoryConstants.RequiresWatermark(category));
    }
}
