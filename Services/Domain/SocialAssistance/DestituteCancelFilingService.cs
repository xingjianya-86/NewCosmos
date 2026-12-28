using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.NavigationData;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.System;
using NewCosmos.Services.Utilities;
using ApplicationEntity = NewCosmos.Models.Entities.Application;

namespace NewCosmos.Services.Domain.SocialAssistance;

/// <summary>
/// 特困供养人员取消（停止）情况表 · 退出直出服务实现。
/// 直出自包含（TemplateFilter 强白名单 + OutputCategories 双挂「停止/唯一叶子」），
/// 不依赖 ArchiveCategoryResolver 停止分支，故可在任意特困停发入口复用（全场景）。
/// 字段装配与年保障金额计算复用 <see cref="DestitutePrintDataBuilder"/>（单点）。
/// </summary>
public class DestituteCancelFilingService : BaseService, IDestituteCancelFilingService
{
    protected override string ServiceName => "DestituteCancelFilingService";

    /// <summary>取消备案表模板分类（加载命中用）：唯一叶子 +「停止」位（单点定义见 ArchiveCategoryResolver）。</summary>
    private static readonly string[] CancelFilingCategories = ArchiveCategoryResolver.DestituteCancelFilingCategories;

    private readonly IApplicationService _applicationService;
    private readonly IStandardConfigService _standardConfigService;
    private readonly IChangeService _changeService;
    private readonly IBusinessTimelineService _timelineService;

    public DestituteCancelFilingService(
        IApplicationService applicationService,
        IStandardConfigService standardConfigService,
        IChangeService changeService,
        IBusinessTimelineService timelineService,
        ILoggerService logger) : base(logger)
    {
        _applicationService = applicationService;
        _standardConfigService = standardConfigService;
        _changeService = changeService;
        _timelineService = timelineService;
    }

    public async Task<bool> PrepareNavigationAsync(long applicationId, string? stopReasonKey, CancellationToken ct = default)
    {
        var appResult = await _applicationService.GetByIdAsync(applicationId, ct);
        if (!appResult.IsSuccess || appResult.Value is null)
        {
            LogWarn($"特困取消备案表：申请 {applicationId} 取数失败——{appResult.Message}，取消直出");
            return false;
        }
        var app = appResult.Value;

        // 停发原因/时间改用档案停保信息详细文本（stopReasonKey 仅保留签名兼容，不再作为输出值）
        var deathReason = await DestitutePrintDataBuilder.ResolveDeathReasonIfNeededAsync(_changeService, app, ct);
        var stopReasonFallback = await DestitutePrintDataBuilder.ResolveStopReasonFallbackAsync(_changeService, app, ct);
        var fields = await DestitutePrintDataBuilder.BuildSingleFieldsAsync(_standardConfigService, _timelineService, app, deathReason, stopReasonFallback, ct);
        var classification = app.ClassificationResult ?? string.Empty;

        PrintNavigationData.ClearDocumentMode();
        PrintNavigationData.BusinessType = "FamilyApplication";
        PrintNavigationData.BusinessId = applicationId;
        PrintNavigationData.Classification = classification;
        PrintNavigationData.FieldData = fields;
        PrintNavigationData.TableData = new();
        PrintNavigationData.SupporterTableData = null;
        // TemplateDocTypeFilter 强白名单（文档类型，方案B）：仅出取消备案表、跳过变动文书事实过滤/补挂核查报告（退出时专用）
        PrintNavigationData.TemplateDocTypeFilter = [TemplateDocTypes.DestituteCancelFiling];
        PrintNavigationData.OutputCategories = CancelFilingCategories;

        LogInfo($"特困取消备案表：申请 {applicationId} 直出已就绪（分类={classification}，原因={app.StopReason}）");
        return true;
    }
}
