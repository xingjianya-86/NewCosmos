using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using NewCosmos.Helpers;
using NewCosmos.Models.Options;
using NewCosmos.Services.Templates;
using NewCosmos.Services.Core;
using NewCosmos.Navigation;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.Domain.AssetVerification;
using NewCosmos.Services.Domain.ElderlyBenefits;

using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.Services.Domain.Reporting;
using NewCosmos.Services.UserManagement;
using NewCosmos.Services.System;
using NewCosmos.Services.Import;
using NewCosmos.Services.Import.RuralSubsistence;
using NewCosmos.Services.Import.UrbanSubsistence;
using NewCosmos.Services.Import.LowIncomeEdge;
using NewCosmos.Services.Import.RigidExpenditure;
using NewCosmos.Services.Import.Destitute;
using NewCosmos.Services.Import.OtherDifficulty;
using NewCosmos.Services.Platform;
using NewCosmos.Services.Domain.ArchiveManagement;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.Printing;
using NewCosmos.Services.Domain.TempRelief;
using NewCosmos.Services.Domain.NearRelative;
using NewCosmos.Services.Domain.Recovery;
using NewCosmos.Services.Lottery;
using NewCosmos.ViewModels.SocialAssistance;
using NewCosmos.ViewModels.ArchiveManagement;
using NewCosmos.ViewModels.ChangeManagement;
using NewCosmos.ViewModels.Main;
using NewCosmos.ViewModels.AssetVerification;
using NewCosmos.ViewModels.Reporting;
using NewCosmos.ViewModels.ElderlyBenefits;
using NewCosmos.ViewModels.TempRelief;
using NewCosmos.ViewModels.UserManagement;
using NewCosmos.ViewModels.Recovery;
using NewCosmos.ViewModels.DatabaseManagement;
using NewCosmos.ViewModels.Auth;
using NewCosmos.ViewModels.Config;
using NewCosmos.ViewModels.Lottery;
using NewCosmos.ViewModels.DutyManagement;
using NewCosmos.Pages.Main;
using NewCosmos.Pages.Auth;
using NewCosmos.Pages.DatabaseManagement;
using NewCosmos.Pages.Config;
using NewCosmos.Pages.UserManagement;
using NewCosmos.Pages.TempRelief;
using NewCosmos.Pages.Recovery;
using NewCosmos.Pages.Lottery;
using NewCosmos.Pages.DutyManagement;

namespace NewCosmos;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        PdfSharpLicenseBootstrap.EnsureLoaded();

        var builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("dmmono.ttf", "dmmono");
                fonts.AddFont("notosansregular.ttf", "notosansregular");
                fonts.AddFont("notosansbold.ttf", "notosansbold");
                fonts.AddFont("notoserifregular.ttf", "notoserifregular");
                fonts.AddFont("notoserifbold.ttf", "notoserifbold");
                fonts.AddFont("MaterialIconsRound-Regular.ttf", "MaterialIconsRound");
            });

        #region 核心服务注册

        builder.Services.AddSingleton<ILoggerService>(sp => new LoggerService(
            sp.GetRequiredService<StorageOptions>(),
            sp.GetRequiredService<AppOptions>(),
            sp.GetRequiredService<PerformanceOptions>()));
        builder.Services.AddSingleton<IConfigService, ConfigService>();
        builder.Services.AddSingleton<ISessionGuard, SessionGuard>();
    builder.Services.AddSingleton<IAddressScopeService, AddressScopeService>();
        builder.Services.AddSingleton<IDeviceIdentityProvider, DeviceIdentityProvider>();
        builder.Services.AddSingleton<ISessionStore, SessionStore>();
        builder.Services.AddSingleton<ISessionHeartbeatService, SessionHeartbeatService>();
        builder.Services.AddSingleton<ISessionLifecycleService, SessionLifecycleService>();
        builder.Services.AddSingleton<IWindowTitleService, WindowTitleService>();
        builder.Services.AddSingleton<IDatabaseBackupService, DatabaseBackupService>();
        builder.Services.AddSingleton<INavigationService, Navigation.NavigationService>();
        builder.Services.AddSingleton<ILoadingProgressRunner, Navigation.LoadingProgressRunner>();
        builder.Services.AddSingleton<IOutputRootMigrationService, OutputRootMigrationService>();
        builder.Services.AddSingleton<ISystemService, SystemService>();
        builder.Services.AddSingleton<Helpers.IPinyinConverter, Helpers.PinyinConverter>();
        // 启动动画：闸门（动画 vs 会话恢复双就绪）+ Web 资产/配置组装
        builder.Services.AddSingleton<ISplashGate, SplashGate>();
        builder.Services.AddSingleton<ISplashAssetsService, SplashAssetsService>();
