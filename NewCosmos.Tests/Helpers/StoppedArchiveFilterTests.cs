using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 停保/退出统计 SQL 片段（AGENTS §8 单点口径）——重点锁死"真·首拒"排除三要素，
/// 防止再次把首次申请即被拒的档案（app110）算进退出对象/停保统计。
/// </summary>
public class StoppedArchiveFilterTests
{
    [Fact]
    public void 首拒排除片段_包含三要素()
    {
        var sql = StoppedArchiveFilter.NotFirstRefusalSql("a");

        // ① 自身为停保码 ② 从未审批享受 ③ 链上无在保前分类
        Assert.Contains("a.classification_result IN (", sql);
        Assert.Contains("a.first_approved_at IS NULL", sql);
        Assert.Contains("NOT EXISTS", sql);
        Assert.Contains("c.old_classification NOT IN (", sql);
        Assert.Contains("c.application_id = a.id OR c.new_application_id = a.id", sql);
    }

    [Fact]
    public void 首拒排除片段_覆盖全部停保码()
    {
        var sql = StoppedArchiveFilter.NotFirstRefusalSql("a");

        foreach (var code in ClassificationConstants.StopCategoryCodes)
            Assert.Contains($"'{code}'", sql);
    }

    [Fact]
    public void 首拒排除片段_按别名替换()
    {
        var sql = StoppedArchiveFilter.NotFirstRefusalSql("nc_biz_applications");

        Assert.Contains("nc_biz_applications.first_approved_at IS NULL", sql);
        Assert.Contains("nc_biz_applications.id", sql);
        Assert.DoesNotContain(" a.", sql);
    }

    [Fact]
    public void 首拒排除片段_以AND_NOT开头可直接追加WHERE()
    {
        var sql = StoppedArchiveFilter.NotFirstRefusalSql("a").TrimStart();

        Assert.StartsWith("AND NOT (", sql);
    }

    [Fact]
    public void 退出停保接续片段_户主死亡当日停旧建新放行()
    {
        var sql = StoppedArchiveFilter.NotRebuildContinuationForExitSql("a").TrimStart();

        Assert.StartsWith("AND (", sql);
        Assert.Contains("nc_biz_change_records hd", sql);
        Assert.Contains("hd.change_type = 'HouseholdDeath'", sql);
        Assert.Contains("hd.triggered_stop = TRUE", sql);
        Assert.Contains("hd.new_application_id IS NOT NULL", sql);
        Assert.Contains("hd.change_date = a.stop_date", sql);
        Assert.Contains("hd.deleted_at IS NULL", sql);
        Assert.Contains("EXISTS", sql);
        Assert.Contains("n.original_application_id = a.id", sql);
    }

    [Fact]
    public void 退出停保接续片段_按别名替换()
    {
        var sql = StoppedArchiveFilter.NotRebuildContinuationForExitSql("nc_biz_applications");

        Assert.Contains("hd.application_id = nc_biz_applications.id", sql);
        Assert.Contains("hd.change_date = nc_biz_applications.stop_date", sql);
        Assert.Contains("n.original_application_id = nc_biz_applications.id", sql);
        Assert.DoesNotContain(" a.", sql);
    }

    [Fact]
    public void 通用同大类接续片段_不含户主死亡放行()
    {
        var sql = StoppedArchiveFilter.NotRebuildContinuationSql("a");

        Assert.Contains("AND NOT EXISTS", sql);
        Assert.Contains("n.original_application_id = a.id", sql);
        Assert.DoesNotContain("HouseholdDeath", sql);
    }
}
