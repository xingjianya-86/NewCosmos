using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 停保/退出统计口径 SQL 片段（唯一事实来源）：
/// 停旧建新（家庭成员变更/同类别经济复核/户主变更等）后旧档案被置 Stopped，
/// 但户仍在同一大类继续享受 → 不属于"停保"；各统计/报表口径统一用本子句排除。
/// 跨大类变更（低保→低收入/特困等）与真正停保（收入超标/不符合）不受影响，仍按停保统计。
/// 分类码均为编译期常量（非用户输入），以 SQL 字面量拼接并做引号转义。
/// </summary>
public static class StoppedArchiveFilter
{
    /// <summary>
    /// "同大类停旧建新接续"排除子句（追加到 WHERE 条件中）。
    /// alias：nc_biz_applications 的别名或表名（如 "a" / "nc_biz_applications"）。
    /// 判定：存在未删除的下游新档案（original_application_id = 旧档案ID），
    /// 其分类非空且非停保类，且与旧档案属于同一大类。
    /// </summary>
    public static string NotRebuildContinuationSql(string alias)
        => $@"
        AND NOT EXISTS (
            {SameCategoryDownstreamSql(alias)}
        )";

    /// <summary>
    /// "退出/停保统计用同大类停旧建新接续"排除子句。
    /// 与 <see cref="NotRebuildContinuationSql"/> 相同，但户主死亡直接导致的停旧建新除外：
    /// 原户主已死亡并退出保障，旧档在死亡当日被置 Stopped 且生成新户主接续档案；
    /// 若仍按同大类接续排除，停保汇总表/退出统计会漏掉已故原户主
    /// （黄金玉 826→827、贺传波 40→41 实测错例）。
    /// 仅认旧档自身当日生效的 HouseholdDeath 停保记录（渐退期满后才停保的历史链 38、
    /// 成员变更等非死亡接续 836 仍按原规则排除）；渐退期接续继续由
    /// <see cref="NotGraceContinuationSql"/> 排除，避免跨口径重复计数。
    /// </summary>
    public static string NotRebuildContinuationForExitSql(string alias)
        => $@"
        AND (
            EXISTS (
                SELECT 1 FROM nc_biz_change_records hd
                WHERE hd.application_id = {alias}.id
                  AND hd.change_type = '{DictionaryConstants.ChangeType.HOUSEHOLD_DEATH}'
                  AND hd.triggered_stop = TRUE
                  AND hd.new_application_id IS NOT NULL
                  AND hd.change_date = {alias}.stop_date
                  AND hd.deleted_at IS NULL
            )
            OR NOT EXISTS (
                {SameCategoryDownstreamSql(alias)}
            )
        )";

    private static string SameCategoryDownstreamSql(string alias)
    {
        var subsistence = Literals(ClassificationConstants.SubsistenceCategoryCodes);
        var lowIncome = Literals(ClassificationConstants.LowIncomeCategoryCodes);
        var destitute = Literals(ClassificationConstants.DestituteCategoryCodes);
        var rigid = Literals(ClassificationConstants.RigidExpenditureCategoryCodes);
        var stops = Literals(ClassificationConstants.StopCategoryCodes);

        return $@"SELECT 1 FROM nc_biz_applications n
            WHERE n.original_application_id = {alias}.id
              AND n.deleted_at IS NULL
              AND n.classification_result IS NOT NULL AND n.classification_result <> ''
              AND n.classification_result NOT IN ({stops})
              AND (
                    ({alias}.classification_result IN ({subsistence}) AND n.classification_result IN ({subsistence}))
                 OR ({alias}.classification_result IN ({lowIncome}) AND n.classification_result IN ({lowIncome}))
                 OR ({alias}.classification_result IN ({destitute}) AND n.classification_result IN ({destitute}))
                 OR ({alias}.classification_result IN ({rigid}) AND n.classification_result IN ({rigid}))
              )";
    }

