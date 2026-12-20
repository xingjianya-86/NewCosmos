using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 每月公示按户籍地归组（严格口径）回归锁：
/// 区划村名 → 户籍地址 → 「未分组」；不回退现住地址/社区。
/// </summary>
public class PublicityVillageResolverTests
{
    [Fact]
    public void 区划村名优先于户籍地址文本()
    {
        var village = PublicityVillageResolver.ResolveByHukou(
            "柳毛村委会",
            "黑龙江省牡丹江市林口县柳树镇柞木村委会");

        Assert.Equal("柳毛村", village);
    }

    [Fact]
    public void 无区划村名时按户籍地址解析()
    {
        var village = PublicityVillageResolver.ResolveByHukou(
            null,
            "牡丹江市林口县柳树镇柞木村委会");

        Assert.Equal("柞木村", village);
    }

    [Fact]
    public void 导入台账社区与地址可正常归村()
    {
        var village = PublicityVillageResolver.ResolveByHukou(
            "复兴村村民委员会",
            "林口县柳树镇复兴村委会");

        Assert.Equal("复兴村", village);
    }

    [Fact]
    public void 错别字土侭村委会归一土甸子村()
    {
        var village = PublicityVillageResolver.ResolveByHukou(
            null,
            "林口县柳树镇土侭村委会");

        Assert.Equal("土甸子村", village);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("   ", "   ")]
    [InlineData(null, "牡丹江市林口县柳树镇")]
    public void 户籍缺失或无法解析到村_严格归未分组(string? hukouVillage, string? hukouAddress)
    {
        var village = PublicityVillageResolver.ResolveByHukou(hukouVillage, hukouAddress);

        Assert.Equal("未分组", village);
    }

    [Fact]
    public void 非本地户籍地址_严格归未分组()
    {
        var village = PublicityVillageResolver.ResolveByHukou(
            null,
            "黑龙江省牡丹江市爱民区新华街道圣林社区静河小区4-1-503");

        Assert.Equal("未分组", village);
    }

    [Fact]
    public void 原有Resolve兼容导入地址兜底不受影响()
    {
        var village = PublicityVillageResolver.Resolve("柳树镇复兴村172号", null);

        Assert.Equal("复兴村", village);
    }
}