#if WINDOWS
        builder.Services.AddSingleton<IFolderPickerService, Platforms.Windows.WindowsFolderPickerService>();
        builder.Services.AddSingleton<IFilePickerService, Platforms.Windows.WindowsFilePickerService>();
        builder.Services.AddSingleton<IPrinterService, Platforms.Windows.WindowsPrinterService>();
        builder.Services.AddSingleton<IAppPackageInstaller, Platforms.Windows.WindowsPackageInstaller>();
        builder.Services.AddSingleton<IAlbumExportService, Platforms.Windows.WindowsAlbumExportService>();
        // 系统栏控制：桌面无系统栏，注入空实现以统调用点
        builder.Services.AddSingleton<ISystemBarsService, Platforms.Windows.WindowsSystemBarsService>();
        // 屏幕常亮（OCR 识别等待期间防熄屏）：桌面走 SetThreadExecutionState
        builder.Services.AddSingleton<IScreenAwakeService, Platforms.Windows.WindowsScreenAwakeService>();
        // 自定义标题栏（纸墨风改色）
        builder.Services.AddSingleton<Platforms.Windows.WindowsTitleBarService>();
#elif ANDROID
        builder.Services.AddSingleton<IFolderPickerService, NewCosmos.Services.Platform.AndroidFolderPickerService>();
        builder.Services.AddSingleton<IFilePickerService, NewCosmos.Services.Platform.AndroidFilePickerService>();
        builder.Services.AddSingleton<IPrinterService, NewCosmos.Services.Platform.AndroidPrinterService>();
        builder.Services.AddSingleton<IAppPackageInstaller, NewCosmos.Services.Platform.AndroidPackageInstaller>();
        builder.Services.AddSingleton<IAlbumExportService, NewCosmos.Platforms.Android.AndroidAlbumExportService>();
        // 系统栏控制：沉浸式全屏 / EdgeToEdge（config app.ini [Android] FullscreenMode）
        builder.Services.AddSingleton<ISystemBarsService, NewCosmos.Platforms.Android.AndroidSystemBarsService>();
        // 屏幕常亮（OCR 识别等待期间防熄屏）：安卓走窗口 KeepScreenOn 标志
        builder.Services.AddSingleton<IScreenAwakeService, NewCosmos.Platforms.Android.ScreenAwakeService>();
        // 原生 Camera2 预览控件（身份证扫描取景框）
        builder.ConfigureMauiHandlers(handlers =>
            handlers.AddHandler<NewCosmos.Controls.CameraPreviewView, NewCosmos.Platforms.Android.Camera.CameraPreviewViewHandler>());

        // 行盒治理（手机端文字上下留白）：关闭 Android includeFontPadding。
        // 根因：Noto Sans/Serif CJK 的 head 表全局字形边界达 2.86em（字身行高仅 1.45em），
        // includeFontPadding=true（TextView 默认）时每行按全局边界撑高，汉字上下各空出近
        // 一个字高，界面大面积留白（用户 2026-11-03 截图反馈）；关闭后行盒回落字身高度。
        // 挂 ViewHandler.ViewMapper 一处覆盖全部文字控件（Label/Entry/Editor/Button/
        // Picker/DatePicker/TimePicker/CheckBox/RadioButton 等）；WinUI 无此属性，不受影响。
        // 注：SearchBar 平台控件为 SearchView（非 TextView）不在覆盖内，全库仅
        // UnifiedReprintPage 一处使用，暂不处理。
        builder.ConfigureMauiHandlers(handlers =>
            Microsoft.Maui.Handlers.ViewHandler.ViewMapper.AppendToMapping("NoFontPadding",
                static (handler, _) =>
                {
                    if (handler.PlatformView is Android.Widget.TextView tv)
                        tv.SetIncludeFontPadding(false); // .NET 10 绑定 IncludeFontPadding 无 setter，走方法形态
                }));
        // SearchBar 平台控件是 SearchView（ViewGroup）文本在其内部 EditText，上面的 TextView
        // 检查拿不到，递归补上（全库仅 UnifiedReprintPage 一处使用）。
        builder.ConfigureMauiHandlers(handlers =>
            Microsoft.Maui.Handlers.SearchBarHandler.Mapper.AppendToMapping("NoFontPadding",
                static (handler, _) =>
                {
                    if (handler.PlatformView is Android.Views.ViewGroup group)
                        NewCosmos.Platforms.Android.AndroidTextMetrics.DisableFontPadding(group);
                }));
