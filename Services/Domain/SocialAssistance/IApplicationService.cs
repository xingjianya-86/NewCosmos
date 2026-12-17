using NewCosmos.Models.Entities;
using NewCosmos.Models.Requests;
using NewCosmos.Models.Results;

namespace NewCosmos.Services.Domain.SocialAssistance;

using ApplicationEntity = NewCosmos.Models.Entities.Application;

/// <summary>
/// 申请服务接口
/// </summary>
public interface IApplicationService
{
    /// <summary>
    /// 根据ID获取申请
    /// </summary>
    Task<Result<ApplicationEntity>> GetByIdAsync(long id, CancellationToken ct = default);

    /// <summary>
    /// 根据身份证号获取申请列表
    /// </summary>
    Task<Result<List<ApplicationEntity>>> GetByIdCardAsync(string idCard, CancellationToken ct = default);

    /// <summary>
    /// 批量查询身份证关联的档案分类结果（一次查询替代 N+1；同身份证多档案取先命中行）
    /// </summary>
    Task<Result<Dictionary<string, string>>> GetClassificationsByIdCardsAsync(IReadOnlyCollection<string> idCards, CancellationToken ct = default);

    /// <summary>
    /// 分页查询申请列表
    /// </summary>
    Task<Result<PagedResult<ApplicationEntity>>> GetPagedAsync(int pageIndex, int pageSize, string status = null, string keyword = null, CancellationToken ct = default);

