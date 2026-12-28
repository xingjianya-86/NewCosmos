using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// 资产核查状态与业务申请终态的联动口径（唯一实现，Web/Code 同源）：
/// <list type="bullet">
/// <item>Approved / Completed 且分类属于受保护低收入（低保/低保边缘/特困）→ INCLUDED('2' 已建档)</item>
/// <item>Refused，或 Stopped 且分类属于停保类（收入超标/不予认定族）→ REFUSED('3' 不予认定)</item>
/// <item>其他（如原在保档案因死亡/迁出等停保）→ 不改写，避免覆盖已有终态</item>
/// </list>
/// </summary>
public static class AssetCheckOutcomeHelper
{
    /// <summary>按申请终态与分类解析应回写的资产核查状态；返回 null 表示不联动。</summary>
    public static string? ResolveTerminalStatus(string? applicationStatus, string? classificationResult)
    {
        var status = (applicationStatus ?? string.Empty).Trim();
        var code = (classificationResult ?? string.Empty).Trim();

        if (status is ApplicationStatusCodes.APPROVED or ApplicationStatusCodes.COMPLETED)
        {
            return !string.IsNullOrEmpty(code) && ClassificationConstants.IsProtectedLowIncomeCode(code)
                ? AssetCheckStatusConstants.INCLUDED
                : null;
        }

        if (status == ApplicationStatusCodes.REFUSED)
            return AssetCheckStatusConstants.REFUSED;

        if (status == ApplicationStatusCodes.STOPPED
            && !string.IsNullOrEmpty(code)
            && ClassificationConstants.IsCodeStop(code))
        {
            return AssetCheckStatusConstants.REFUSED;
        }

        return null;
    }

    /// <summary>
    /// 桌面端表单提交时的提前回写口径：停保类分类（如收入超标）不提前写终态，留待最终归档按结果写 '3'；
    /// 其他非空分类沿用原行为写 INCLUDED('2')；无分类不写。
    /// </summary>
    public static string? ResolveSubmitStatus(string? classificationResult)
    {
        var code = (classificationResult ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(code))
            return null;
        if (ClassificationConstants.IsCodeStop(code))
            return null;
        return AssetCheckStatusConstants.INCLUDED;
    }
}
