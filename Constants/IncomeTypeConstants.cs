namespace NewCosmos.Constants;

public static class IncomeTypeConstants
{
    public static class Codes
    {
        public const string WAGE = "Wage";
        public const string BUSINESS = "Business";
        public const string PROPERTY = "Property";
        public const string TRANSFER = "Transfer";
        public const string ALIMONY = "Alimony";
        public const string OTHER = "Other";
    }

    /// <summary>
    /// 务工收入子类型 key（落库英文 key；中文显示与历史值归一走 <see cref="IncomeDetailTypeMapper"/>）。
    /// </summary>
    public static class LaborSubType
    {
        public const string WAGE = "Wage";
        public const string BONUS = "Bonus";
        public const string ALLOWANCE = "Allowance";
        public const string TEMPORARY_WORK = "TemporaryWork";
        public static readonly string[] All = { WAGE, BONUS, ALLOWANCE, TEMPORARY_WORK };
    }

    /// <summary>
    /// 经营收入子类型 key。
    /// </summary>
    public static class BusinessSubType
    {
        public const string AGRICULTURE = "Agriculture";
        public const string COMMERCE = "Commerce";
        public static readonly string[] All = { AGRICULTURE, COMMERCE };
    }

    /// <summary>
    /// 经营主体类型 key（nc_biz_business_incomes.business_entity_type）。
    /// </summary>
    public static class BusinessEntityType
    {
        public const string INDIVIDUAL_BUSINESS = "IndividualBusiness";
        public const string ENTERPRISE = "Enterprise";
        public const string COOPERATIVE = "Cooperative";
        public const string OTHER = "Other";
        public static readonly string[] All =
        {
            INDIVIDUAL_BUSINESS, ENTERPRISE, COOPERATIVE, OTHER
        };
    }

    /// <summary>
    /// 财产收入类型 key。
    /// </summary>
    public static class PropertyIncomeType
    {
        public const string DEPOSIT_INTEREST = "DepositInterest";
        public const string HOUSE_RENT = "HouseRent";
        public const string DIVIDEND = "Dividend";
        public const string INTANGIBLE_ASSET = "IntangibleAsset";
        public const string OTHER = "Other";
        public static readonly string[] All =
        {
            DEPOSIT_INTEREST, HOUSE_RENT, DIVIDEND, INTANGIBLE_ASSET, OTHER
        };
    }

    /// <summary>
    /// 转移收入子类型 key。
    /// </summary>
    public static class TransferSubType
    {
        public const string PENSION = "Pension";
        public const string LOW_INCOME_SUBSIDY = "LowIncomeSubsidy";
        public const string DISABILITY_SUBSIDY = "DisabilitySubsidy";
        public const string OTHER_SUBSIDY = "OtherSubsidy";
        public const string POLICY_SUBSIDY = "PolicySubsidy";
        public static readonly string[] All =
        {
            PENSION, LOW_INCOME_SUBSIDY, DISABILITY_SUBSIDY, OTHER_SUBSIDY, POLICY_SUBSIDY
        };
    }

    /// <summary>土地收入默认单价（元/亩，后续从配置读取）</summary>
    public static class LandUnitPrice
    {
        public const decimal SELF_FARM = 700m;
        public const decimal SUBLEASE = 400m;
        public const decimal CONTRACT = 600m;
    }

    /// <summary>赡养费默认比例（默认月赡养费 = 低保标准 × 该比例）</summary>
    public const decimal DEFAULT_SUPPORT_FEE_RATIO = 0.20m;

    public static string GetDescription(string code) =>
        Helpers.DictDisplayHelper.GetIncomeTypeDisplay(code);
}
