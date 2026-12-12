using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 档案业务时间（补打中心按月名单口径）：
/// 普通档案取首次审批时间（未审批兜底更新时间）；
/// 户主死亡/户主变更接续新档取“建档时间 / 首次审批时间”二者较晚者——
/// 停旧建新会继承旧档 first_approved_at，若直接按该列归月，新档会被归到旧月份、
/// 在当月“应出档”名单中永久缺席。
/// </summary>
public static class ArchiveBusinessTime
{
    /// <summary>是否为需要按建档/审批较晚者归月的换户接续链类型。</summary>
    public static bool IsHeadChangeChain(string? chainType)
        => string.Equals(chainType, ChainTypeConstants.HOUSEHOLD_DEATH, StringComparison.Ordinal)
           || string.Equals(chainType, ChainTypeConstants.HEAD_CHANGE, StringComparison.Ordinal);

    /// <summary>
    /// 解析补打中心列表展示/月份过滤使用的业务时间。
    /// </summary>
    /// <param name="createdAt">档案建档时间</param>
    /// <param name="firstApprovedAt">首次审批时间（可能继承自旧档）</param>
    /// <param name="updatedAt">更新时间（普通档案未审批时的兜底）</param>
    /// <param name="originalApplicationId">上游旧档 ID（0/NULL 表示普通档案）</param>
    /// <param name="chainType">档案链类型</param>
    public static DateTime Resolve(
        DateTime createdAt,
        DateTime? firstApprovedAt,
        DateTime updatedAt,
        long originalApplicationId,
        string? chainType)
    {
        if (originalApplicationId > 0 && IsHeadChangeChain(chainType))
        {
            var approved = firstApprovedAt ?? createdAt;
            return approved > createdAt ? approved : createdAt;
        }

        return firstApprovedAt ?? updatedAt;
    }
}
