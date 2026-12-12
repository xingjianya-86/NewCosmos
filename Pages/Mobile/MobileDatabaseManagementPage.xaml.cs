using NewCosmos.ViewModels.DatabaseManagement;

namespace NewCosmos.Pages.Mobile;

/// <summary>手机端·数据中心：单列快捷入口 + Schema/状态/备份；复用桌面 ViewModel。</summary>
public partial class MobileDatabaseManagementPage : ContentPage
{
    private readonly DatabaseManagementViewModel _viewModel;

    public MobileDatabaseManagementPage(DatabaseManagementViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.StartLoadingInBackground();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.OnDisappearing();
    }
}
