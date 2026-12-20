using NewCosmos.Constants;
using NewCosmos.Services.Domain.ElderlyBenefits;
using Xunit;

namespace NewCosmos.Tests.Domain;

/// <summary>
/// 高龄补发分段计算（ElderlyPaybackCalculator 唯一实现）。
/// 锁点：起算 = max(政策开始 2024-10, 满80周岁次月)；判龄按【上月最后一天】（生日当月不计）；
/// 分段按月标准调价切段，总额 = Σ(段月标准×段月数)。
/// </summary>
public class ElderlyPaybackCalculatorTests
{
    [Theory]
    // 判龄基准 = monthStart 前一天（上月末）：生日当月尚未满龄
    [InlineData(1940, 6, 15, 2024, 6, 83)]   // 2024-06 的上月末=05-31，未过 6 月生日 → 83
    [InlineData(1940, 6, 15, 2024, 7, 84)]   // 2024-07 的上月末=06-30，已过生日 → 84
    [InlineData(1940, 6, 15, 2024, 5, 83)]   // 2024-05 上月末=04-30 → 83
    [InlineData(2000, 1, 1, 2024, 1, 23)]    // 生日当月（2024-01 上月末 2023-12-31）→ 23 而非 24
    public void GetAgeAtMonth_按上月末判龄_生日当月不计(int y, int m, int d, int my, int mm, int expected)
    {
        var age = ElderlyPaybackCalculator.GetAgeAtMonth(new DateTime(y, m, d), new DateTime(my, mm, 1));
        Assert.Equal(expected, age);
    }

