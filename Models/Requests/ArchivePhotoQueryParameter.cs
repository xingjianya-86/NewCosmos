using NewCosmos.Services.Platform;

namespace NewCosmos.Models.Requests;

/// <summary>
/// 档案照片页导航参数：从业务列表/表单（高龄/工作流/月度审核等）点「照片」进入时，
/// 预填检索关键词（通常为身份证号）并在进页后自动检索。
/// ApplicationId：从表单带入的申请 ID（拍照/选图入库时优先透传，保持照片与申请的关联）。
/// AssignContext：识别回填上下文（表单 VM 实现）；带回填来源表单的上下文。
/// PresetCategory：进入时预设照片类别（查询筛选与上传类别同步）。
/// </summary>
public sealed record ArchivePhotoQueryParameter(
    string? Keyword = null,
    bool AutoSearch = true,
    long? ApplicationId = null,
    IOcrAssignContext? AssignContext = null,
    string? PresetCategory = null);
