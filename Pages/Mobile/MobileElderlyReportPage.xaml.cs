using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端「高龄津贴月报」专用页（原生紧凑列表/卡片，避免回退桌面页）。</summary>
public partial class MobileElderlyReportPage : ContentPage
{
    private readonly ElderlyReportViewModel _viewModel;

    public MobileElderlyReportPage(ElderlyReportViewModel viewModel)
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