#endif

        builder.Services.AddSingleton<IDictCacheService, DictCacheService>();
        builder.Services.AddSingleton<IFileService, FileService>();

        // 内网证件 OCR 识别（Xiaomi-OCR-0，deploy\ocr\ocr_api.py）：图片+类别 → 字段/文本行
        builder.Services.AddSingleton<Services.Platform.IOcrRecognizeClient, Services.Platform.RemoteOcrRecognizeClient>();

        // AI 重病判定（deploy\ocr\ocr_api.py /ai/severity，与 OCR 同服务）：
        // 客户端判定核心在 Helpers\SevereDiseaseJudge（静态随包，不入 DI）；此处为服务客户端+缓存+管线
        builder.Services.AddSingleton<Services.Platform.IAiJudgeClient, Services.Platform.RemoteAiJudgeClient>();
        builder.Services.AddSingleton<Services.Core.IAiJudgmentCacheService, Services.Core.AiJudgmentCacheService>();
        builder.Services.AddSingleton<Services.Domain.SevereDisease.ISevereDiseaseAdviceService, Services.Domain.SevereDisease.SevereDiseaseAdviceService>();

        // 在线更新与客户端版本台账
        builder.Services.AddSingleton<IUpdateService, UpdateService>();
        builder.Services.AddSingleton<IAppUpdateCoordinator, AppUpdateCoordinator>();
        builder.Services.AddSingleton<IUpdateHistoryService, UpdateHistoryService>();
        builder.Services.AddSingleton<NewCosmos.Services.System.IClientVersionService, NewCosmos.Services.System.ClientVersionService>();

        #endregion

        #region 数据库配置注册

        builder.Services.AddSingleton<DatabaseOptions>(sp =>
        {
            var configService = sp.GetRequiredService<IConfigService>();
            return configService.GetDatabaseOptions();
        });

        builder.Services.AddSingleton<AppOptions>(sp =>
        {
            var configService = sp.GetRequiredService<IConfigService>();
            return configService.GetAppOptions();
        });

        builder.Services.AddSingleton<StorageOptions>(sp =>
        {
            var configService = sp.GetRequiredService<IConfigService>();
            return configService.GetStorageOptions();
        });

        builder.Services.AddSingleton<PerformanceOptions>(sp =>
        {
            var configService = sp.GetRequiredService<IConfigService>();
            return configService.GetPerformanceOptions();
        });

        builder.Services.AddSingleton<PreferencesOptions>(sp =>
        {
            var configService = sp.GetRequiredService<IConfigService>();
            return configService.GetPreferencesOptions();
        });

        builder.Services.AddSingleton<IDatabaseService, PostgreSqlDatabaseService>();

        #endregion

        #region 领域服务注册 - 社会救助

        builder.Services.AddSingleton<IApplicationService, ApplicationService>();
        builder.Services.AddSingleton<IDestituteCancelFilingService, DestituteCancelFilingService>();
        // 状态流转单一权威入口（§9 规范2：状态机单一权威 + §8 审计留痕）
        builder.Services.AddSingleton<IApplicationStatusService, ApplicationStatusService>();
        builder.Services.AddSingleton<IHouseholdSurveyService, HouseholdSurveyService>();
        builder.Services.AddSingleton<IFamilyMemberService, FamilyMemberService>();
        builder.Services.AddSingleton<IClassificationService, ClassificationService>();
        builder.Services.AddSingleton<IIncomeCalculationService, IncomeCalculationService>();
        // 非死亡性停保 → 其他困难人员台账联动（停保/恢复保障单向调用）
        builder.Services.AddSingleton<IOtherDifficultyLedgerService, OtherDifficultyLedgerService>();
        builder.Services.AddSingleton<IGuaranteeAmountService, GuaranteeAmountService>();
        builder.Services.AddSingleton<IGracePeriodService, GracePeriodService>();
        builder.Services.AddSingleton<IVisitRecordService, VisitRecordService>();
        builder.Services.AddSingleton<IPersonSearchService, PersonSearchService>();
        builder.Services.AddSingleton<ILandContractService, LandContractService>();
        builder.Services.AddSingleton<ISubsidyDataService, SubsidyDataService>();
        // 快速核验：按身份证聚合查询系统内台账（只读，入口在低收入模块首页功能卡）
        builder.Services.AddSingleton<IQuickVerifyService, QuickVerifyService>();
        builder.Services.AddSingleton<ISupporterService, SupporterService>();
        builder.Services.AddSingleton<ICaregiverService, CaregiverService>();
        builder.Services.AddSingleton<IEconomicDetailService, EconomicDetailService>();
        builder.Services.AddSingleton<ICapabilityAssessmentService, CapabilityAssessmentService>();
        builder.Services.AddSingleton<ICollegeStudentService, CollegeStudentService>();

        #endregion

        #region 领域服务注册 - 普惠高龄

        builder.Services.AddSingleton<ElderlyCategoryService>();
        builder.Services.AddSingleton<IElderlyApplicationService, ElderlyApplicationService>();
        builder.Services.AddSingleton<IElderlyCertificationService, ElderlyCertificationService>();
        builder.Services.AddSingleton<IElderlyCertificationImportService, ElderlyCertificationImportService>();
        builder.Services.AddSingleton<ElderlyCertificationPersonReportService>();
        builder.Services.AddSingleton<ElderlyCertificationReportService>();
        builder.Services.AddSingleton<IElderlyInfoChangeService, ElderlyInfoChangeService>();

        #endregion

        #region 领域服务注册 - 临时救助

        builder.Services.AddSingleton<ITempReliefService, TempReliefService>();

        #endregion

        #region 领域服务注册 - 后补追缴

        builder.Services.AddSingleton<IRecoveryService, RecoveryService>();
        // 追缴历史取数器（月保障标准时间轴，供 RecoveryAmountCalculator 分段计算）
        builder.Services.AddSingleton<IRecoveryHistoryProvider, RecoveryHistoryProvider>();

        #endregion

        #region 领域服务注册 - 近亲属备案

        builder.Services.AddSingleton<INearRelativeService, NearRelativeService>();

        #endregion

        #region 领域服务注册 - 资产核查

        builder.Services.AddSingleton<IAssetVerificationService, AssetVerificationService>();
        builder.Services.AddSingleton<IPdfVerificationService, PdfVerificationService>();

        #endregion

        #region 领域服务注册 - 用户管理

        builder.Services.AddSingleton<IUserService, UserService>();
        builder.Services.AddSingleton<IUserSessionService, UserSessionService>();
        builder.Services.AddSingleton<IOrganizationService, OrganizationService>();
        
        #endregion
        
        #region 权限服务注册（新权限系统）
        
        builder.Services.AddSingleton<INewPermissionService, NewPermissionService>();
        builder.Services.AddSingleton<IDataScopeService, DataScopeService>();
        builder.Services.AddSingleton<IRoleService, RoleService>();
        
        #endregion

        #region 系统服务注册 - 对话服务

        builder.Services.AddSingleton<IDialogService, DialogService>();
        builder.Services.AddSingleton<ILoadingProgressService, LoadingProgressService>();

        #endregion

        #region 系统服务注册 - 数据库管理

        builder.Services.AddSingleton<ISchemaSyncService, SchemaSyncService>();
        builder.Services.AddSingleton<ISeedMergeService, SeedMergeService>();
        builder.Services.AddSingleton<ISchemaService, SchemaService>();
        builder.Services.AddSingleton<IDatabaseManagementService, DatabaseManagementService>();
        builder.Services.AddSingleton<IStandardConfigService, StandardConfigService>();
        builder.Services.AddSingleton<IDictionaryService, DictionaryService>();
        builder.Services.AddSingleton<IRegionService, RegionService>();
        builder.Services.AddSingleton<IHolidayManageService, HolidayManageService>();
        builder.Services.AddSingleton<IDutyService, DutyService>();
        builder.Services.AddSingleton<AddressResolver>();
        builder.Services.AddSingleton<TemplateFieldBuilder>();

        #endregion

        #region 领域服务注册 - 报表

        builder.Services.AddSingleton<IMonthlyReportService, MonthlyReportService>();
        builder.Services.AddSingleton<IPrintService, PrintService>();
        builder.Services.AddSingleton<IStatisticsService, StatisticsService>();

        #endregion

        #region 导入服务注册

        builder.Services.AddSingleton<RuralSubsistenceImportService>();
        builder.Services.AddSingleton<UrbanSubsistenceImportService>();
        builder.Services.AddSingleton<LowIncomeEdgeImportService>();
        builder.Services.AddSingleton<RigidExpenditureImportService>();
        builder.Services.AddSingleton<DestituteImportService>();
        builder.Services.AddSingleton<OtherDifficultyImportService>();

        builder.Services.AddSingleton<ICombinedImportService>(sp => sp.GetRequiredService<RuralSubsistenceImportService>());
        builder.Services.AddSingleton<ICombinedImportService>(sp => sp.GetRequiredService<UrbanSubsistenceImportService>());
        builder.Services.AddSingleton<ICombinedImportService>(sp => sp.GetRequiredService<LowIncomeEdgeImportService>());
        builder.Services.AddSingleton<ICombinedImportService>(sp => sp.GetRequiredService<RigidExpenditureImportService>());
        builder.Services.AddSingleton<ICombinedImportService>(sp => sp.GetRequiredService<DestituteImportService>());
        builder.Services.AddSingleton<ICombinedImportService>(sp => sp.GetRequiredService<OtherDifficultyImportService>());

        builder.Services.AddSingleton<ElderlySubsidyImportService>();
        builder.Services.AddSingleton<AnnualPlantingSubsidyImportService>();
        builder.Services.AddSingleton<LandContractImportService>();
        builder.Services.AddSingleton<BankFlowImportService>();

        builder.Services.AddSingleton<IImportService>(sp => sp.GetRequiredService<ElderlySubsidyImportService>());
        builder.Services.AddSingleton<IImportService>(sp => sp.GetRequiredService<AnnualPlantingSubsidyImportService>());
        builder.Services.AddSingleton<IImportService>(sp => sp.GetRequiredService<LandContractImportService>());
        builder.Services.AddSingleton<IImportService>(sp => sp.GetRequiredService<BankFlowImportService>());

        builder.Services.AddSingleton<IImportServiceManager, ImportServiceManager>();

        // 银行流水核对查询（查看页 + 经济状况界面按身份证带出）
        builder.Services.AddSingleton<Services.Domain.BankFlow.IBankFlowQueryService, Services.Domain.BankFlow.BankFlowQueryService>();

        #endregion

        #region 基础服务（P1：文档处理引擎 + 时间线）

        builder.Services.AddSingleton<Services.Utilities.IHolidayService, Services.Utilities.HolidayService>();
        builder.Services.AddSingleton<Services.Utilities.IBusinessTimelineService, Services.Utilities.BusinessTimelineService>();

        #endregion

        #region 业务服务（P2：模板/文档/变更/一事一议/入户调查/归档）

        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.ITemplateService, Services.Domain.ArchiveManagement.TemplateService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IArchiveService, Services.Domain.ArchiveManagement.ArchiveService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IProofUnitTemplateService, Services.Domain.ArchiveManagement.ProofUnitTemplateService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.DeathIdentityAggregator>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IDeathStatementService, Services.Domain.ArchiveManagement.DeathStatementService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IArchivePhotoService, Services.Domain.ArchiveManagement.ArchivePhotoService>();
builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IArchivePhotoPendingService, Services.Domain.ArchiveManagement.ArchivePhotoPendingService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IArchivePhotoWebPMigrationService, Services.Domain.ArchiveManagement.ArchivePhotoWebPMigrationService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IPublicityOutputService, Services.Domain.ArchiveManagement.PublicityOutputService>();
        builder.Services.AddSingleton<Services.Domain.ChangeManagement.IChangeService, Services.Domain.ChangeManagement.ChangeService>();
        builder.Services.AddSingleton<Services.Domain.ChangeManagement.IChangeDocumentApplicabilityService, Services.Domain.ChangeManagement.ChangeDocumentApplicabilityService>();
        builder.Services.AddSingleton<Services.Domain.ChangeManagement.IImportedArchiveService, Services.Domain.ChangeManagement.ImportedArchiveService>();
        builder.Services.AddSingleton<Services.Domain.ChangeManagement.IDynamicManagementRecordService, Services.Domain.ChangeManagement.DynamicManagementRecordService>();
        builder.Services.AddSingleton<Services.Domain.SpecialApproval.ISpecialApprovalFormService, Services.Domain.SpecialApproval.SpecialApprovalFormService>();
        builder.Services.AddSingleton<Services.Domain.ArchiveManagement.IArchiveSpecialApprovalFieldsProvider, Services.Domain.SpecialApproval.ArchiveSpecialApprovalFieldsProvider>();

        #endregion

        #region 模板引擎注册

        builder.Services.AddSingleton<ITemplateEngineFactory, TemplateEngineFactory>();

        #endregion

        #region 打印服务注册

        builder.Services.AddSingleton<IPrintRecordService, PrintRecordService>();
        builder.Services.AddSingleton<IPrintExecuteService, PrintExecuteService>();
        // 推送打印队列（手机端入队，PC 端打印代理执行）
        builder.Services.AddSingleton<IPrintQueueService, PrintQueueService>();
        builder.Services.AddSingleton<IPrintJobFactory, PrintJobFactory>();
        // 打印动作统一路由（app.ini [Print] OutputMode 开关：Local=现状本地 / Queue=推送 Windows Agent）
        builder.Services.AddSingleton<IQueuePrintRunner, QueuePrintRunner>();
        builder.Services.AddSingleton<IPrintAgentService, PrintAgentService>();
        // 照片打印（手机采集照片 → PC 端 Word COM 排版直接打印，无模板）
        // 纯 Office COM 实现（PhotoPrintService 全文件 #if WINDOWS）；Android 端仅入队，由 PC 打印代理执行
