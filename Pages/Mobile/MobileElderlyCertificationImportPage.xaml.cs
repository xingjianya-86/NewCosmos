using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端「高龄认证数据导入」专用页（避免回退桌面 Excel/文件夹选择页）。</summary>
public partial class MobileElderlyCertificationImportPage : ContentPage
{
    private readonly ElderlyCertificationImportViewModel _viewModel;

    public MobileElderlyCertificationImportPage(ElderlyCertificationImportViewModel viewModel)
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
