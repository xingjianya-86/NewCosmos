using NewCosmos.Constants;
using NewCosmos.Services.Domain.ElderlyBenefits;
using Xunit;

namespace NewCosmos.Tests.Domain;

/// <summary>
/// 高龄多发追缴周期口径（与 Web 端同源）：去世人员死亡当月不计算，追缴最早从死亡次月起算。
/// </summary>
public class ElderlyRecoverPeriodTests
{
    [Fact]
    public void GetStartMonthAfterDeath_取死亡次月()
    {
        Assert.Equal("2026-10", ElderlyRecoverPeriod.GetStartMonthAfterDeath(new DateTime(2026, 9, 24)));
        Assert.Equal("2027-01", ElderlyRecoverPeriod.GetStartMonthAfterDeath(new DateTime(2026, 12, 31)));
        Assert.Equal(string.Empty, ElderlyRecoverPeriod.GetStartMonthAfterDeath(null));
    }

    [Fact]
    public void NormalizeStartMonth_死亡当月被修正为次月_更晚起算月保留()
    {
        var death = new DateTime(2026, 9, 24);

        Assert.Equal("2026-10", ElderlyRecoverPeriod.NormalizeStartMonth(
            ElderlyBenefitConstants.StopReasonDeceased, death, "2026-09"));
        Assert.Equal("2026-10", ElderlyRecoverPeriod.NormalizeStartMonth(
            ElderlyBenefitConstants.StopReasonDeceased, death, "2026-08"));
        Assert.Equal("2026-11", ElderlyRecoverPeriod.NormalizeStartMonth(
            ElderlyBenefitConstants.StopReasonDeceased, death, "2026-11"));
        // 非去世原因不受死亡日期约束
        Assert.Equal("2026-09", ElderlyRecoverPeriod.NormalizeStartMonth(
            ElderlyBenefitConstants.StopReasonMovedOut, death, "2026-09"));
    }

    [Fact]
    public void ValidateRange_死亡当月不计提示_死亡当月办理提示暂无多发月份()
    {
        var death = new DateTime(2026, 9, 24);

        Assert.Equal(
            ElderlyRecoverPeriod.DeathMonthExcludedMessage,
            ElderlyRecoverPeriod.ValidateRange(
                ElderlyBenefitConstants.StopReasonDeceased, death, "2026-09", "2026-12"));
        Assert.Null(ElderlyRecoverPeriod.ValidateRange(
            ElderlyBenefitConstants.StopReasonDeceased, death, "2026-10", "2026-12"));

        var deathInCurrentMonth = new DateTime(2026, 12, 5);
        Assert.Equal(
            ElderlyRecoverPeriod.NoOverdueMonthsMessage,
            ElderlyRecoverPeriod.ValidateRange(
                ElderlyBenefitConstants.StopReasonDeceased, deathInCurrentMonth, "2027-01", "2026-12"));
        Assert.Null(ElderlyRecoverPeriod.ValidateRange(
            ElderlyBenefitConstants.StopReasonCertificationFail, deathInCurrentMonth, "2026-12", "2026-12"));
    }
}
