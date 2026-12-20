using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·高龄认证报告导出页（专用纵向卡片布局）。</summary>
public partial class MobileElderlyCertificationReportPage : ContentPage
{
    private readonly ElderlyCertificationReportViewModel _viewModel;

    public MobileElderlyCertificationReportPage(ElderlyCertificationReportViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.OnAppearingAsync();
    }
}
