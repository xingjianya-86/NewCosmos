using NewCosmos.Services.Domain.ArchiveManagement;
using Xunit;

namespace NewCosmos.Tests;

/// <summary>
/// 赡养人费用输出口径（与 Web 端共用 ArchiveFields 源）：无赡养能力者金额一律按 0 输出。
/// </summary>
public class SupporterFeePolicyTests
{
    [Fact]
    public void EffectiveFee_有赡养能力_保留原金额()
    {
        Assert.Equal(126.40m, SupporterFeePolicy.EffectiveMonthly(true, 126.40m));
        Assert.Equal(3033.60m, SupporterFeePolicy.EffectiveAnnual(true, 3033.60m));
    }

    [Fact]
    public void EffectiveFee_无赡养能力_即使库内残留金额也按0()
    {
        Assert.Equal(0m, SupporterFeePolicy.EffectiveMonthly(false, 126.40m));
        Assert.Equal(0m, SupporterFeePolicy.EffectiveAnnual(false, 3033.60m));
    }

    [Fact]
    public void 零金额显示文本_固定()
    {
        Assert.Equal("0.00", SupporterFeePolicy.ZeroAmount);
        Assert.Equal("零元整", SupporterFeePolicy.ZeroAmountChinese);
    }
}
