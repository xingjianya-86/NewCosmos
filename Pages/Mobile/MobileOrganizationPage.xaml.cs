using NewCosmos.ViewModels.UserManagement;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·经办机构管理：全宽组织树 + 选中详情 + 全屏编辑，复用桌面 ViewModel。</summary>
public partial class MobileOrganizationPage : ContentPage
{
    private readonly OrganizationTreeViewModel _viewModel;

    public MobileOrganizationPage(OrganizationTreeViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var userId = App.CurrentUserId ?? 0;
        await _viewModel.LoadPermissionsAsync(userId);
        await _viewModel.LoadTreeAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.OnDisappearing();
    }
}
