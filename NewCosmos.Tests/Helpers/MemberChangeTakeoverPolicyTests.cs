using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 普通保存「名册结构变化 → 家庭成员变更（停旧建新）」准入判定。
/// 重点锁死：草稿/异地协助/已提交不得接管（没有旧档案可停，状态机禁止 Draft→Stopped），
/// 否则草稿保存后再点提交会误弹「停止旧档案并建立新档案」（2026-12 邹吉伦实测）。
/// </summary>
public class MemberChangeTakeoverPolicyTests
{
    [Theory]
    [InlineData(ApplicationStatusCodes.DRAFT)]
    [InlineData(ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT)]
    [InlineData(ApplicationStatusCodes.SUBMITTED)]
    [InlineData(ApplicationStatusCodes.REFUSED)]
    [InlineData(ApplicationStatusCodes.STOPPED)]
    [InlineData("")]
    [InlineData(null)]
    public void 未进入保障的档案_不接管(string? status)
    {
        Assert.False(MemberChangeTakeoverPolicy.IsAllowed(status, isCompletionMode: false, hasLoadedBaseline: true));
        Assert.False(MemberChangeTakeoverPolicy.IsInForce(status));
    }

    [Theory]
    [InlineData(ApplicationStatusCodes.APPROVED)]
    [InlineData(ApplicationStatusCodes.COMPLETED)]
    public void 已进入保障的档案_允许接管(string status)
    {
        Assert.True(MemberChangeTakeoverPolicy.IsAllowed(status, isCompletionMode: false, hasLoadedBaseline: true));
        Assert.True(MemberChangeTakeoverPolicy.IsInForce(status));
    }

    [Fact]
    public void 数据补全模式_即使已审批也不接管()
    {
        Assert.False(MemberChangeTakeoverPolicy.IsAllowed(
            ApplicationStatusCodes.APPROVED, isCompletionMode: true, hasLoadedBaseline: true));
    }

    [Fact]
    public void 无加载基准_即使已审批也不接管()
    {
        Assert.False(MemberChangeTakeoverPolicy.IsAllowed(
            ApplicationStatusCodes.APPROVED, isCompletionMode: false, hasLoadedBaseline: false));
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("DRAFT")]
    public void 状态码大小写不符_按未进入保障处理(string status)
    {
        Assert.False(MemberChangeTakeoverPolicy.IsInForce(status));
    }
}
