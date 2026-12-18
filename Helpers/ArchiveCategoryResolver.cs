using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 档案模板分类解析（唯一事实来源）：
/// 档案制作（ArchiveOutputViewModel）与补打中心批量模板库都按模板 categories 选模板，避免名称前缀带来的漏选/误选。
/// </summary>
public static class ArchiveCategoryResolver
{
    /// <summary>特困供养人员取消备案表模板唯一叶子分类（模板侧 categories 与本值 +「停止」一致）。</summary>
    public const string DestituteCancelFilingCategory = "档案_特困取消备案表";

    /// <summary>取消备案表模板分类集（退出直出 / 停保特困补打加载命中用）：唯一叶子 +「停止」位。</summary>
    public static readonly string[] DestituteCancelFilingCategories = [DestituteCancelFilingCategory, "停止"];

    /// <summary>
    /// 单条档案的业务分类（与档案输出逐条口径一致）：
    /// 传入 businessType 与当前记录的 classification，返回应匹配的模板分类数组。
    /// operationOverride 非空时用其替换默认操作位（如「人员变更」「经济复核」），
    /// 供输出文书/变动场景按分类加载变动类模板。
    /// status 传入当前档案状态（如 Stopped）：停保特困档案补挂取消备案表唯一叶子，
    /// 与 ArchiveFieldBuilder 的字段装配条件（Stopped 且分类为特困）同口径，在享特困不挂。
    /// </summary>
    public static string[] GetRecordCategories(
        string businessType,
        string? classification,
        string? operationOverride = null,
        string? status = null)
    {
        if (businessType == "FamilyApplication")
        {
            // 变动操作：[classification, operation]；无 classification 时仅 [operation]
            var list = new List<string>();
            if (!string.IsNullOrEmpty(classification)) list.Add(classification);

            if (string.IsNullOrEmpty(operationOverride))
            {
                // 无变动操作时默认挂「新增」位，但**判定为停保/不合格（收入超标、不予认定等）时不挂**：
                // 模板按 categories 任一命中即入选（TemplateService 用 `categories && $1`），
                // 而「档案_授权承诺书_P1」「部省协查函」只挂「新增」、自身不含停保码，
                // 会借这位混进停保档清单；「档案_变更告知书」等停保文书靠自己的停保码命中，不受影响。
                if (!ClassificationConstants.IsCodeStop(classification ?? string.Empty))
                    list.Add("新增");

                // 停保特困档案：特困取消备案表只挂「档案_特困取消备案表 / 停止」，故意不挂特困分类码
                // （防在享特困整档误选）；补打/档案输出按状态补挂唯一叶子，使其与死亡退出直出同口径可见。
                if (string.Equals(status, ApplicationStatusCodes.STOPPED, StringComparison.Ordinal)
                    && ClassificationConstants.IsCodeDestitute(classification ?? string.Empty)
                    && !list.Contains(DestituteCancelFilingCategory))
                    list.Add(DestituteCancelFilingCategory);
            }
            else
            {
                list.Add(operationOverride);
                // 变动场景并入固定变动分类集（模板挂叶子 Path 时也能命中）
                foreach (var c in DocumentOperationCategories)
                    if (!list.Contains(c)) list.Add(c);
            }

            return list.ToArray();
        }

        return businessType switch
        {
            "AssetVerification" => [ClassificationConstants.AssetVerification],
            "MonthlyReport" => ["月报表"],
            "EconomicReview" => BuildWithOperation(classification, operationOverride ?? "经济复核"),
            "ElderlyBenefits" => classification switch
            {
                "Stop" => ["普惠高龄/停止"],
                "Review" => ["普惠高龄/停止", "普惠高龄/新增", "普惠高龄/变更"],
                "MonthlyNew" => ["普惠高龄/月报"],
                "MonthlyStop" => ["普惠高龄/月报"],
                _ => ["普惠高龄/新增"]
            },
            TempReliefConstants.BusinessType => classification == "Small"
                ? [TempReliefConstants.CategorySmall]
                : [TempReliefConstants.CategoryLarge],
            "Recovery" => ["追缴"],
            _ => [businessType]
        };
    }

    /// <summary>
    /// 低收入人口·变动类模板分类集（输出文书/补打共用；与 TemplateCategoryProvider 变更组叶子 Path 对齐）。
    /// 原「档案_保障金减少」已移除（2026-11）：模板不在库，减发由《档案_变更告知书》"待遇调整"方向承载。
    /// </summary>
    public static readonly string[] DocumentOperationCategories =
    [
        "经济复核", "资金变更", "人员变更", "户主变更",
        "档案_增员减员调整表", "档案_渐退期审批表", "档案_变更告知书", "档案_定期复核审批表"
    ];

    /// <summary>
    /// 补打中心批量模板库的域级分类范围（取并集，跨记录混合分类也能一次列出）：
    /// 与 GetRecordCategories 同源分类常量；返回 null 表示未接入该域，调用方按「全量放行」保守处理。
    /// FamilyApplication 并入变动分类集与特困取消备案表唯一叶子：保证增减员表/渐退审批/变更告知书/停保特困取消备案表
    /// 可被补打批量模板库选到（逐户仍按状态 + 分类判定是否适用）。
    /// DynamicManagementRecord（2026-11-18 方案B）：接入「变更档案」分类（= 模板 248 唯一挂载分类），
    /// 取代原 MatchesDomainTemplate 名称前缀兜底——名称模糊过滤全库废除。
    /// </summary>
    public static string[]? GetReprintDomainCategories(string domainKey) => domainKey switch
    {
        "FamilyApplication" =>
            [.. ClassificationConstants.ArchiveCategoryCodes, "新增", DestituteCancelFilingCategory, .. DocumentOperationCategories],
        TempReliefConstants.BusinessType =>
            [TempReliefConstants.CategoryLarge, TempReliefConstants.CategorySmall],
        "ElderlyBenefits" =>
            ["普惠高龄/新增", "普惠高龄/停止", "普惠高龄/变更", "普惠高龄/月报"],
        "AssetVerification" => [ClassificationConstants.AssetVerification],
        "DynamicManagementRecord" => ["变更档案"],
        _ => null
    };

    private static string[] BuildWithOperation(string? classification, string operation)
    {
        var categories = new List<string>(2);
        if (!string.IsNullOrEmpty(classification))
            categories.Add(classification);
        categories.Add(operation);
        return categories.ToArray();
    }
}
