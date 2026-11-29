using NewCosmos.Services.Core;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.ElderlyBenefits;

public partial class ElderlyCertificationDetailPage : ContentPage, IParameterizedPage<long>
{
    private readonly ElderlyCertificationDetailViewModel _viewModel;
    private readonly ILoggerService _logger;

    public ElderlyCertificationDetailPage(
        ElderlyCertificationDetailViewModel viewModel,
        ILoggerService logger)
    {
        _logger = logger;
        _logger.LogPageLoad("ElderlyCertificationDetailPage", true);

        try
        {
            InitializeComponent();
            _viewModel = viewModel;
            BindingContext = _viewModel;
        }
        catch (Exception ex)
        {
            _logger.LogPageLoad("ElderlyCertificationDetailPage", false, ex.Message);
            throw;
        }
    }

    /// <summary>导航参数入口：认证任务 ID（仅经 NavigateToPageAsync 单一通道调用）。</summary>
    Task IParameterizedPage<long>.SetParameterAsync(long parameter)
    {
        _viewModel.Initialize(parameter);
        return Task.CompletedTask;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.OnAppearingAsync();
    }
}
