using System.Collections.Generic;

namespace NewCosmos.Constants;

/// <summary>
/// 文书模板「行字段 / 索引槽」基础键白名单。
/// <para>
/// 月报/花名册类模板在 config_json 里使用 BASE_1..BASE_N 的编号槽位，例如
/// HEAD_NAME_1..HEAD_NAME_10、ELDERLY_NAME_1..ELDERLY_NAME_13；
/// 这些 BASE 并不是实体字段常量，运行期由 PrintExecuteService / TemplateJobRenderer
/// 的 FlattenTableRowsToFields 按行数据展平成 _N 键。模板体检必须认可这些基础键，
/// 否则会把正常的行槽位误报成「不在 FieldKeys 白名单」。
/// </para>
/// <para>
/// 维护：三端（桌面/手机 MAUI、Web Server、打印 Agent）校验都走本清单；
/// 新增行字段时先在这里加基础键，再在对应报表 Builder 中提供 BASE 行值。
/// </para>
/// </summary>
public static class TemplateRowFieldKeys
{
    private static readonly HashSet<string> BaseKeys = new(StringComparer.Ordinal)
    {
        "ADJ_ADD_GENDER",
        "ADJ_ADD_HEALTH",
        "ADJ_ADD_ID_CARD",
        "ADJ_ADD_INCOME",
        "ADJ_ADD_NAME",
        "ADJ_ADD_REASON",
        "ADJ_ADD_RELATION",
        "ADJ_ADD_WORKPLACE",
        "ADJ_REMOVE_GENDER",
        "ADJ_REMOVE_HEALTH",
        "ADJ_REMOVE_ID_CARD",
        "ADJ_REMOVE_INCOME",
        "ADJ_REMOVE_NAME",
        "ADJ_REMOVE_REASON",
        "ADJ_REMOVE_RELATION",
        "ADJ_REMOVE_WORKPLACE",
        "BIZ_TYPE",
        "CATEGORY",
        "CLASSIFICATION",
        "CLASSIFIED_MEMBER_BIRTH_DATE",
        "CLASSIFIED_MEMBER_GENDER",
        "CLASSIFIED_MEMBER_HEALTH",
        "CLASSIFIED_MEMBER_INCOME",
        "CLASSIFIED_MEMBER_NAME",
        "CLASSIFIED_MEMBER_RELATION",
        "CURRENT_AMOUNT",
        "CURRENT_CLASSIFICATION",
        "CURRENT_FAMILY_SIZE",
        "DECEASED_DATE",
        "DECEASED_NAME",
        "DECREASE_AMOUNT",
        "DECREASE_MEMBER",
        "DECREASE_MEMBER_REASON",
        "DECREASE_PERSON",
        "DECREASE_REASON",
        "DIRECT_EXIT",
        "DIRECTORY_DATE",
        "DIRECTORY_PAGE",
        "DIRECTORY_PERSON",
        "DIRECTORY_TITLE",
        "DM_SUPPORTER_FEE",
        "DM_SUPPORTER_HEALTH",
        "DM_SUPPORTER_NAME",
        "DM_SUPPORTER_OCCUPATION",
        "DM_SUPPORTER_RELATION",
        "ELDERLY_ACTUAL_AMOUNT",
        "ELDERLY_ADDRESS",
        "ELDERLY_AGE",
        "ELDERLY_CATEGORY",
        "ELDERLY_CONFIRM_DATE",
        "ELDERLY_CONTACT_NAME",
        "ELDERLY_CONTACT_RELATION",
        "ELDERLY_FAMILY_ADDRESS",
        "ELDERLY_GENDER",
        "ELDERLY_ID_CARD",
        "ELDERLY_INDEX",
        "ELDERLY_NAME",
        "ELDERLY_PAYBACK_AMOUNT",
        "ELDERLY_PAYBACK_MONTHS",
        "ELDERLY_PAYBACK_REASON",
        "ELDERLY_PAYBACK_TIME",
        "ELDERLY_PHONE",
        "ELDERLY_STANDARD",
        "ELDERLY_STOP_REASON",
        "ELDERLY_STOP_TIME",
        "ENJOY_DATE",
        "FAMILY_MEMBER_ADDRESS",
        "FAMILY_MEMBER_AGE",
        "FAMILY_MEMBER_CERT_TYPE",
        "FAMILY_MEMBER_EMPLOYMENT",
        "FAMILY_MEMBER_HEALTH",
        "FAMILY_MEMBER_HUKOU",
        "FAMILY_MEMBER_ID_CARD",
        "FAMILY_MEMBER_NAME",
        "FAMILY_MEMBER_RELATION",
        "FAMILY_SIZE",
        "GRACE_PERIOD",
        "HEAD_ADDRESS",
        "HEAD_BIRTH",
        "HEAD_FAMILY_SIZE",
        "HEAD_ID_CARD",
        "HEAD_NAME",
        "ID_CARD",
        "INCREASE_AMOUNT",
        "INCREASE_REASON",
        "INTO_DIBAO",
        "INTO_EDGE",
        "INTO_RIGID",
        "INTO_TEKU",
        "LABOR_LOCATION",
        "LABOR_TYPE",
        "MONTH_AMOUNT",
        "NAME",
        "NEAR_RELATIVE_ROW_HELP_TYPE",
        "NEAR_RELATIVE_ROW_HUKOU",
        "NEAR_RELATIVE_ROW_ID_CARD",
        "NEAR_RELATIVE_ROW_MONTH_AMOUNT",
        "NEAR_RELATIVE_ROW_NAME",
        "NEAR_RELATIVE_ROW_RELATION",
        "NEAR_RELATIVE_ROW_RESIDENCE",
        "NEAR_RELATIVE_SUMMARY_FAMILY_SIZE",
        "NEAR_RELATIVE_SUMMARY_HELP_TYPE",
        "NEAR_RELATIVE_SUMMARY_HUKOU",
        "NEAR_RELATIVE_SUMMARY_ID_CARD",
        "NEAR_RELATIVE_SUMMARY_NAME",
        "NEAR_RELATIVE_SUMMARY_POSITION",
        "NEAR_RELATIVE_SUMMARY_RELATION",
        "NEAR_RELATIVE_SUMMARY_REPORT_AMOUNT",
        "NEAR_RELATIVE_SUMMARY_RESIDENCE",
        "NEAR_RELATIVE_SUMMARY_STAFF_NAME",
        "NEAR_RELATIVE_SUMMARY_WORK_UNIT",
        "NEW_ADDRESS",
        "NEW_AGE",
        "NEW_AMOUNT",
        "NEW_ANNUAL_INCOME",
        "NEW_AUDIT_DATE",
        "NEW_BANK_ACCOUNT",
        "NEW_CATEGORY",
        "NEW_CLASSIFICATION",
        "NEW_FAMILY_SIZE",
        "NEW_GENDER",
        "NEW_HEALTH",
        "NEW_ID_CARD",
        "NEW_MARITAL_STATUS",
        "NEW_MEMBER_INFO",
        "NEW_NAME",
        "NEW_RELATION",
        "OLD_AMOUNT",
        "OLD_CLASSIFICATION",
        "OLD_FAMILY_SIZE",
        "SEQ",
        "SHARED_ADDRESS",
        "SHARED_GENDER",
        "SHARED_HEALTH",
        "SHARED_MARITAL",
        "SHARED_MEMBER_AGE",
        "SHARED_MEMBER_EMPLOYMENT",
        "SHARED_MEMBER_GENDER",
        "SHARED_MEMBER_NAME",
        "SHARED_MEMBER_RELATION",
        "SHARED_NAME",
        "SHARED_NATIONALITY",
        "SHARED_RELATION",
        "STOP_DATE",
        "STOP_MONTH",
        "STOP_REASON",
        "SUPPORTER_ABILITY",
        "SUPPORTER_AGE",
        "SUPPORTER_AMOUNT",
        "SUPPORTER_FAMILY_SIZE",
        "SUPPORTER_GENDER",
        "SUPPORTER_HEALTH",
        "SUPPORTER_INCOME",
        "SUPPORTER_INCOME_SOURCE",
        "SUPPORTER_MARITAL",
        "SUPPORTER_MONTHLY_INCOME",
        "SUPPORTER_NAME",
        "SUPPORTER_NATIONALITY",
        "SUPPORTER_OCCUPATION",
        "SUPPORTER_PHONE",
        "SUPPORTER_RELATION",
        "SUPPORTER_WORK",
        "SUPPORTER_WORKPLACE",
        "TEMP_MEMBER_ANNUAL_INCOME",
        "TEMP_MEMBER_GENDER",
        "TEMP_MEMBER_ID_CARD",
        "TEMP_MEMBER_NAME",
        "TEMP_MEMBER_RELATION",
        "TEMP_MEMBER_WORK_UNIT",
        "TR_ADDRESS",
        "TR_AGE",
        "TR_AMOUNT",
        "TR_AUDIT_DATE",
        "TR_BANK_ACCOUNT",
        "TR_CATEGORY",
        "TR_FAMILY_SIZE",
        "TR_GENDER",
        "TR_ID_CARD",
        "TR_NAME",
        "TR_PHONE",
        "TR_REASON",
        "TR_SELF_PAY",
        "TR_SEQ",
    };

