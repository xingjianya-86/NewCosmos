using NewCosmos.Services.Domain.ArchiveManagement;

namespace NewCosmos.Services.Domain.SpecialApproval;

/// <summary>
/// 桌面端一事一议字段适配：供共享 ArchiveFieldBuilder 使用，接口映射到 ISpecialApprovalFormService。
/// </summary>
public sealed class ArchiveSpecialApprovalFieldsProvider(ISpecialApprovalFormService service)
    : IArchiveSpecialApprovalFieldsProvider
{
    public async Task<ArchiveSpecialApprovalFields?> GetByApplicationIdAsync(
        long applicationId,
        CancellationToken ct = default)
    {
        var form = await service.GetByApplicationIdAsync(applicationId, ct);
        if (form is null)
        {
            return null;
        }

        return new ArchiveSpecialApprovalFields(
            form.BasicSituation,
            form.SpecialMatters,
            form.AuditResult,
            form.ReportUnit);
    }
}
