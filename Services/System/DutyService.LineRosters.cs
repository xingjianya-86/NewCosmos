using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;

namespace NewCosmos.Services.System;

public partial class DutyService
{
    #region 2027 新规范：6 份排序名单导入

    /// <summary>新格式导入预览（排序.xlsx / 新模板）：6 份名单 + 可选轮转设置</summary>
    private async Task<Result<DutyMemberImportPreview>> PreviewSortingRosterImportAsync(
        DutySortingParseResult parse, CancellationToken ct)
    {
        var membersResult = await GetMembersAsync(ct);
        if (!membersResult.IsSuccess)
            return Result.Failure<DutyMemberImportPreview>(membersResult.ErrorCode!, membersResult.Message!);
        var existingMembers = membersResult.Value ?? new List<DutyMemberView>();
        var existingByName = existingMembers.ToDictionary(m => m.Name, StringComparer.Ordinal);

        var preview = new DutyMemberImportPreview { IsLineRosterMode = true };
        foreach (var roster in parse.Rosters)
            preview.Rosters.Add(roster);
        preview.Errors.AddRange(parse.Errors);

        var allEntries = parse.Rosters.SelectMany(r => r.Entries).ToList();
        var distinctNames = allEntries.Select(e => e.Name).Distinct(StringComparer.Ordinal).ToList();
        preview.TotalMembers = distinctNames.Count;
        preview.NewCount = distinctNames.Count(n => !existingByName.ContainsKey(n));
        preview.UpdateCount = distinctNames.Count(n => existingByName.ContainsKey(n));

        foreach (var roster in parse.Rosters.Where(r => r.Entries.Count == 0))
            preview.ClearedGroupNames.Add(string.IsNullOrEmpty(roster.ListName) ? roster.GroupName : roster.ListName);

        // 轮转设置（锚点 + 各线当前序列）：按线名单校验
        preview.AnchorDate = parse.AnchorDate;
        foreach (var (key, memberName) in parse.CurrentSeqByLine)
        {
            if (!preview.CurrentSeqByLine.TryGetValue(key.Group, out var lines))
            {
                lines = new Dictionary<string, string>();
                preview.CurrentSeqByLine[key.Group] = lines;
            }
            lines[key.DateType] = memberName;

            if (key.Group == DutyConstants.Groups.MIDDLE && key.DateType != DutyConstants.DateTypes.HOLIDAY)
            {
                preview.Errors.Add($"轮转设置：{DutyConstants.Groups.DisplayName(key.Group)} 仅在{DutyConstants.DateTypes.DisplayName(DutyConstants.DateTypes.HOLIDAY)}线参与挂名，不能填写{DutyConstants.DateTypes.DisplayName(key.DateType)}序列");
                continue;
            }
            var entries = GetSortingLineEntries(parse.Rosters, key.Group, key.DateType);
            if (entries == null || !entries.Any(e => e.Name == memberName))
            {
                var scopeName = DutyConstants.LineScopes.DisplayName(DutyConstants.LineScopes.ForLine(key.Group, key.DateType));
                preview.Errors.Add($"轮转设置：{DutyConstants.Groups.DisplayName(key.Group)} 的{DutyConstants.DateTypes.DisplayName(key.DateType)}当前序列「{memberName}」不在「{scopeName}」名单内");
            }
        }

        // 轮转线归属移出计数（旧行不在目标集合中）
        var existingLineRows = await LoadLineRosterKeysAsync(ct);
        if (existingLineRows.IsSuccess)
        {
            var targetKeys = BuildTargetLineKeys(parse.Rosters, existingByName);
            preview.RemoveCount = existingLineRows.Value!.Count(k => !targetKeys.Contains(k));
        }

        LogInfo($"值班成员导入预览（排序 6 名单）: {preview.SummaryText}，校验错误 {preview.Errors.Count} 条");
        return Result.Success(preview);
    }