#if WINDOWS
        builder.Services.AddSingleton<IPhotoPrintService, PhotoPrintService>();
#endif

        // 签名留痕（手写签名 PNG 存取，供文书渲染内嵌「本人签名」占位符）
        builder.Services.AddSingleton<Services.Domain.Signatures.ISignatureService, Services.Domain.Signatures.SignatureService>();

        #endregion

        #region 彩票服务注册

        builder.Services.AddSingleton<ILotteryDataService, LotteryDataService>();
        builder.Services.AddSingleton<ILotteryPredictService, LotteryPredictService>();
        builder.Services.AddSingleton<IUserPurchaseService, UserPurchaseService>();

        #endregion

        #region ViewModel 注册

        builder.Services.AddTransient<LoginViewModel>();
        builder.Services.AddTransient<MainViewModel>();

        builder.Services.AddTransient<ApplicationFormViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.ApplicationWorkflowViewModel>();
        // 快速核验 · 模拟测算（低收入模块首页功能卡入口）
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.QuickVerifyViewModel>();


        builder.Services.AddTransient<CapabilityAssessmentViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.SpecialApprovalFormViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.ArchiveOutputViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.ArchiveProductionViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.TemplateManagementViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.ArchiveQueryViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.DeathStatementViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.ProofUnitTemplateManageViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ArchiveManagement.MonthlyPublicityViewModel>();

        builder.Services.AddTransient<NewCosmos.ViewModels.ChangeManagement.ChangeViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ChangeManagement.MemberChangeReasonPopupViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ChangeManagement.GracePeriodConfirmViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ChangeManagement.HouseholdDeathChangeViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ChangeManagement.HeadChangeViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.ChangeManagement.SupportChangeViewModel>();

        builder.Services.AddTransient<QuickAssetVerificationViewModel>();
        builder.Services.AddTransient<MonthlyAssetAuditViewModel>();
        builder.Services.AddTransient<MonthlyReportViewModel>();

        builder.Services.AddTransient<DatabaseManagementViewModel>();
        builder.Services.AddTransient<DictionaryManagementViewModel>();
        builder.Services.AddTransient<RegionManagementViewModel>();
        builder.Services.AddTransient<StandardConfigManagementViewModel>();
        builder.Services.AddTransient<DataImportViewModel>();

        builder.Services.AddTransient<MonthlyReportMainViewModel>();
        builder.Services.AddTransient<ReportHistoryViewModel>();

        builder.Services.AddTransient<UserManagementViewModel>();
        builder.Services.AddTransient<OnlineSessionsViewModel>();
        builder.Services.AddTransient<OrganizationTreeViewModel>();
        builder.Services.AddTransient<OrganizationImportViewModel>();
        builder.Services.AddTransient<UserEditorViewModel>();
        builder.Services.AddTransient<RoleEditorViewModel>();
        builder.Services.AddTransient<OrganizationEditorViewModel>();

        builder.Services.AddTransient<ConfigWizardViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<UpdateLogViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.Shared.LoadingProgressDialogViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.CollegeStudentManagementViewModel>();

        builder.Services.AddTransient<ElderlyApplicationListViewModel>();
        builder.Services.AddTransient<ElderlyApplicationFormViewModel>();
        builder.Services.AddTransient<ElderlyStopListViewModel>();
        builder.Services.AddTransient<ElderlyStopViewModel>();
        builder.Services.AddTransient<GracePeriodExpiringListViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.BankFlow.BankFlowViewViewModel>();
        builder.Services.AddTransient<ElderlyReportViewModel>();
        builder.Services.AddTransient<ElderlyCertificationListViewModel>();
        builder.Services.AddTransient<ElderlyCertificationImportViewModel>();
        builder.Services.AddTransient<ElderlyCertificationDetailViewModel>();
        builder.Services.AddTransient<ElderlyCertificationStopPreviewViewModel>();
        builder.Services.AddTransient<ElderlyCertificationReportViewModel>();
        builder.Services.AddTransient<ElderlyInfoChangeListViewModel>();
        builder.Services.AddTransient<ElderlyPendingListViewModel>();
        builder.Services.AddTransient<ElderlyReviewListViewModel>();
        builder.Services.AddTransient<ElderlyReviewViewModel>();

        builder.Services.AddTransient<TempReliefListViewModel>();
        builder.Services.AddTransient<TempReliefFormViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.NearRelativeEntryViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.NearRelativeListViewModel>();
        builder.Services.AddTransient<NewCosmos.ViewModels.SocialAssistance.RemoteAssistanceListViewModel>();

        // ── 统一补打中心（五域 Provider + 三栏按人补打/跨户批量） ──
        // 注意：必须注册接口 IReprintDomainProvider——UnifiedReprintViewModel 注入的是 IEnumerable<IReprintDomainProvider>，
        // 仅注册具体类会导致注入空序列（名单恒空且无任何报错）。
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.Providers.SocialAssistanceReprintProvider>();
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.Providers.TempReliefReprintProvider>();
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.Providers.ElderlyReprintProvider>();
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.Providers.AssetVerificationReprintProvider>();
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.Providers.DynamicRecordReprintProvider>();
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.IReprintDomainProvider>(sp => sp.GetRequiredService<NewCosmos.ViewModels.Reprint.Providers.SocialAssistanceReprintProvider>());
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.IReprintDomainProvider>(sp => sp.GetRequiredService<NewCosmos.ViewModels.Reprint.Providers.TempReliefReprintProvider>());
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.IReprintDomainProvider>(sp => sp.GetRequiredService<NewCosmos.ViewModels.Reprint.Providers.ElderlyReprintProvider>());
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.IReprintDomainProvider>(sp => sp.GetRequiredService<NewCosmos.ViewModels.Reprint.Providers.AssetVerificationReprintProvider>());
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.IReprintDomainProvider>(sp => sp.GetRequiredService<NewCosmos.ViewModels.Reprint.Providers.DynamicRecordReprintProvider>());
        builder.Services.AddTransient<NewCosmos.ViewModels.Reprint.UnifiedReprintViewModel>();

        builder.Services.AddTransient<RecoverySearchViewModel>();
        builder.Services.AddTransient<RecoveryFormViewModel>();
        builder.Services.AddTransient<RecoveryManualViewModel>();

        // 彩票模块 ViewModel
        builder.Services.AddTransient<LotteryHomeViewModel>();
        builder.Services.AddTransient<LotteryPredictionViewModel>();
        builder.Services.AddTransient<LotteryHistoryViewModel>();
        builder.Services.AddTransient<LotteryResultViewModel>();

        // 值班管理模块 ViewModel
        builder.Services.AddTransient<DutyScheduleViewModel>();
        builder.Services.AddTransient<DutyMemberViewModel>();
        builder.Services.AddTransient<HolidayViewModel>();
        builder.Services.AddTransient<DutyAdjustViewModel>();

        #endregion

        #region Page 注册

        builder.Services.AddTransient<LoginPage>();
        builder.Services.AddTransient<Pages.Splash.SplashPage>();
        builder.Services.AddTransient<MainPage>();

        // 手机端专用页面（Phase 2: UI 分离）
        builder.Services.AddTransient<Pages.Mobile.MobileMainPage>();
        builder.Services.AddTransient<ViewModels.Mobile.MobileMainViewModel>();
        builder.Services.AddTransient<Pages.Mobile.MobileAssetVerificationHomePage>();
        builder.Services.AddTransient<Pages.Mobile.MobileQuickAssetVerificationPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileMonthlyAssetAuditPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileOcrScanPage>();
        builder.Services.AddTransient<ViewModels.Mobile.OcrAssignViewModel>();
        builder.Services.AddTransient<Pages.Mobile.OcrAssignPage>();
        // P1：低收入人口救助帮扶手机端
        builder.Services.AddTransient<Pages.Mobile.MobileApplicationWorkflowPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileApplicationFormPage>();
        // P3：高龄津贴手机端
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyBenefitsHomePage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyApplicationListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyApplicationFormPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyStopListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyStopPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyReviewListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyCertificationListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyCertificationDetailPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyCertificationStopPreviewPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyCertificationReportPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyReportPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyCertificationImportPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyInfoChangeListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyReviewPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileElderlyPendingListPage>();
        // P2：保障对象动态管理手机端
        builder.Services.AddTransient<Pages.Mobile.MobileChangePage>();
        builder.Services.AddTransient<Pages.Mobile.MobileHeadChangePage>();
        builder.Services.AddTransient<Pages.Mobile.MobileHouseholdDeathChangePage>();
        builder.Services.AddTransient<Pages.Mobile.MobileGracePeriodConfirmPage>();
        // P4：临时救助手机端
        builder.Services.AddTransient<ViewModels.TempRelief.MobileTempReliefFormViewModel>();
        builder.Services.AddTransient<Pages.Mobile.MobileTempReliefListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileTempReliefFormPage>();
        // P5：只读查询/报表手机端
        builder.Services.AddTransient<Pages.Mobile.MobileGracePeriodExpiringListPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileArchiveQueryPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileDeathStatementPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileDutySchedulePage>();
        // P6：推送打印任务查看
        builder.Services.AddTransient<ViewModels.Mobile.MobilePrintJobsViewModel>();
        builder.Services.AddTransient<Pages.Mobile.MobilePrintJobsPage>();
        // P7：后补追缴手机端
        builder.Services.AddTransient<Pages.Mobile.MobileRecoverySearchPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileRecoveryFormPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileRecoveryManualPage>();
        // P8：管理工具手机端（数据中心/用户权限/经办机构/文书模板/历史补打）
        builder.Services.AddTransient<Pages.Mobile.MobileDatabaseManagementPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileUserManagementPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileOrganizationPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileTemplateManagementPage>();
        builder.Services.AddTransient<Pages.Mobile.MobileUnifiedReprintPage>();

        // 业务域模块首页（首页布局重构）
        builder.Services.AddTransient<Pages.SocialAssistance.SocialAssistanceHomePage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyBenefitsHomePage>();
        builder.Services.AddTransient<Pages.AssetVerification.AssetVerificationHomePage>();
        builder.Services.AddTransient<ViewModels.SocialAssistance.SocialAssistanceHomeViewModel>();
        builder.Services.AddTransient<ViewModels.ElderlyBenefits.ElderlyBenefitsHomeViewModel>();
        builder.Services.AddTransient<ViewModels.AssetVerification.AssetVerificationHomeViewModel>();

        builder.Services.AddTransient<Pages.SocialAssistance.ApplicationFormPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.ApplicationWorkflowPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.QuickVerifyPage>();
        builder.Services.AddTransient<Pages.Reprint.UnifiedReprintPage>();

        builder.Services.AddTransient<Pages.SocialAssistance.CapabilityAssessmentPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.SpecialApprovalFormPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.CollegeStudentManagementPage>();
        builder.Services.AddTransient<Pages.AssetVerification.QuickAssetVerificationPage>();
        builder.Services.AddTransient<Pages.AssetVerification.MonthlyAssetAuditPage>();
        builder.Services.AddTransient<Pages.AssetVerification.MonthlyReportPage>();
        builder.Services.AddTransient<Pages.Reporting.MonthlyReportPage>();
        builder.Services.AddTransient<Pages.UserManagement.UserManagementPage>();
        builder.Services.AddTransient<Pages.UserManagement.OnlineSessionsPage>();
        builder.Services.AddTransient<OrganizationPage>();
        builder.Services.AddTransient<OrganizationImportPage>();
        builder.Services.AddTransient<DatabaseManagementPage>();
        builder.Services.AddTransient<DataImportPage>();
        builder.Services.AddTransient<Pages.BankFlow.BankFlowViewPage>();
          builder.Services.AddTransient<Pages.DatabaseManagement.DictionaryManagementPage>();
        builder.Services.AddTransient<Pages.DatabaseManagement.StandardConfigManagementPage>();
        builder.Services.AddTransient<Pages.DatabaseManagement.RegionManagementPage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.ArchiveOutputPage>();        // 手机端档案输出（单列三分区）：Android 由 ResolvePage 按 Mobile{桌面页名} 约定解析
        builder.Services.AddTransient<Pages.Mobile.MobileArchiveOutputPage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.ArchiveProductionPage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.TemplateManagementPage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.ArchiveQueryPage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.DeathStatementPage>();
        // 档案照片查询/导出（桌面端）：按身份证/备注检索 → 预览 → 导出到输出根
        builder.Services.AddTransient<ViewModels.ArchiveManagement.ArchivePhotoQueryViewModel>();
        builder.Services.AddTransient<Pages.ArchiveManagement.ArchivePhotoQueryPage>();
        // 手机端专用布局：PageResolver 在 Android 自动优先 Mobile + 桌面页名（MobileArchivePhotoQueryPage）。
        builder.Services.AddTransient<Pages.Mobile.MobileArchivePhotoQueryPage>();
