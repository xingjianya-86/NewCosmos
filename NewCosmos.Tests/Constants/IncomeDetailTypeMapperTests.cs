using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Tests.Constants;

/// <summary>
/// 收入明细枚举字段 key ↔ 中文/历史别名归一。
/// 锁点：Core key 落库、历史中文值归一、未知自由文本原样保留、显示值可逆。
/// </summary>
public class IncomeDetailTypeMapperTests
{
    [Theory]
    [InlineData("Wage", "Wage")]
    [InlineData("工资", "Wage")]
    [InlineData(" Bonus ", "Bonus")]
    [InlineData("奖金", "Bonus")]
    [InlineData("津贴", "Allowance")]
    [InlineData("临时务工", "TemporaryWork")]
    [InlineData("临时工", "临时工")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void 务工子类型_归一(string? input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.NormalizeLaborSubType(input));

    [Theory]
    [InlineData("Wage", "工资")]
    [InlineData("Bonus", "奖金")]
    [InlineData("Allowance", "津贴")]
    [InlineData("TemporaryWork", "临时务工")]
    [InlineData("未知值", "未知值")]
    public void 务工子类型_显示(string? input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.GetLaborSubTypeDisplay(input));

    [Theory]
    [InlineData("农业经营", "Agriculture")]
    [InlineData("商业经营", "Commerce")]
    [InlineData("Agriculture", "Agriculture")]
    public void 经营类型_归一(string input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.NormalizeBusinessSubType(input));

    [Theory]
    [InlineData("个体工商户", "IndividualBusiness")]
    [InlineData("企业", "Enterprise")]
    [InlineData("农民专业合作社", "Cooperative")]
    [InlineData("合作社", "Cooperative")]
    [InlineData("其他", "Other")]
    public void 经营主体类型_归一(string input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.NormalizeBusinessEntityType(input));

    [Theory]
    [InlineData("存款利息", "DepositInterest")]
    [InlineData("房产租金", "HouseRent")]
    [InlineData("房屋出租", "HouseRent")]
    [InlineData("股息红利", "Dividend")]
    [InlineData("无形资产收益", "IntangibleAsset")]
    [InlineData("其他", "Other")]
    public void 财产收入类型_归一(string input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.NormalizePropertyIncomeType(input));

    [Theory]
    [InlineData("养老金", "Pension")]
    [InlineData("低保金", "LowIncomeSubsidy")]
    [InlineData("残疾人补贴", "DisabilitySubsidy")]
    [InlineData("其他补贴", "OtherSubsidy")]
    [InlineData("政策性补贴", "PolicySubsidy")]
    public void 转移收入类型_归一(string input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.NormalizeTransferSubType(input));

    [Theory]
    [InlineData("医疗", "Medical")]
    [InlineData("教育", "Education")]
    [InlineData("残疾康复", "DisabilityRehab")]
    [InlineData("生活", "Living")]
    [InlineData("居住", "Living")]
    [InlineData("Medical", "Medical")]
    public void 刚性支出类型_归一(string input, string expected)
        => Assert.Equal(expected, IncomeDetailTypeMapper.NormalizeRigidExpenditureType(input));

    [Fact]
    public void 全部标准key_显示后仍可归一回原key()
    {
        foreach (var key in IncomeTypeConstants.LaborSubType.All)
        {
            Assert.Equal(key, IncomeDetailTypeMapper.NormalizeLaborSubType(
                IncomeDetailTypeMapper.GetLaborSubTypeDisplay(key)));
        }

        foreach (var key in IncomeTypeConstants.BusinessSubType.All)
        {
            Assert.Equal(key, IncomeDetailTypeMapper.NormalizeBusinessSubType(
                IncomeDetailTypeMapper.GetBusinessSubTypeDisplay(key)));
        }

        foreach (var key in IncomeTypeConstants.BusinessEntityType.All)
        {
            Assert.Equal(key, IncomeDetailTypeMapper.NormalizeBusinessEntityType(
                IncomeDetailTypeMapper.GetBusinessEntityTypeDisplay(key)));
        }

        foreach (var key in IncomeTypeConstants.PropertyIncomeType.All)
        {
            Assert.Equal(key, IncomeDetailTypeMapper.NormalizePropertyIncomeType(
                IncomeDetailTypeMapper.GetPropertyIncomeTypeDisplay(key)));
        }

        foreach (var key in IncomeTypeConstants.TransferSubType.All)
        {
            Assert.Equal(key, IncomeDetailTypeMapper.NormalizeTransferSubType(
                IncomeDetailTypeMapper.GetTransferSubTypeDisplay(key)));
        }

        foreach (var key in DictionaryConstants.RigidExpenditureType.All)
        {
            Assert.Equal(key, IncomeDetailTypeMapper.NormalizeRigidExpenditureType(
                IncomeDetailTypeMapper.GetRigidExpenditureTypeDisplay(key)));
        }
    }
}
