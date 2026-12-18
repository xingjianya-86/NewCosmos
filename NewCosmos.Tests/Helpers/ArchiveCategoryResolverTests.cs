using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// 停保特困档案补打/档案输出模板分类回归锁：
/// 《特困供养人员取消备案表》只挂「档案_特困取消备案表 / 停止」，故意不挂特困分类码；
/// 补打中心与档案输出按记录状态（Stopped）补挂唯一叶子，在享特困/非特困/变动流程不得混入。
/// </summary>
public class ArchiveCategoryResolverTests
{
    [Theory]
    [InlineData(ClassificationConstants.RuralDestituteScattered)]
    [InlineData(ClassificationConstants.UrbanDestituteScattered)]
    [InlineData(ClassificationConstants.RuralDestituteCentralized)]
    [InlineData(ClassificationConstants.UrbanDestituteCentralized)]
    public void 停保特困档案_补挂取消备案表唯一叶子(string classification)
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", classification, null, ApplicationStatusCodes.STOPPED);

        Assert.Contains(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
        Assert.NotEmpty(categories.Intersect(ArchiveCategoryResolver.DestituteCancelFilingCategories));
    }

    [Fact]
    public void 在享特困档案_不挂取消备案表()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralDestituteScattered, null, ApplicationStatusCodes.APPROVED);

        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
        Assert.Empty(categories.Intersect(ArchiveCategoryResolver.DestituteCancelFilingCategories));
    }

    [Fact]
    public void 停保非特困档案_不挂取消备案表()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralSubsistence, null, ApplicationStatusCodes.STOPPED);

        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
    }

    [Fact]
    public void 变动流程_不混入取消备案表()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralDestituteScattered, "人员变更", ApplicationStatusCodes.STOPPED);

        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
    }

    [Fact]
    public void 补打批量模板库_纳入取消备案表唯一叶子()
    {
        var scope = ArchiveCategoryResolver.GetReprintDomainCategories("FamilyApplication");

        Assert.NotNull(scope);
        Assert.Contains(ArchiveCategoryResolver.DestituteCancelFilingCategory, scope!);
    }
}
