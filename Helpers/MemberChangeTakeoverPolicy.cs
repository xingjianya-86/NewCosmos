using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 普通保存前「名册结构变化 → 接管为家庭成员变更（停旧建新）」的准入判定（唯一口径）。
/// <para>
/// 只有已进入保障的档案（已审批/已完成）才有"旧档案"可停：状态机只允许
/// Approved/Completed → Stopped，Draft/Submitted/Refused 走不到停旧建新。
/// 草稿（含异地协助办理中）的成员增减属于普通编辑，必须原地保存——
/// 否则草稿提交时会误弹"该操作将停止旧档案并建立新档案"，点继续还会因
/// Draft→Stopped 非法整单回滚（2026-12 邹吉伦实测）。
/// </para>
/// <para>
/// Web 服务端 ApplicationFormService 的名册结构守卫采用同一口径（草稿/补全不接管），
/// 三侧（桌面 VM / Web 前端 / Web 服务端）修改时必须同步。
/// </para>
/// </summary>
public static class MemberChangeTakeoverPolicy
{
    /// <summary>
    /// 当前表单上下文是否允许把名册结构变化接管为家庭成员变更。
    /// </summary>
    /// <param name="applicationStatus">档案状态（ApplicationStatusCodes）。</param>
    /// <param name="isCompletionMode">是否数据补全模式（补全不接管）。</param>
    /// <param name="hasLoadedBaseline">加载时是否有名册基准（新建档/补全快照为空时不接管，否则全员误判增员）。</param>
    public static bool IsAllowed(string? applicationStatus, bool isCompletionMode, bool hasLoadedBaseline)
    {
        if (!hasLoadedBaseline || isCompletionMode)
            return false;

        return IsInForce(applicationStatus);
    }

    /// <summary>
    /// 档案是否处于"已进入保障"状态（唯一可停旧建新的状态集合）。
    /// </summary>
    public static bool IsInForce(string? applicationStatus) =>
        applicationStatus is ApplicationStatusCodes.APPROVED or ApplicationStatusCodes.COMPLETED;
}
