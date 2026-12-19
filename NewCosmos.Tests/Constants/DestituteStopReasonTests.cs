using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Tests.Constants;

/// <summary>
/// 特困取消备案表输出口径：
/// 停发时间=整句「于{次月1日}停止其特困{分散|集中}供养待遇。」（无空格）；
/// 停发原因=详细文本（app.StopReason，户主死亡补死亡原因，空原因回退停保变更原因/其他），不再输出 ☑/□ 五行选择。
/// </summary>
public class DestituteStopReasonTests
{
    // 停发办理日 2026-12-16 → 待遇停止生效日取次月 1 日（2027-01-01）。
    private static readonly DateTime StopDate = new(2026, 12, 16);

    [Fact]
    public void 停发时间_分散供养整句_无空格()
        => Assert.Equal("于2027年1月1日停止其特困分散供养待遇。",
            DestituteStopReason.BuildStopTimeSentence(StopDate, "Scattered", "RuralDestituteScattered"));

    [Fact]
    public void 停发时间_集中供养整句()
        => Assert.Equal("于2027年1月1日停止其特困集中供养待遇。",
            DestituteStopReason.BuildStopTimeSentence(StopDate, "Centralized", "RuralDestituteCentralized"));

    [Fact]
    public void 停发时间_供养方式缺失时按分类码兜底()
        => Assert.Equal("于2027年1月1日停止其特困分散供养待遇。",
            DestituteStopReason.BuildStopTimeSentence(StopDate, null, "UrbanDestituteScattered"));

    [Fact]
    public void 停发时间_完全取不到供养方式时省略()
        => Assert.Equal("于2027年1月1日停止其特困供养待遇。",
            DestituteStopReason.BuildStopTimeSentence(StopDate, "", ""));

    [Fact]
    public void 停发时间_次月1日_普通月份()
        => Assert.Equal("于2027年2月1日停止其特困分散供养待遇。",
            DestituteStopReason.BuildStopTimeSentence(new DateTime(2027, 1, 15), "Scattered", "RuralDestituteScattered"));

    [Fact]
    public void 停发时间_办理日恰为月初仍取次月1日()
        => Assert.Equal("于2027年4月1日停止其特困集中供养待遇。",
            DestituteStopReason.BuildStopTimeSentence(new DateTime(2027, 3, 1), "Centralized", "RuralDestituteCentralized"));

    [Fact]
    public void 停发时间_无日期返回空串()
        => Assert.Equal(string.Empty, DestituteStopReason.BuildStopTimeSentence(null, "Scattered", null));

    [Fact]
    public void 停发原因_户主死亡补死亡原因()
        => Assert.Equal("户主死亡（因病自然死亡）",
            DestituteStopReason.BuildReasonText(ChangeReasonTypeConstants.HeadDeceased, "因病自然死亡"));

    [Fact]
    public void 停发原因_其他停保原样输出()
        => Assert.Equal("经济复核后 由 低保转入收入超标",
            DestituteStopReason.BuildReasonText("经济复核后 由 低保转入收入超标", "因病自然死亡"));

    [Fact]
    public void 停发原因_原因为空回退死亡原因再回退变更原因()
    {
        Assert.Equal("户主死亡（因病自然死亡）", DestituteStopReason.BuildReasonText(" ", "因病自然死亡"));
        Assert.Equal("复核判定不合格 · 收入超标",
            DestituteStopReason.BuildReasonText(null, null, "复核判定不合格 · 收入超标"));
        Assert.Equal("其他", DestituteStopReason.BuildReasonText("", "", ""));
    }

    [Fact]
    public void 停发原因_不再输出五行勾选()
    {
        var text = DestituteStopReason.BuildReasonText("户主死亡", "因病自然死亡");
        Assert.DoesNotContain("☑", text);
        Assert.DoesNotContain("□", text);
        Assert.DoesNotContain("\n", text);
    }
}
