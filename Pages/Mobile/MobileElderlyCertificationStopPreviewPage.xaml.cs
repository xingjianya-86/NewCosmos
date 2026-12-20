using NewCosmos.Models.Entities;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·高龄认证停发预览页（专用纵向卡片布局）。</summary>
public partial class MobileElderlyCertificationStopPreviewPage : ContentPage, IParameterizedPage<ElderlyCertCampaign>
{
    private readonly ElderlyCertificationStopPreviewViewModel _viewModel;

    public MobileElderlyCertificationStopPreviewPage(ElderlyCertificationStopPreviewViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    Task IParameterizedPage<ElderlyCertCampaign>.SetParameterAsync(ElderlyCertCampaign campaign)
    {
        _viewModel.Initialize(campaign);
        return Task.CompletedTask;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.OnAppearingAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.OnDisappearing();
    }
}
