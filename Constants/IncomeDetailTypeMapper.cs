namespace NewCosmos.Constants;

/// <summary>
/// 收入明细枚举字段的 key ↔ 中文显示 / 历史值归一。
/// <para>
/// 落库口径：<see cref="IncomeTypeConstants"/> 中的英文 key；展示口径：中文。
/// 历史中文值（工资/临时务工/房屋出租/政策性补贴…）在保存与打印出口统一归一，
/// 未识别的自由文本原样透传，不猜测、不丢信息。
/// </para>
/// </summary>
public static class IncomeDetailTypeMapper
{
    // ── 务工收入子类型 ──────────────────────────────────────────────────────

    public static string NormalizeLaborSubType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "wage" or "工资" => IncomeTypeConstants.LaborSubType.WAGE,
            "bonus" or "奖金" => IncomeTypeConstants.LaborSubType.BONUS,
            "allowance" or "津贴" => IncomeTypeConstants.LaborSubType.ALLOWANCE,
            "temporarywork" or "临时务工" => IncomeTypeConstants.LaborSubType.TEMPORARY_WORK,
            _ => text
        };
    }

    public static string GetLaborSubTypeDisplay(string? value) => NormalizeLaborSubType(value) switch
    {
        IncomeTypeConstants.LaborSubType.WAGE => "工资",
        IncomeTypeConstants.LaborSubType.BONUS => "奖金",
        IncomeTypeConstants.LaborSubType.ALLOWANCE => "津贴",
        IncomeTypeConstants.LaborSubType.TEMPORARY_WORK => "临时务工",
        var other => other
    };

    // ── 经营收入子类型 ──────────────────────────────────────────────────────

    public static string NormalizeBusinessSubType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "agriculture" or "农业经营" => IncomeTypeConstants.BusinessSubType.AGRICULTURE,
            "commerce" or "商业经营" => IncomeTypeConstants.BusinessSubType.COMMERCE,
            _ => text
        };
    }

    public static string GetBusinessSubTypeDisplay(string? value) => NormalizeBusinessSubType(value) switch
    {
        IncomeTypeConstants.BusinessSubType.AGRICULTURE => "农业经营",
        IncomeTypeConstants.BusinessSubType.COMMERCE => "商业经营",
        var other => other
    };

    // ── 经营主体类型 ────────────────────────────────────────────────────────

    public static string NormalizeBusinessEntityType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "individualbusiness" or "个体工商户" => IncomeTypeConstants.BusinessEntityType.INDIVIDUAL_BUSINESS,
            "enterprise" or "企业" => IncomeTypeConstants.BusinessEntityType.ENTERPRISE,
            "cooperative" or "农民专业合作社" or "合作社" => IncomeTypeConstants.BusinessEntityType.COOPERATIVE,
            "other" or "其他" => IncomeTypeConstants.BusinessEntityType.OTHER,
            _ => text
        };
    }

    public static string GetBusinessEntityTypeDisplay(string? value) =>
        NormalizeBusinessEntityType(value) switch
        {
            IncomeTypeConstants.BusinessEntityType.INDIVIDUAL_BUSINESS => "个体工商户",
            IncomeTypeConstants.BusinessEntityType.ENTERPRISE => "企业",
            IncomeTypeConstants.BusinessEntityType.COOPERATIVE => "农民专业合作社",
            IncomeTypeConstants.BusinessEntityType.OTHER => "其他",
            var other => other
        };

    // ── 财产收入类型 ────────────────────────────────────────────────────────

    public static string NormalizePropertyIncomeType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "depositinterest" or "存款利息" => IncomeTypeConstants.PropertyIncomeType.DEPOSIT_INTEREST,
            "houserent" or "房产租金" or "房屋出租" => IncomeTypeConstants.PropertyIncomeType.HOUSE_RENT,
            "dividend" or "股息红利" => IncomeTypeConstants.PropertyIncomeType.DIVIDEND,
            "intangibleasset" or "无形资产收益" => IncomeTypeConstants.PropertyIncomeType.INTANGIBLE_ASSET,
            "other" or "其他" => IncomeTypeConstants.PropertyIncomeType.OTHER,
            _ => text
        };
    }

    public static string GetPropertyIncomeTypeDisplay(string? value) =>
        NormalizePropertyIncomeType(value) switch
        {
            IncomeTypeConstants.PropertyIncomeType.DEPOSIT_INTEREST => "存款利息",
            IncomeTypeConstants.PropertyIncomeType.HOUSE_RENT => "房屋出租",
            IncomeTypeConstants.PropertyIncomeType.DIVIDEND => "股息红利",
            IncomeTypeConstants.PropertyIncomeType.INTANGIBLE_ASSET => "无形资产收益",
            IncomeTypeConstants.PropertyIncomeType.OTHER => "其他",
            var other => other
        };

    // ── 转移收入子类型 ──────────────────────────────────────────────────────

    public static string NormalizeTransferSubType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "pension" or "养老金" => IncomeTypeConstants.TransferSubType.PENSION,
            "lowincomesubsidy" or "低保金" => IncomeTypeConstants.TransferSubType.LOW_INCOME_SUBSIDY,
            "disabilitysubsidy" or "残疾人补贴" => IncomeTypeConstants.TransferSubType.DISABILITY_SUBSIDY,
            "othersubsidy" or "其他补贴" => IncomeTypeConstants.TransferSubType.OTHER_SUBSIDY,
            "policysubsidy" or "政策性补贴" => IncomeTypeConstants.TransferSubType.POLICY_SUBSIDY,
            _ => text
        };
    }

    public static string GetTransferSubTypeDisplay(string? value) => NormalizeTransferSubType(value) switch
    {
        IncomeTypeConstants.TransferSubType.PENSION => "养老金",
        IncomeTypeConstants.TransferSubType.LOW_INCOME_SUBSIDY => "低保金",
        IncomeTypeConstants.TransferSubType.DISABILITY_SUBSIDY => "残疾人补贴",
        IncomeTypeConstants.TransferSubType.OTHER_SUBSIDY => "其他补贴",
        IncomeTypeConstants.TransferSubType.POLICY_SUBSIDY => "政策性补贴",
        var other => other
    };

    // ── 刚性支出类型 ────────────────────────────────────────────────────────

    public static string NormalizeRigidExpenditureType(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.ToLowerInvariant() switch
        {
            "medical" or "医疗" => DictionaryConstants.RigidExpenditureType.MEDICAL,
            "education" or "教育" => DictionaryConstants.RigidExpenditureType.EDUCATION,
            "disabilityrehab" or "残疾康复" => DictionaryConstants.RigidExpenditureType.DISABILITY_REHAB,
            "living" or "生活" or "居住" => DictionaryConstants.RigidExpenditureType.LIVING,
            _ => text
        };
    }

    public static string GetRigidExpenditureTypeDisplay(string? value) =>
        NormalizeRigidExpenditureType(value) switch
        {
            DictionaryConstants.RigidExpenditureType.MEDICAL => "医疗",
            DictionaryConstants.RigidExpenditureType.EDUCATION => "教育",
            DictionaryConstants.RigidExpenditureType.DISABILITY_REHAB => "残疾康复",
            DictionaryConstants.RigidExpenditureType.LIVING => "生活",
            var other => other
        };
}
