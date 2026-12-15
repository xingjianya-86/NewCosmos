using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Requests;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ArchiveManagement;
using NewCosmos.Services.Domain.Printing;
using NewCosmos.Services.Platform;
using NewCosmos.Services.UserManagement;
using NewCosmos.ViewModels.Base;
using NewCosmos.ViewModels.Shared;
using System.Collections.ObjectModel;

namespace NewCosmos.ViewModels.ArchiveManagement;

/// <summary>
/// 档案照片查询/导出（桌面端）：按身份证或备注关键词 + 类别检索。
/// 列表带缩略图（异步加载，WebP 统一转 JPEG 适配 WinUI）、支持勾选多张、预览单张；
/// 导出支持「导出全部 / 导出选中 / 另存为…（自选目录）」，文件名按 2026-11-04 命名规则
/// （姓名_身份证后4位_类别_编号），旧数据无名时回退原格式。
/// 另提供「历史照片转 WebP」批量维护入口（旧 JPEG 统一压缩为 WebP，单张 ≤500KB）。
/// 「推送打印」把勾选照片以 JobKind=Photo 写入打印队列，由本机 PC 打印代理认领执行
/// （与手机端照片打印同链路，版式逐批选择）。
/// </summary>
public partial class ArchivePhotoQueryViewModel : PagedSearchViewModelBase, IOcrAssignContext
{
    private readonly IArchivePhotoService _photoService;
    private readonly IArchivePhotoPendingService _pendingPhotoService;
    private readonly IArchivePhotoWebPMigrationService _webpMigrationService;
    private readonly IDialogService _dialogService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IPrintQueueService _printQueueService;
    private readonly INewPermissionService _permissionService;
    private readonly IOcrRecognizeClient _ocrClient;
    private readonly IScreenAwakeService _screenAwake;
    private readonly IPrinterService _printerService;
    private CancellationTokenSource? _convertCts;
    private CancellationTokenSource? _thumbCts;
    private bool _autoSearchOnAppear;

    /// <summary>从采集页/补传页返回时是否需要无条件重查（刚插入的照片要立即出现在列表）。</summary>
    private bool _returnRefreshNeeded;

    /// <summary>表单带入的申请 ID（「打开采集页」优先用，保持照片与当前申请的关联）。</summary>
    private long? _prefillApplicationId;

    /// <summary>表单带入的识别回填上下文（透传采集页，保住「拍照 → OCR → 回填表单」能力）。</summary>
    private IOcrAssignContext? _assignContext;

    /// <summary>本页 OCR 回填提示（校验位错误等），分配页确认后汇总展示。</summary>
    private readonly List<string> _ocrWarnings = new();

    /// <summary>补传会话队列（合并自照片补传页：多人连续采集，点「下一位」推进）。</summary>
    private readonly List<PhotoBackfillPerson> _sessionQueue = new();
    private int _sessionIndex = -1;

    protected override IServiceProvider ServiceProvider => _serviceProvider;
    protected override ILoggerService Logger => _logger;

    /// <summary>批量转换进度（绑定 ProgressPopupView）。</summary>
    public ProgressViewModel Progress { get; } = new();

    [ObservableProperty]
    private ObservableCollection<ArchivePhotoListItem> _photos = new();

    [ObservableProperty]
    private string _keyword = string.Empty;

    /// <summary>待归属照片数量（无身份证先存的照片）。</summary>
    [ObservableProperty]
    private int _pendingPhotoCount;

    /// <summary>当前归属人展示（插入/采集前解析；未指定时为提示文案）。</summary>
    [ObservableProperty]
    private string _ownerText = "当前归属：未指定（输入身份证/姓名，或点「扫描识别」）";

    /// <summary>是否处于多人补传会话（显示「下一位」）。</summary>
    [ObservableProperty]
    private bool _hasSession;

    /// <summary>会话进度文案（第 N/M 人）。</summary>
    [ObservableProperty]
    private string _sessionText = string.Empty;

    /// <summary>是否处于「人员补全」模式（候选人员列表，替代照片列表）。</summary>
    [ObservableProperty]
    private bool _isBackfillMode;

    /// <summary>人员补全检索关键词（与照片查询关键词分开，避免互相污染）。</summary>
    [ObservableProperty]
    private string _backfillKeyword = string.Empty;

    [ObservableProperty]
    private ObservableCollection<PhotoBackfillCandidate> _backfillCandidates = new();

    [ObservableProperty]
    private BackfillDomainOption? _selectedBackfillDomain;

    /// <summary>人员补全业务域选项（空 = 全部）。</summary>
    public ObservableCollection<BackfillDomainOption> BackfillDomainOptions { get; } = new();

    /// <summary>是否可「识别已存档照片并回填」（仅从表单带上下文进入时可用）。</summary>
    [ObservableProperty]
    private bool _canRecognize;

    public string PendingPhotosText => $"待归属照片 ({PendingPhotoCount})";

    partial void OnPendingPhotoCountChanged(int value) => OnPropertyChanged(nameof(PendingPhotosText));

    /// <summary>打开待归属照片池；带入当前查询身份证作为归属默认值。</summary>
    [RelayCommand]
    private async Task OpenPendingPhotosAsync()
        => await NavigateToPageAsync<Pages.ArchiveManagement.PendingPhotosPage, PendingPhotosParameter>(
            new PendingPhotosParameter(string.IsNullOrWhiteSpace(Keyword) ? null : Keyword.Trim()));

    /// <summary>类别代码，空 = 全部。</summary>
    [ObservableProperty]
    private string _selectedCategoryCode = string.Empty;

    public ObservableCollection<PhotoCategoryFilterOption> CategoryOptions { get; } = new();

    [ObservableProperty]
    private PhotoCategoryFilterOption? _selectedCategoryOption;

    /// <summary>采集/选图直接使用的照片类别（固定可见，不再弹类别选择框）。</summary>
    public ObservableCollection<PhotoCategoryFilterOption> InsertCategoryOptions { get; } = new();

    [ObservableProperty]
    private PhotoCategoryFilterOption? _selectedInsertCategoryOption;

    /// <summary>导出格式选项：默认 WebP（库内原图、体积小）；JPG 供民政等不支持 WebP 的外部系统。</summary>
    public ObservableCollection<ExportFormatOption> ExportFormatOptions { get; } = new();

    [ObservableProperty]
    private ExportFormatOption? _selectedExportFormatOption;

    /// <summary>当前导出格式代码（webp / jpeg），三个导出入口与手机端「更多」菜单共用。</summary>
    public string ExportFormat => SelectedExportFormatOption?.Code ?? PhotoFormatConstants.WebP;

    /// <summary>本机已安装打印机（桌面端照片打印用；手机端为空，由 PC 默认打印机执行）。</summary>
    public ObservableCollection<string> PrinterNames { get; } = new();

    /// <summary>当前选择的打印机；空 = 未选择（打印代理使用本机默认打印机）。</summary>
    [ObservableProperty]
    private string? _selectedPrinter;

    partial void OnSelectedExportFormatOptionChanged(ExportFormatOption? value)
        => OnPropertyChanged(nameof(ExportFormat));

    [ObservableProperty]
    private ArchivePhotoListItem? _selectedPhoto;

    [ObservableProperty]
    private ImageSource? _previewImage;

    [ObservableProperty]
    private string _previewInfo = "选择左侧照片查看预览";

    /// <summary>手机端全屏预览是否打开（桌面端预览走右侧面板，此层始终隐藏）。</summary>
    [ObservableProperty]
    private bool _isPreviewOpen;

    /// <summary>手机端全屏预览大图加载中。</summary>
    [ObservableProperty]
    private bool _isPreviewLoading;

    /// <summary>是否已取到预览大图。</summary>
    public bool HasPreviewImage => PreviewImage is not null;

    /// <summary>预览空态（没取到图也没在加载：读取失败/照片已删）。</summary>
    public bool ShowPreviewEmpty => !HasPreviewImage && !IsPreviewLoading;

