using NewCosmos.Services.Core;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.ElderlyBenefits;

public partial class ElderlyApplicationFormPage : ContentPage, IParameterizedPage<ElderlyFormPageParameter>
{
    private readonly ElderlyApplicationFormViewModel _viewModel;
    private readonly ILoggerService _logger;

    public ElderlyApplicationFormPage(ElderlyApplicationFormViewModel viewModel, ILoggerService logger)
    {
        _logger = logger;
        _logger.LogPageLoad("ElderlyApplicationFormPage", true);

        try
        {
            InitializeComponent();
            _viewModel = viewModel;
            BindingContext = _viewModel;
        }
        catch (Exception ex)
        {
            _logger.LogPageLoad("ElderlyApplicationFormPage", false, ex.Message);
            throw;
        }
    }

    /// <summary>导航参数入口（接口显式实现，仅经 NavigateToPageAsync 单一通道调用）</summary>
    Task IParameterizedPage<ElderlyFormPageParameter>.SetParameterAsync(ElderlyFormPageParameter parameter)
        => SetOperationModeCoreAsync(parameter.Mode, parameter.ApplicationId, parameter.NavigateToStopAfterSave,
                                     parameter.PrefillIdCard, parameter.PrefillName, parameter.ReturnToReview,
                                     parameter.InfoChangeTaskId);

    /// <summary>设置操作模式核心逻辑（Create/Edit/View，含保存后跳停发的联动开关 + 下月待办预填 + 复核补全返回 + 信息变更模式）</summary>
    private async Task SetOperationModeCoreAsync(FormOperationMode mode, long? applicationId = null,
        bool navigateToStopAfterSave = false, string? prefillIdCard = null, string? prefillName = null,
        bool returnToReview = false, long infoChangeTaskId = 0)
    {
        _logger.Debug($"[PAGE] 设置普惠高龄表单操作模式: {mode} infoChangeTaskId={infoChangeTaskId}");

        _viewModel.OperationMode = mode;
        _viewModel.PendingStopApplicationId = applicationId ?? 0;
        _viewModel.SetNavigateToStopAfterSave(navigateToStopAfterSave);
        _viewModel.SetReturnToReview(returnToReview);
        _viewModel.SetInfoChangeTask(infoChangeTaskId);

        if (mode == FormOperationMode.Create)
        {
            await _viewModel.InitializeAsync();

            // 下月待办「待新增」快捷办理：预填身份证/姓名（身份证预填后自动判类 + 补发计算）
            if (!string.IsNullOrWhiteSpace(prefillIdCard))
            {
                _viewModel.Name = prefillName?.Trim() ?? string.Empty;
                _viewModel.IdCard = prefillIdCard.Trim();
            }
        }
        else if (applicationId.HasValue && applicationId.Value > 0)
        {
            await _viewModel.InitializeAsync();
            await _viewModel.LoadAsync(applicationId.Value);

            // 信息变更模式：档案加载完再取认证任务/待审批上下文并记录 diff 基线
            if (infoChangeTaskId > 0)
            {
                await _viewModel.LoadInfoChangeContextAsync();
            }
        }
    }
}