    /// <summary>是否为已登记的行字段基础键（不含 _N 后缀）。</summary>
    public static bool IsKnownBase(string? key)
        => !string.IsNullOrWhiteSpace(key) && BaseKeys.Contains(key);

    /// <summary>
    /// 拆分 BASE_数字 形式的索引槽键；成功时 <paramref name="baseKey"/> 为基础键。
    /// 仅接受正整数槽位（_1 起）。
    /// </summary>
    public static bool TryGetIndexedBase(string? key, out string baseKey)
    {
        baseKey = string.Empty;
        if (string.IsNullOrWhiteSpace(key)) return false;

        var index = key.LastIndexOf('_');
        if (index <= 0 || index >= key.Length - 1) return false;

        var suffix = key[(index + 1)..];
        if (!int.TryParse(suffix, out var slot) || slot <= 0) return false;

        baseKey = key[..index];
        return true;
    }

    /// <summary>
    /// 模板 fieldKey 是否合法：精确命中 FieldsKeys 常量白名单，或为已登记基础键的 _N 槽位。
    /// </summary>
    public static bool IsKnownFieldKey(string? key, ISet<string> exactWhitelist)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (exactWhitelist.Contains(key) || BaseKeys.Contains(key)) return true;
        return TryGetIndexedBase(key, out var baseKey)
            && (BaseKeys.Contains(baseKey) || exactWhitelist.Contains(baseKey));
    }

    /// <summary>全部基础键（只读视图，供体检脚本/文档使用）。</summary>
    public static IReadOnlyCollection<string> All => BaseKeys;
}