    [Fact]
    public void GetCategoryForAge_年龄档位映射()
    {
        Assert.Equal(ElderlyBenefitConstants.Cat100Plus, ElderlyPaybackCalculator.GetCategoryForAge(100, null));
        Assert.Equal(ElderlyBenefitConstants.Cat100Plus, ElderlyPaybackCalculator.GetCategoryForAge(105, null));
        Assert.Equal(ElderlyBenefitConstants.Cat90To99, ElderlyPaybackCalculator.GetCategoryForAge(90, null));
        Assert.Equal(ElderlyBenefitConstants.Cat90To99, ElderlyPaybackCalculator.GetCategoryForAge(99, null));
        // 80-89 且无高补身份 → 其他高龄
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, ElderlyPaybackCalculator.GetCategoryForAge(85, null));
    }

    [Fact]
    public void Calculate_起算于满80次月_非政策起点()
    {
        // 1944-11-15 生日 → 满80 = 2024-11-15 → 次月起算 2024-12（晚于政策 2024-10）
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1944, 11, 15), null, "2025-02", _ => 50m);

        Assert.Equal("2024-12", r.StartMonth);
        Assert.Equal("2025-02", r.EndMonth);
        Assert.Equal(3, r.TotalMonths);      // 2024-12, 2025-01, 2025-02
        Assert.Equal(150m, r.TotalAmount);   // 50 × 3
    }

    [Fact]
    public void Calculate_满80早于政策开始_以政策起点起算()
    {
        // 1930 年生：满80 在 2010 年，远早于政策 2024-10 → 起算 2024-10
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1930, 1, 1), null, "2024-12", _ => 60m);

        Assert.Equal("2024-10", r.StartMonth);
        Assert.Equal(3, r.TotalMonths);      // 2024-10, 11, 12
        Assert.Equal(180m, r.TotalAmount);
    }

    [Fact]
    public void Calculate_跨年龄档自动切段_各段金额分算()
    {
        // 关键语义：getMonthlyAmount 的入参是【分类码】而非月份（标准按档配置）。
        // 1935-05-01 生日：2024-10..2025-05 为 89 岁（其他高龄档），2025-06 上月末满 90 → 进 90-99 档。
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1935, 5, 1), null, "2025-06",
            category => category == ElderlyBenefitConstants.Cat90To99 ? 80m : 50m);

        Assert.Equal(9, r.TotalMonths);      // 2024-10 .. 2025-06
        Assert.Equal(480m, r.TotalAmount);   // 50×8（89岁）+ 80×1（90岁档）
        Assert.Equal(2, r.Segments.Count);   // 跨档必须切段
        Assert.Equal(r.TotalAmount, r.Segments.Sum(s => s.SegmentAmount));
        Assert.Equal(ElderlyBenefitConstants.Cat90To99, r.Segments.Last().CategoryCode);
    }

    /// <summary>本例基准：80-89 档普通 25 元、高补贴 100 元（与 nc_config_standards 的 CAT2/CAT1 一致）。</summary>
    private static decimal StandardByCategory(string category) =>
        category == ElderlyBenefitConstants.CatLowSubsidy ? 100m : 25m;

    [Fact]
    public void Calculate_身份生效月切段_生效月前普通档_当月起高补贴档()
    {
        // 1944-09-09 生日 → 满80 = 2024-09-09 → 起算 2024-10；受理 2026-12 → 止算 2026-12（27 个月）
        // 身份（低保）自 2026-12 起生效 → 2024-10..2026-11 按 CAT2 25 元（26 个月），2026-12 按 CAT1 100 元。
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1944, 9, 9), ElderlyBenefitConstants.IdentityLowSubsidy, "2026-12",
            StandardByCategory, "2026-12");

        Assert.Equal("2024-10", r.StartMonth);
        Assert.Equal("2026-12", r.EndMonth);
        Assert.Equal(27, r.TotalMonths);
        Assert.Equal(750m, r.TotalAmount);            // 25×26 + 100×1
        Assert.Equal(2, r.Segments.Count);
        Assert.Equal(r.TotalAmount, r.Segments.Sum(s => s.SegmentAmount));

        var ordinary = r.Segments[0];
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, ordinary.CategoryCode);
        Assert.Equal(25m, ordinary.MonthlyAmount);
        Assert.Equal("2024-10", ordinary.SegmentStartMonth);
        Assert.Equal("2026-11", ordinary.SegmentEndMonth);
        Assert.Equal(26, ordinary.Months);
        Assert.Equal(650m, ordinary.SegmentAmount);

        var special = r.Segments[1];
        Assert.Equal(ElderlyBenefitConstants.CatLowSubsidy, special.CategoryCode);
        Assert.Equal(100m, special.MonthlyAmount);
        Assert.Equal("2026-12", special.SegmentStartMonth);
        Assert.Equal("2026-12", special.SegmentEndMonth);
        Assert.Equal(1, special.Months);
        Assert.Equal(100m, special.SegmentAmount);
    }

    [Fact]
    public void Calculate_身份生效月为空_全区间按命中身份_旧行为回归()
    {
        // 不传生效月 = 旧行为：27 个月全按高补贴档 100 元（本例改动前库里就是 2700 元单段）
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1944, 9, 9), ElderlyBenefitConstants.IdentityLowSubsidy, "2026-12",
            StandardByCategory);

        Assert.Equal(27, r.TotalMonths);
        Assert.Equal(2700m, r.TotalAmount);
        Assert.Single(r.Segments);
        Assert.Equal(ElderlyBenefitConstants.CatLowSubsidy, r.Segments[0].CategoryCode);
    }

    [Fact]
    public void Calculate_身份生效月晚于止算月_全区间按普通档()
    {
        // 生效月（2027-06）在补发区间之外 → 整段按无身份判普通档 25 元
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1944, 9, 9), ElderlyBenefitConstants.IdentityLowSubsidy, "2026-12",
            StandardByCategory, "2027-06");

        Assert.Equal(27, r.TotalMonths);
        Assert.Equal(675m, r.TotalAmount);            // 25 × 27
        Assert.Single(r.Segments);
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, r.Segments[0].CategoryCode);
    }

    [Fact]
    public void Calculate_身份生效月为审批次月_全区间按普通档()
    {
        // 本例口径：低保 2026-12-03 审批 → 待遇自审批次月 2027-01 起享受，
        // 2027-01 恰好是计发起始月（受理次月），补发止于 2026-12 → 27 个月全按普通档 25 元。
        var r = ElderlyPaybackCalculator.Calculate(
            new DateTime(1944, 9, 9), ElderlyBenefitConstants.IdentityLowSubsidy, "2026-12",
            StandardByCategory, "2027-01");

        Assert.Equal("2024-10", r.StartMonth);
        Assert.Equal("2026-12", r.EndMonth);
        Assert.Equal(27, r.TotalMonths);
        Assert.Equal(675m, r.TotalAmount);            // 25 × 27
        Assert.Single(r.Segments);
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, r.Segments[0].CategoryCode);
    }

    [Theory]
    // 空 / 格式非法 → 恒 true（退化旧行为，按命中身份判档）
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("202612", true)]
    [InlineData("2026-12", true)]   // 生效月当月起生效
    [InlineData("2026-11", true)]
    [InlineData("2027-01", false)]  // 生效月之后的月份尚未生效
    public void IsEffectiveAtMonth_按生效月判定(string? effectiveMonth, bool expected)
    {
        Assert.Equal(expected, ElderlyPaybackCalculator.IsEffectiveAtMonth(new DateTime(2026, 12, 1), effectiveMonth));
    }

    [Fact]
    public void CalculateRange_同一年龄档_按起止月含首尾月累计()
    {
        // 2026-09 至 2026-12 共 4 个月，未跨 90/100 岁档
        var r = ElderlyPaybackCalculator.CalculateRange(
            new DateTime(1940, 1, 1), null, "2026-09", "2026-12", StandardByCategory);

        Assert.Equal("2026-09", r.StartMonth);
        Assert.Equal("2026-12", r.EndMonth);
        Assert.Equal(4, r.TotalMonths);
        Assert.Equal(100m, r.TotalAmount);  // 25 × 4
        Assert.Single(r.Segments);
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, r.Segments[0].CategoryCode);
    }

    [Fact]
    public void CalculateRange_区间跨90岁生日次月_按两段分算()
    {
        // 1936-10-15 生日：2026-09、2026-10 仍 89 岁（其他高龄 25），
        // 2026-11 起按上月末已满 90 岁进 90-99 档（80）
        var r = ElderlyPaybackCalculator.CalculateRange(
            new DateTime(1936, 10, 15), null, "2026-09", "2026-12",
            category => category == ElderlyBenefitConstants.Cat90To99 ? 80m : 25m);

        Assert.Equal(4, r.TotalMonths);
        Assert.Equal(210m, r.TotalAmount);  // 25×2 + 80×2
        Assert.Equal(2, r.Segments.Count);
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, r.Segments[0].CategoryCode);
        Assert.Equal("2026-09", r.Segments[0].SegmentStartMonth);
        Assert.Equal("2026-10", r.Segments[0].SegmentEndMonth);
        Assert.Equal(2, r.Segments[0].Months);
        Assert.Equal(50m, r.Segments[0].SegmentAmount);
        Assert.Equal(ElderlyBenefitConstants.Cat90To99, r.Segments[1].CategoryCode);
        Assert.Equal("2026-11", r.Segments[1].SegmentStartMonth);
        Assert.Equal("2026-12", r.Segments[1].SegmentEndMonth);
        Assert.Equal(2, r.Segments[1].Months);
        Assert.Equal(160m, r.Segments[1].SegmentAmount);
    }

    [Fact]
    public void CalculateRange_身份生效月在区间中间_前段普通后段高补贴()
    {
        // 80-89 档：普通 25，低保高补贴 100；身份 2026-11 起生效
        var r = ElderlyPaybackCalculator.CalculateRange(
            new DateTime(1944, 9, 9), ElderlyBenefitConstants.IdentityLowSubsidy,
            "2026-09", "2026-12", StandardByCategory, "2026-11");

        Assert.Equal(4, r.TotalMonths);
        Assert.Equal(250m, r.TotalAmount);  // 25×2 + 100×2
        Assert.Equal(2, r.Segments.Count);
        Assert.Equal(ElderlyBenefitConstants.CatOtherElderly, r.Segments[0].CategoryCode);
        Assert.Equal("2026-09", r.Segments[0].SegmentStartMonth);
        Assert.Equal("2026-10", r.Segments[0].SegmentEndMonth);
        Assert.Equal(ElderlyBenefitConstants.CatLowSubsidy, r.Segments[1].CategoryCode);
        Assert.Equal("2026-11", r.Segments[1].SegmentStartMonth);
        Assert.Equal("2026-12", r.Segments[1].SegmentEndMonth);
    }

    [Fact]
    public void CalculateRange_起止月非法或倒置_返回空结果()
    {
        var badFormat = ElderlyPaybackCalculator.CalculateRange(
            new DateTime(1940, 1, 1), null, "2026-9", "2026-12", StandardByCategory);
        var reversed = ElderlyPaybackCalculator.CalculateRange(
            new DateTime(1940, 1, 1), null, "2026-12", "2026-09", StandardByCategory);

        Assert.Equal(0, badFormat.TotalMonths);
        Assert.Empty(badFormat.Segments);
        Assert.Equal(0, reversed.TotalMonths);
        Assert.Empty(reversed.Segments);
    }
}