    /// <summary>
    /// "渐退期接续"排除子句（追加到 WHERE 条件中）。
    /// 户主死亡/经济复核等停旧建新后，下游新档存在在效渐退期（is_active=TRUE）时，
    /// 户仍在渐退期内按原额续发，不属于真实停保；该户由「退出对象兜底情况纠治表」承载。
    /// 与 <see cref="NotRebuildContinuationSql"/> 的区别：不看新旧分类是否同大类——
    /// 户主死亡常伴低保→低收入跨大类，但仍属待遇延续（樊万河 68→80 实测错例）。
    /// alias：nc_biz_applications 的别名或表名。
    /// </summary>
    public static string NotGraceContinuationSql(string alias)
    {
        return $@"
        AND NOT EXISTS (
            SELECT 1 FROM nc_biz_applications gc
            JOIN nc_biz_grace_periods gp ON gp.application_id = gc.id
            WHERE gc.original_application_id = {alias}.id
              AND gc.deleted_at IS NULL
              AND gp.deleted_at IS NULL
              AND gp.is_active = TRUE
        )";
    }

    /// <summary>
    /// "停旧建新终结档"排除子句（追加到 WHERE 条件中）。
    /// 经济复核/成员变更触发停保时，除了被停的旧档，还会生成一条"新档分类即停保码"的终结记录，
    /// 两者是同一户：不排除则普通停保行按户重复计数（2026-10 月报停保卡片 8 户、表格仅 5 户实测）。
    /// 判定：original_application_id 非空（有上游旧档）且自身分类为停保码且上游档案未删；
    /// 上游已软删的终结档保留计数（无旧档可承载该户的停保行）。
    /// 分类码为编译期常量，以 SQL 字面量拼接，无注入风险。
    /// </summary>
    public static string TerminalRebuildArchiveSql(string alias)
    {
        var stops = Literals(ClassificationConstants.StopCategoryCodes);

        return $@"
        AND NOT ({alias}.original_application_id IS NOT NULL
                 AND {alias}.classification_result IN ({stops})
                 AND EXISTS (SELECT 1 FROM nc_biz_applications up
                             WHERE up.id = {alias}.original_application_id AND up.deleted_at IS NULL))";
    }

    /// <summary>
    /// "真·首拒（首次申请即被拒）"排除子句（追加到 WHERE 条件中）。
    /// 归档终结判不合格会把从未享受过的首拒档直接置 Stopped 并写 stop_reason；它没有审批享受事实
    /// （first_approved_at 为空），链上也取不到在保前分类，属《档案_变更告知书》"不予认定"方向，
    /// 不是"退出/停保"对象（权威口径见 docs\20261119_告知书停止与不予认定方向判定.md，app110 实测错例）。
    /// 判定（三条同时成立才排除）：自身为停保码 + first_approved_at 为空 +
    /// 链上（application_id/new_application_id）无非停保码的 old_classification。
    /// 停旧建新档案会复制 first_approved_at（ChangeService.RebuildAndReview），该判据同时覆盖接续档。
    /// 分类码为编译期常量，以 SQL 字面量拼接，无注入风险。
    /// </summary>
    public static string NotFirstRefusalSql(string alias)
    {
        var stops = Literals(ClassificationConstants.StopCategoryCodes);

        return $@"
        AND NOT (
            {alias}.classification_result IN ({stops})
            AND {alias}.first_approved_at IS NULL
            AND NOT EXISTS (
                SELECT 1 FROM nc_biz_change_records c
                WHERE (c.application_id = {alias}.id OR c.new_application_id = {alias}.id)
                  AND c.deleted_at IS NULL
                  AND c.old_classification IS NOT NULL AND c.old_classification <> ''
                  AND c.old_classification NOT IN ({stops})
            )
        )";
    }

    private static string Literals(IEnumerable<string> codes) =>
        string.Join(",", codes.Select(c => $"'{c.Replace("'", "''")}'"));
}
