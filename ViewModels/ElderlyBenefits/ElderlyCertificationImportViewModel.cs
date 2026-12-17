using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.Import;
using NewCosmos.Services.Platform;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace NewCosmos.ViewModels.ElderlyBenefits;

/// <summary>
/// 高龄年度认证·批量导入页（Excel 名单 + 图片 ZIP）。
/// 与 Web 端 <c>/elderly/certifications/import</c> 同口径：选文件 → 预览 → 应用导入，
/// 原先内联在名单页的导入卡整体迁出，名单页只留「批量导入」入口按钮。
/// </summary>
public partial class ElderlyCertificationImportViewModel : ViewModelBase
{
    private readonly IElderlyCertificationService _certificationService;
    private readonly IElderlyCertificationImportService _importService;
    private readonly IDialogService _dialogService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IFilePickerService _filePickerService;
    private readonly IFolderPickerService _folderPickerService;
    private readonly INewPermissionService _permissionService;

    #region 抽象属性实现

    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    #endregion

    #region 数据

    public ObservableCollection<ElderlyCertCampaign> Campaigns { get; } = new();
    public ObservableCollection<ElderlyCertImportRowPreview> PreviewIssues { get; } = new();

    /// <summary>导入过程日志（界面可见，避免只写文件“看不到导入日志”）。</summary>
    public ObservableCollection<string> ImportLogs { get; } = new();

    [ObservableProperty]
    private ElderlyCertCampaign? _selectedCampaign;

    [ObservableProperty]
    private bool _campaignsLoading;

    [ObservableProperty]
    private string _selectedExcelPath = string.Empty;

    [ObservableProperty]
    private string _selectedZipPath = string.Empty;

    [ObservableProperty]
    private string _excelFileName = "未选择";

    [ObservableProperty]
    private string _zipFileName = "未选择";

    /// <summary>图片文件夹（桌面端直接选“图片”目录，763MB 无需压缩成 ZIP）。</summary>
    [ObservableProperty]
    private string _selectedPhotoDirectory = string.Empty;

    [ObservableProperty]
    private string _photoDirectoryName = "未选择";

    [ObservableProperty]
    private ElderlyCertImportPreview? _preview;

    [ObservableProperty]
    private bool _hasPreview;

    [ObservableProperty]
    private string _previewSummary = string.Empty;

    [ObservableProperty]
    private bool _allowAdverseOverwrite;

    [ObservableProperty]
    private string _batchStatusText = string.Empty;

    [ObservableProperty]
    private bool _canManage;

    #endregion

    public ElderlyCertificationImportViewModel(
        IElderlyCertificationService certificationService,
        IElderlyCertificationImportService importService,
        IDialogService dialogService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        IFilePickerService filePickerService,
        IFolderPickerService folderPickerService,
        INewPermissionService permissionService)
    {
        _certificationService = certificationService;
        _importService = importService;
        _dialogService = dialogService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _filePickerService = filePickerService;
        _folderPickerService = folderPickerService;
        _permissionService = permissionService;

        Title = "年度认证批量导入";
    }

    /// <summary>导航参数入口：预选认证批次（0 = 取第一个批次）。</summary>
    public void Initialize(long campaignId) => _pendingCampaignId = campaignId;

    private long _pendingCampaignId;

    #region 生命周期

    public override async Task OnAppearingAsync()
    {
        AddLog("打开年度认证批量导入页");
        await LoadPermissionAsync();
        await LoadCampaignsAsync();
    }

    private async Task LoadPermissionAsync()
    {
        try
        {
            var userId = App.CurrentUserId ?? 0;
            if (userId <= 0) return;
            var permissions = await _permissionService.CheckPermissionsAsync(
                userId, new[] { PermissionCodes.ELDERLY_VIEW, PermissionCodes.ELDERLY_EDIT });
            CanManage = permissions.TryGetValue(PermissionCodes.ELDERLY_EDIT, out var canManage) && canManage;
        }
        catch (Exception ex)
        {
            CanManage = false;
            _logger.LogError(ex, "导入页权限加载失败");
        }
    }

    private async Task LoadCampaignsAsync()
    {
        await ExecuteAsync(async () =>
        {
            var ct = CancellationToken;
            var result = await _certificationService.GetCampaignsAsync(ct);
            if (result.IsFailure)
                return Result.Failure(result.ErrorCode!, result.Message!);

            var list = result.Value ?? new List<ElderlyCertCampaign>();
            Campaigns.Clear();
            foreach (var campaign in list)
                Campaigns.Add(campaign);

            var wanted = Campaigns.FirstOrDefault(c => c.Id == _pendingCampaignId)
                         ?? Campaigns.FirstOrDefault();
            _pendingCampaignId = 0;
            SelectedCampaign = wanted;
            return Result.Success();
        }, "加载认证批次...");
    }

    #endregion

    #region 文件选择

