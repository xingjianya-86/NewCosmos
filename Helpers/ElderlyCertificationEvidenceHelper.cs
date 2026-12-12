namespace NewCosmos.Helpers;

/// <summary>
/// 高龄年度认证凭证判定（纯逻辑，便于单测）。
/// 规则：按人比对当前有效凭证的 SHA256——相同则不处理（保留原批次照片），不同则替换。
/// </summary>
public static class ElderlyCertificationEvidenceHelper
{
    /// <summary>
    /// 本次导入照片与该人当前有效凭证是否同一张（SHA256 相同，忽略大小写与首尾空白）。
    /// 任一为空视为不同（无现有凭证时必须入库）。
    /// </summary>
    public static bool IsSameSha(string? existingSha, string? incomingSha)
    {
        if (string.IsNullOrWhiteSpace(existingSha) || string.IsNullOrWhiteSpace(incomingSha))
            return false;

        return string.Equals(existingSha.Trim(), incomingSha.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
