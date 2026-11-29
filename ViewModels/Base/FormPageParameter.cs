using NewCosmos.Models.Enums;

namespace NewCosmos.ViewModels.Base;

/// <summary>
/// 通用业务表单页导航参数（Create 无 id；Edit/View/Review/Completion 必带 id）。
/// </summary>
public sealed record FormPageParameter(FormOperationMode Mode, long? ApplicationId = null);

/// <summary>
/// 高龄津贴申请表单页导航参数：保存后跳转停发办理的可选联动；
/// Create 模式可选预填身份证/姓名（下月待办「待新增」快捷办理用，预填后自动判类）；
/// ReturnToReview = 复核前置补全来源（保存后返回复核页继续办理，不跳档案输出页）；
/// InfoChangeTaskId = 年度认证「信息变更」入口（>0 时进入信息变更模式：只放行合同白名单字段，
/// 保存不写申请主表，改为比对差异提交 Pending 变更单）。
/// </summary>
public sealed record ElderlyFormPageParameter(
    FormOperationMode Mode,
    long? ApplicationId = null,
    bool NavigateToStopAfterSave = false,
    string? PrefillIdCard = null,
    string? PrefillName = null,
    bool ReturnToReview = false,
    long InfoChangeTaskId = 0);

/// <summary>
/// 高龄类别复核页导航参数：队列记录 / 在享档案 / 名册记录 三选一定位人员。
/// </summary>
public sealed record ElderlyReviewPageParameter(
    long? ReviewId = null,
    long? ApplicationId = null,
    string? IdCard = null,
    long? HistoryId = null);

/// <summary>
/// 资产核查记录转救助申请的表单导航参数。
/// </summary>
public sealed record AssetCheckFormParameter(long AssetCheckId);

/// <summary>
/// 以申请档案为主键驱动的子表单页导航参数（能力鉴定 / 一事一议申报）。
/// </summary>
public sealed record ApplicationScopedParameter(long ApplicationId);

/// <summary>
/// 近亲属备案录入页导航参数。
/// StaffId > 0 = 编辑已有备案（列表页入口）；
/// ApplicationId = 工作流卡片级入口，携带户主上下文，打开后按申请档案完整带出对象行（未取到档案时回退填申请ID与户主姓名/身份证）。
/// </summary>
public sealed record NearRelativeEntryParameter(
    long StaffId = 0,
    long? ApplicationId = null,
    string? ApplicantName = null,
    string? ApplicantIdCard = null);


/// <summary>档案产出页初始化来源参数：申请档案。</summary>
public sealed record ApplicationArchiveParameter(long ApplicationId);

/// <summary>
/// 档案照片页导航参数：按人（身份证）+ 申请定位，采集/查阅该人的证件与核查照片。
/// SessionQueue/SessionIndex：补传会话模式（历史档案批量补传），提供"下一位"连续采集；
/// 从各业务表单单人进入时为 null。
/// AssignContext：识别结果回填上下文（表单 VM 实现）；null = 只存档不识别（档案查询/补传入口）。
/// PresetCategory：预设照片类别（补传页类别 Picker 传入，进采集页即选中）；null = 采集页保持默认身份证。
/// </summary>
public sealed record ArchivePhotoParameter(
    string ApplicantIdCard,
    long? ApplicationId = null,
    string? ApplicantName = null,
    IReadOnlyList<NewCosmos.Models.Entities.PhotoBackfillPerson>? SessionQueue = null,
    int SessionIndex = 0,
    NewCosmos.Services.Platform.IOcrAssignContext? AssignContext = null,
    string? PresetCategory = null);

/// <summary>
/// 档案产出页初始化来源参数：复核/成员变更归档。
/// ApplicationId = 待输出的档案ID（复核流程为旧档案、成员变更为停旧建新后的新档案）；
/// OriginalApplicationId = 变更前旧档案ID（可空，停保告知书判定用）；
/// BusinessTitle = 展示标题（经济复核/成员变更），模板分类与打印权限内部仍走 EconomicReview。
/// </summary>
public sealed record ApplicationReviewArchiveParameter(
    long ApplicationId,
    long? OriginalApplicationId = null,
    string BusinessTitle = "经济复核");