    partial void OnPreviewImageChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(HasPreviewImage));
        OnPropertyChanged(nameof(ShowPreviewEmpty));
    }

    partial void OnIsPreviewLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowPreviewEmpty));

    /// <summary>待转 WebP 的历史照片数。</summary>
    [ObservableProperty]
    private int _pendingWebPCount;

    /// <summary>是否正在批量转换。</summary>
    [ObservableProperty]
    private bool _isConverting;

    /// <summary>已勾选张数（多选导出用）。</summary>
    public int SelectedCount => Photos.Count(p => p.IsSelected);

    public string ConvertWebPButtonText => PendingWebPCount > 0
        ? $"历史照片转 WebP（剩余 {PendingWebPCount} 张）"
        : "历史照片已全部为 WebP";

    /// <summary>转换按钮可用性：有待转记录且当前未在转换。</summary>
    public bool CanConvertWebP => !IsConverting && PendingWebPCount > 0;

    partial void OnPendingWebPCountChanged(int value)
    {
        OnPropertyChanged(nameof(ConvertWebPButtonText));
        OnPropertyChanged(nameof(CanConvertWebP));
    }

    partial void OnIsConvertingChanged(bool value)
        => OnPropertyChanged(nameof(CanConvertWebP));

    public ArchivePhotoQueryViewModel(
        IArchivePhotoService photoService,
        IArchivePhotoPendingService pendingPhotoService,
        IArchivePhotoWebPMigrationService webpMigrationService,
        IDialogService dialogService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        IPrintQueueService printQueueService,
        INewPermissionService permissionService,
        IOcrRecognizeClient ocrClient,
        IScreenAwakeService screenAwake,
        IPrinterService printerService)
    {
        _photoService = photoService;
        _pendingPhotoService = pendingPhotoService;
        _webpMigrationService = webpMigrationService;
        _dialogService = dialogService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _printQueueService = printQueueService;
        _permissionService = permissionService;
        _ocrClient = ocrClient;
        _screenAwake = screenAwake;
        _printerService = printerService;

        PageSize = 20;
        Title = "档案照片";

        CategoryOptions.Add(new PhotoCategoryFilterOption(string.Empty, "全部类别"));
        foreach (var (code, name) in PhotoCategoryConstants.All)
        {
            CategoryOptions.Add(new PhotoCategoryFilterOption(code, name));
            InsertCategoryOptions.Add(new PhotoCategoryFilterOption(code, name));
        }
        _selectedCategoryOption = CategoryOptions[0];
        _selectedInsertCategoryOption = InsertCategoryOptions.FirstOrDefault(o => o.Code == PhotoCategoryConstants.ID_CARD)
            ?? InsertCategoryOptions.FirstOrDefault();

        BackfillDomainOptions.Add(new BackfillDomainOption(string.Empty, "全部业务域"));
        BackfillDomainOptions.Add(new BackfillDomainOption("ElderlyBenefits", "高龄津贴"));
        BackfillDomainOptions.Add(new BackfillDomainOption("SocialAssistance", "低收入人口"));
        BackfillDomainOptions.Add(new BackfillDomainOption("TempRelief", "临时救助"));
        BackfillDomainOptions.Add(new BackfillDomainOption("AssetVerification", "资产核查"));
        _selectedBackfillDomain = BackfillDomainOptions[0];

        // 导出格式（默认 WebP；JPG 供民政等外部系统）——顺序即默认优先
        ExportFormatOptions.Add(new ExportFormatOption(PhotoFormatConstants.WebP, "WebP（原图）"));
        ExportFormatOptions.Add(new ExportFormatOption(PhotoFormatConstants.Jpeg, "JPG（外部系统兼容）"));
        _selectedExportFormatOption = ExportFormatOptions[0];
    }

    /// <summary>业务页/表单「照片」入口注入：预填关键词（身份证号）、申请 ID、识别上下文与补传会话。</summary>
    public void ApplyParameter(ArchivePhotoQueryParameter parameter)
    {
        if (!string.IsNullOrWhiteSpace(parameter.Keyword))
            Keyword = parameter.Keyword.Trim();
        _autoSearchOnAppear = parameter.AutoSearch;
        _prefillApplicationId = parameter.ApplicationId;
        _assignContext = parameter.AssignContext;
        CanRecognize = parameter.AssignContext != null;

        if (!string.IsNullOrWhiteSpace(parameter.PresetCategory))
        {
            var preset = CategoryOptions.FirstOrDefault(o => o.Code == parameter.PresetCategory);
            if (preset != null) SelectedCategoryOption = preset;
            var insertPreset = InsertCategoryOptions.FirstOrDefault(o => o.Code == parameter.PresetCategory);
            if (insertPreset != null) SelectedInsertCategoryOption = insertPreset;
        }

        if (parameter.SessionQueue is { Count: > 0 })
        {
            _sessionQueue.Clear();
            _sessionQueue.AddRange(parameter.SessionQueue);
            _sessionIndex = 0;
            StartSessionPerson(_sessionQueue[0]);
            _autoSearchOnAppear = true;
        }
        else if (parameter.OpenBackfill)
        {
            IsBackfillMode = true;
            _autoSearchOnAppear = false;
        }
    }

    /// <summary>进入/推进补传会话的当前人员：填查询框、刷新归属人展示与会话进度。</summary>
    private void StartSessionPerson(PhotoBackfillPerson person)
    {
        Keyword = person.IdCard;
        OwnerText = string.IsNullOrWhiteSpace(person.Name)
            ? $"当前归属：{DataMasker.MaskIdCard(person.IdCard)}（未建档也可归档）"
            : $"当前归属：{person.Name}（{DataMasker.MaskIdCard(person.IdCard)}）";
        HasSession = _sessionQueue.Count > 1;
        SessionText = _sessionQueue.Count > 0
            ? $"补传队列：第 {_sessionIndex + 1}/{_sessionQueue.Count} 人"
            : string.Empty;
    }

    /// <summary>关键词输入合法身份证时同步归属人展示（便于确认插入/采集对象）。</summary>
    partial void OnKeywordChanged(string value)
    {
        var idCard = IdCardValidator.Normalize(value);
        if (IdCardValidator.IsValid(idCard))
            OwnerText = $"当前归属：{DataMasker.MaskIdCard(idCard)}（未建档也可归档）";
    }

    /// <summary>
    /// 加载本机打印机：默认选系统默认打印机；没有默认时选第一台；枚举失败/无打印机保持空
    /// （打印代理会回落系统默认，不阻断入队）。与档案输出/查询页同一口径。
    /// </summary>
    private void LoadPrinterList()
    {
        try
        {
            var printers = _printerService.GetInstalledPrinters();
            PrinterNames.Clear();
            foreach (var printer in printers)
                PrinterNames.Add(printer);

            var defaultPrinter = _printerService.GetDefaultPrinter();
            if (!string.IsNullOrEmpty(defaultPrinter) && PrinterNames.Contains(defaultPrinter))
                SelectedPrinter = defaultPrinter;
            else if (PrinterNames.Count > 0)
                SelectedPrinter = PrinterNames[0];
            else
                SelectedPrinter = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "加载打印机列表失败");
        }
    }

    public override async Task OnAppearingAsync()
    {
        await base.OnAppearingAsync();
        LoadPrinterList();
        await RefreshPendingCountAsync();
        await RefreshPendingPhotosCountAsync();

        // 业务页带身份证进入 → 自动检索；从采集页/补传页返回 → 无条件重查（新插入照片要立即可见）
        if (_autoSearchOnAppear || _returnRefreshNeeded)
        {
            _autoSearchOnAppear = false;
            _returnRefreshNeeded = false;
            PageIndex = 1;
            await LoadDataAsync();
        }
    }

    partial void OnSelectedCategoryOptionChanged(PhotoCategoryFilterOption? value)
    {
        if (value == null) return;
        SelectedCategoryCode = value.Code;
        PageIndex = 1;
        SafeFireAndForget(LoadDataAsync);
    }

    // 按关键词/检索回车或「查询」按钮 → 基类 SearchCommand（PageIndex=1 + LoadDataAsync）；
    // 与基类逐字重复的本地 ApplySearchAsync 已删除（2026-11-15 死代码清理）。

    partial void OnSelectedPhotoChanged(ArchivePhotoListItem? value)
    {
        // 桌面端：右侧预览面板；手机端：预览列已隐藏，选中即弹全屏预览层
        var phone = DeviceInfo.Idiom == DeviceIdiom.Phone;

        if (value == null)
        {
            PreviewImage = null;
            IsPreviewLoading = false;
            IsPreviewOpen = false;
            PreviewInfo = phone ? "点选列表中的照片放大查看" : "选择左侧照片查看预览";
            return;
        }

        var photo = value.Photo;
        PreviewInfo = $"{photo.PhotoCategoryName} · {DataMasker.MaskIdCard(photo.ApplicantIdCard)} · {photo.CreatedAt:yyyy-MM-dd HH:mm}";
        var photoName = PhotoNameBuilder.TryParsePersonName(photo.PhotoName);
        OwnerText = string.IsNullOrWhiteSpace(photoName)
            ? $"当前归属：{DataMasker.MaskIdCard(photo.ApplicantIdCard)}（未建档也可归档）"
            : $"当前归属：{photoName}（{DataMasker.MaskIdCard(photo.ApplicantIdCard)}）";
        PreviewImage = null;

        if (phone)
        {
            IsPreviewOpen = true;
            IsPreviewLoading = true;
        }

        SafeFireAndForget(async () =>
        {
            try
            {
                var data = await _photoService.GetPhotoDataAsync(photo.Id, CancellationToken);
                if (data.IsFailure || data.Value == null || data.Value.Length == 0)
                {
                    PreviewInfo = "照片读取失败（可能已被删除）";
                    return;
                }

                // WebP→JPEG 适配收敛到 PhotoDisplayHelper（与手机采集页同一实现，2026-11-15）
                var source = PhotoDisplayHelper.ToDisplaySource(data.Value, photo.ImageFormat, out var error);
                if (source == null)
                {
                    PreviewInfo = error ?? "照片预览失败";
                    return;
                }

                await MainThread.InvokeOnMainThreadAsync(() => PreviewImage = source);
            }
            catch (OperationCanceledException)
            {
                // 离开页面/新操作顶掉：忽略
            }
            catch (Exception ex)
            {
                _logger.Warn($"照片预览加载失败 Id={photo.Id}: {ex.Message}");
                PreviewInfo = "照片预览失败";
            }
            finally
            {
                IsPreviewLoading = false;
            }
        });
    }

    /// <summary>关闭手机端全屏预览并清空选中（下次点同一行可再次打开）。</summary>
    [RelayCommand]
    private void ClosePreview()
    {
        IsPreviewOpen = false;
        IsPreviewLoading = false;
        PreviewImage = null;
        SelectedPhoto = null;
    }

    /// <summary>
    /// 「更多」菜单：收拢低频/条件功能（手机端另含清空勾选）。
    /// 导出入口集中在「导出 ▾」，人员补传是独立模式按钮，不再重复放这里。
    /// </summary>
    [RelayCommand]
    private async Task MoreOptionsAsync()
    {
        var buttons = new List<string>();
        if (DeviceInfo.Idiom == DeviceIdiom.Phone)
            buttons.Add("清空勾选");
        buttons.Add("删除选中");
        if (CanRecognize) buttons.Add("识别回填");
        if (CanConvertWebP)
            buttons.Add($"历史照片转 WebP（剩余 {PendingWebPCount} 张）");

        var choice = await _dialogService.DisplayActionSheetAsync("更多操作", "取消", null, buttons.ToArray());
        if (string.IsNullOrEmpty(choice) || choice == "取消") return;

        if (choice == "清空勾选") ClearSelection();
        else if (choice == "删除选中") await DeleteSelectedPhotosAsync();
        else if (choice == "识别回填") await RecognizePhotosAsync();
        else if (choice.StartsWith("历史照片转", StringComparison.Ordinal)) await ConvertLegacyPhotosAsync();
    }

    /// <summary>
    /// 「导出 ▾」：把原先分散的导出全部/导出选中/另存为/导出格式收成一个入口，
    /// 按钮数量减少但能力不丢；有勾选时「另存为」导出勾选，否则导出当前查询结果。
    /// </summary>
    [RelayCommand]
    private async Task ExportMenuAsync()
    {
        var options = new List<string> { "导出全部到档案目录" };
        if (SelectedCount > 0)
            options.Add($"导出选中到档案目录（{SelectedCount}）");
        options.Add("另存为…（自选目录）");
        options.Add($"导出格式（当前：{PhotoFormatConstants.GetDisplayName(ExportFormat)}）");

        var choice = await _dialogService.DisplayActionSheetAsync("导出照片", "取消", null, options.ToArray());
        if (string.IsNullOrEmpty(choice) || choice == "取消") return;

        if (choice.StartsWith("导出全部", StringComparison.Ordinal)) await ExportAllAsync();
        else if (choice.StartsWith("导出选中", StringComparison.Ordinal)) await ExportSelectedAsync();
        else if (choice.StartsWith("另存为", StringComparison.Ordinal)) await ExportToFolderAsync();
        else if (choice.StartsWith("导出格式", StringComparison.Ordinal)) await PickExportFormatAsync();
    }

    /// <summary>选导出格式（手机端/桌面端均从「导出 ▾」进入）。</summary>
    private async Task PickExportFormatAsync()
    {
        var buttons = ExportFormatOptions.Select(o => o.Name).ToArray();
        var current = PhotoFormatConstants.GetDisplayName(ExportFormat);
        var choice = await _dialogService.DisplayActionSheetAsync(
            $"导出格式（当前 {current}）", "取消", null, buttons);
        if (string.IsNullOrEmpty(choice) || choice == "取消") return;

        foreach (var option in ExportFormatOptions)
        {
            if (option.Name == choice)
            {
                SelectedExportFormatOption = option;
                _logger.LogBusiness("档案照片-导出格式切换", ("Format", option.Code));
                return;
            }
        }
    }

    protected override async Task LoadDataAsync()
    {
        await ExecuteAsync(async () =>
        {
            var result = await _photoService.GetPhotosPagedAsync(
                Keyword, SelectedCategoryCode, PageIndex, PageSize, CancellationToken);

            if (result.IsFailure)
                return Result.Failure(result.ErrorCode!, result.Message!);

            Photos.Clear();
            foreach (var photo in result.Value?.Items ?? new List<ArchivePhoto>())
                Photos.Add(new ArchivePhotoListItem(photo, NotifySelectionChanged));

            TotalCount = result.Value?.TotalCount ?? 0;
            SelectedPhoto = null;
            NotifySelectionChanged();
            return Result.Success();
        }, "查询照片...");

        // 缩略图后台加载（不阻塞列表渲染）
        SafeFireAndForget(LoadThumbnailsAsync);
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(PushPrintText));
    }

    /// <summary>为当前页照片异步生成缩略图（4 路并发，切页/重新查询时取消上一批）——实现收敛到 <see cref="PhotoDisplayHelper"/>。</summary>
    private async Task LoadThumbnailsAsync()
    {
        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        var cts = new CancellationTokenSource();
        _thumbCts = cts;

        await PhotoDisplayHelper.LoadThumbnailsAsync(_photoService, Photos.ToList(), _logger, cts.Token);
    }

    /// <summary>刷新待转 WebP 的历史照片数（页面进入/转换完成后调用）。</summary>
    private async Task RefreshPendingCountAsync()
    {
        var result = await _webpMigrationService.CountPendingAsync(CancellationToken);
        if (result.IsSuccess)
            PendingWebPCount = result.Value;
    }

    /// <summary>刷新待归属照片数量（与 WebP 待转换计数分开）。</summary>
    private async Task RefreshPendingPhotosCountAsync()
    {
        var result = await _pendingPhotoService.CountPendingAsync(CancellationToken);
        if (result.IsSuccess)
            PendingPhotoCount = result.Value;
    }

    /// <summary>
    /// 历史照片批量转 WebP：确认 → 进度 → 汇总；可取消、可重复执行（已完成/已转换的自动跳过）。
    /// </summary>
    [RelayCommand]
    private async Task ConvertLegacyPhotosAsync()
    {
        if (IsConverting) return;

        if (PendingWebPCount <= 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "没有需要转换的历史照片。", "确定");
            return;
        }

        var confirmed = await _dialogService.DisplayAlertAsync(
            "历史照片转 WebP",
            $"将把 {PendingWebPCount} 张旧照片压缩为 WebP（单张 ≤500KB）。\n\n" +
            "转换会更新 photo_data，请先备份数据库；转换过程可取消，已完成的会保留。是否继续？",
            "开始转换", "取消");
        if (!confirmed) return;

        IsConverting = true;
        _convertCts = new CancellationTokenSource();
        Progress.InitializeSteps(new List<string> { "历史照片转 WebP" });
        Progress.ProgressText = "准备转换...";

        try
        {
            var progress = new Progress<PhotoWebPMigrationProgress>(p =>
            {
                Progress.ProgressValue = p.Total > 0 ? (double)p.Processed / p.Total : 0;
                Progress.ProgressText =
                    $"已处理 {p.Processed}/{p.Total}，成功 {p.Converted}，跳过 {p.Skipped}，失败 {p.Failed}";
            });

            var result = await _webpMigrationService.ConvertAllAsync(progress, _convertCts.Token);
            if (result.IsFailure)
            {
                Progress.CanCloseProgress = true;
                await _dialogService.DisplayAlertAsync("转换失败", result.Message ?? "转换失败", "确定");
                return;
            }

            var summary = result.Value;
            Progress.ProgressValue = 1;
            Progress.ProgressText = "转换完成";
            Progress.MarkAllCompleted();

            var failedText = summary.Failed > 0
                ? $"\n失败 {summary.Failed} 张，已保留原格式，可修复后重试。"
                : string.Empty;
            var cancelledText = summary.Cancelled
                ? "\n已取消，可稍后继续。"
                : string.Empty;

            await _dialogService.DisplayAlertAsync(
                "转换完成",
                $"成功 {summary.Converted} 张，跳过 {summary.Skipped} 张，失败 {summary.Failed} 张。" +
                $"{failedText}{cancelledText}\n\n" +
                "全部完成后建议执行 VACUUM (ANALYZE) nc_biz_archive_photos。",
                "确定");
        }
        catch (OperationCanceledException)
        {
            Progress.CanCloseProgress = true;
            Progress.ProgressText = "已取消";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "历史照片转 WebP 失败");
            Progress.CanCloseProgress = true;
            await _dialogService.DisplayAlertAsync("转换失败", ex.Message, "确定");
        }
        finally
        {
            IsConverting = false;
            _convertCts?.Dispose();
            _convertCts = null;
            await RefreshPendingCountAsync();
            await LoadDataAsync();
        }
    }

    /// <summary>取消批量转换（已完成的记录保留，可稍后重跑）。</summary>
    [RelayCommand]
    private void CancelConvert() => _convertCts?.Cancel();

    #region 勾选

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in Photos) item.IsSelected = true;
        NotifySelectionChanged();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in Photos) item.IsSelected = false;
        NotifySelectionChanged();
    }

    #endregion

    #region 导出

    /// <summary>导出当前查询结果（最多 500 张）到输出根。</summary>
    [RelayCommand]
    private async Task ExportAllAsync()
    {
        await ExecuteAsync(async () =>
        {
            const int maxExport = 500;
            var root = OutputPathHelper.GetCategoryDirectory(OutputCategories.ArchivePhoto);
            var exported = 0;
            var page = 1;

            while (exported < maxExport)
            {
                var pageResult = await _photoService.GetPhotosPagedAsync(
                    Keyword, SelectedCategoryCode, page, 100, CancellationToken);
                if (pageResult.IsFailure)
                {
                    _logger.Error($"档案照片导出：第 {page} 页查询失败，已导出 {exported} 张: {pageResult.ErrorCode} {pageResult.Message}");
                    await _dialogService.DisplayAlertAsync("导出中断",
                        $"第 {page} 页查询失败，已导出 {exported} 张。请重试：{pageResult.Message}", "确定");
                    return Result.Failure(pageResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, pageResult.Message ?? "照片分页查询失败");
                }
                if (pageResult.Value == null || pageResult.Value.Items.Count == 0)
                    break;

                foreach (var photo in pageResult.Value.Items)
                {
                    if (exported >= maxExport) break;
                    if (await ExportOneAsync(photo, Path.Combine(root, IdCardTail(photo)), CancellationToken))
                        exported++;
                }

                if (pageResult.Value.Items.Count < 100) break;
                page++;
            }

            _logger.LogBusiness("档案照片导出", ("Count", exported), ("Format", ExportFormat), ("Root", root));

            await _dialogService.DisplayAlertAsync("导出完成",
                exported == 0
                    ? "没有可导出的照片"
                    : $"已导出 {exported} 张照片到：\n{root}",
                "确定");
            return Result.Success();
        }, "导出照片...");
    }

    /// <summary>导出勾选的照片（多选）。</summary>
    [RelayCommand]
    private async Task ExportSelectedAsync()
    {
        var checkedItems = Photos.Where(p => p.IsSelected).ToList();
        if (checkedItems.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先勾选要导出的照片（行首复选框）", "确定");
            return;
        }

        var root = OutputPathHelper.GetCategoryDirectory(OutputCategories.ArchivePhoto);
        await ExecuteAsync(async () =>
        {
            var exported = 0;
            foreach (var item in checkedItems)
            {
                if (await ExportOneAsync(item.Photo, Path.Combine(root, IdCardTail(item.Photo)), CancellationToken))
                    exported++;
            }

            _logger.LogBusiness("档案照片导出选中", ("Count", exported), ("Format", ExportFormat), ("Root", root));
            await _dialogService.DisplayAlertAsync("导出完成",
                $"已导出 {exported}/{checkedItems.Count} 张照片到：\n{root}", "确定");
            return Result.Success();
        }, "导出选中照片...");
    }

    /// <summary>另存为：选目录 → 导出勾选照片（未勾选时导出当前查询全部，最多 500 张）。</summary>
    [RelayCommand]
    private async Task ExportToFolderAsync()
    {
        var picker = _serviceProvider.GetService<IFolderPickerService>();
        if (picker == null)
        {
            await _dialogService.DisplayAlertAsync("提示", "当前平台不支持选择文件夹", "确定");
            return;
        }

        var picked = await picker.PickFolderAsync("选择照片保存位置", OutputPathHelper.OutputRoot);
        if (picked.Status == FolderPickStatus.Canceled) return;
        if (picked.Status == FolderPickStatus.Failed || string.IsNullOrWhiteSpace(picked.Path))
        {
            await _dialogService.DisplayAlertAsync("保存失败", picked.Error ?? "无法访问所选文件夹", "确定");
            return;
        }

        var targetDir = picked.Path!;
        var checkedItems = Photos.Where(p => p.IsSelected).ToList();

        const int maxExport = 500;
        await ExecuteAsync(async () =>
        {
            var exported = 0;
            var failed = 0;

            if (checkedItems.Count > 0)
            {
                foreach (var item in checkedItems)
                {
                    if (await ExportOneAsync(item.Photo, targetDir, CancellationToken)) exported++;
                    else failed++;
                }
            }
            else
            {
                var page = 1;
                while (exported < maxExport)
                {
                    var pageResult = await _photoService.GetPhotosPagedAsync(
                        Keyword, SelectedCategoryCode, page, 100, CancellationToken);
                    if (pageResult.IsFailure)
                    {
                        _logger.Error($"档案照片另存为：第 {page} 页查询失败，已导出 {exported} 张: {pageResult.ErrorCode} {pageResult.Message}");
                        await _dialogService.DisplayAlertAsync("导出中断",
                            $"第 {page} 页查询失败，已导出 {exported} 张。请重试：{pageResult.Message}", "确定");
                        return Result.Failure(pageResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, pageResult.Message ?? "照片分页查询失败");
                    }
                    if (pageResult.Value == null || pageResult.Value.Items.Count == 0)
                        break;

                    foreach (var photo in pageResult.Value.Items)
                    {
                        if (exported >= maxExport) break;
                        if (await ExportOneAsync(photo, targetDir, CancellationToken)) exported++;
                        else failed++;
                    }

                    if (pageResult.Value.Items.Count < 100) break;
                    page++;
                }
            }

            _logger.LogBusiness("档案照片另存为",
                ("Count", exported), ("Failed", failed), ("Format", ExportFormat), ("Target", targetDir));

            var scope = checkedItems.Count > 0 ? $"勾选 {checkedItems.Count} 张" : "当前查询结果";
            await _dialogService.DisplayAlertAsync("保存完成",
                $"已保存 {exported} 张（{scope}）到：\n{targetDir}" +
                (failed > 0 ? $"\n失败 {failed} 张（详见日志）" : string.Empty),
                "确定");
            return Result.Success();
        }, "保存照片...");
    }

    /// <summary>导出单张到指定目录；同名文件自动追加 Id 防覆盖。返回是否成功。
    /// 导出格式按 <see cref="ExportFormat"/>（默认 WebP 原样；选 JPG 时转码，转码失败显式判失败，不静默回退）。</summary>
    private async Task<bool> ExportOneAsync(ArchivePhoto photo, string dir, CancellationToken ct)
    {
        try
        {
            var data = await _photoService.GetPhotoDataAsync(photo.Id, ct);
            if (data.IsFailure || data.Value == null || data.Value.Length == 0)
            {
                _logger.Warn($"照片导出失败（读取为空）Id={photo.Id}: {data.Message}");
                return false;
            }

            var bytes = data.Value;
            var format = ImageTranscoder.DetectFormat(bytes);
            if (string.IsNullOrEmpty(format))
                format = photo.ImageFormat;

            // 导出为 JPG：已是 JPEG 透传，其余（WebP/PNG）转 JPEG q90
            if (ExportFormat == PhotoFormatConstants.Jpeg && format != PhotoFormatConstants.Jpeg)
            {
                if (!ImageTranscoder.TryToJpeg(bytes, out var jpegBytes))
                {
                    _logger.Warn($"照片导出转 JPG 失败 Id={photo.Id}（原格式 {format}）");
                    return false;
                }

                bytes = jpegBytes;
                format = PhotoFormatConstants.Jpeg;
            }

            Directory.CreateDirectory(dir);

            var filePath = Path.Combine(dir, PhotoNameBuilder.BuildExportFileName(photo, format));
            if (File.Exists(filePath))
                filePath = Path.Combine(dir, PhotoNameBuilder.BuildExportFileName(photo, format, forceIdSuffix: true));

            await File.WriteAllBytesAsync(filePath, bytes, ct);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warn($"照片导出失败 Id={photo.Id}: {ex.Message}");
            return false;
        }
    }

    // 导出文件名规则已收敛到 PhotoNameBuilder.BuildExportFileName（2026-11-15，与手机采集页共用）。

    private static string IdCardTail(ArchivePhoto photo)
        => photo.ApplicantIdCard.Length >= 6 ? photo.ApplicantIdCard[^6..] : photo.ApplicantIdCard;

    #endregion

    #region 插入（PC 端：页内选图 / 拖拽 / 打开采集页 / 照片补传）

    /// <summary>插入来源（日志口径）。</summary>
    private const string InsertSourcePick = "选图";
    private const string InsertSourceDrop = "拖拽";
    private const string InsertSourceCapture = "采集";

    /// <summary>
    /// 插入照片：先锁定"已存在被查询的人"（18 位身份证 + 低收入/高龄/临时救助/资产核查档案中存在）
    /// → 选类别 → 本机多选图片 → 走与手机端采集同一保存入口入库 → 立即刷新。
    /// 归属人解析不出（且无身份证上下文）时存待归属池；已定位到身份证但查库失败/不唯一时显式拒绝并说明原因。
    /// </summary>
    [RelayCommand]
    private async Task InsertPhotosAsync()
    {
        try
        {
            var category = await ResolveInsertCategoryAsync();
            if (category == null) return; // 用户取消选类别

            var (owner, reason, isInArchive) = await ResolveOwnerForInsertAsync();
            if (owner == null && reason != null)
            {
                await _dialogService.DisplayAlertAsync("无法插入", reason, "确定");
                return;
            }

            var picked = await MediaPicker.Default.PickPhotosAsync();
            if (picked == null) return;

            var files = new List<byte[]>();
            foreach (var file in picked)
            {
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms);
                    if (ms.Length > 0) files.Add(ms.ToArray());
                }
                catch (Exception ex)
                {
                    _logger.Warn($"读取所选图片失败 {file.FileName}: {ex.Message}");
                }
            }

            if (owner == null)
                await InsertBytesToPendingAsync(files, category, InsertSourcePick);
            else
                await InsertBytesAsync(owner, category, files, InsertSourcePick, isInArchive);
        }
        catch (FeatureNotSupportedException)
        {
            await _dialogService.DisplayAlertAsync("提示", "当前平台不支持选图", "确定");
        }
        catch (PermissionException)
        {
            await _dialogService.DisplayAlertAsync("权限不足", "请在系统设置中允许相册访问权限", "确定");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "插入照片失败");
            await _dialogService.DisplayAlertAsync("错误", $"插入失败：{ex.Message}", "确定");
        }
    }

    /// <summary>
    /// 拖拽图片文件插入（Windows 拖放入口，由页面 code-behind 在 UI 线程回调）。
    /// 与「插入照片」共用同一套归属人校验、类别判定与入库逻辑。
    /// </summary>
    public async Task InsertFromDroppedPathsAsync(IReadOnlyList<string>? paths)
    {
        try
        {
            if (paths == null || paths.Count == 0)
            {
                await _dialogService.DisplayAlertAsync("提示",
                    "未检测到可插入的图片文件（支持 jpg / jpeg / png / webp / bmp / gif）", "确定");
                return;
            }

            var category = await ResolveInsertCategoryAsync();
            if (category == null) return;

            var (owner, reason, isInArchive) = await ResolveOwnerForInsertAsync();
            if (owner == null && reason != null)
            {
                await _dialogService.DisplayAlertAsync("无法插入", reason, "确定");
                return;
            }

            var files = new List<byte[]>(paths.Count);
            foreach (var path in paths)
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(path);
                    if (bytes.Length > 0) files.Add(bytes);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"读取拖入图片失败 {Path.GetFileName(path)}: {ex.Message}");
                }
            }

            if (owner == null)
                await InsertBytesToPendingAsync(files, category, InsertSourceDrop);
            else
                await InsertBytesAsync(owner, category, files, InsertSourceDrop, isInArchive);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "拖拽插入照片失败");
            await _dialogService.DisplayAlertAsync("错误", $"插入失败：{ex.Message}", "确定");
        }
    }

    /// <summary>
    /// 锁定插入归属人：关键词/选中行/当前结果同属一人 → 合法身份证；关键词为姓名时按档案库唯一命中补位。
    /// 返回值：reason 非空 = 已定位到具体身份证但校验失败或命中多人，调用方须显式提示且不得静默转待归属；
    /// owner 与 reason 皆空 = 确实没有身份证上下文（走待归属照片池）。
    /// IsInArchive=false 表示该身份证不在四类档案/导入库中，仍允许按身份证归档。
    /// </summary>
    private async Task<(PhotoOwner? Owner, string? Reason, bool IsInArchive)> ResolveOwnerForInsertAsync()
    {
        var idCard = PhotoOwnerResolver.Resolve(
            Keyword, Photos.Select(p => p.ApplicantIdCard), SelectedPhoto?.ApplicantIdCard);

        string? reason = null;
        if (string.IsNullOrEmpty(idCard))
        {
            (idCard, reason) = await ResolveIdCardFromKeywordAsync();

            // 关键词解析不出，但当前列表已明显跨多人：必须让用户先明确人选，不能静默进待归属
            if (string.IsNullOrEmpty(idCard) && reason == null)
            {
                var distinct = Photos
                    .Select(p => p.ApplicantIdCard?.Trim())
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Distinct(StringComparer.Ordinal)
                    .Take(2)
                    .Count();
                if (distinct > 1)
                    reason = "当前列表包含多位人员，无法确定归属。\n\n" +
                             "请先在列表选中该人的照片，或输入完整 18 位身份证号后再插入。";
            }
        }

        if (string.IsNullOrEmpty(idCard))
            return (null, reason, false);

        var result = await _photoService.ResolveOwnerForInsertAsync(idCard, CancellationToken);
        if (result.IsFailure)
            return (null, result.Message ?? "档案人员不存在", false);

        var owner = result.Value.Owner;
        if (_prefillApplicationId is > 0)
            owner.ApplicationId = _prefillApplicationId;
        return (owner, null, result.Value.IsInArchive);
    }

    /// <summary>
    /// 关键词不是身份证时，按姓名/身份证片段在四类档案与导入库中查唯一人员，补出身份证。
    /// 0 人 = 无身份证上下文（reason 为空，可存待归属）；多人/查库失败 = 返回可执行提示（不得静默入库）。
    /// </summary>
    private async Task<(string? IdCard, string? Reason)> ResolveIdCardFromKeywordAsync()
    {
        var kw = Keyword?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(kw)) return (null, null);

        var result = await _photoService.GetBackfillCandidatesAsync(null, kw, 1, 2, CancellationToken);
        if (result.IsFailure)
            return (null, $"按关键词查询档案人员失败：{result.Message}");

        var total = result.Value?.TotalCount ?? 0;
        if (total <= 0) return (null, null); // 无匹配 → 按无身份证上下文处理（存待归属）

        if (total > 1)
            return (null,
                $"关键词「{kw}」匹配到 {total} 位档案人员，无法确定归属。\n\n" +
                "请改输入完整 18 位身份证号，或先在列表选中该人的照片后再插入。");

        var idCard = (result.Value!.Items.FirstOrDefault()?.IdCard ?? string.Empty).Trim();
        return IdCardValidator.IsValid(idCard)
            ? (idCard, null)
            : (null, "匹配到的档案人员身份证号校验位不正确（疑似录入错误），请先在档案中更正后再插入");
    }

    /// <summary>
    /// 插入类别：直接取工具栏「上传类别」下拉（默认身份证，一次选择后续沿用），不再弹类别选择框。
    /// </summary>
    private Task<string?> ResolveInsertCategoryAsync()
        => Task.FromResult<string?>(
            SelectedInsertCategoryOption?.Code ?? PhotoCategoryConstants.ID_CARD);

    /// <summary>
    /// 组装水印上下文种子（仅「入户排查/公示核查」类别，PC 插入路径）：插入时刻 + 归属人姓名/身份证；
    /// 地址、村屯坐标、档案时间轴时间由 InsertPhotosAsync 内 FillWatermarkContextAsync 整批补齐（不逐张查库）。
    /// </summary>
    private static PhotoWatermarkInfo? BuildWatermarkContext(PhotoOwner owner, string category)
        => PhotoCategoryConstants.RequiresWatermark(category)
            ? new PhotoWatermarkInfo(
                CapturedAt: DateTime.Now,
                PersonName: owner.PersonName ?? string.Empty,
                IdCard: owner.IdCard ?? string.Empty)
            : null;

    /// <summary>无有效归属人时：把图片存入待归属照片池，拿到身份证后再归属。</summary>
    private async Task InsertBytesToPendingAsync(List<byte[]> files, string category, string source)
    {
        if (files.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "没有可插入的图片文件", "确定");
            return;
        }

        await ExecuteAsync(async () =>
        {
            var saved = 0;
            string? firstError = null;
            foreach (var bytes in files)
            {
                var result = await _pendingPhotoService.SavePendingAsync(
                    bytes, category, null, null, null, source, CancellationToken);
                if (result.IsFailure)
                {
                    firstError ??= result.Message;
                    _logger.Warn($"待归属照片保存失败: {result.Message}");
                    continue;
                }
                saved++;
            }

            await RefreshPendingPhotosCountAsync();
            if (saved > 0)
                await _dialogService.ShowSnackBarAsync($"未指定有效身份证，已存入待归属 {saved} 张（可稍后在「待归属照片」归属）");
            else
                await _dialogService.DisplayAlertAsync("保存失败", firstError ?? "未保存任何照片", "确定");

            return Result.Success();
        }, "存入待归属照片...");
    }

    /// <summary>批量入库 → 记业务日志 → 刷新列表与待转计数 → 汇总提示（成功/失败张数 + 首个原因）。</summary>
    private async Task InsertBytesAsync(PhotoOwner owner, string category, List<byte[]> files, string source,
        bool isInArchive = true)
    {
        if (files.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "没有可插入的图片文件", "确定");
            return;
        }

        var result = await ExecuteAsync(async () =>
        {
            // 水印上下文（仅「入户排查/公示核查」类别；姓名/身份证取归属人，地址/坐标/档案时间由服务整批补齐）
            var watermark = BuildWatermarkContext(owner, category);
            var insert = await _photoService.InsertPhotosAsync(owner, category, files, watermark, CancellationToken);
            if (insert.IsFailure)
                return Result.Failure<BatchPhotoInsertResult>(insert.ErrorCode!, insert.Message!);

            _logger.LogBusiness("档案照片插入",
                ("Source", source),
                ("Applicant", DataMasker.MaskIdCard(owner.IdCard)),
                ("Category", category),
                ("Total", insert.Value.Total),
                ("Succeeded", insert.Value.Succeeded),
                ("Failed", insert.Value.Failed));
            return Result.Success(insert.Value);
        }, files.Count > 1 ? $"插入 {files.Count} 张照片..." : "插入照片...");

        if (result.IsFailure)
        {
            await _dialogService.DisplayAlertAsync("插入失败", result.Message ?? "插入失败", "确定");
            return;
        }

        var summary = result.Value;
        var catName = PhotoCategoryConstants.GetDisplayName(category);
        var message = summary.Failed == 0
            ? $"已插入 {summary.Succeeded} 张照片（{catName}）到 {owner.Summary}"
            : $"已插入 {summary.Succeeded} 张，失败 {summary.Failed} 张（{catName}）到 {owner.Summary}" +
              (string.IsNullOrWhiteSpace(summary.FirstError) ? string.Empty : $"\n原因：{summary.FirstError}");
        if (!isInArchive)
            message += "\n\n提示：该身份证不在低收入/高龄/临时救助/资产核查档案中，已仅按身份证归档（暂无姓名段）。";

        await LoadDataAsync();
        await RefreshPendingCountAsync();
        if (!summary.HasSuccess)
        {
            await _dialogService.DisplayAlertAsync("插入失败", message, "确定");
            return;
        }

        if (summary.Failed == 0)
        {
            await _dialogService.ShowSnackBarAsync(message.Replace("\n\n", "；"));
            return;
        }

        await _dialogService.DisplayAlertAsync("部分插入失败", message, "确定");
    }

    #endregion

    #region 采集 / 人员补全（合并自「档案照片(采集)」与「照片补传」）

    /// <summary>拍照采集（单张）：解析归属人 → 拍照 → 与「插入照片」同一保存链路；无身份证时进待归属池。</summary>
    [RelayCommand]
    private Task TakePhotoAsync() => CaptureAsync(camera: true);

    /// <summary>从相册选择（可多选）：解析归属人 → 选图 → 同一保存链路；无身份证时进待归属池。</summary>
    [RelayCommand]
    private Task PickPhotoAsync() => CaptureAsync(camera: false);

    private async Task CaptureAsync(bool camera)
    {
        try
        {
            var category = await ResolveInsertCategoryAsync();
            if (category == null) return; // 用户取消选类别

            var (owner, reason, isInArchive) = await ResolveOwnerForInsertAsync();
            if (owner == null && reason != null)
            {
                await _dialogService.DisplayAlertAsync("无法插入", reason, "确定");
                return;
            }

            var files = new List<FileResult>();
            if (camera)
            {
                var shot = await MediaPicker.Default.CapturePhotoAsync();
                if (shot != null) files.Add(shot);
            }
            else
            {
                var picked = await MediaPicker.Default.PickPhotosAsync();
                if (picked != null) files.AddRange(picked);
            }

            if (files.Count == 0) return; // 用户取消

            var raws = new List<byte[]>(files.Count);
            foreach (var file in files)
            {
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms);
                    if (ms.Length > 0) raws.Add(ms.ToArray());
                }
                catch (Exception ex)
                {
                    _logger.Warn($"读取采集图片失败 {file.FileName}: {ex.Message}");
                }
            }

            if (owner == null)
                await InsertBytesToPendingAsync(raws, category, InsertSourceCapture);
            else
                await InsertBytesAsync(owner, category, raws, InsertSourceCapture, isInArchive);
        }
        catch (FeatureNotSupportedException)
        {
            await _dialogService.DisplayAlertAsync("提示", "该设备不支持此功能", "确定");
        }
        catch (PermissionException)
        {
            await _dialogService.DisplayAlertAsync("权限不足", "请在系统设置中允许相机/相册访问权限", "确定");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "采集照片失败");
            await _dialogService.DisplayAlertAsync("错误", $"采集失败：{ex.Message}", "确定");
        }
    }

    /// <summary>补传会话「下一位」：推进队列并重查该人照片；队列结束给出提示。</summary>
    [RelayCommand]
    private async Task NextPersonAsync()
    {
        if (_sessionQueue.Count == 0)
        {
            HasSession = false;
            SessionText = string.Empty;
            return;
        }

        _sessionIndex++;
        if (_sessionIndex >= _sessionQueue.Count)
        {
            HasSession = false;
            SessionText = $"补传队列已完成（共 {_sessionQueue.Count} 人）";
            OwnerText = "当前归属：未指定（输入身份证/姓名，或点「扫描识别」）";
            await _dialogService.ShowSnackBarAsync($"补传队列已完成，共 {_sessionQueue.Count} 人");
            return;
        }

        StartSessionPerson(_sessionQueue[_sessionIndex]);
        PageIndex = 1;
        await LoadDataAsync();
    }

    /// <summary>删除勾选（或当前选中）照片：二次确认后逐张删除并刷新。</summary>
    [RelayCommand]
    private async Task DeleteSelectedPhotosAsync()
    {
        var targets = Photos.Where(p => p.IsSelected).ToList();
        if (targets.Count == 0 && SelectedPhoto != null) targets.Add(SelectedPhoto);
        if (targets.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先勾选或选中要删除的照片", "确定");
            return;
        }

        var confirm = await _dialogService.DisplayAlertAsync(
            "删除照片", $"确定删除选中的 {targets.Count} 张照片吗？删除后不可恢复。", "删除", "取消");
        if (!confirm) return;

        var deleted = 0;
        string? firstError = null;
        await ExecuteAsync(async () =>
        {
            foreach (var item in targets)
            {
                var result = await _photoService.DeletePhotoAsync(item.Id, CancellationToken);
                if (result.IsFailure)
                {
                    firstError ??= result.Message;
                    _logger.Warn($"删除照片失败 Id={item.Id}: {result.Message}");
                    continue;
                }
                deleted++;
            }
            return Result.Success();
        }, "删除照片...");

        await LoadDataAsync();
        await RefreshPendingCountAsync();
        await _dialogService.ShowSnackBarAsync(firstError == null
            ? $"已删除 {deleted} 张照片"
            : $"已删除 {deleted} 张，失败 {targets.Count - deleted} 张：{firstError}");
    }

    /// <summary>打开/关闭「人员补全」模式（原照片补传页：四域按人检索 → 多选 → 组队连续采集/打印）。</summary>
    [RelayCommand]
    private async Task ToggleBackfillModeAsync()
    {
        IsBackfillMode = !IsBackfillMode;
        if (!IsBackfillMode) return;

        if (BackfillCandidates.Count == 0 && !string.IsNullOrWhiteSpace(BackfillKeyword))
            await LoadBackfillCandidatesAsync();
        else
            NotifyBackfillSelectionChanged();
    }

    /// <summary>
    /// 顶部「查询 / 回车」：照片检索。当前若在人员补全模式，先切回照片模式再查，保证结果可见；
    /// 关键词不是身份证且查无照片时，按姓名/档案唯一命中补出身份证再查一次。
    /// </summary>
    [RelayCommand]
    private async Task PhotoSearchAsync()
    {
        if (IsBackfillMode) IsBackfillMode = false;

        PageIndex = 1;
        await LoadDataAsync();
        if (Photos.Count > 0) return;

        var keyword = Keyword?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(keyword)) return;
        if (IdCardValidator.IsValid(IdCardValidator.Normalize(keyword))) return;

        var (idCard, _) = await ResolveIdCardFromKeywordAsync();
        if (string.IsNullOrEmpty(idCard)) return;

        Keyword = idCard;
        PageIndex = 1;
        await LoadDataAsync();
    }

    /// <summary>点人员补全名单的某一行：直接切到照片模式并按该人身份证查询照片。</summary>
    [RelayCommand]
    private async Task OpenCandidatePhotosAsync(PhotoBackfillCandidate? candidate)
    {
        if (candidate == null) return;
        var idCard = candidate.IdCard?.Trim();
        if (string.IsNullOrEmpty(idCard)) return;

        IsBackfillMode = false;
        Keyword = idCard;
        OwnerText = string.IsNullOrWhiteSpace(candidate.PersonName)
            ? $"当前归属：{DataMasker.MaskIdCard(idCard)}（未建档也可归档）"
            : $"当前归属：{candidate.PersonName}（{DataMasker.MaskIdCard(idCard)}）";
        PageIndex = 1;
        await LoadDataAsync();
    }

    /// <summary>人员补全检索（必须输入姓名/身份证，避免一进页拉全库）。</summary>
    [RelayCommand]
    private async Task SearchBackfillAsync() => await LoadBackfillCandidatesAsync();

    private async Task LoadBackfillCandidatesAsync()
    {
        var keyword = BackfillKeyword?.Trim() ?? string.Empty;
        if (keyword.Length == 0)
        {
            DetachBackfillCandidates();
            BackfillCandidates.Clear();
            NotifyBackfillSelectionChanged();
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _photoService.GetBackfillCandidatesAsync(
                string.IsNullOrEmpty(SelectedBackfillDomain?.Code) ? null : SelectedBackfillDomain!.Code,
                keyword, 1, 100, CancellationToken);
            if (result.IsFailure)
                return Result.Failure(result.ErrorCode!, result.Message!);

            DetachBackfillCandidates();
            BackfillCandidates.Clear();
            foreach (var item in result.Value?.Items ?? new List<PhotoBackfillCandidate>())
            {
                item.PropertyChanged += OnBackfillCandidatePropertyChanged;
                BackfillCandidates.Add(item);
            }

            NotifyBackfillSelectionChanged();
            return Result.Success();
        }, "搜索人员...");
    }

    private void DetachBackfillCandidates()
    {
        foreach (var item in BackfillCandidates)
            item.PropertyChanged -= OnBackfillCandidatePropertyChanged;
    }

    private void OnBackfillCandidatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PhotoBackfillCandidate.IsSelected))
            NotifyBackfillSelectionChanged();
    }

    private void NotifyBackfillSelectionChanged()
    {
        OnPropertyChanged(nameof(BackfillSelectedCount));
        OnPropertyChanged(nameof(BackfillSelectedWithPhotoCount));
        OnPropertyChanged(nameof(BackfillButtonText));
        OnPropertyChanged(nameof(BackfillPrintButtonText));
        OnPropertyChanged(nameof(IsBackfillAllSelected));
        OnPropertyChanged(nameof(BackfillSelectAllText));
    }

    public int BackfillSelectedCount => BackfillCandidates.Count(c => c.IsSelected);

    public int BackfillSelectedWithPhotoCount => BackfillCandidates.Count(c => c.IsSelected && c.HasPhoto);

    public string BackfillButtonText => BackfillSelectedCount > 0 ? $"补传照片（{BackfillSelectedCount}）" : "补传照片";

    public string BackfillPrintButtonText => BackfillSelectedWithPhotoCount > 0
        ? $"打印选中人员照片（{BackfillSelectedWithPhotoCount}）"
        : "打印选中人员照片";

    public bool IsBackfillAllSelected => BackfillCandidates.Count > 0 && BackfillCandidates.All(c => c.IsSelected);

    public string BackfillSelectAllText => IsBackfillAllSelected ? "取消全选" : "全选";

    [RelayCommand]
    private void ToggleBackfillSelectAll()
    {
        var selectAll = !IsBackfillAllSelected;
        foreach (var item in BackfillCandidates)
            item.IsSelected = selectAll;
        NotifyBackfillSelectionChanged();
    }

    [RelayCommand]
    private void ClearBackfillSelection()
    {
        foreach (var item in BackfillCandidates)
            item.IsSelected = false;
        NotifyBackfillSelectionChanged();
    }

    /// <summary>补传照片：把勾选人员组成会话队列，切回照片列表并定位到第一位，连续采集。</summary>
    [RelayCommand]
    private async Task BackfillSelectedAsync()
    {
        var selected = BackfillCandidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先勾选需要补传照片的人员", "确定");
            return;
        }

        _sessionQueue.Clear();
        _sessionQueue.AddRange(selected.Select(c => new PhotoBackfillPerson(c.IdCard, c.BusinessId, c.PersonName)));
        _sessionIndex = 0;
        IsBackfillMode = false;
        StartSessionPerson(_sessionQueue[0]);
        PageIndex = 1;
        await LoadDataAsync();
    }

    /// <summary>打印选中人员已有照片（无照片跳过）；版式一次选择，任务由 PC 打印代理执行。</summary>
    [RelayCommand]
    private async Task PrintBackfillSelectedAsync()
    {
        var selected = BackfillCandidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先勾选需要打印照片的人员", "确定");
            return;
        }

        var withPhoto = selected.Where(c => c.HasPhoto).ToList();
        var skipped = selected.Count - withPhoto.Count;
        if (withPhoto.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "选中人员均无照片，请先补传后再打印", "确定");
            return;
        }

        if (!await PhotoPrintPushHelper.EnsurePrintPermissionAsync(
                _permissionService, _dialogService, CancellationToken))
            return;

        var skipHint = skipped > 0 ? $"（{skipped} 人无照片将跳过）" : string.Empty;
        var confirm = await _dialogService.DisplayAlertAsync("确认打印",
            $"将为 {withPhoto.Count} 人推送照片打印{skipHint}，任务由电脑端执行。", "继续", "取消");
        if (!confirm) return;

        var choice = await _dialogService.DisplayActionSheetAsync(
            "选择打印版式", "取消", null, PhotoLayoutConstants.BuildChoiceButtons());
        if (string.IsNullOrEmpty(choice) || choice == "取消") return;

        var forcedLayout = PhotoLayoutConstants.FromDisplayName(choice);

        await ExecuteAsync(async () =>
        {
            var items = new List<PhotoPrintPushHelper.PushItem>();
            foreach (var person in withPhoto)
            {
                var photosResult = await _photoService.GetByPersonAsync(person.IdCard, null, CancellationToken);
                if (photosResult.IsFailure || photosResult.Value == null) continue;

                foreach (var photo in photosResult.Value)
                {
                    items.Add(new PhotoPrintPushHelper.PushItem(
                        Photo: photo,
                        BusinessId: person.BusinessId,
                        ApplicantName: person.PersonName,
                        ApplicantIdCard: person.IdCard,
                        FailureLabel: person.PersonName));
                }
            }

            var push = await PhotoPrintPushHelper.PushAsync(
                _photoService, _printQueueService, items, forcedLayout, SelectedPrinter, CancellationToken);

            _logger.LogBusiness("档案照片-人员补全推送打印",
                ("People", withPhoto.Count), ("Photos", push.OkCount), ("Failures", push.Failures.Count),
                ("Printer", SelectedPrinter ?? "默认"));

            if (push.Failures.Count == 0)
            {
                await _dialogService.DisplayAlertAsync("已推送打印",
                    $"共 {push.OkCount} 张照片已入队，电脑端打印代理将自动打印。", "确定");
                return Result.Success();
            }

            await _dialogService.DisplayAlertAsync(
                push.OkCount > 0 ? "部分推送失败" : "推送失败",
                $"成功 {push.OkCount} 张，失败 {push.Failures.Count} 项：\n{string.Join("\n", push.Failures.Take(5))}",
                "确定");
            return push.OkCount > 0
                ? Result.Success()
                : Result.Failure(ErrorCodes.UNKNOWN_ERROR, "推送打印失败");
        }, "推送打印...");
    }

    #endregion

    #region 扫描识别（OCR 回填查询框 + 来源表单）

    /// <summary>
    /// 扫描证件：复用 <see cref="Pages.Mobile.MobileOcrScanPage"/>（拍照/选图/扫描 → 内网 OCR → 分配页），
    /// 识别结果回填本页查询框；若本页带来源表单上下文，同一条结果也转发给来源表单。
    /// </summary>
    [RelayCommand]
    private async Task ScanIdCardAsync()
    {
        try
        {
            // 桌面端无 Camera2 取景：直接选图 → 内网 OCR → 分配页回填，避免进相机页后权限/预览报错
            if (DeviceInfo.Platform == DevicePlatform.WinUI)
            {
                await ScanFromFileAsync();
                return;
            }

            await NavigateToPageAsync<Pages.Mobile.MobileOcrScanPage, OcrScanParameter>(
                new OcrScanParameter(this, OnScanCompleted));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开证件扫描页失败");
            await _dialogService.DisplayAlertAsync("错误", $"扫描识别失败：{ex.Message}", "确定");
        }
    }

    /// <summary>桌面端扫描识别：文件选择 → 内网 OCR（身份证）→ 分配页回填（本页 + 来源表单）。</summary>
    private async Task ScanFromFileAsync()
    {
        var picker = _serviceProvider.GetRequiredService<IFilePickerService>();
        var pick = await picker.PickFileAsync("选择证件照片",
            new[] { ".jpg", ".jpeg", ".png", ".webp" });
        if (pick.Status != FilePickStatus.Picked || string.IsNullOrWhiteSpace(pick.Path))
            return; // 用户取消

        var bytes = await File.ReadAllBytesAsync(pick.Path, CancellationToken);
        if (bytes.Length == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "照片内容为空，请重新选择", "确定");
            return;
        }

        var ocrResult = await ExecuteAsync(async () =>
        {
            using var stream = new MemoryStream(bytes);
            return await _ocrClient.RecognizeAsync(
                stream, PhotoCategoryConstants.ID_CARD, CancellationToken);
        }, "正在识别身份证，请稍候…（约需 10–60 秒）");

        if (ocrResult.IsFailure)
        {
            _logger.Warn($"证件 OCR 识别失败: {ocrResult.ErrorCode} {ocrResult.Message}");
            await _dialogService.DisplayAlertAsync("识别失败",
                BuildScanFailureMessage(ocrResult.ErrorCode, ocrResult.Message), "确定");
            return;
        }

        var recognized = ocrResult.Value;

        recognized.PhotoLabel = Path.GetFileName(pick.Path);
        if (!recognized.HasAny)
        {
            await _dialogService.DisplayAlertAsync("识别结果", "未识别出有效字段，请保证证件清晰、光线充足后重试。", "确定");
            return;
        }

        var completion = new TaskCompletionSource<int>();
        await NavigateToPageAsync<Pages.Mobile.OcrAssignPage, OcrAssignParameter>(
            new OcrAssignParameter(new[] { recognized }, this, applied => completion.TrySetResult(applied)));

        var appliedCount = await completion.Task;
        if (appliedCount > 0)
        {
            _logger.LogBusiness("档案照片-扫描识别回填", ("Applied", appliedCount));
            await _dialogService.ShowSnackBarAsync($"已回填 {appliedCount} 条识别结果");
            PageIndex = 1;
            await LoadDataAsync();
        }
    }

    /// <summary>
    /// 扫描识别失败提示：按错误码区分取消/超时/图片问题/服务不可达；
    /// 只有服务不可达才提示检查 OcrServiceUrl，避免“操作已取消”也让人去改配置。
    /// </summary>
    private static string BuildScanFailureMessage(string? errorCode, string? message) => errorCode switch
    {
        ErrorCodes.CANCELLED => "识别已取消，请重试",
        ErrorCodes.OCR_TIMEOUT => "识别服务响应超时，请稍后重试",
        ErrorCodes.OCR_SERVICE_UNREACHABLE =>
            (message ?? "识别服务未连接") + "\n\n请检查 network.ini 的 OcrServiceUrl 或内网连接。",
        ErrorCodes.OCR_IMAGE_INVALID => message ?? "图片无法识别（格式或大小不符），请换一张图片",
        _ => message ?? "识别失败，请稍后重试"
    };

    /// <summary>扫描页返回：实际回填条数 &gt; 0 时按回填的身份证/姓名重查列表。</summary>
    private void OnScanCompleted(int applied)
    {
        if (applied <= 0) return;
        PageIndex = 1;
        SafeFireAndForget(LoadDataAsync);
    }

    IReadOnlyList<OcrAssignmentTarget> IOcrAssignContext.GetTargets(string categoryCode)
        => string.Equals(categoryCode, PhotoCategoryConstants.ID_CARD, StringComparison.Ordinal)
            ? new[] { new OcrAssignmentTarget(OcrAssignmentPlanner.TargetKeys.Head, "档案照片查询框") }
            : Array.Empty<OcrAssignmentTarget>();

    IReadOnlyList<OcrAssignmentPlanner.MemberRow> IOcrAssignContext.GetMemberRows()
    {
        // 名单只放当前查询人：识别证件号/姓名与之一致时，分配页自动预选「档案照片查询框」
        var idCard = PhotoOwnerResolver.Resolve(Keyword, Photos.Select(p => p.ApplicantIdCard), SelectedPhoto?.ApplicantIdCard)
                     ?? string.Empty;
        var name = SelectedPhoto == null
            ? string.Empty
            : PhotoNameBuilder.TryParsePersonName(SelectedPhoto.Photo.PhotoName);
        return new[] { new OcrAssignmentPlanner.MemberRow(OcrAssignmentPlanner.TargetKeys.Head, name, idCard) };
    }

    IReadOnlyList<string> IOcrAssignContext.Warnings => _ocrWarnings;

    void IOcrAssignContext.ClearWarnings() => _ocrWarnings.Clear();

    /// <summary>
    /// 身份证识别结果 → 回填查询框（优先身份证、其次姓名）；校验位不通过不回填并留提示。
    /// 同一结果在存在来源表单上下文时转发给来源表单（目标取「申请人/户主」行）。
    /// </summary>
    async Task<bool> IOcrAssignContext.ApplyAsync(OcrRecognizedRecord record, OcrAssignmentTarget target)
    {
        var applied = false;

        if (string.Equals(record.Category, PhotoCategoryConstants.ID_CARD, StringComparison.Ordinal))
        {
            var idCard = IdCardValidator.Normalize(record.GetField(OcrFieldKeys.IdCard));
            var name = record.GetField(OcrFieldKeys.Name).Trim();

            if (!string.IsNullOrEmpty(idCard))
            {
                if (IdCardValidator.IsValid(idCard))
                {
                    Keyword = idCard;
                    applied = true;
                }
                else
                {
                    _ocrWarnings.Add("识别到的身份证校验位不正确，未回填查询框，请核对证件或手工输入。");
                }
            }
            else if (!string.IsNullOrEmpty(name))
            {
                Keyword = name;
                applied = true;
            }

            if (!applied && idCard.Length == 0 && name.Length == 0)
                _ocrWarnings.Add("未识别到姓名/身份证，查询框未回填。");
        }

        // 来源表单转发（本页 + 来源表单）
        if (_assignContext != null)
        {
            try
            {
                var targets = _assignContext.GetTargets(record.Category);
                var sourceTarget = targets.FirstOrDefault(t => t.Key == OcrAssignmentPlanner.TargetKeys.Head)
                                   ?? targets.FirstOrDefault();
                if (sourceTarget != null)
                    applied |= await _assignContext.ApplyAsync(record, sourceTarget);
            }
            catch (Exception ex)
            {
                _logger.Warn($"OCR 结果转发来源表单失败: {ex.Message}");
                _ocrWarnings.Add("识别结果未能回填来源表单，请在表单中手工核对。");
            }
        }

        return applied;
    }

    /// <summary>
    /// 识别已存档照片并推送回填来源表单（原「档案照片(采集)」批量识别能力并入）：
    /// 取当前人员名下可识别类别照片 → 内网 OCR（3 路并发）→ 分配页逐条选回填去向。
    /// </summary>
    [RelayCommand]
    private async Task RecognizePhotosAsync()
    {
        if (_assignContext is null)
        {
            await _dialogService.DisplayAlertAsync("提示", "当前入口不支持识别回填（仅从表单进入时可回填）", "确定");
            return;
        }

        var idCard = SelectedPhoto?.ApplicantIdCard?.Trim()
                     ?? PhotoOwnerResolver.Resolve(Keyword, Photos.Select(p => p.ApplicantIdCard), null);
        if (string.IsNullOrEmpty(idCard))
        {
            await _dialogService.DisplayAlertAsync("提示", "请先定位到具体人员（输入身份证号或选中其照片）", "确定");
            return;
        }

        var allResult = await _photoService.GetByPersonAsync(idCard, category: null, CancellationToken);
        if (allResult.IsFailure)
        {
            await _dialogService.DisplayAlertAsync("提示", allResult.Message ?? "照片列表加载失败", "确定");
            return;
        }

        var photos = (allResult.Value ?? new List<ArchivePhoto>())
            .Where(p => OcrFieldKeys.GetFields(p.PhotoCategory) is not null)
            .ToList();
        if (photos.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "该人员名下没有可识别类别的照片", "确定");
            return;
        }

        var personName = PhotoNameBuilder.TryParsePersonName(photos[0].PhotoName);
        var estimate = OcrConstants.FormatEstimate(photos.Count);
        var start = await _dialogService.DisplayAlertAsync(OcrConstants.PromptTitle,
            $"将识别该人员名下全部 {photos.Count} 张照片（跨类别，全部重新识别）。\n\n" +
            $"预计耗时 {estimate}（{OcrConstants.EstimateRangeText}，多张并发实际更快）。\n" +
            "图片仅发送至内网识别服务，不上传外网。识别完成后可为每条结果选择回填位置。",
            "开始识别", "取消");
        if (!start) return;

        var results = new OcrRecognizeResult?[photos.Count];
        using (_screenAwake.KeepAwake())
        {
            await ExecuteAsync(async () =>
            {
                using var gate = new SemaphoreSlim(OcrConstants.BatchConcurrency);
                var done = 0;
                var tasks = photos.Select(async (photo, index) =>
                {
                    await gate.WaitAsync(CancellationToken);
                    try
                    {
                        results[index] = await RecognizeOnePhotoAsync(photo);
                        var n = Interlocked.Increment(ref done);
                        MainThread.BeginInvokeOnMainThread(() =>
                            LoadingMessage = string.Format(OcrConstants.ProgressTextFormat, n, photos.Count));
                    }
                    finally
                    {
                        gate.Release();
                    }
                });
                await Task.WhenAll(tasks);
                return Result.Success();
            }, string.Format(OcrConstants.ProgressTextFormat, 0, photos.Count));
        }

        var ordered = results.Where(r => r is not null).Cast<OcrRecognizeResult>().ToList();
        if (ordered.All(r => !r.HasAny))
        {
            var firstFail = ordered.FirstOrDefault(r => !string.IsNullOrEmpty(r.FailReason))?.FailReason;
            await _dialogService.DisplayAlertAsync("识别结果",
                "均未识别出有效字段，请正对证件、保证光线充足后重拍，或手动录入。" +
                (string.IsNullOrWhiteSpace(firstFail) ? string.Empty : $"\n{firstFail}"), "确定");
            return;
        }

        _logger.LogBusiness("档案照片-批量 OCR 识别",
            ("Applicant", DataMasker.MaskName(personName)), ("Total", ordered.Count));

        var completion = new TaskCompletionSource<int>();
        await NavigateToPageAsync<Pages.Mobile.OcrAssignPage, OcrAssignParameter>(
            new OcrAssignParameter(ordered, _assignContext, applied => completion.TrySetResult(applied)));

        var appliedCount = await completion.Task;
        if (appliedCount > 0)
        {
            _logger.LogBusiness("档案照片-OCR 回填来源表单", ("Applied", appliedCount));
            await _dialogService.ShowSnackBarAsync($"已回填 {appliedCount} 条识别结果");
        }

        await LoadDataAsync();
    }

    /// <summary>识别单张存档照片：取回二进制 → 生成缩略图 → 按照片自身类别识别 → 带溯源信息返回。</summary>
    private async Task<OcrRecognizeResult> RecognizeOnePhotoAsync(ArchivePhoto photo)
    {
        var label = string.IsNullOrWhiteSpace(photo.PhotoName) ? $"照片 #{photo.Id}" : photo.PhotoName;
        try
        {
            var dataResult = await _photoService.GetPhotoDataAsync(photo.Id, CancellationToken);
            if (dataResult.IsFailure || dataResult.Value is not { Length: > 0 })
            {
                return new OcrRecognizeResult
                {
                    Category = photo.PhotoCategory,
                    PhotoId = photo.Id,
                    PhotoLabel = label,
                    FailReason = dataResult.Message ?? "照片读取失败"
                };
            }

            var bytes = dataResult.Value;
            var thumb = ImageCompressor.CreateThumbnail(bytes, OcrConstants.ThumbnailMaxEdge);
            using var stream = new MemoryStream(bytes);
            var result = await _ocrClient.RecognizeAsync(stream, photo.PhotoCategory, CancellationToken);

            if (result.HasValue)
            {
                var value = result.Value;
                value.PhotoId = photo.Id;
                value.PhotoLabel = label;
                value.Thumbnail = thumb;
                if (!value.HasAny)
                    value.FailReason = "未识别出有效字段";
                return value;
            }

            _logger.Warn($"照片 {label} 识别失败: {result.ErrorCode} {result.Message}");
            return new OcrRecognizeResult
            {
                Category = photo.PhotoCategory,
                PhotoId = photo.Id,
                PhotoLabel = label,
                Thumbnail = thumb,
                FailReason = result.Message ?? "识别失败"
            };
        }
        catch (Exception ex)
        {
            _logger.Warn($"照片 {label} 识别异常: {ex.Message}");
            return new OcrRecognizeResult
            {
                Category = photo.PhotoCategory,
                PhotoId = photo.Id,
                PhotoLabel = label,
                FailReason = ex.Message
            };
        }
    }

    #endregion

    #region 推送打印

    /// <summary>推送打印按钮文案（勾选时带张数，与「导出选中」同款反馈）。</summary>
    public string PushPrintText => SelectedCount > 0 ? $"推送打印（{SelectedCount}）" : "推送打印";

    /// <summary>
    /// 推送打印勾选照片：权限门控（复用 PRINT_FAMILYAPPLICATION，与手机端照片打印同口径、不新增权限种子）
    /// → 选版式（一次选择应用到本批；「按默认」逐张按类别取 证件原寸/整页）→ 逐张入队
    /// （JobKind=Photo，照片二进制内联在队列里）→ 本机 PC 打印代理认领后用 Word COM 排版打印。
    /// 打印机使用页面当前选择；未选择时由代理使用本机默认打印机。
    /// </summary>
    [RelayCommand]
    private async Task PushPrintSelectedAsync()
    {
        var checkedItems = Photos.Where(p => p.IsSelected).ToList();
        if (checkedItems.Count == 0)
        {
            await _dialogService.DisplayAlertAsync("提示", "请先勾选要推送打印的照片（行首复选框）", "确定");
            return;
        }

        // 权限门控：复用「家庭收入档案打印」权限码（与手机端照片打印同一实现）
        if (!await PhotoPrintPushHelper.EnsurePrintPermissionAsync(
                _permissionService, _dialogService, CancellationToken))
            return;

        // 选版式：按默认（逐张按类别）或强制统一版式；取消则中止（选项组与补传页/采集页共用）。
        // 「特殊位置」仅当本批勾选照片全部为本人照片/证件照时出现（混选时请按类别筛选后单独打印）。
        var allowCorner = checkedItems.All(i =>
            string.Equals(i.Photo.PhotoCategory, PhotoCategoryConstants.PERSON_PHOTO, StringComparison.Ordinal));
        var choice = await _dialogService.DisplayActionSheetAsync(
            "选择打印版式", "取消", null, PhotoLayoutConstants.BuildChoiceButtons(allowCorner));
        if (choice == null || choice == "取消") return;

        // null = 按默认：证件类原寸、其余整页
        var forcedLayout = PhotoLayoutConstants.FromDisplayName(choice);

        await ExecuteAsync(async () =>
        {
            // 取图/组任务/入队循环收敛到 PhotoPrintPushHelper（与补传页/采集页共用）
            var items = checkedItems.Select(i => new PhotoPrintPushHelper.PushItem(
                Photo: i.Photo,
                BusinessId: i.Photo.ApplicationId,
                ApplicantName: PhotoNameBuilder.TryParsePersonName(i.Photo.PhotoName),
                ApplicantIdCard: i.Photo.ApplicantIdCard,
                FailureLabel: i.DisplayName)).ToList();

            var push = await PhotoPrintPushHelper.PushAsync(
                _photoService, _printQueueService, items, forcedLayout, SelectedPrinter, CancellationToken);
            var okCount = push.OkCount;
            var failures = push.Failures;

            if (okCount > 0)
            {
                _logger.LogBusiness("档案照片查询-推送打印入队",
                    ("Count", okCount), ("Failures", failures.Count),
                    ("Printer", SelectedPrinter ?? "默认"));
            }

            if (failures.Count == 0)
            {
                await _dialogService.DisplayAlertAsync("已推送打印",
                    $"共 {okCount} 张照片已入队，电脑端打印代理将自动打印。", "确定");
                return Result.Success();
            }

            await _dialogService.DisplayAlertAsync(
                okCount > 0 ? "部分推送失败" : "推送失败",
                $"成功 {okCount} 张，失败 {failures.Count} 项：\n{string.Join("\n", failures.Take(5))}",
                "确定");
            return okCount > 0
                ? Result.Success()
                : Result.Failure(ErrorCodes.UNKNOWN_ERROR, "推送打印失败");
        }, "推送打印...");
    }

    #endregion
}

