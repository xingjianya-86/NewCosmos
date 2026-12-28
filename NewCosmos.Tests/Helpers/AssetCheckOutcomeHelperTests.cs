using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Tests.Helpers;

public class AssetCheckOutcomeHelperTests
{
    [Theory]
    [InlineData(ApplicationStatusCodes.APPROVED, ClassificationConstants.RuralSubsistence, AssetCheckStatusConstants.INCLUDED)]
    [InlineData(ApplicationStatusCodes.COMPLETED, ClassificationConstants.RuralDestituteScattered, AssetCheckStatusConstants.INCLUDED)]
    [InlineData(ApplicationStatusCodes.STOPPED, ClassificationConstants.RuralIncomeExceeded, AssetCheckStatusConstants.REFUSED)]
    [InlineData(ApplicationStatusCodes.STOPPED, ClassificationConstants.Ineligible, AssetCheckStatusConstants.REFUSED)]
    [InlineData(ApplicationStatusCodes.REFUSED, ClassificationConstants.IneligibleOther, AssetCheckStatusConstants.REFUSED)]
    public void 终态联动_按申请终态与分类回写核查状态(string status, string classification, string expected)
        => Assert.Equal(expected, AssetCheckOutcomeHelper.ResolveTerminalStatus(status, classification));

    [Theory]
    [InlineData(ApplicationStatusCodes.STOPPED, ClassificationConstants.RuralSubsistence)]
    [InlineData(ApplicationStatusCodes.DRAFT, ClassificationConstants.RuralIncomeExceeded)]
    [InlineData(ApplicationStatusCodes.APPROVED, ClassificationConstants.RuralRigidExpenditure)]
    [InlineData(ApplicationStatusCodes.APPROVED, "")]
    public void 终态联动_其他组合不联动(string status, string classification)
        => Assert.Null(AssetCheckOutcomeHelper.ResolveTerminalStatus(status, classification));

    [Theory]
    [InlineData(ClassificationConstants.RuralSubsistence, AssetCheckStatusConstants.INCLUDED)]
    [InlineData(ClassificationConstants.RuralRigidExpenditure, AssetCheckStatusConstants.INCLUDED)]
    [InlineData(ClassificationConstants.RuralIncomeExceeded, null)]
    [InlineData("", null)]
    public void 提交提前回写_仅非停保分类写已建档(string classification, string? expected)
        => Assert.Equal(expected, AssetCheckOutcomeHelper.ResolveSubmitStatus(classification));
}