    [RelayCommand]
    private async Task PickExcelAsync()
    {
        var result = await _filePickerService.PickFileAsync(
            "选择认证名单 Excel", new[] { ".xlsx", ".xls" });
        if (result.Status == FilePickStatus.Picked)
        {
            SelectedExcelPath = result.Path ?? string.Empty;
            ExcelFileName = result.FileName ?? Path.GetFileName(SelectedExcelPath);
            AddLog($"已选择 Excel：{ExcelFileName}");
            ClearPreviewState();
        }
        else if (result.Status == FilePickStatus.Failed)
        {
            await _dialogService.DisplayAlertAsync("选择失败", result.Error ?? "无法打开文件选择器", "确定");
        }
    }

    [RelayCommand]
    private async Task PickZipAsync()
    {
        var result = await _filePickerService.PickFileAsync(
            "选择认证图片 ZIP", new[] { ".zip" });
        if (result.Status == FilePickStatus.Picked)
        {
            SelectedZipPath = result.Path ?? string.Empty;
            ZipFileName = result.FileName ?? Path.GetFileName(SelectedZipPath);
            SelectedPhotoDirectory = string.Empty;
            PhotoDirectoryName = "未选择";
            AddLog($"已选择图片 ZIP：{ZipFileName}");
            ClearPreviewState();
        }
        else if (result.Status == FilePickStatus.Failed)
        {
            await _dialogService.DisplayAlertAsync("选择失败", result.Error ?? "无法打开文件选择器", "确定");
        }
    }

    [RelayCommand]
    private async Task PickPhotoFolderAsync()
    {
        var result = await _folderPickerService.PickFolderAsync("选择认证照片文件夹（图片目录）");
        if (result.Status == FolderPickStatus.Picked && !string.IsNullOrWhiteSpace(result.Path))
        {
            SelectedPhotoDirectory = result.Path!;
            PhotoDirectoryName = new DirectoryInfo(result.Path!).Name;
            SelectedZipPath = string.Empty;
            ZipFileName = "未选择";
            AddLog($"已选择图片文件夹：{SelectedPhotoDirectory}");
            ClearPreviewState();
        }
        else if (result.Status == FolderPickStatus.Failed)
        {
            await _dialogService.DisplayAlertAsync("选择失败", result.Error ?? "无法打开文件夹选择器", "确定");
        }
    }

    /// <summary>多图候选人工选一张；选中后只保存这一张。</summary>
    [RelayCommand]
    private async Task ChoosePhotoAsync(ElderlyCertImportRowPreview? row)
    {
        if (row == null || row.PhotoCandidates.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "该人没有可选择的照片", "确定");
            return;
        }

        var labels = row.PhotoCandidates
            .Select((candidate, index) =>
                $"{index + 1}. {candidate.DisplayLabel}  {Path.GetFileName(candidate.FileName)}")
            .ToArray();
        var chosen = await _dialogService.DisplayActionSheetAsync(
            $"选择保留照片：{row.Name}", "取消", string.Empty, labels);
        if (string.IsNullOrWhiteSpace(chosen) || chosen == "取消") return;

        var index = Array.IndexOf(labels, chosen);
        if (index < 0 || index >= row.PhotoCandidates.Count) return;

