using NewCosmos.Services.Core;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.ElderlyBenefits;

namespace NewCosmos.Pages.ElderlyBenefits;

public partial class ElderlyCertificationImportPage : ContentPage, IParameterizedPage<long>
{
    private readonly ElderlyCertificationImportViewModel _viewModel;
    private readonly ILoggerService _logger;

    public ElderlyCertificationImportPage(
        ElderlyCertificationImportViewModel viewModel,
        ILoggerService logger)
    {
        _logger = logger;
        _logger.LogPageLoad("ElderlyCertificationImportPage", true);

        try
        {
            InitializeComponent();
            _viewModel = viewModel;
            BindingContext = _viewModel;
        }
        catch (Exception ex)
        {
            _logger.LogPageLoad("ElderlyCertificationImportPage", false, ex.Message);
            throw;
        }
    }

    /// <summary>导航参数入口：预选认证批次（0 = 取第一个批次）。</summary>
    Task IParameterizedPage<long>.SetParameterAsync(long parameter)
    {
        _viewModel.Initialize(parameter);
        return Task.CompletedTask;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.OnAppearingAsync();
    }
}
