using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Models.NavigationData;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.ViewModels.Base;

namespace NewCosmos.ViewModels.SocialAssistance;

/// <summary>
/// 异地协助专用命令（仅基本信息 + 入户调查 + 邻里走访文书）。
/// 不走分类认定/归档，办结后终态只读。
/// </summary>
public partial class ApplicationFormViewModel
{
    /// <summary>
    /// 异地协助办结：先保存（未建档的记录在此建档）再置终态 RemoteAssistanceCompleted（终态只读）。
    /// 与 Web 端「persist → complete」同口径：一次点击完成保存 + 办结。
    /// </summary>
    [RelayCommand]
    private async Task CompleteRemoteAssistanceAsync()
    {
        if (IsViewMode) return;
        if (!IsRemoteAssistance) return;

        // 草稿最小验证与「保存草稿」同口径，避免绕过校验建出空记录
        if (!await ValidateDraftBasicsAsync()) return;

        var proceed = await _serviceProvider.GetRequiredService<IDialogService>().DisplayAlertAsync(
            "确认办结",
            $"确定办结「{ApplicantName}」的异地协助吗？办结后不可再编辑。",
            "确认办结", "取消");
        if (!proceed) return;

        var dialog = _serviceProvider.GetRequiredService<IDialogService>();
        var result = await ExecuteAsync(async () =>
        {
            // 先保存当前表单内容（新建记录在此回填 _applicationId）
            await SaveApplicationInternalAsync(ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT, CancellationToken);
            if (_applicationId <= 0)
                return Result.Failure(ErrorCodes.VALIDATION_FAILED, "保存后未取得申请编号，无法办结");

            // 再办结
            var appService = _serviceProvider.GetRequiredService<NewCosmos.Services.Domain.SocialAssistance.IApplicationService>();
            var operatorName = string.IsNullOrEmpty(App.CurrentUserName) ? "System" : App.CurrentUserName;
            var complete = await appService.CompleteRemoteAssistanceAsync(_applicationId, operatorName, CancellationToken);
            if (complete.IsFailure)
                return complete;

            ApplicationStatus = ApplicationStatusCodes.REMOTE_ASSISTANCE_COMPLETED;
            _originalStatus = ApplicationStatusCodes.REMOTE_ASSISTANCE_COMPLETED;
            // OperationMode 保持 RemoteAssistance：IsViewMode 由「已办结」状态判定为只读，
            // 标题/横幅/出文书按钮仍按异地协助展示（切 View 会退回普通低收入认定样式）
            NotifyModeDependentProperties();
            return Result.Success();
        }, "办结中...");

        if (result.IsFailure)
        {
            // 不能只写 ErrorMessage：表单页历史上没有错误条，失败会表现为“点了没反应”。
            await dialog.DisplayAlertAsync("办结失败", result.Message ?? "未知错误", "确定");
            return;
        }

        await ShowSnackBarAsync("异地协助已办结，可在列表点「出文书」进入档案制作");
    }

    /// <summary>
    /// 异地协助出文书：设置模板文档类型过滤（入户调查表 + 邻里访问调查表），进入档案制作页。
    /// </summary>
    [RelayCommand]
    private async Task OpenRemoteDocumentsAsync()
    {
        if (_applicationId <= 0)
        {
            await _serviceProvider.GetRequiredService<IDialogService>()
                .DisplayAlertAsync("提示", "请先保存记录后再出文书", "确定");
            return;
        }

        // 模板文档类型过滤：只出入户调查表和邻里访问调查表
        PrintNavigationData.ClearDocumentMode();
        PrintNavigationData.TemplateDocTypeFilter = new[]
        {
            TemplateDocTypes.Survey,
            TemplateDocTypes.NeighborVisit
        };
        PrintNavigationData.IsRemoteAssistance = true;

        await NavigateToPageAsync<Pages.ArchiveManagement.ArchiveProductionPage, ApplicationArchiveParameter>(
            new ApplicationArchiveParameter(_applicationId));
    }
}
