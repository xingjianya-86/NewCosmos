namespace NewCosmos.Constants;

public static class ImportTypeCodes
{
    public const string RURAL_SUBSISTENCE = "RURAL_SUBSISTENCE";
    public const string URBAN_SUBSISTENCE = "URBAN_SUBSISTENCE";
    public const string LOW_INCOME_EDGE = "LOW_INCOME_EDGE";
    public const string RIGID_EXPENDITURE = "RIGID_EXPENDITURE";
    public const string DESTITUTE = "DESTITUTE";
    public const string OTHER_DIFFICULTY = "OTHER_DIFFICULTY";

    public const string ELDERLY_SUBSIDY = "ELDERLY_SUBSIDY";
    public const string ANNUAL_PLANTING_SUBSIDY = "ANNUAL_PLANTING_SUBSIDY";
    public const string LAND_CONTRACT = "LAND_CONTRACT";
    public const string BANK_FLOW_VERIFY = "BANK_FLOW_VERIFY";

    public static readonly string[] All =
    {
        RURAL_SUBSISTENCE,
        URBAN_SUBSISTENCE,
        LOW_INCOME_EDGE,
        RIGID_EXPENDITURE,
        DESTITUTE,
        OTHER_DIFFICULTY,
        ELDERLY_SUBSIDY,
        ANNUAL_PLANTING_SUBSIDY,
        LAND_CONTRACT,
        BANK_FLOW_VERIFY
    };

    public static readonly string[] Implemented =
    {
        RURAL_SUBSISTENCE,
        URBAN_SUBSISTENCE,
        LOW_INCOME_EDGE,
        RIGID_EXPENDITURE,
        DESTITUTE,
        OTHER_DIFFICULTY,
        ELDERLY_SUBSIDY,
        ANNUAL_PLANTING_SUBSIDY,
        LAND_CONTRACT,
        BANK_FLOW_VERIFY
    };

    public static string GetDisplayName(string code) => code switch
    {
        RURAL_SUBSISTENCE => "农村低保对象导入",
        URBAN_SUBSISTENCE => "城市低保对象导入",
        LOW_INCOME_EDGE => "最低生活保障边缘家庭导入",
        RIGID_EXPENDITURE => "刚性支出困难家庭导入",
        DESTITUTE => "特困人员导入",
        OTHER_DIFFICULTY => "其他困难人员导入",
        ELDERLY_SUBSIDY => "高龄补贴导入",
        ANNUAL_PLANTING_SUBSIDY => "年度种植补贴导入",
        LAND_CONTRACT => "土地承包导入",
        BANK_FLOW_VERIFY => "银行流水核对导入",
        _ => code
    };

    public static bool IsCombinedType(string code) => code switch
    {
        RURAL_SUBSISTENCE => true,
        URBAN_SUBSISTENCE => true,
        LOW_INCOME_EDGE => true,
        RIGID_EXPENDITURE => true,
        DESTITUTE => true,
        OTHER_DIFFICULTY => true,
        _ => false
    };

    /// <summary>
    /// 该导入类型是否提供「受保护低收入身份」台账（低保/城市低保/边缘/特困）。
    /// 只有这 4 类导入成功后需要联动资产核查；刚性支出、其他困难不算受保护身份。
    /// </summary>
    public static bool IsProtectedIdentityType(string code) => code switch
    {
        RURAL_SUBSISTENCE => true,
        URBAN_SUBSISTENCE => true,
        LOW_INCOME_EDGE => true,
        DESTITUTE => true,
        _ => false
    };

    public static readonly string[] SingleFileTypes =
    {
        ELDERLY_SUBSIDY,
        ANNUAL_PLANTING_SUBSIDY,
        LAND_CONTRACT,
        BANK_FLOW_VERIFY
    };

    public static bool IsSingleFileType(string code) => code switch
    {
        ELDERLY_SUBSIDY => true,
        ANNUAL_PLANTING_SUBSIDY => true,
        LAND_CONTRACT => true,
        BANK_FLOW_VERIFY => true,
        _ => false
    };

    public static (string FamilyPattern, string PersonPattern) GetFilePatterns(string code) => code switch
    {
        RURAL_SUBSISTENCE => ("农村低保家庭查询_*.xlsx", "农村低保人员查询_*.xlsx"),
        URBAN_SUBSISTENCE => ("城市低保家庭查询_*.xlsx", "城市低保人员查询_*.xlsx"),
        LOW_INCOME_EDGE => ("低保边缘家庭查询_*.xlsx", "低保边缘人员查询_*.xlsx"),
        RIGID_EXPENDITURE => ("刚性支出困难家庭查询_*.xlsx", "刚性支出困难人员查询_*.xlsx"),
        DESTITUTE => ("特困人员家庭查询_*.xlsx", "特困人员人员查询_*.xlsx"),
        OTHER_DIFFICULTY => ("其他困难人员家庭查询_*.xlsx", "其他困难人员人员查询_*.xlsx"),
        _ => (string.Empty, string.Empty)
    };

    public static (string FamilyTable, string PersonTable) GetTableNames(string code) => code switch
    {
        RURAL_SUBSISTENCE => ("nc_biz_rural_subsistence_families", "nc_biz_rural_subsistence_persons"),
        URBAN_SUBSISTENCE => ("nc_biz_urban_subsistence_families", "nc_biz_urban_subsistence_persons"),
        LOW_INCOME_EDGE => ("nc_biz_low_income_edge_families", "nc_biz_low_income_edge_persons"),
        RIGID_EXPENDITURE => ("nc_biz_rigid_expenditure_families", "nc_biz_rigid_expenditure_persons"),
        DESTITUTE => ("nc_biz_destitute_families", "nc_biz_destitute_persons"),
        OTHER_DIFFICULTY => ("nc_biz_other_difficulty_families", "nc_biz_other_difficulty_persons"),
        _ => (string.Empty, string.Empty)
    };
}
