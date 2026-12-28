using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Services.Domain.ChangeManagement;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 特困人员变更供养方式/变更供养机构口径：方向判定、勾选框文本、评估结果、生效整句、必填材料校验。
/// </summary>
public class DestituteSupportChangeHelperTests
{
    [Fact]
    public void 方向判定_三种方向与无变化()
    {
        Assert.Equal(
            DestituteSupportChangeHelper.DirectionScatteredToCentralized,
            DestituteSupportChangeHelper.ResolveDirection("Scattered", "Centralized", 0, 10));
        Assert.Equal(
            DestituteSupportChangeHelper.DirectionCentralizedToScattered,
            DestituteSupportChangeHelper.ResolveDirection("Centralized", "Scattered", 10, 0));
        Assert.Equal(
            DestituteSupportChangeHelper.DirectionCentralizedInstitutionChange,
            DestituteSupportChangeHelper.ResolveDirection("Centralized", "Centralized", 10, 11));
        Assert.Equal(string.Empty,
            DestituteSupportChangeHelper.ResolveDirection("Centralized", "Centralized", 10, 10));
        Assert.Equal(string.Empty,
            DestituteSupportChangeHelper.ResolveDirection("Scattered", "Scattered", 0, 0));
    }

    [Fact]
    public void 供养方式名称与归一()
    {
        Assert.Equal("集中供养", DestituteSupportChangeHelper.ModeName("Centralized"));
        Assert.Equal("分散供养", DestituteSupportChangeHelper.ModeName("Scattered"));
        Assert.Equal("集中供养", DestituteSupportChangeHelper.ModeName("集中供养"));
        Assert.Equal("分散供养", DestituteSupportChangeHelper.ModeName("分散"));
        Assert.Equal(string.Empty, DestituteSupportChangeHelper.ModeName(null));
    }

    [Fact]
    public void 材料需求_跨方式需评估报告_集中换机构不需要()
    {
        Assert.True(DestituteSupportChangeHelper.RequiresAssessmentReport(
            DestituteSupportChangeHelper.DirectionScatteredToCentralized));
        Assert.True(DestituteSupportChangeHelper.RequiresAssessmentReport(
            DestituteSupportChangeHelper.DirectionCentralizedToScattered));
        Assert.False(DestituteSupportChangeHelper.RequiresAssessmentReport(
            DestituteSupportChangeHelper.DirectionCentralizedInstitutionChange));

        Assert.True(DestituteSupportChangeHelper.RequiresAgreement(
            DestituteSupportChangeHelper.DirectionScatteredToCentralized));
        Assert.True(DestituteSupportChangeHelper.RequiresAgreement(
            DestituteSupportChangeHelper.DirectionCentralizedToScattered));
        Assert.True(DestituteSupportChangeHelper.RequiresAgreement(
            DestituteSupportChangeHelper.DirectionCentralizedInstitutionChange));
    }

    [Fact]
    public void 评估事项_方框选择格式()
    {
        Assert.Equal("自主吃饭：☑能 □不能", DestituteSupportChangeHelper.AssessmentItemText("自主吃饭", 1));
        Assert.Equal("自主吃饭：□能 ☑不能", DestituteSupportChangeHelper.AssessmentItemText("自主吃饭", 0));
        Assert.Equal("自主洗澡：☑能 □不能", DestituteSupportChangeHelper.AssessmentItemText("自主洗澡", 1));
    }

    [Theory]
    [InlineData(6, true, false, false)]
    [InlineData(5, false, true, false)]
    [InlineData(4, false, true, false)]
    [InlineData(3, false, true, false)]
    [InlineData(2, false, false, true)]
    [InlineData(0, false, false, true)]
    public void 评估结果_按能完成项数三选一(int completed, bool full, bool partial, bool completeLoss)
    {
        var r = DestituteSupportChangeHelper.BuildAssessmentResultTexts(completed);
        Assert.Equal($"{(full ? "☑" : "□")}具备生活自理能力", r.Result1);
        Assert.Equal($"{(partial ? "☑" : "□")}部分丧失生活自理能力", r.Result2);
        Assert.Equal($"{(completeLoss ? "☑" : "□")}完全丧失生活自理能力", r.Result3);
    }

    [Fact]
    public void 生效整句_业务周期次月1日()
    {
        var effective = DestituteSupportChangeHelper.ResolveEffectiveDate(2026, 12);
        Assert.Equal(new DateTime(2027, 1, 1), effective);
        Assert.Equal(
            "从2027年1月1日开始享受特困集中供养待遇",
            DestituteSupportChangeHelper.BuildEffectiveText(effective, "Centralized"));
        Assert.Equal(
            "从2027年1月1日开始享受特困分散供养待遇",
            DestituteSupportChangeHelper.BuildEffectiveText(effective, "Scattered"));
    }

