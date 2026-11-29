using NewCosmos.Services.Core;
using Xunit;

namespace NewCosmos.Tests.Services;

/// <summary>
/// 在线更新版本判定机制验证（<see cref="UpdateService.CompareVersions"/>）。
/// <para>
/// 回答的问题：**2.0.x 客户端能否收到 2.1.x 更新**。
/// 判定式复刻自 <c>UpdateService.CheckAsync</c>（UpdateService.cs:104-106）：
/// <code>
/// updateAvailable = CompareVersions(latest, current) &gt; 0;
/// forceUpdate     = updateAvailable &amp;&amp; (forceByManifest || CompareVersions(minSupported, current) &gt; 0);
/// </code>
/// 本类只锁纯逻辑，不发网络请求。
/// </para>
/// </summary>
public class UpdateVersionCompareTests
{
    /// <summary>与 CheckAsync 完全同式的判定入口，便于逐用例断言两个结论。</summary>
    private static (bool Available, bool Force) Decide(
        string latest, string minSupported, string current, bool forceByManifest = false)
    {
        var available = UpdateService.CompareVersions(latest, current) > 0;
        var force = available
            && (forceByManifest || UpdateService.CompareVersions(minSupported, current) > 0);
        return (available, force);
    }

    // ── 核心问题：2.0.x 能否收到 2.1.x ─────────────────────────────

    /// <summary>清单 2.1.x vs 本机 2.0.x 必须判为「有更新」。</summary>
    [Theory]
    [InlineData("2.1.20261130", "2.0.20261129")] // 跨 minor，日期推进
    [InlineData("2.1.0", "2.0.20261129")]         // 跨 minor，最小第三段
    [InlineData("2.1.20261130", "2.0.20261128")]  // 跨 minor，老一天的基线
    [InlineData("3.0.20261130", "2.0.20261129")]  // 跨 major
    [InlineData("2.0.20261130", "2.0.20261129")]  // 同 minor，日期推进
    [InlineData("2.0.20261201", "2.0.20261129")]  // 同 minor，跨月
    public void NewerMinorOrPatch_IsUpdateAvailable(string latest, string current)
    {
        var (available, _) = Decide(latest, latest, current);
        Assert.True(available, $"清单 {latest} 应比本机 {current} 更新");
    }

    // ── 不该提示的场景 ─────────────────────────────────────────────

    /// <summary>同一版本不得重复提示更新。</summary>
    [Theory]
    [InlineData("2.0.20261129", "2.0.20261129")]
    [InlineData("2.1.20261130", "2.1.20261130")]
    public void SameVersion_NoUpdate(string latest, string current)
    {
        Assert.False(Decide(latest, latest, current).Available);
    }

    /// <summary>本机比清单新（回滚/本地抢先升级）不得提示更新。</summary>
    [Theory]
    [InlineData("2.0.20261128", "2.0.20261129")]
    [InlineData("1.2.20261124", "2.0.20261129")]
    public void OlderLatest_NoUpdate(string latest, string current)
    {
        Assert.False(Decide(latest, latest, current).Available);
    }

    // ── 版本号规范化与兜底 ─────────────────────────────────────────

    /// <summary>NormalizeVersion 剥 v/V 前缀并去空白，手工打的标签不致判定失效。</summary>
    [Theory]
    [InlineData("v2.1.20261130", "2.0.20261129")]
    [InlineData("V2.1.20261130", "v2.0.20261129")]
    [InlineData(" 2.1.20261130 ", "2.0.20261129")]
    public void PrefixAndWhitespace_AreNormalized(string latest, string current)
    {
        Assert.True(UpdateService.CompareVersions(latest, current) > 0);
    }

    /// <summary>解析失败回退字符串序比较——畸形版本号必须给出确定结论，不能抛异常。</summary>
    [Theory]
    [InlineData("2.1.x", "2.0.20261129", 1)] // '1' &gt; '0' → 落后判定翻正
    [InlineData("2.1", "2.0.20261129", 1)]
    [InlineData("", "2.0.20261129", -1)]     // NormalizeVersion("") → "0.0"
    public void Unparsable_FallsBackToOrdinal_NoThrow(string latest, string current, int expectedSign)
    {
        Assert.Equal(expectedSign, Math.Sign(UpdateService.CompareVersions(latest, current)));
    }

    // ── 强制升级分支 ───────────────────────────────────────────────

    /// <summary>
    /// 发版脚本默认 <c>minSupported = 版本号本身</c>（publish_release.ps1:57），
    /// 所以**成功发布 2.1.x 后，2.0.x 客户端会被强制升级**——
    /// 「收不到」时最容易误判成机制拦人，实际是压根没发上去。
    /// </summary>
    [Theory]
    // latest,            current,             minSupported,      manifestForce, expectForce
    [InlineData("2.1.20261130", "2.0.20261129", "2.1.20261130", false, true)]  // 默认 minSupported=本版 → 强制
    [InlineData("2.1.20261130", "2.0.20261129", "2.0.20261129", false, false)] // -SoftUpdate：minSupported=上一版 → 非强制
    [InlineData("2.1.20261130", "2.0.20261129", "2.0.20261129", true, true)]   // 清单 force=true → 强制
    [InlineData("2.1.20261130", "2.1.20261130", "2.1.20261130", true, false)]  // 已是最新 → 不提示
    [InlineData("2.0.20261128", "2.0.20261129", "2.0.20261128", true, false)]  // 清单落后本机 → 不提示
    public void ForceUpdate_Decision(
        string latest, string current, string minSupported, bool manifestForce, bool expectForce)
    {
        var (available, force) = Decide(latest, minSupported, current, manifestForce);
        Assert.Equal(expectForce, force);
        // force 只在「有更新」时才可能为 true
        if (force) Assert.True(available);
    }

    // ── 线上实测基线 ───────────────────────────────────────────────

    /// <summary>
    /// 线上 stable/update.json 与 android/update.json 实测均为
    /// <c>latestVersion = minSupportedVersion = 2.0.20261129</c>（2026-11-28 发布）。
    /// </summary>
    [Fact]
    public void LiveManifest_2_0_20261129_Behavior()
    {
        const string live = "2.0.20261129";

        // 本机同版本 → 已是最新，不提示（这正是「2.0.x 收不到 2.1.x」的直接表现）
        Assert.False(Decide(live, live, live).Available);

        // 老版本客户端仍能正常收到升级 → 既有升级链路未被破坏
        Assert.True(Decide(live, live, "2.0.20261128").Available);
        Assert.True(Decide(live, live, "1.2.20261124").Available);
        Assert.True(Decide(live, live, "1.1.20261019").Available);

        // 一旦 2.1.x 真发布上去（latest/minSupported 都变 2.1），2.0.x 立刻可升且被强制
        const string next = "2.1.20261130";
        var (available, force) = Decide(next, next, live);
        Assert.True(available);
        Assert.True(force);
    }
}
