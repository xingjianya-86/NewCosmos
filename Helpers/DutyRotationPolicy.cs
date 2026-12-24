using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 值班轮转规则版本判定（2027-01-01 新规范生效边界，单一实现点，供生成逻辑与单元测试引用）：
/// - 生效日前：沿用旧规则（组内一份顺序、节假日跳过中层、全部已选组计入同日冲突、前序班次可跨生效日接续）。
/// - 生效日起：按 (组,日期类型) 轮转线名单顺序；节假日不跳过中层；中层挂名不计入同日冲突；前序班次以生效日为界。
/// </summary>
public static class DutyRotationPolicy
{
    /// <summary>指定值班日是否适用 2027-01-01 新规范</summary>
    public static bool IsNewRule(DateTime dutyDate) =>
        dutyDate.Date >= DutyConstants.NewRuleEffectiveDate;

    /// <summary>
    /// 法定节假日是否跳过中层干部成员（仅旧规则生效；新规范中层也按节假日白班/夜班名册参与轮转）。
    /// </summary>
    public static bool ShouldSkipMiddleCandidate(DateTime dutyDate, string dateType, string groupCode) =>
        !IsNewRule(dutyDate) &&
        dateType == DutyConstants.DateTypes.HOLIDAY &&
        groupCode != DutyConstants.Groups.MIDDLE;

    /// <summary>
    /// 该组选中成员是否占用当日“一人一班”冲突名额：
    /// 新规范下中层管理组 24 小时带班为挂名，不占用、不影响白班/夜班（允许中层挂名 + 白班/夜班同日）；
    /// 旧规则全部组均占用；新规范下其他组（领导/男生/女生）仍占用且彼此互斥。
    /// </summary>
    public static bool OccupiesSameDaySlot(DateTime dutyDate, string groupCode) =>
        !IsNewRule(dutyDate) || groupCode != DutyConstants.Groups.MIDDLE;

    /// <summary>
    /// 生成目标月时，某条历史班次事实（日期为 factDate）是否允许作为接续起点：
    /// 生效日前目标月沿用全部历史；生效日起目标月只接续生效日及之后的新规范班次（不接续 2026 年旧游标）。
    /// </summary>
    public static bool IsPreviousFactAllowed(DateTime targetMonthStart, DateTime factDate)
    {
        if (!IsNewRule(targetMonthStart)) return true;
        return factDate.Date >= DutyConstants.NewRuleEffectiveDate;
    }
}