    private async Task<Result<DutyMemberImportResult>> ImportSortingRostersAsync(
        string filePath, DutyRosterImportOptions? options, CancellationToken ct)
    {
        var ensureResult = await EnsureTablesExistAsync(ct);
        if (ensureResult.IsFailure)
            return Result.Failure<DutyMemberImportResult>(ensureResult.ErrorCode!, ensureResult.Message!);

        var parse = DutyRosterSortingParser.Parse(filePath);
        if (!parse.IsNewFormat)
            return Result.Failure<DutyMemberImportResult>(ErrorCodes.FILE_FORMAT_ERROR, "未能识别排序名单格式");
        if (parse.Errors.Count > 0)
        {
            return Result.Failure<DutyMemberImportResult>(ErrorCodes.VALIDATION_FAILED,
                $"导入文件存在 {parse.Errors.Count} 条校验错误，请修正后重试：{parse.Errors.First()}");
        }
        if (parse.Rosters.All(r => r.Entries.Count == 0))
            return Result.Failure<DutyMemberImportResult>(ErrorCodes.VALIDATION_FAILED, "名单为空：6 份名单均无成员");

        foreach (var (key, memberName) in parse.CurrentSeqByLine)
        {
            if (key.Group == DutyConstants.Groups.MIDDLE && key.DateType != DutyConstants.DateTypes.HOLIDAY)
            {
                return Result.Failure<DutyMemberImportResult>(ErrorCodes.VALIDATION_FAILED,
                    $"轮转设置：{DutyConstants.Groups.DisplayName(key.Group)} 仅参与{DutyConstants.DateTypes.DisplayName(DutyConstants.DateTypes.HOLIDAY)}挂名");
            }
            var entries = GetSortingLineEntries(parse.Rosters, key.Group, key.DateType);
            if (entries == null || !entries.Any(e => e.Name == memberName))
            {
                var scopeName = DutyConstants.LineScopes.DisplayName(DutyConstants.LineScopes.ForLine(key.Group, key.DateType));
                return Result.Failure<DutyMemberImportResult>(ErrorCodes.VALIDATION_FAILED,
                    $"轮转设置：{DutyConstants.Groups.DisplayName(key.Group)} 的{DutyConstants.DateTypes.DisplayName(key.DateType)}当前序列「{memberName}」不在「{scopeName}」名单内");
            }
        }

        var membersResult = await GetMembersAsync(ct);
        if (!membersResult.IsSuccess)
            return Result.Failure<DutyMemberImportResult>(membersResult.ErrorCode!, membersResult.Message!);
        var existingMembers = membersResult.Value ?? new List<DutyMemberView>();
        var existingByName = existingMembers.ToDictionary(m => m.Name, StringComparer.Ordinal);

        // 姓名 → 电话：按名单顺序合并（首个非空为准）
        var filePhones = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in parse.Rosters.SelectMany(r => r.Entries))
        {
            if (!filePhones.TryGetValue(entry.Name, out var phone) || string.IsNullOrWhiteSpace(phone))
            {
                if (!string.IsNullOrWhiteSpace(entry.Phone))
                    filePhones[entry.Name] = entry.Phone.Trim();
                else if (!filePhones.ContainsKey(entry.Name))
                    filePhones[entry.Name] = string.Empty;
            }
        }

        // 目标 (group,date_type,member) 移出计数按姓名+线维度比较（已存在成员）
        var targetNameKeys = BuildTargetLineNameKeys(parse.Rosters);
        var existingNameKeys = await LoadLineRosterNameKeysAsync(ct);
        var removeCount = existingNameKeys.IsSuccess
            ? existingNameKeys.Value!.Count(k => !targetNameKeys.Contains(k))
            : 0;

        var result = new DutyMemberImportResult();
        var memberIds = new Dictionary<string, long>(StringComparer.Ordinal);
        var effectiveFrom = (options?.EffectiveDate ?? parse.AnchorDate ?? DateTime.Today).Date;
        var batchName = string.IsNullOrWhiteSpace(options?.BatchName)
            ? $"{effectiveFrom:yyyy-MM-dd} 新规范名单"
            : options!.BatchName.Trim();
        var importedBy = string.IsNullOrWhiteSpace(options?.Operator) ? "本机操作" : options!.Operator.Trim();
        var sourceFileName = Path.GetFileName(filePath);
        string sourceFileHash;
        await using (var hashStream = File.OpenRead(filePath))
            sourceFileHash = Convert.ToHexString(await global::System.Security.Cryptography.SHA256.HashDataAsync(hashStream, ct)).ToLowerInvariant();

