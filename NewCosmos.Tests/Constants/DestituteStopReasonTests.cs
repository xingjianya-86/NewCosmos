using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Tests.Constants;

public class DestituteStopReasonTests
{
    [Theory]
    [InlineData(2026, 11, 30, "Centralized", "RuralDestituteCentralized", 2026, 12, "于2027年1月1日停止其特困集中供养待遇。")]
    [InlineData(2026, 12, 24, "Scattered", "RuralDestituteScattered", 2027, 1, "于2027年2月1日停止其特困分散供养待遇。")]
    [InlineData(2026, 6, 19, "Centralized", "RuralDestituteCentralized", 2026, 7, "于2026年8月1日停止其特困集中供养待遇。")]
    [InlineData(2026, 12, 16, null, "UrbanDestituteScattered", 2026, 12, "于2027年1月1日停止其特困分散供养待遇。")]
    [InlineData(2026, 12, 16, "", "", 2026, 12, "于2027年1月1日停止其特困供养待遇。")]
    public void 停发时间_按业务月次月1日生成整句(
        int y, int m, int d, string? supportType, string classification,
        int businessYear, int businessMonth, string expected)
        => Assert.Equal(expected, DestituteStopReason.BuildStopTimeSentence(
            new DateTime(y, m, d), supportType, classification, businessYear, businessMonth));

    [Fact]
    public void 停发时间_无日期返回空串()
        => Assert.Equal(string.Empty, DestituteStopReason.BuildStopTimeSentence(null, "Scattered", null, 2026, 12));

    [Fact]
    public void 停发原因_户主死亡补死亡原因()
        => Assert.Equal("户主死亡（因病自然死亡）",
            DestituteStopReason.BuildReasonText(ChangeReasonTypeConstants.HeadDeceased, "因病自然死亡"));

    [Fact]
    public void 停发原因_其他停保原样输出()
        => Assert.Equal("经济复核后 由 低保转入收入超标",
            DestituteStopReason.BuildReasonText("经济复核后 由 低保转入收入超标", "因病自然死亡"));

    [Fact]
    public void 停发原因_回退顺序与详情文本()
    {
        Assert.Equal("户主死亡（因病自然死亡）", DestituteStopReason.BuildReasonText(" ", "因病自然死亡"));
        Assert.Equal("其他", DestituteStopReason.BuildReasonText("", "", ""));

        var text = DestituteStopReason.BuildReasonText("户主死亡", "因病自然死亡");
        Assert.DoesNotContain("☑", text);
        Assert.DoesNotContain("□", text);
        Assert.DoesNotContain("\n", text);
    }
}
