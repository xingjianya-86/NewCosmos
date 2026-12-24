using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using OfficeOpenXml;
using System.Globalization;

namespace NewCosmos.Helpers;

/// <summary>排序格式（6 份名单）解析结果：名单、校验错误、可选轮转设置</summary>
public sealed class DutySortingParseResult
{
    /// <summary>是否识别为新 6 名单（排序）格式</summary>
    public bool IsNewFormat { get; set; }
    public List<DutyGroupRoster> Rosters { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public DateTime? AnchorDate { get; set; }
    /// <summary>各轮转线当前序列（下个值班的人）：(组编码, 日期类型) → 姓名</summary>
    public Dictionary<(string Group, string DateType), string> CurrentSeqByLine { get; set; } = new();

    /// <summary>按 (组, 日期类型) 展开的可轮转名单（新格式由 6 份名单映射到 10 条线）</summary>
    public Dictionary<(string Group, string DateType), List<DutyRosterEntry>> GetEntriesByLine()
    {
        var map = new Dictionary<(string Group, string DateType), List<DutyRosterEntry>>();
        foreach (var roster in Rosters)
        {
            if (string.IsNullOrEmpty(roster.ScopeCode) || !DutyConstants.LineScopes.IsValid(roster.ScopeCode)) continue;
            var group = DutyConstants.LineScopes.GroupCode(roster.ScopeCode);
            foreach (var dateType in DutyConstants.LineScopes.DateTypesFor(roster.ScopeCode))
                map[(group, dateType)] = roster.Entries.OrderBy(e => e.Seq).ToList();
        }
        return map;
    }
}

/// <summary>
/// 2027 新规范「排序」工作簿解析器（6 份名单：带班领导 / 工作日及周末白班 / 工作日及周末夜班 /
/// 节假日 24 小时 / 节假日白班 / 节假日夜班）+ 可选「轮转设置」工作表。
/// 同时供导入服务与单元测试使用；旧 4 组 8 列格式不在此解析（由导入服务旧路径处理）。
/// </summary>
public static class DutyRosterSortingParser
{
    private static readonly string[] ScopeColumnOrder =
    {
        DutyConstants.LineScopes.LEADER,
        DutyConstants.LineScopes.FEMALE_REGULAR,
        DutyConstants.LineScopes.MALE_REGULAR,
        DutyConstants.LineScopes.MIDDLE_HOLIDAY,
        DutyConstants.LineScopes.FEMALE_HOLIDAY,
        DutyConstants.LineScopes.MALE_HOLIDAY,
    };

    private static readonly Dictionary<string, string> DateTypeHeaders = new()
    {
        [DutyConstants.DateTypes.DisplayName(DutyConstants.DateTypes.WORKDAY) + "序列"] = DutyConstants.DateTypes.WORKDAY,
        [DutyConstants.DateTypes.DisplayName(DutyConstants.DateTypes.RESTDAY) + "序列"] = DutyConstants.DateTypes.RESTDAY,
        [DutyConstants.DateTypes.DisplayName(DutyConstants.DateTypes.HOLIDAY) + "序列"] = DutyConstants.DateTypes.HOLIDAY,
    };

