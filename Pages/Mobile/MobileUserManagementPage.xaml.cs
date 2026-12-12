using NewCosmos.ViewModels.UserManagement;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·用户与权限：用户/角色/权限三段 + 全屏编辑，复用桌面 ViewModel。</summary>
public partial class MobileUserManagementPage : ContentPage
{
    private readonly UserManagementViewModel _viewModel;

    public MobileUserManagementPage(UserManagementViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var userId = App.CurrentUserId ?? 0;
        await _viewModel.InitializePermissionsAsync(userId);
        await _viewModel.OnAppearingAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.OnDisappearing();
    }
}
