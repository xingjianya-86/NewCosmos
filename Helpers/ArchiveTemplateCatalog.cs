using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 补打中心统一适用模板清单的分组口径（PC/Web 镜像维护）：
/// 变动文书 = DocumentOperationCategories；状态专项 = 停保特困取消备案表等按状态推导的文书；
/// 整档材料 = 原 GetRecordCategories 的分类码/新增/操作位模板。
/// 三组取并集查模板，按模板 ID 去重；分组优先级：状态专项 &gt; 变动文书 &gt; 整档材料。
/// </summary>
public static class ArchiveTemplateCatalog
{
    public const string GroupMain = "main";
    public const string GroupChange = "change";
    public const string GroupStatus = "status";
    public const string GroupArchive = "archive";
    public const string GroupDefault = "default";

    public const string LabelMain = "业务主表";
    public const string LabelChange = "变动文书";
    public const string LabelStatus = "状态专项";
    public const string LabelArchive = "整档材料";
    public const string LabelDefault = "业务文书";

    public const string ProfileFamilyApplication = "FamilyApplication";
    public const string ProfileDynamicRecord = "DynamicRecord";

    /// <summary>三组候选分类集；模板须按 <see cref="All"/> 一次查询后再按 <see cref="ResolveGroup"/> 归组。</summary>
    public sealed record CategoryGroups(string[] Archive, string[] Change, string[] Status)
    {
        public string[] All => Archive
            .Concat(Change)
            .Concat(Status)
            .Where(category => !string.IsNullOrWhiteSpace(category))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>停保特困档案：状态专项《特困供养人员取消备案表》适用条件（与字段装配口径一致）。</summary>
    public static bool IsDestituteCancelFiling(string? businessType, string? classification, string? status)
        => string.Equals(businessType, "FamilyApplication", StringComparison.Ordinal)
           && string.Equals(status, ApplicationStatusCodes.STOPPED, StringComparison.Ordinal)
           && ClassificationConstants.IsCodeDestitute(classification ?? string.Empty);

    /// <summary>
    /// 解析一条记录的三组候选分类。整档材料复用 <see cref="ArchiveCategoryResolver.GetRecordCategories"/>，
    /// 停保特困的唯一叶子单独归入状态专项，不再混在整档材料里；变动文书仅低收入人口域启用。
    /// </summary>
    public static CategoryGroups ResolveGroups(
        string businessType,
        string? classification,
        string? operationOverride = null,
        string? status = null)
    {
        var archive = ArchiveCategoryResolver
            .GetRecordCategories(businessType, classification, operationOverride, status)
            .Where(category => !string.Equals(
                category, ArchiveCategoryResolver.DestituteCancelFilingCategory, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var change = businessType is "FamilyApplication" or "EconomicReview"
            ? ArchiveCategoryResolver.DocumentOperationCategories.ToArray()
            : [];

        var statusCategories = IsDestituteCancelFiling(businessType, classification, status)
            ? new[] { ArchiveCategoryResolver.DestituteCancelFilingCategory }
            : [];

        return new CategoryGroups(archive, change, statusCategories);
    }

    /// <summary>按模板 categories 判定所属分组：状态专项 &gt; 变动文书 &gt; 整档材料。</summary>
    public static string ResolveGroup(IReadOnlyCollection<string>? templateCategories, CategoryGroups groups)
    {
        if (templateCategories is not { Count: > 0 })
        {
            return GroupArchive;
        }

        if (Intersects(templateCategories, groups.Status))
        {
            return GroupStatus;
        }

        if (Intersects(templateCategories, groups.Change))
        {
            return GroupChange;
        }

        return GroupArchive;
    }

    public static string GetGroupLabel(string? groupKey) => groupKey switch
    {
        GroupMain => LabelMain,
        GroupChange => LabelChange,
        GroupStatus => LabelStatus,
        GroupArchive => LabelArchive,
        _ => LabelDefault
    };

    /// <summary>组内排序位：动态记录 = 主表 → 变动文书 → 状态专项 → 整档材料；低收入 = 整档材料 → 变动文书 → 状态专项。</summary>
    public static int GetGroupSort(string? profile, string? groupKey)
        => string.Equals(profile, ProfileDynamicRecord, StringComparison.Ordinal)
            ? groupKey switch
            {
                GroupMain => 0,
                GroupChange => 1,
                GroupStatus => 2,
                GroupArchive => 3,
                _ => 9
            }
            : groupKey switch
            {
                GroupMain => 0,
                GroupArchive => 1,
                GroupChange => 2,
                GroupStatus => 3,
                _ => 9
            };

    /// <summary>
    /// 默认勾选：动态记录默认只勾「本次变更相关」（主表/变动文书/状态专项），整档材料仅展示；
    /// 低收入补打默认保留原整档视图（整档材料 + 状态专项；变动文书仅原整档口径能带出的默认勾）。
    /// 仅对已过事实门/字段门的适用模板调用。
    /// </summary>
    public static bool IsDefaultSelected(
        string? profile,
        string? groupKey,
        IReadOnlyCollection<string>? templateCategories,
        CategoryGroups groups,
        string? docType = null)
    {
        if (string.Equals(profile, ProfileDynamicRecord, StringComparison.Ordinal))
        {
            return groupKey is not GroupArchive;
        }

        if (groupKey is GroupArchive or GroupStatus or GroupDefault or GroupMain)
        {
            return true;
        }

        if (groupKey == GroupChange)
        {
            if (string.Equals(docType, TemplateDocTypes.ChangeNotice, StringComparison.Ordinal))
            {
                return true;
            }

            return templateCategories is { Count: > 0 } && Intersects(templateCategories, groups.Archive);
        }

        return true;
    }

    private static bool Intersects(IReadOnlyCollection<string> left, IReadOnlyCollection<string> right)
    {
        if (left.Count == 0 || right.Count == 0)
        {
            return false;
        }

        foreach (var category in left)
        {
            if (right.Contains(category, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
