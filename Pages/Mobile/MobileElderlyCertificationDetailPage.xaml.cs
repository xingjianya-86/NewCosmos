using NewCosmos.Services.Core;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·高龄认证详情/人工核查页（专用纵向卡片布局）。</summary>
public partial class MobileElderlyCertificationDetailPage : ContentPage, IParameterizedPage<long>
{
    private readonly ElderlyCertificationDetailViewModel _viewModel;
    private readonly ILoggerService _logger;

    public MobileElderlyCertificationDetailPage(ElderlyCertificationDetailViewModel viewModel, ILoggerService logger)
    {
        _logger = logger;
        _logger.LogPageLoad("MobileElderlyCertificationDetailPage", true);
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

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
