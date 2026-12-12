using NewCosmos.ViewModels.ArchiveManagement;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·文书模板管理：模板列表/详情/上传/字段映射/默认份数，复用桌面 ViewModel。</summary>
public partial class MobileTemplateManagementPage : ContentPage
{
    private readonly TemplateManagementViewModel _viewModel;

    public MobileTemplateManagementPage(TemplateManagementViewModel viewModel)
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
