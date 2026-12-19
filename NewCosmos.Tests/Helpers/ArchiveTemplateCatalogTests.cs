using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 补打中心统一适用模板清单分组口径回归锁（PC/Web 镜像）：
/// 停保特困取消备案表必须进入「状态专项」组而不是丢失在变动文书模式之外；
/// 动态记录默认只勾主表/变动文书/状态专项，整档材料仅展示。
/// </summary>
public class ArchiveTemplateCatalogTests
{
    private static ArchiveTemplateCatalog.CategoryGroups DestituteStoppedGroups()
        => ArchiveTemplateCatalog.ResolveGroups(
            "FamilyApplication",
            ClassificationConstants.RuralDestituteScattered,
            null,
            ApplicationStatusCodes.STOPPED);

    [Fact]
    public void 停保特困_分组含状态专项且整档不含取消备案表叶子()
    {
        var groups = DestituteStoppedGroups();

        Assert.Contains(ArchiveCategoryResolver.DestituteCancelFilingCategory, groups.Status);
        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, groups.Archive);
        Assert.Contains(ArchiveCategoryResolver.DestituteCancelFilingCategory, groups.All);
        Assert.Contains(ClassificationConstants.RuralDestituteScattered, groups.Archive);
        Assert.Contains("档案_变更告知书", groups.Change);
    }

    [Fact]
    public void 在享特困_无状态专项()
    {
        var groups = ArchiveTemplateCatalog.ResolveGroups(
            "FamilyApplication",
            ClassificationConstants.RuralDestituteScattered,
            null,
            ApplicationStatusCodes.APPROVED);

        Assert.Empty(groups.Status);
        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, groups.All);
    }

    [Fact]
    public void 停保非特困_无状态专项()
    {
        var groups = ArchiveTemplateCatalog.ResolveGroups(
            "FamilyApplication",
            ClassificationConstants.RuralSubsistence,
            null,
            ApplicationStatusCodes.STOPPED);

        Assert.Empty(groups.Status);
        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, groups.All);
    }

    [Fact]
    public void 非低收入域_不变动文书分组()
    {
        var groups = ArchiveTemplateCatalog.ResolveGroups("TempRelief", "Large");

        Assert.Empty(groups.Change);
        Assert.Empty(groups.Status);
    }

    [Fact]
    public void 模板归组_状态专项优先于变动文书()
    {
        var groups = DestituteStoppedGroups();

        Assert.Equal(
            ArchiveTemplateCatalog.GroupStatus,
            ArchiveTemplateCatalog.ResolveGroup(
                new[] { ArchiveCategoryResolver.DestituteCancelFilingCategory, "停止" }, groups));
        Assert.Equal(
            ArchiveTemplateCatalog.GroupChange,
            ArchiveTemplateCatalog.ResolveGroup(
                new[] { "档案_变更告知书", ClassificationConstants.Ineligible }, groups));
        Assert.Equal(
            ArchiveTemplateCatalog.GroupArchive,
            ArchiveTemplateCatalog.ResolveGroup(
                new[] { ClassificationConstants.RuralDestituteScattered, "新增" }, groups));
    }

    [Fact]
    public void 动态记录默认勾选_只勾主表变动文书和状态专项()
    {
        var groups = DestituteStoppedGroups();

        Assert.True(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileDynamicRecord,
            ArchiveTemplateCatalog.GroupMain,
            new[] { "变更档案" },
            groups));
        Assert.True(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileDynamicRecord,
            ArchiveTemplateCatalog.GroupChange,
            new[] { "档案_变更告知书" },
            groups,
            TemplateDocTypes.ChangeNotice));
        Assert.True(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileDynamicRecord,
            ArchiveTemplateCatalog.GroupStatus,
            new[] { ArchiveCategoryResolver.DestituteCancelFilingCategory, "停止" },
            groups));
        Assert.False(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileDynamicRecord,
            ArchiveTemplateCatalog.GroupArchive,
            new[] { ClassificationConstants.RuralDestituteScattered },
            groups));
    }

    [Fact]
    public void 低收入补打默认勾选_整档和状态专项勾_纯变动文书不勾()
    {
        var groups = DestituteStoppedGroups();

        Assert.True(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileFamilyApplication,
            ArchiveTemplateCatalog.GroupArchive,
            new[] { ClassificationConstants.RuralDestituteScattered },
            groups));
        Assert.True(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileFamilyApplication,
            ArchiveTemplateCatalog.GroupStatus,
            new[] { ArchiveCategoryResolver.DestituteCancelFilingCategory, "停止" },
            groups));
        Assert.True(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileFamilyApplication,
            ArchiveTemplateCatalog.GroupChange,
            new[] { "档案_变更告知书" },
            groups,
            TemplateDocTypes.ChangeNotice));
        Assert.False(ArchiveTemplateCatalog.IsDefaultSelected(
            ArchiveTemplateCatalog.ProfileFamilyApplication,
            ArchiveTemplateCatalog.GroupChange,
            new[] { "档案_增员减员调整表" },
            groups));
    }

    [Fact]
    public void 分组排序_动态记录变动文书在整档材料之前()
    {
        Assert.True(
            ArchiveTemplateCatalog.GetGroupSort(
                ArchiveTemplateCatalog.ProfileDynamicRecord,
                ArchiveTemplateCatalog.GroupChange)
            < ArchiveTemplateCatalog.GetGroupSort(
                ArchiveTemplateCatalog.ProfileDynamicRecord,
                ArchiveTemplateCatalog.GroupArchive));

        Assert.True(
            ArchiveTemplateCatalog.GetGroupSort(
                ArchiveTemplateCatalog.ProfileFamilyApplication,
                ArchiveTemplateCatalog.GroupArchive)
            < ArchiveTemplateCatalog.GetGroupSort(
                ArchiveTemplateCatalog.ProfileFamilyApplication,
                ArchiveTemplateCatalog.GroupChange));
    }
}
