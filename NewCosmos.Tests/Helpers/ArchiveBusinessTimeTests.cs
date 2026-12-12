using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 补打中心档案业务时间：普通档案=首次审批（无则更新时间）；
/// 户主死亡/户主变更接续新档=建档与首次审批较晚者——修复停旧建新继承旧档
/// first_approved_at 后被归到历史月份、当月“应出档”名单缺席的问题。
/// </summary>
public class ArchiveBusinessTimeTests
{
    private static readonly DateTime Created = new(2026, 11, 30, 10, 4, 21);
    private static readonly DateTime Updated = new(2026, 11, 30, 10, 41, 51);
    private static readonly DateTime OldApproved = new(2024, 3, 1);

    [Fact]
    public void 普通档案_取首次审批时间()
    {
        var result = ArchiveBusinessTime.Resolve(Created, OldApproved, Updated, 0, null);

        Assert.Equal(OldApproved, result);
    }

    [Fact]
    public void 普通档案_无首次审批_取更新时间()
    {
        var result = ArchiveBusinessTime.Resolve(Created, null, Updated, 0, null);

        Assert.Equal(Updated, result);
    }

    [Fact]
    public void 户主死亡接续_继承旧审批_取建档时间()
    {
        var result = ArchiveBusinessTime.Resolve(
            Created, OldApproved, Updated, 826, ChainTypeConstants.HOUSEHOLD_DEATH);

        Assert.Equal(Created, result);
    }

    [Fact]
    public void 户主变更接续_同口径取较晚者()
    {
        var result = ArchiveBusinessTime.Resolve(
            Created, OldApproved, Updated, 826, ChainTypeConstants.HEAD_CHANGE);

        Assert.Equal(Created, result);
    }

    [Fact]
    public void 换户接续_审批晚于建档_取审批时间()
    {
        var created = new DateTime(2026, 8, 24);
        var approved = new DateTime(2026, 9, 21);

        var result = ArchiveBusinessTime.Resolve(
            created, approved, created, 51, ChainTypeConstants.HOUSEHOLD_DEATH);

        Assert.Equal(approved, result);
    }

    [Fact]
    public void 换户接续_无首次审批_取建档时间()
    {
        var result = ArchiveBusinessTime.Resolve(
            Created, null, Updated, 826, ChainTypeConstants.HOUSEHOLD_DEATH);

        Assert.Equal(Created, result);
    }

    [Fact]
    public void 非换户接续_保持首次审批时间()
    {
        var result = ArchiveBusinessTime.Resolve(
            Created, OldApproved, Updated, 826, ChainTypeConstants.CATEGORY_REBUILD);

        Assert.Equal(OldApproved, result);
    }

    [Fact]
    public void 无上游档案ID_即使链类型是换户_仍按普通档案()
    {
        var result = ArchiveBusinessTime.Resolve(
            Created, OldApproved, Updated, 0, ChainTypeConstants.HOUSEHOLD_DEATH);

        Assert.Equal(OldApproved, result);
    }
}
