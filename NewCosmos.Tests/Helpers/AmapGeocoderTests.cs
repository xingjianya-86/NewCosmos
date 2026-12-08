using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>高德地理编码（2026-12 水印三改）：地址拼接、URL 组装与响应解析的纯逻辑测试。</summary>
public class AmapGeocoderTests
{
    [Fact]
    public void BuildAddress_县镇村直接拼接_空级跳过()
    {
        Assert.Equal("林口县柳树镇复兴村", AmapGeocoder.BuildAddress("林口县", "柳树镇", "复兴村"));
        Assert.Equal("林口县柳树镇", AmapGeocoder.BuildAddress("林口县", "柳树镇", ""));
        Assert.Equal("林口县", AmapGeocoder.BuildAddress("林口县", null, " "));
        Assert.Equal("", AmapGeocoder.BuildAddress(null, "", "  "));
    }

    [Fact]
    public void BuildGeocodeUrl_包含地址城市与Key_且转义()
    {
        var url = AmapGeocoder.BuildGeocodeUrl("林口县柳树镇复兴村", "林口县", "abc123");

        Assert.StartsWith("https://restapi.amap.com/v3/geocode/geo?", url);
        Assert.Contains("output=json", url);

        var decoded = Uri.UnescapeDataString(url);
        Assert.Contains("address=林口县柳树镇复兴村", decoded);
        Assert.Contains("city=林口县", decoded);
        Assert.Contains("key=abc123", decoded);
    }

    [Fact]
    public void BuildGeocodeUrl_无城市_省略city参数()
    {
        var decoded = Uri.UnescapeDataString(
            AmapGeocoder.BuildGeocodeUrl("林口县", null, "abc123"));

        Assert.DoesNotContain("city=", decoded);
    }

    [Fact]
    public void ResolveKey_配置值优先_其次环境变量()
    {
        Assert.Equal("from-config", AmapGeocoder.ResolveKey(" from-config "));
        Assert.Equal(string.Empty, AmapGeocoder.ResolveKey("  "));
    }

    [Fact]
    public void ParseGeocodeResponse_标准响应_返回经纬与级别()
    {
        const string json = """
            {"status":"1","info":"OK","count":"1","geocodes":[{
              "formatted_address":"黑龙江省牡丹江市林口县柳树镇复兴村",
              "level":"村庄",
              "location":"130.022538,44.892901"
            }]}
            """;

        var hit = AmapGeocoder.ParseGeocodeResponse(json);

        Assert.NotNull(hit);
        Assert.Equal(130.022538, hit!.Value.Longitude, 6);
        Assert.Equal(44.892901, hit.Value.Latitude, 6);
        Assert.Equal("村庄", hit.Value.Level);
        Assert.True(AmapGeocoder.IsVillageLevel(hit.Value, "复兴村"));
    }

    [Fact]
    public void ParseGeocodeResponse_Key无效与坏输入_返回空不抛()
    {
        Assert.Null(AmapGeocoder.ParseGeocodeResponse(null));
        Assert.Null(AmapGeocoder.ParseGeocodeResponse(""));
        Assert.Null(AmapGeocoder.ParseGeocodeResponse("{}"));
        Assert.Null(AmapGeocoder.ParseGeocodeResponse(
            """{"status":"0","info":"INVALID_USER_KEY","infocode":"10001","geocodes":[]}"""));
        Assert.Null(AmapGeocoder.ParseGeocodeResponse("not-json"));
        Assert.Null(AmapGeocoder.ParseGeocodeResponse(
            """{"status":"1","geocodes":[{"location":"bad"}]}"""));
        Assert.Null(AmapGeocoder.ParseGeocodeResponse("""{"status":"1","geocodes":[]}"""));
    }

    [Fact]
    public void IsVillageLevel_乡镇中心不算村级()
    {
        var townHit = new AmapGeocodeHit(130.016528, 44.910941, "乡镇", "黑龙江省牡丹江市林口县柳树镇");

        Assert.False(AmapGeocoder.IsVillageLevel(townHit, "复兴村"));
    }

    [Fact]
    public void IsVillageLevel_同名村庄在外县_按县镇校验拒绝()
    {
        // 高德对「镇直第一居民委员会」这类通用名会匹配到外省同名地，不能把坐标写进林口县的村行
        var wrong = new AmapGeocodeHit(125.661858, 48.483359, "村庄", "黑龙江省齐齐哈尔市克山县镇直第一居民委员会");

        Assert.False(AmapGeocoder.IsVillageLevel(wrong, "柳树镇镇直第一社区", "林口县", "柳树镇"));
        Assert.False(AmapGeocoder.IsVillageLevel(wrong, "复兴村", "林口县", "柳树镇"));

        var right = new AmapGeocodeHit(130.022539, 44.892901, "村庄", "黑龙江省牡丹江市林口县柳树镇复兴村");
        Assert.True(AmapGeocoder.IsVillageLevel(right, "复兴村", "林口县", "柳树镇"));
    }
}