/// <summary>
/// 照片清单行（桌面查询页）：包一层实体，带勾选状态与异步缩略图。
/// 实体本身不加 UI 字段，避免污染数据映射。
/// </summary>
public partial class ArchivePhotoListItem : ObservableObject, Helpers.IPhotoThumbnailTarget
{
    private readonly Action? _onSelectionChanged;

    public ArchivePhotoListItem(ArchivePhoto photo, Action? onSelectionChanged = null)
    {
        Photo = photo;
        _onSelectionChanged = onSelectionChanged;
    }

    public ArchivePhoto Photo { get; }

    public long Id => Photo.Id;
    public string ApplicantIdCard => Photo.ApplicantIdCard;
    public string CategoryName => Photo.PhotoCategoryName;
    public long FileSize => Photo.FileSize;
    public DateTime CreatedAt => Photo.CreatedAt;

    /// <summary>显示名：PhotoName 优先，旧数据回退「照片 #Id」。</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Photo.PhotoName)
        ? $"照片 #{Photo.Id}"
        : Photo.PhotoName!;

    /// <summary>多选勾选状态（导出选中用）。</summary>
    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged?.Invoke();

    /// <summary>缩略图（异步加载；null = 未加载/失败，显示占位）。</summary>
    [ObservableProperty]
    private ImageSource? _thumbnail;

    public bool HasThumbnail => Thumbnail is not null;

    partial void OnThumbnailChanged(ImageSource? value) => OnPropertyChanged(nameof(HasThumbnail));
}

/// <summary>照片查询类别选项（空代码 = 全部）。</summary>
public sealed record PhotoCategoryFilterOption(string Code, string Name);

/// <summary>人员补全业务域选项（空代码 = 全部）。</summary>
public sealed record BackfillDomainOption(string Code, string Name);

/// <summary>导出格式选项（webp 默认 / jpeg 供民政等外部系统）。</summary>
public sealed record ExportFormatOption(string Code, string Name);