    [Fact]
    public void 必填材料_跨方式齐备时通过()
    {
        var docs = new (string? DocType, string? TemplateName)[]
        {
            (TemplateDocTypes.DestituteSupportChangeApproval, "档案_特困供养变更审批表_特困人员"),
            (TemplateDocTypes.DestituteCareAssessmentReport, "档案_特困自理能力评估报告_特困人员"),
            (TemplateDocTypes.Agreement, "档案_集中供养协议_特困人员")
        };
        var missing = DestituteSupportChangeHelper.FindMissingRequiredMaterials(
            DestituteSupportChangeHelper.DirectionScatteredToCentralized, "Centralized", docs);
        Assert.Empty(missing);
    }

    [Fact]
    public void 必填材料_跨方式缺评估报告时列出()
    {
        var docs = new (string? DocType, string? TemplateName)[]
        {
            (TemplateDocTypes.DestituteSupportChangeApproval, "档案_特困供养变更审批表_特困人员"),
            (TemplateDocTypes.Agreement, "档案_分散供养协议_特困人员")
        };
        var missing = DestituteSupportChangeHelper.FindMissingRequiredMaterials(
            DestituteSupportChangeHelper.DirectionCentralizedToScattered, "Scattered", docs);
        Assert.Equal(new[] { "特困供养生活自理能力评估报告" }, missing);
    }

    [Fact]
    public void 必填材料_集中换机构不需要评估但需要对应协议()
    {
        var docs = new (string? DocType, string? TemplateName)[]
        {
            (TemplateDocTypes.DestituteSupportChangeApproval, "档案_特困供养变更审批表_特困人员"),
            (TemplateDocTypes.Agreement, "档案_分散供养协议_特困人员")
        };
        var missing = DestituteSupportChangeHelper.FindMissingRequiredMaterials(
            DestituteSupportChangeHelper.DirectionCentralizedInstitutionChange, "Centralized", docs);
        Assert.Equal(new[] { "特困人员集中供养协议" }, missing);
    }

    [Fact]
    public void 必填材料_空文档全部缺失()
    {
        var missing = DestituteSupportChangeHelper.FindMissingRequiredMaterials(
            DestituteSupportChangeHelper.DirectionScatteredToCentralized, "Centralized", []);
        Assert.Equal(3, missing.Count);
    }

    private static ChangeDocumentApplicabilityService Applicability() => new(null!, null!, null!);

    [Fact]
    public void 模板适用_变更审批表仅变更新档放行()
    {
        var svc = Applicability();
        var newFacts = new ChangeDocumentFacts
        {
            ApplicationId = 1,
            Classification = "RuralDestituteCentralized",
            HasDestituteSupportChange = true,
            DestituteSupportChangeDirection = DestituteSupportChangeHelper.DirectionScatteredToCentralized
        };
        var normalFacts = new ChangeDocumentFacts
        {
            ApplicationId = 2,
            Classification = "RuralDestituteCentralized"
        };

        Assert.True(svc.IsTemplateApplicable(null, newFacts, TemplateDocTypes.DestituteSupportChangeApproval));
        Assert.False(svc.IsTemplateApplicable(null, normalFacts, TemplateDocTypes.DestituteSupportChangeApproval));
    }

    [Fact]
    public void 模板适用_评估报告仅跨方式方向放行()
    {
        var svc = Applicability();
        var crossDir = new ChangeDocumentFacts
        {
            ApplicationId = 1,
            Classification = "RuralDestituteCentralized",
            HasDestituteSupportChange = true,
            DestituteSupportChangeDirection = DestituteSupportChangeHelper.DirectionScatteredToCentralized
        };
        var institutionDir = new ChangeDocumentFacts
        {
            ApplicationId = 2,
            Classification = "RuralDestituteCentralized",
            HasDestituteSupportChange = true,
            DestituteSupportChangeDirection = DestituteSupportChangeHelper.DirectionCentralizedInstitutionChange
        };
        var normalFacts = new ChangeDocumentFacts
        {
            ApplicationId = 3,
            Classification = "RuralDestituteCentralized"
        };

        Assert.True(svc.IsTemplateApplicable(null, crossDir, TemplateDocTypes.DestituteCareAssessmentReport));
        Assert.False(svc.IsTemplateApplicable(null, institutionDir, TemplateDocTypes.DestituteCareAssessmentReport));
        Assert.False(svc.IsTemplateApplicable(null, normalFacts, TemplateDocTypes.DestituteCareAssessmentReport));
    }
}