builder.Services.AddTransient<ViewModels.ArchiveManagement.PendingPhotosViewModel>();
builder.Services.AddTransient<Pages.ArchiveManagement.PendingPhotosPage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.ProofUnitTemplateManagePage>();
        builder.Services.AddTransient<Pages.ArchiveManagement.MonthlyPublicityPage>();

        builder.Services.AddTransient<Pages.ChangeManagement.ChangePage>();
        builder.Services.AddTransient<Pages.ChangeManagement.HouseholdDeathChangePage>();
        builder.Services.AddTransient<Pages.ChangeManagement.HeadChangePage>();
        builder.Services.AddTransient<Pages.ChangeManagement.SupportChangePage>();
        builder.Services.AddTransient<Pages.ChangeManagement.MemberChangeReasonPopup>();
        builder.Services.AddTransient<Pages.ChangeManagement.GracePeriodConfirmPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.SelectMembersPopup>();
        
        builder.Services.AddTransient<ConfigWizardPage>();
        builder.Services.AddTransient<Pages.Config.SettingsPage>();
        builder.Services.AddTransient<Pages.Config.UpdateLogPage>();

        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyApplicationListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyApplicationFormPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyStopListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyStopPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.GracePeriodExpiringListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyReportPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyCertificationListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyCertificationImportPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyCertificationDetailPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyCertificationStopPreviewPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyCertificationReportPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyInfoChangeListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyPendingListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyReviewListPage>();
        builder.Services.AddTransient<Pages.ElderlyBenefits.ElderlyReviewPage>();

        builder.Services.AddTransient<TempReliefListPage>();
        builder.Services.AddTransient<TempReliefFormPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.NearRelativeEntryPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.NearRelativeListPage>();
        builder.Services.AddTransient<Pages.SocialAssistance.RemoteAssistanceListPage>();

        builder.Services.AddTransient<RecoverySearchPage>();
        builder.Services.AddTransient<RecoveryFormPage>();
        builder.Services.AddTransient<RecoveryManualPage>();

        // 彩票模块 Page
        builder.Services.AddTransient<LotteryHomePage>();
        builder.Services.AddTransient<LotteryPredictionPage>();
        builder.Services.AddTransient<LotteryHistoryPage>();
        builder.Services.AddTransient<LotteryResultPage>();

        // 值班管理模块 Page
        builder.Services.AddTransient<DutySchedulePage>();
        builder.Services.AddTransient<Pages.DutyManagement.DutyAdjustPage>();
        builder.Services.AddTransient<DutyMemberPage>();
        builder.Services.AddTransient<Pages.DutyManagement.HolidayPage>();

        #endregion

        return builder.Build();
    }
}
