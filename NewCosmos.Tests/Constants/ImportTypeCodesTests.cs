using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Tests.Constants;

/// <summary>
/// 导入类型 → 受保护低收入身份台账判定。
/// 只有低保/城市低保/边缘/特困 4 类导入成功后需要联动资产核查；
/// 刚性支出、其他困难及单文件类型不算受保护身份。
/// </summary>
public class ImportTypeCodesTests
{
    [Theory]
    [InlineData(ImportTypeCodes.RURAL_SUBSISTENCE, true)]
    [InlineData(ImportTypeCodes.URBAN_SUBSISTENCE, true)]
    [InlineData(ImportTypeCodes.LOW_INCOME_EDGE, true)]
    [InlineData(ImportTypeCodes.DESTITUTE, true)]
    [InlineData(ImportTypeCodes.RIGID_EXPENDITURE, false)]
    [InlineData(ImportTypeCodes.OTHER_DIFFICULTY, false)]
    [InlineData(ImportTypeCodes.ELDERLY_SUBSIDY, false)]
    [InlineData(ImportTypeCodes.ANNUAL_PLANTING_SUBSIDY, false)]
    [InlineData(ImportTypeCodes.LAND_CONTRACT, false)]
    [InlineData(ImportTypeCodes.BANK_FLOW_VERIFY, false)]
    public void IsProtectedIdentityType_仅四类受保护身份台账(string code, bool expected)
    {
        Assert.Equal(expected, ImportTypeCodes.IsProtectedIdentityType(code));
    }

    [Theory]
    [InlineData("")]
    [InlineData("UNKNOWN")]
    [InlineData("rural_subsistence")]
    public void IsProtectedIdentityType_未知或大小写不符返回false(string code)
    {
        Assert.False(ImportTypeCodes.IsProtectedIdentityType(code));
    }
}
