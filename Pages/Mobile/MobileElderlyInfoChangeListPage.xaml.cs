using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·高龄认证信息变更审核页（专用纵向卡片布局）。</summary>
public partial class MobileElderlyInfoChangeListPage : ContentPage
{
    private readonly ElderlyInfoChangeListViewModel _viewModel;

    public MobileElderlyInfoChangeListPage(ElderlyInfoChangeListViewModel viewModel)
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
