using NewCosmos.Models.Results;

namespace NewCosmos.Services.Import;

/// <summary>
/// 高龄年度认证 Excel+ZIP 批量导入：预览（只读）→ 应用（落库）。
/// Excel 名单中的“图片文件名”是唯一匹配依据；ZIP 内一人可多图，按文件名一对一匹配。
/// </summary>
public interface IElderlyCertificationImportService
{
    /// <summary>
    /// 解析 Excel 名单与 ZIP 图片，返回预览统计和异常清单。不写数据库。
    /// </summary>
    Task<Result<ElderlyCertImportPreview>> PreviewAsync(
        long campaignId,
        string excelPath,
        string zipPath,
        CancellationToken ct = default);

    /// <summary>
    /// 多 ZIP 分卷或图片文件夹导入（桌面端直接选文件夹；Web 端可分村多个 ZIP）。
    /// zipPaths 与 photoDirectory 至少提供一个。
    /// </summary>
    Task<Result<ElderlyCertImportPreview>> PreviewAsync(
        long campaignId,
        string excelPath,
        IReadOnlyList<string> zipPaths,
        string? photoDirectory,
        CancellationToken ct = default);

    /// <summary>
    /// 按预览结果应用导入：写认证结果、凭证、导入批次与行留痕。
    /// 应用前校验 Excel/ZIP 哈希，防止预览后文件被替换。
    /// </summary>
    Task<Result<ElderlyCertImportApplyResult>> ApplyAsync(
        ElderlyCertImportPreview preview,
        ElderlyCertImportApplyOptions options,
        CancellationToken ct = default);
}