    public static DutySortingParseResult Parse(string filePath)
    {
        var result = new DutySortingParseResult();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            result.Errors.Add("导入文件不存在");
            return result;
        }
        if (!filePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            return result; // 旧 .xls 走旧格式解析

        try
        {
            ExcelPackage.License.SetNonCommercialOrganization("民政社会救助管理系统");
            using var package = new ExcelPackage(new FileInfo(filePath));

            ExcelWorksheet? sheet = null;
            var headerRow = 0;
            foreach (var ws in package.Workbook.Worksheets)
            {
                var found = FindHeaderRow(ws);
                if (found > 0)
                {
                    sheet = ws;
                    headerRow = found;
                    break;
                }
            }
            if (sheet == null)
                return result; // 未识别为新格式（可能是旧格式）

            result.IsNewFormat = true;
            var pairColumns = new List<(int NameCol, int PhoneCol)>();
            for (var col = 1; col <= sheet.Dimension.End.Column; col++)
            {
                var header = sheet.Cells[headerRow, col].Text?.Trim() ?? string.Empty;
                var next = col < sheet.Dimension.End.Column ? sheet.Cells[headerRow, col + 1].Text?.Trim() ?? string.Empty : string.Empty;
                if (header == "姓名" && next == "手机号")
                {
                    pairColumns.Add((col, col + 1));
                    col++;
                }
            }
            if (pairColumns.Count != ScopeColumnOrder.Length)
            {
                result.Errors.Add($"排序表表头应包含 6 组「姓名 + 手机号」列（顺序：{string.Join(" / ", ScopeColumnOrder.Select(DutyConstants.LineScopes.DisplayName))}），实际识别到 {pairColumns.Count} 组");
                return result;
            }

            for (var i = 0; i < ScopeColumnOrder.Length; i++)
            {
                var scope = ScopeColumnOrder[i];
                var (nameCol, phoneCol) = pairColumns[i];
                var roster = new DutyGroupRoster
                {
                    ScopeCode = scope,
                    GroupCode = DutyConstants.LineScopes.GroupCode(scope)
                };
                var seenNames = new HashSet<string>(StringComparer.Ordinal);
                var seq = 0;
                for (var row = headerRow + 1; row <= sheet.Dimension.End.Row; row++)
                {
                    var name = sheet.Cells[row, nameCol].Text?.Trim() ?? string.Empty;
                    var phone = ReadPhone(sheet.Cells[row, phoneCol]);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        if (!string.IsNullOrWhiteSpace(phone))
                            result.Errors.Add($"「{DutyConstants.LineScopes.DisplayName(scope)}」第 {row} 行：有手机号但姓名为空");
                        continue;
                    }
                    if (name.Length > 50)
                    {
                        result.Errors.Add($"「{DutyConstants.LineScopes.DisplayName(scope)}」第 {row} 行：姓名超长（上限 50 字）");
                        continue;
                    }
                    if (!seenNames.Add(name))
                    {
                        result.Errors.Add($"「{DutyConstants.LineScopes.DisplayName(scope)}」第 {row} 行：姓名「{name}」在同一名单内重复");
                        continue;
                    }
                    seq++;
                    roster.Entries.Add(new DutyRosterEntry { Seq = seq, Name = name, Phone = phone });
                }
                result.Rosters.Add(roster);
            }

            // 可选「轮转设置」工作表（起始日期 + 各轮转线当前序列）
            var settings = package.Workbook.Worksheets.FirstOrDefault(w => w.Name == "轮转设置")
                           ?? package.Workbook.Worksheets.Skip(1).FirstOrDefault(w =>
                               string.Equals((w.Cells[1, 1].Text ?? string.Empty).Trim(), "起始日期", StringComparison.Ordinal));
            if (settings != null)
                ParseRotationSettingsSheet(settings, result);

            return result;
        }
        catch (Exception ex)
        {
            result.IsNewFormat = true;
            result.Errors.Add($"解析排序表失败：{ex.Message}");
            return result;
        }
    }

    /// <summary>寻找含 ≥6 组「姓名 + 手机号」的表头行；找不到返回 0</summary>
    private static int FindHeaderRow(ExcelWorksheet ws)
    {
        var maxRow = Math.Min(ws.Dimension?.End.Row ?? 0, 12);
        var maxCol = ws.Dimension?.End.Column ?? 0;
        for (var row = 1; row <= maxRow; row++)
        {
            var pairs = 0;
            for (var col = 1; col < maxCol; col++)
            {
                if ((ws.Cells[row, col].Text ?? string.Empty).Trim() == "姓名" &&
                    (ws.Cells[row, col + 1].Text ?? string.Empty).Trim() == "手机号")
                {
                    pairs++;
                    col++;
                }
            }
            if (pairs >= 6) return row;
        }
        return 0;
    }

    private static string ReadPhone(ExcelRange cell)
    {
        var value = cell.Value;
        if (value == null) return string.Empty;
        var text = value switch
        {
            double d => ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture),
            float f => ((long)Math.Round(f)).ToString(CultureInfo.InvariantCulture),
            decimal m => ((long)Math.Round(m)).ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            int n => n.ToString(CultureInfo.InvariantCulture),
            _ => (cell.Text ?? string.Empty).Trim()
        };
        return text.Replace(" ", string.Empty).Replace("-", string.Empty).Trim();
    }

    private static void ParseRotationSettingsSheet(ExcelWorksheet sheet, DutySortingParseResult result)
    {
        var lineColumns = new Dictionary<int, string>();
        var lastRow = sheet.Dimension?.End.Row ?? 0;
        var lastCol = sheet.Dimension?.End.Column ?? 0;
        for (var row = 1; row <= lastRow; row++)
        {
            var key = (sheet.Cells[row, 1].Text ?? string.Empty).Trim();
            if (key == "起始日期")
            {
                var value = (sheet.Cells[row, 2].Text ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(value) && !DateTime.TryParse(value, out _))
                {
                    result.Errors.Add($"轮转设置：起始日期无效「{value}」（格式：yyyy-MM-dd）");
                }
                else if (!string.IsNullOrWhiteSpace(value))
                {
                    result.AnchorDate = DateTime.Parse(value).Date;
                }
                continue;
            }
            if (key == "组名")
            {
                lineColumns.Clear();
                for (var col = 2; col <= lastCol; col++)
                {
                    var header = (sheet.Cells[row, col].Text ?? string.Empty).Trim();
                    if (DateTypeHeaders.TryGetValue(header, out var dateType))
                        lineColumns[col] = dateType;
                }
                continue;
            }

            var groupCode = DutyConstants.Groups.DisplayOrder.FirstOrDefault(g =>
                string.Equals(DutyConstants.Groups.DisplayName(g), key, StringComparison.Ordinal));
            if (groupCode == null) continue;
            foreach (var (col, dateType) in lineColumns)
            {
                var value = (sheet.Cells[row, col].Text ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(value))
                    result.CurrentSeqByLine[(groupCode, dateType)] = value;
            }
        }
    }
}
