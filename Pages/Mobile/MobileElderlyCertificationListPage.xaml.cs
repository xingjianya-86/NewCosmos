using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>
/// 手机端·高龄年度认证任务列表：专用纵向卡片布局，避免直接回退 PC 七列表格。
/// </summary>
public partial class MobileElderlyCertificationListPage : ContentPage
{
    private readonly ElderlyCertificationListViewModel _viewModel;

    public MobileElderlyCertificationListPage(ElderlyCertificationListViewModel viewModel)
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

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.OnDisappearing();
    }
}