    /// <summary>
    /// 按月分页查询档案（updated_at 范围口径，与统一补打中心名单业务时间一致）
    /// </summary>
    Task<Result<PagedResult<ApplicationEntity>>> GetByMonthPagedAsync(int year, int month, int pageIndex, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// 创建申请（简化版
/// </summary>
    Task<Result<long>> CreateAsync(ApplicationEntity application, CancellationToken ct = default);

    /// <summary>
    /// 更新申请
    /// </summary>
    /// <param name="request">更新请求</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="allowNonEditable">是否允许更新非草稿状态档案（补全模式对已建档的 Approved 档案使用）</param>
    Task<Result> UpdateAsync(ApplicationUpdateRequest request, CancellationToken ct = default, bool allowNonEditable = false);

    /// <summary>
    /// 更新申请（简化版
    /// </summary>
    /// <param name="application">申请实体</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="allowNonEditable">是否允许更新非草稿状态档案（补全模式对已建档的 Approved 档案使用）</param>
    Task<Result> UpdateAsync(ApplicationEntity application, CancellationToken ct = default, bool allowNonEditable = false);

    /// <summary>
    /// 标记导入库建档档案的数据补全完成（置 data_completed_at=NOW()）
    /// </summary>
    Task<Result> MarkDataCompletedAsync(long id, CancellationToken ct = default);

    /// <summary>
    /// 删除申请（草稿状态）
    /// </summary>
    Task<Result> DeleteAsync(long id, CancellationToken ct = default);

    /// <summary>
    /// 提交申请
    /// </summary>
    Task<Result> SubmitAsync(long id, string submittedBy, CancellationToken ct = default);

    /// <summary>
    /// 审批申请
    /// </summary>
    Task<Result> ApproveAsync(ApplicationApproveRequest request, CancellationToken ct = default);

    /// <summary>
    /// 更新经济信息
    /// </summary>
    Task<Result> UpdateEconomicInfoAsync(EconomicInfoUpdateRequest request, CancellationToken ct = default);

    /// <summary>
    /// 获取下一个申请编号（按当天日期前缀）
    /// </summary>
    Task<Result<string>> GetNextApplicationNoAsync(CancellationToken ct = default);

    /// <summary>
    /// 获取下一个申请编号（按指定日期前缀，导入库建档按纳入月份编号）
    /// </summary>
    Task<Result<string>> GetNextApplicationNoAsync(DateTime date, CancellationToken ct = default);

    /// <summary>
    /// 修改申请日期（申请时间）：同改申请编号日期段与 created_at（申请日期权威来源，
    /// 解析链见 ArchiveAnchorHelper.ResolveApplicationDate——只改一处无效，编号日期段优先）。
    /// 仅草稿（status=Draft 且 current_step&lt;5）可改；新日期 ≤ 今天且不早于当年 1 月 1 日。
    /// 改期会改变该档批次（公示窗口/卷号/文书申请日期/批次顺延提示），返回新申请编号；
    /// 全程单事务并写审计（nc_biz_application_logs，action=修改申请日期）。
    /// <para>
    /// 联动（2026-11-11）：批次锚点=入户调查日期优先，只改申请日期批次不变——故同事务把入户日期
    /// 自动钳进窗口 [新申请日, min(会议日, 今天)]（Step4 三重校验同口径）；导入库建档档
    /// （source_type=ImportedArchive，调查日=纳入时间铁律）与无调查记录的档不动。
    /// </para>
    /// </summary>
    Task<Result<ChangeApplicationDateResult>> ChangeApplicationDateAsync(long applicationId, DateTime newDate, string operatorName, CancellationToken ct = default);

/// <summary>
    /// 检查身份证号是否存
/// </summary>
    Task<Result<bool>> CheckIdCardExistsAsync(string idCard, long? excludeId = null, CancellationToken ct = default);

    /// <summary>
    /// 获取已完成档案建设但未提交的申请（分页，支持关键词搜索）
    /// CurrentStep 已完成且 status=ApplicationStatusCodes.DRAFT
    /// </summary>
    Task<Result<PagedResult<ApplicationEntity>>> GetArchiveBuiltNotSubmittedPagedAsync(string keyword, int pageIndex, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// 获取已完成档案建设但未提交的申请总数
    /// </summary>
    Task<Result<int>> GetArchiveBuiltNotSubmittedCountAsync(CancellationToken ct = default);

    /// <summary>
    /// 获取草稿申请（分页，支持关键词搜索）
    /// status=ApplicationStatusCodes.DRAFT AND current_step &lt; 5
    /// </summary>
    Task<Result<PagedResult<ApplicationEntity>>> GetDraftPagedAsync(string keyword, int pageIndex, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// 获取草稿申请总数
    /// </summary>
    Task<Result<int>> GetDraftCountAsync(CancellationToken ct = default);

    /// <summary>
    /// 获取已完结档案（分页，支持关键词搜索）
    /// current_step = WorkflowSteps.ARCHIVED
    /// </summary>
    Task<Result<PagedResult<ApplicationEntity>>> GetArchivedPagedAsync(string keyword, int pageIndex, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// 获取已完结档案总数
    /// </summary>
    Task<Result<int>> GetArchivedCountAsync(CancellationToken ct = default);

    /// <summary>
    /// 完成归档：current_step 推进到 6 并将 status 置为 Approved（已审批/在保）。
    /// 系统无独立审批工作流，归档即视为审批通过；已 Approved/Completed 的档案仅推进步骤，不改状态。
    /// </summary>
    /// <param name="applicationId">档案 ID</param>
    /// <param name="operatorName">操作人姓名，写入 nc_biz_application_logs.operator_name。
    /// 调用方须传真实登录名；传 "System" 会使审计不可追溯（历史缺陷）。</param>
    Task<Result> CompleteArchiveAsync(long applicationId, string operatorName, CancellationToken ct = default);

    /// <summary>
    /// 异地协助办结：将 status 从 RemoteAssistanceDraft 置为 RemoteAssistanceCompleted。
    /// 已办结后为终态只读，不进入月报/在保/停保口径。
    /// </summary>
    /// <param name="applicationId">档案 ID</param>
    /// <param name="operatorName">操作人姓名，写入 nc_biz_application_logs.operator_name。</param>
    Task<Result> CompleteRemoteAssistanceAsync(long applicationId, string operatorName, CancellationToken ct = default);

    /// <summary>
    /// 异地协助列表分页（只查 application_type=RemoteAssistance）。
    /// </summary>
    Task<Result<PagedResult<ApplicationEntity>>> GetRemoteAssistancePagedAsync(
        string keyword, int pageIndex, int pageSize, string? status = null, CancellationToken ct = default);

    /// <summary>
    /// 为单人保成员创建草稿申请
    /// </summary>
    Task<Result<long>> CreateSingleRescueDraftAsync(long sourceApplicationId, FamilyMember member, CancellationToken ct = default);

    /// <summary>
    /// 成员变更流程：定向更新主表表单字段（申请理由 / 原因详情 / 计赡养费人口）。
    /// 供 ExecuteMemberChangeSaveAsync 在工作草稿上落 Step3/Step4 修改，旧档案保持原样。
    /// </summary>
    Task<Result> UpdateDraftFormFieldsAsync(
        long applicationId, string applicationReason, string applicationReasonDetail,
        int? alimonyFamilySize, CancellationToken ct = default);

    /// <summary>
    /// 在数据库事务中执行工作单元：正常完成提交，异常自动回滚。
    /// 供 ViewModel 编排多服务保存流程使用（子服务经 HasTransaction 自动加入本事务）。
    /// </summary>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken ct = default);

    /// <summary>
    /// 在数据库事务中执行返回 Result 的工作单元：Result 成功才提交，失败回滚并原样返回。
    /// </summary>
    Task<Result> ExecuteInTransactionForResultAsync(Func<CancellationToken, Task<Result>> work, CancellationToken ct = default);
}