        foreach (var candidate in row.PhotoCandidates)
            candidate.IsRecommended = false;
        row.PhotoCandidates[index].IsRecommended = true;
        row.SelectedPhotoFileName = row.PhotoCandidates[index].FileName;
    }

    #endregion

    #region 预览 / 应用

    [RelayCommand]
    private async Task PreviewImportAsync()
    {
        if (SelectedCampaign == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择认证批次", "确定");
            return;
        }
        if (string.IsNullOrWhiteSpace(SelectedExcelPath))
        {
            await _dialogService.DisplayAlertAsync("提示", "请先选择 Excel 名单", "确定");
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedPhotoDirectory)
            && string.IsNullOrWhiteSpace(SelectedZipPath))
        {
            await _dialogService.DisplayAlertAsync("提示", "请选择图片文件夹或图片 ZIP", "确定");
            return;
        }

        if (IsBusy) return;

        var source = string.IsNullOrWhiteSpace(SelectedPhotoDirectory)
            ? $"ZIP {ZipFileName}"
            : $"文件夹 {PhotoDirectoryName}";
        AddLog($"开始预览：批次 {SelectedCampaign.DisplayName}，Excel {ExcelFileName}，图片 {source}");
        var stopwatch = Stopwatch.StartNew();

        IsBusy = true;
        LoadingMessage = "正在解析 Excel 名单与照片，请稍候...";
        try
        {
            var result = !string.IsNullOrWhiteSpace(SelectedPhotoDirectory)
                ? await _importService.PreviewAsync(
                    SelectedCampaign.Id, SelectedExcelPath,
                    Array.Empty<string>(), SelectedPhotoDirectory, CancellationToken)
                : await _importService.PreviewAsync(
                    SelectedCampaign.Id, SelectedExcelPath, SelectedZipPath, CancellationToken);
            if (result.IsFailure)
            {
                ClearPreviewState();
                PreviewSummary = $"预览失败：{UserFriendlyMessages.Get(result.ErrorCode!, result.Message)}";
                AddLog($"预览失败（{stopwatch.Elapsed.TotalSeconds:F1}s）：{result.ErrorCode} {result.Message}");
                await _dialogService.DisplayAlertAsync("预览失败", PreviewSummary, "确定");
                return;
            }

            Preview = result.Value;
            HasPreview = true;
            PreviewSummary = Preview.SummaryText;

            PreviewIssues.Clear();
            foreach (var row in Preview.Rows
                         .Where(r => !r.CanApply
                             || r.CheckStatus != ElderlyCertificationConstants.CheckStatusPass
                             || r.PhotoCandidates.Count > 1)
                         .Take(300))
                PreviewIssues.Add(row);

            BatchStatusText = Preview.Warnings.Count > 0
                ? $"预览完成。提示：{string.Join("；", Preview.Warnings.Take(3))}"
                : "预览完成，未发现额外提示。";

            AddLog($"预览完成（{stopwatch.Elapsed.TotalSeconds:F1}s）：{Preview.SummaryText}");
            foreach (var warning in Preview.Warnings)
                AddLog($"提示：{warning}");
            foreach (var error in Preview.Errors)
                AddLog($"错误：{error}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "高龄认证导入预览异常");
            ClearPreviewState();
            AddLog($"预览异常：{ex.Message}");
            await _dialogService.DisplayAlertAsync("预览失败", $"预览异常：{ex.Message}", "确定");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyImportAsync()
    {
        if (!CanManage)
        {
            await _dialogService.DisplayAlertAsync("无权限", "当前账号没有高龄编辑权限，不能应用导入", "确定");
            return;
        }
        if (Preview == null || !HasPreview)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先预览导入", "确定");
            return;
        }

        var confirm = await _dialogService.DisplayAlertAsync(
            "确认应用导入",
            $"{Preview.SummaryText}\n\n将写入认证结果和凭证，是否继续？",
            "应用", "取消");
        if (!confirm) return;

        var options = new ElderlyCertImportApplyOptions
        {
            CampaignId = Preview.CampaignId,
            ExcelPath = Preview.ExcelPath,
            ZipPath = Preview.ZipPath,
            PhotoDirectory = string.IsNullOrWhiteSpace(SelectedPhotoDirectory) ? null : SelectedPhotoDirectory,
            OperatorName = App.CurrentUserName,
            AllowAdverseOverwrite = AllowAdverseOverwrite,
            ExcelHash = Preview.ExcelHash,
            ZipHash = Preview.ZipHash
        };

        AddLog($"开始应用导入：{Preview.SummaryText}");
        var stopwatch = Stopwatch.StartNew();
        IsBusy = true;
        LoadingMessage = "正在写入认证结果、压缩照片并入库，请稍候...";
        try
        {
            var result = await _importService.ApplyAsync(Preview, options, CancellationToken);
            if (result.IsFailure)
            {
                var message = UserFriendlyMessages.Get(result.ErrorCode!, result.Message);
                AddLog($"导入失败（{stopwatch.Elapsed.TotalSeconds:F1}s）：{result.ErrorCode} {result.Message}");
                BatchStatusText = $"导入失败：{message}";
                await _dialogService.DisplayAlertAsync("导入失败", message, "确定");
                return;
            }

            BatchStatusText = result.Value.SummaryText;
            AddLog($"导入完成（{stopwatch.Elapsed.TotalSeconds:F1}s）：{result.Value.SummaryText}");
            foreach (var error in result.Value.Errors)
                AddLog($"失败：{error}");
            await _dialogService.DisplayAlertAsync("导入完成", result.Value.SummaryText, "确定");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "高龄认证导入应用异常");
            AddLog($"导入异常：{ex.Message}");
            BatchStatusText = $"导入异常：{ex.Message}";
            await _dialogService.DisplayAlertAsync("导入失败", $"导入异常：{ex.Message}", "确定");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ClearPreview() => ClearPreviewState();

    [RelayCommand]
    private async Task OpenUnmatchedEvidenceAsync()
    {
        if (Preview == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先预览导入", "确定");
            return;
        }
        if (Preview.UnmatchedEntries.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("未匹配图片", "本次 ZIP 没有多余图片", "确定");
            return;
        }

        var lines = Preview.UnmatchedEntries.Take(30)
            .Select(e => $"{e.FileName}（{e.DisplaySize}）")
            .ToList();
        var more = Preview.UnmatchedEntries.Count > 30 ? $"\n……共 {Preview.UnmatchedEntries.Count} 张" : string.Empty;
        await _dialogService.DisplayAlertAsync(
            "未匹配图片",
            string.Join("\n", lines) + more,
            "关闭");
    }

    #endregion

    #region 工具

    private void AddLog(string message)
    {
        ImportLogs.Add($"{DateTime.Now:HH:mm:ss}  {message}");
        while (ImportLogs.Count > 500)
            ImportLogs.RemoveAt(0);
    }

    private void ClearPreviewState()
    {
        Preview = null;
        HasPreview = false;
        PreviewSummary = string.Empty;
        BatchStatusText = string.Empty;
        PreviewIssues.Clear();
    }

    #endregion
}