        await using var tx = await _dbService.BeginTransactionScopeAsync(ct);
        try
        {
            // 1. 成员：新增 / 已有仅按文件同步电话（不改启停、不动旧分组归属以保留历史兼容）
            foreach (var name in filePhones.Keys)
            {
                filePhones.TryGetValue(name, out var filePhone);
                var phone = filePhone ?? string.Empty;
                if (existingByName.TryGetValue(name, out var existing))
                {
                    memberIds[name] = existing.Id;
                    if (!string.IsNullOrWhiteSpace(phone) &&
                        !string.Equals(existing.Phone ?? string.Empty, phone, StringComparison.Ordinal))
                    {
                        var updatePhone = await _dbService.ExecuteNonQueryAsync(
                            "UPDATE nc_duty_members SET phone = $2, updated_at = NOW() WHERE id = $1",
                            ct, existing.Id, phone);
                        if (updatePhone.IsFailure)
                            throw new BusinessException(updatePhone.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, updatePhone.Message ?? "同步成员电话失败");
                    }
                    result.UpdateCount++;
                }
                else
                {
                    var insert = await _dbService.ExecuteScalarAsync<long>(@"
                        INSERT INTO nc_duty_members (name, phone, is_active, sort_order, remark, created_at, updated_at)
                        VALUES ($1, $2, TRUE, COALESCE((SELECT MAX(sort_order) + 1 FROM nc_duty_members), 0), '', NOW(), NOW())
                        RETURNING id", ct, name, phone);
                    if (insert.IsFailure)
                        throw new BusinessException(insert.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, insert.Message ?? "新增成员失败");
                    memberIds[name] = insert.Value;
                    result.NewCount++;
                }
            }

            // 2. 轮转线名单：6 份名单展开到对应轮转线后整体替换（旧 nc_duty_member_groups 保持不动）
            foreach (var roster in parse.Rosters)
            {
                var group = roster.GroupCode;
                var dateTypes = DutyConstants.LineScopes.DateTypesFor(roster.ScopeCode);
                var ordered = roster.Entries.OrderBy(e => e.Seq).ToList();
                foreach (var dateType in dateTypes)
                {
                    var del = await _dbService.ExecuteNonQueryAsync(
                        "DELETE FROM nc_duty_line_rosters WHERE group_code = $1 AND date_type = $2", ct, group, dateType);
                    if (del.IsFailure)
                        throw new BusinessException(del.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, del.Message ?? "清空轮转线名单失败");
                    if (ordered.Count == 0) continue;
                    // 多行 VALUES 批写（created_at 走表默认值 NOW()）
                    var (values, args) = MultiRowValuesBuilder.Build(
                        ordered.Count, 4,
                        i => new object?[] { group, dateType, memberIds[ordered[i].Name], ordered[i].Seq },
                        o => $"(${o}, ${o + 1}, ${o + 2}, ${o + 3})");
                    var ins = await _dbService.ExecuteNonQueryAsync(
                        "INSERT INTO nc_duty_line_rosters (group_code, date_type, member_id, sort_order) VALUES " + values,
                        ct, args);
                    if (ins.IsFailure)
                        throw new BusinessException(ins.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, ins.Message ?? "写入轮转线名单失败");
                }
            }
            result.RemoveCount = removeCount;

            // 2.5 归档名单批次：同生效日期生成修订版本，旧版保留快照（不删除）；固化批次轮转线快照
            var revResult = await _dbService.ExecuteScalarAsync<long>(
                "SELECT COALESCE(MAX(revision_no), 0) FROM nc_duty_roster_batches WHERE effective_from = $1",
                ct, effectiveFrom);
            var revisionNo = (int)(revResult.IsSuccess ? revResult.Value : 0) + 1;
            var supersedesResult = await _dbService.QuerySingleAsync<long?>(
                "SELECT id FROM nc_duty_roster_batches WHERE effective_from = $1 AND status <> $2 ORDER BY revision_no DESC, id DESC LIMIT 1",
                ct, effectiveFrom, DutyConstants.BatchStatuses.SUPERSEDED);
            var supersedesId = supersedesResult.IsSuccess ? supersedesResult.Value : null;

            var laterCountResult = await _dbService.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM nc_duty_roster_batches WHERE effective_from > $1", ct, effectiveFrom);
            var hasLaterBatch = laterCountResult.IsSuccess && laterCountResult.Value > 0;
            var newStatus = hasLaterBatch ? DutyConstants.BatchStatuses.HISTORICAL : DutyConstants.BatchStatuses.CURRENT;

            var supersedeSame = await _dbService.ExecuteNonQueryAsync(
                "UPDATE nc_duty_roster_batches SET status = $2 WHERE effective_from = $1 AND status <> $2",
                ct, effectiveFrom, DutyConstants.BatchStatuses.SUPERSEDED);
            if (supersedeSame.IsFailure)
                throw new BusinessException(supersedeSame.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, supersedeSame.Message ?? "更新批次替代状态失败");
            if (!hasLaterBatch)
            {
                var historicalOlder = await _dbService.ExecuteNonQueryAsync(
                    "UPDATE nc_duty_roster_batches SET status = $2 WHERE effective_from < $1 AND status = $3",
                    ct, effectiveFrom, DutyConstants.BatchStatuses.HISTORICAL, DutyConstants.BatchStatuses.CURRENT);
                if (historicalOlder.IsFailure)
                    throw new BusinessException(historicalOlder.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, historicalOlder.Message ?? "更新旧批次状态失败");
            }

            var batchNo = $"B{effectiveFrom:yyyyMMdd}-{revisionNo:00}";
            var batchRemark = $"来源文件 {sourceFileName}；生效 {effectiveFrom:yyyy-MM-dd}；名单 {parse.Rosters.Sum(r => r.MemberCount)} 人次";
            var insertBatch = await _dbService.ExecuteScalarAsync<long>(@"
                INSERT INTO nc_duty_roster_batches
                    (batch_no, batch_name, rule_version, effective_from, anchor_date, revision_no, supersedes_id,
                     status, imported_at, imported_by, source_file_name, source_file_hash, remark, created_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, NOW(), $9, $10, $11, $12, NOW())
                RETURNING id", ct,
                batchNo, batchName, DutyConstants.RuleVersions.NEW_2027, effectiveFrom, parse.AnchorDate,
                revisionNo, supersedesId, newStatus, importedBy, sourceFileName, sourceFileHash, batchRemark);
            if (insertBatch.IsFailure)
                throw new BusinessException(insertBatch.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, insertBatch.Message ?? "写入名单批次失败");
            var batchId = insertBatch.Value;

            foreach (var roster in parse.Rosters)
            {
                var group = roster.GroupCode;
                var ordered = roster.Entries.OrderBy(e => e.Seq).ToList();
                foreach (var dateType in DutyConstants.LineScopes.DateTypesFor(roster.ScopeCode))
                {
                    if (ordered.Count == 0) continue;
                    var (snapValues, snapArgs) = MultiRowValuesBuilder.Build(
                        ordered.Count, 6,
                        i => new object?[] { batchId, group, dateType, memberIds[ordered[i].Name], ordered[i].Name, ordered[i].Seq },
                        o => $"(${o}, ${o + 1}, ${o + 2}, ${o + 3}, ${o + 4}, ${o + 5})");
                    var snapIns = await _dbService.ExecuteNonQueryAsync(@"
                        INSERT INTO nc_duty_batch_line_rosters
                            (batch_id, group_code, date_type, member_id, member_name, sort_order)
                        VALUES " + snapValues, ct, snapArgs);
                    if (snapIns.IsFailure)
                        throw new BusinessException(snapIns.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, snapIns.Message ?? "写入批次名单快照失败");
                }
            }
            await RefreshBatchEffectiveToAsync(ct);
            var importLog = await InsertImportOperationAsync(
                batchId, "IMPORT", importedBy, sourceFileName, effectiveFrom, parse.AnchorDate,
                $"导入 6 份名单：新增 {result.NewCount} 人，已有 {result.UpdateCount} 人（批次 {batchNo}）", ct);
            if (importLog.IsFailure)
                throw new BusinessException(importLog.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, importLog.Message ?? "写入导入日志失败");

            result.RosterBatchId = batchId;
            result.RosterBatchNo = batchNo;
            result.RosterBatchName = batchName;

            // 3. 轮转设置：起始日期 + 各线当前序列（完整 10 条有效轮转线）
            if (parse.AnchorDate.HasValue)
            {
                var anchorDate = parse.AnchorDate.Value;
                foreach (var group in DutyConstants.Groups.DisplayOrder)
                {
                    foreach (var dateType in new[] { DutyConstants.DateTypes.WORKDAY, DutyConstants.DateTypes.RESTDAY, DutyConstants.DateTypes.HOLIDAY })
                    {
                        long? lastMemberId = null;
                        var lineKey = (group, dateType);
                        if (parse.CurrentSeqByLine.TryGetValue(lineKey, out var currentName))
                        {
                            var entries = GetSortingLineEntries(parse.Rosters, group, dateType);
                            var idx = entries?.FindIndex(e => e.Name == currentName) ?? -1;
                            if (idx > 0)
                            {
                                var prevName = entries![idx - 1].Name;
                                lastMemberId = await ResolveMemberIdByNameAsync(prevName, memberIds, ct);
                            }
                        }

                        var upsert = await _dbService.ExecuteNonQueryAsync(@"
                            INSERT INTO nc_duty_rotation_state (group_code, date_type, last_member_id, updated_at)
                            VALUES ($1, $2, $3, NOW())
                            ON CONFLICT (group_code, date_type)
                            DO UPDATE SET last_member_id = EXCLUDED.last_member_id, updated_at = NOW()",
                            ct, group, dateType, lastMemberId);
                        if (upsert.IsFailure)
                            throw new BusinessException(upsert.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, upsert.Message ?? "设置轮转游标失败");
                    }
                }

                var anchorResult = await _dbService.ExecuteNonQueryAsync(@"
                    INSERT INTO nc_duty_settings (setting_key, setting_value, remark, updated_at)
                    VALUES ($1, $2, NOW(), NOW())
                    ON CONFLICT (setting_key)
                    DO UPDATE SET setting_value = EXCLUDED.setting_value, updated_at = NOW()",
                    ct, DutyConstants.SettingKeys.IMPORT_ANCHOR_DATE, anchorDate.ToString("yyyy-MM-dd"));
                if (anchorResult.IsFailure)
                    throw new BusinessException(anchorResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, anchorResult.Message ?? "写入轮转锚点失败");

                foreach (var group in DutyConstants.Groups.DisplayOrder)
                {
                    foreach (var dateType in new[] { DutyConstants.DateTypes.WORKDAY, DutyConstants.DateTypes.RESTDAY, DutyConstants.DateTypes.HOLIDAY })
                    {
                        long? anchorLast = null;
                        var lineKey = (group, dateType);
                        if (parse.CurrentSeqByLine.TryGetValue(lineKey, out var currentName))
                        {
                            var entries = GetSortingLineEntries(parse.Rosters, group, dateType);
                            var idx = entries?.FindIndex(e => e.Name == currentName) ?? -1;
                            if (idx > 0)
                            {
                                var prevName = entries![idx - 1].Name;
                                anchorLast = await ResolveMemberIdByNameAsync(prevName, memberIds, ct);
                            }
                        }

                        var key = DutyConstants.SettingKeys.AnchorStartKey(group, dateType);
                        var anchorStart = await _dbService.ExecuteNonQueryAsync(@"
                            INSERT INTO nc_duty_settings (setting_key, setting_value, remark, updated_at)
                            VALUES ($1, $2, $3, NOW())
                            ON CONFLICT (setting_key)
                            DO UPDATE SET setting_value = EXCLUDED.setting_value, updated_at = NOW()",
                            ct, key, anchorLast?.ToString() ?? string.Empty,
                            $"锚点月校准起点（2027新规范）：{group}/{dateType}");
                        if (anchorStart.IsFailure)
                            throw new BusinessException(anchorStart.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, anchorStart.Message ?? "写入锚点校准起点失败");
                    }
                }
                result.AnchorDate = anchorDate;
            }

            await tx.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            LogException(ex, "批量导入值班成员名单（排序 6 名单）");
            return Result.FromException<DutyMemberImportResult>(ex);
        }

        result.Success = true;
        result.Message = result.SummaryText;
        Logger.LogBusiness("批量导入值班成员名单（排序 6 名单）",
            ("File", Path.GetFileName(filePath)),
            ("New", result.NewCount),
            ("Updated", result.UpdateCount),
            ("RemovedLineAssignments", result.RemoveCount),
            ("Anchor", result.AnchorDate?.ToString("yyyy-MM-dd") ?? "none"));
        return Result.Success(result);
    }

    private async Task<long> ResolveMemberIdByNameAsync(
        string name, Dictionary<string, long> memberIds, CancellationToken ct)
    {
        if (memberIds.TryGetValue(name, out var id)) return id;
        var lookup = await _dbService.ExecuteScalarAsync<long>(
            "SELECT id FROM nc_duty_members WHERE name = $1 LIMIT 1", ct, name);
        if (!lookup.IsSuccess || lookup.Value <= 0)
            throw new BusinessException(ErrorCodes.DUTY_MEMBER_NOT_FOUND, $"未找到成员「{name}」");
        return lookup.Value;
    }

    private static List<DutyRosterEntry>? GetSortingLineEntries(
        List<DutyGroupRoster> rosters, string groupCode, string dateType)
    {
        var scope = DutyConstants.LineScopes.ForLine(groupCode, dateType);
        if (string.IsNullOrEmpty(scope)) return null;
        return rosters.FirstOrDefault(r => r.ScopeCode == scope)?.Entries.OrderBy(e => e.Seq).ToList();
    }

    private async Task<Result<HashSet<(string Group, string DateType, long MemberId)>>> LoadLineRosterKeysAsync(CancellationToken ct)
    {
        var result = await _dbService.QueryAsync<DutyLineRosterAssignment>(
            "SELECT group_code, date_type, member_id FROM nc_duty_line_rosters", ct);
        if (!result.IsSuccess)
            return Result.Failure<HashSet<(string, string, long)>>(result.ErrorCode!, result.Message!);
        return Result.Success((result.Value ?? new List<DutyLineRosterAssignment>())
            .Select(r => (r.GroupCode, r.DateType, r.MemberId)).ToHashSet());
    }

    private async Task<Result<HashSet<(string Group, string DateType, string Name)>>> LoadLineRosterNameKeysAsync(CancellationToken ct)
    {
        var result = await _dbService.QueryAsync<DutyLineRosterNameRow>(@"
            SELECT r.group_code, r.date_type, m.name
            FROM nc_duty_line_rosters r
            JOIN nc_duty_members m ON m.id = r.member_id", ct);
        if (!result.IsSuccess)
            return Result.Failure<HashSet<(string, string, string)>>(result.ErrorCode!, result.Message!);
        return Result.Success((result.Value ?? new List<DutyLineRosterNameRow>())
            .Select(r => (r.GroupCode, r.DateType, r.Name)).ToHashSet());
    }

    private static HashSet<(string Group, string DateType, long MemberId)> BuildTargetLineKeys(
        List<DutyGroupRoster> rosters, Dictionary<string, DutyMemberView> existingByName)
    {
        var set = new HashSet<(string, string, long)>();
        foreach (var roster in rosters)
        {
            if (!DutyConstants.LineScopes.IsValid(roster.ScopeCode)) continue;
            var group = roster.GroupCode;
            foreach (var dateType in DutyConstants.LineScopes.DateTypesFor(roster.ScopeCode))
            {
                foreach (var entry in roster.Entries)
                {
                    if (existingByName.TryGetValue(entry.Name, out var member))
                        set.Add((group, dateType, member.Id));
                }
            }
        }
        return set;
    }

    private static HashSet<(string Group, string DateType, string Name)> BuildTargetLineNameKeys(List<DutyGroupRoster> rosters)
    {
        var set = new HashSet<(string, string, string)>();
        foreach (var roster in rosters)
        {
            if (!DutyConstants.LineScopes.IsValid(roster.ScopeCode)) continue;
            foreach (var dateType in DutyConstants.LineScopes.DateTypesFor(roster.ScopeCode))
                foreach (var entry in roster.Entries)
                    set.Add((roster.GroupCode, dateType, entry.Name));
        }
        return set;
    }

    private sealed class DutyLineRosterNameRow
    {
        public string GroupCode { get; set; } = string.Empty;
        public string DateType { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    #endregion
}
