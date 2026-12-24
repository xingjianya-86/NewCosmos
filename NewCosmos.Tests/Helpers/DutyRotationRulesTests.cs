using NewCosmos.Constants;
using NewCosmos.Helpers;
using OfficeOpenXml;
using Xunit;

namespace NewCosmos.Tests.Helpers;

public class DutyRotationRulesTests
{
    [Fact]
    public void EffectiveDate_Boundary_Is20270101()
    {
        Assert.False(DutyRotationPolicy.IsNewRule(new DateTime(2026, 12, 31)));
        Assert.True(DutyRotationPolicy.IsNewRule(new DateTime(2027, 1, 1)));
        Assert.True(DutyRotationPolicy.IsNewRule(new DateTime(2027, 2, 5)));
    }

    [Fact]
    public void MiddleSkipRule_OnlyAppliesToOldRuleHolidayNonMiddleGroup()
    {
        Assert.True(DutyRotationPolicy.ShouldSkipMiddleCandidate(new DateTime(2026, 10, 1), DutyConstants.DateTypes.HOLIDAY, DutyConstants.Groups.MALE));
        Assert.True(DutyRotationPolicy.ShouldSkipMiddleCandidate(new DateTime(2026, 10, 1), DutyConstants.DateTypes.HOLIDAY, DutyConstants.Groups.FEMALE));
        Assert.False(DutyRotationPolicy.ShouldSkipMiddleCandidate(new DateTime(2026, 10, 1), DutyConstants.DateTypes.HOLIDAY, DutyConstants.Groups.MIDDLE));
        Assert.False(DutyRotationPolicy.ShouldSkipMiddleCandidate(new DateTime(2026, 10, 1), DutyConstants.DateTypes.WORKDAY, DutyConstants.Groups.MALE));
        // 2027-01-01 起：节假日不再跳过中层成员
        Assert.False(DutyRotationPolicy.ShouldSkipMiddleCandidate(new DateTime(2027, 1, 1), DutyConstants.DateTypes.HOLIDAY, DutyConstants.Groups.MALE));
        Assert.False(DutyRotationPolicy.ShouldSkipMiddleCandidate(new DateTime(2027, 2, 5), DutyConstants.DateTypes.HOLIDAY, DutyConstants.Groups.FEMALE));
    }

    [Fact]
    public void SameDayConflict_MiddleNominalDuty_ExemptOnlyFrom2027()
    {
        // 旧规则：全部组都占用同日冲突名额
        Assert.True(DutyRotationPolicy.OccupiesSameDaySlot(new DateTime(2026, 12, 31), DutyConstants.Groups.MIDDLE));
        Assert.True(DutyRotationPolicy.OccupiesSameDaySlot(new DateTime(2026, 12, 31), DutyConstants.Groups.LEADER));
        // 新规范：仅中层挂名不占用，其他实际班组仍互斥
        Assert.False(DutyRotationPolicy.OccupiesSameDaySlot(new DateTime(2027, 1, 1), DutyConstants.Groups.MIDDLE));
        Assert.True(DutyRotationPolicy.OccupiesSameDaySlot(new DateTime(2027, 1, 1), DutyConstants.Groups.LEADER));
        Assert.True(DutyRotationPolicy.OccupiesSameDaySlot(new DateTime(2027, 1, 1), DutyConstants.Groups.MALE));
        Assert.True(DutyRotationPolicy.OccupiesSameDaySlot(new DateTime(2027, 1, 1), DutyConstants.Groups.FEMALE));
    }

    [Fact]
    public void PreviousFactBoundary_NewRuleMonthIgnoresOldFacts()
    {
        // 2027-01 目标月：不接续 2026-12 旧规则班次
        Assert.False(DutyRotationPolicy.IsPreviousFactAllowed(new DateTime(2027, 1, 1), new DateTime(2026, 12, 31)));
        Assert.True(DutyRotationPolicy.IsPreviousFactAllowed(new DateTime(2027, 1, 1), new DateTime(2027, 1, 1)));
        // 2027-02 目标月：可接续 2027-01 新规范班次
        Assert.True(DutyRotationPolicy.IsPreviousFactAllowed(new DateTime(2027, 2, 1), new DateTime(2027, 1, 31)));
        Assert.False(DutyRotationPolicy.IsPreviousFactAllowed(new DateTime(2027, 2, 1), new DateTime(2026, 12, 31)));
        // 旧目标月：历史全部可接续
        Assert.True(DutyRotationPolicy.IsPreviousFactAllowed(new DateTime(2026, 12, 1), new DateTime(2026, 11, 30)));
    }

    [Fact]
    public void LineScopes_MapSixListsToTenRotationLines()
    {
        Assert.Equal(new[] { DutyConstants.Groups.LEADER, DutyConstants.Groups.MIDDLE, DutyConstants.Groups.MALE, DutyConstants.Groups.FEMALE }, DutyConstants.Groups.DisplayOrder);

        // 六份名单
        Assert.Equal(6, DutyConstants.LineScopes.DisplayOrder.Length);
        Assert.Equal(6, DutyConstants.LineScopes.DisplayOrder.Distinct().Count());
        foreach (var scope in DutyConstants.LineScopes.DisplayOrder)
            Assert.True(DutyConstants.LineScopes.IsValid(scope));

        // 领导三种日期共用一份名单
        Assert.Equal(DutyConstants.LineScopes.LEADER, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.LEADER, DutyConstants.DateTypes.WORKDAY));
        Assert.Equal(DutyConstants.LineScopes.LEADER, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.LEADER, DutyConstants.DateTypes.RESTDAY));
        Assert.Equal(DutyConstants.LineScopes.LEADER, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.LEADER, DutyConstants.DateTypes.HOLIDAY));

        // 女生组：工作日/休息日共用工作日及周末白班，节假日独立
        Assert.Equal(DutyConstants.LineScopes.FEMALE_REGULAR, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.WORKDAY));
        Assert.Equal(DutyConstants.LineScopes.FEMALE_REGULAR, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.RESTDAY));
        Assert.Equal(DutyConstants.LineScopes.FEMALE_HOLIDAY, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.HOLIDAY));

        // 男生组：工作日/休息日共用工作日及周末夜班，节假日独立
        Assert.Equal(DutyConstants.LineScopes.MALE_REGULAR, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.MALE, DutyConstants.DateTypes.WORKDAY));
        Assert.Equal(DutyConstants.LineScopes.MALE_REGULAR, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.MALE, DutyConstants.DateTypes.RESTDAY));
        Assert.Equal(DutyConstants.LineScopes.MALE_HOLIDAY, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.MALE, DutyConstants.DateTypes.HOLIDAY));

        // 中层仅节假日
        Assert.Equal(DutyConstants.LineScopes.MIDDLE_HOLIDAY, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.MIDDLE, DutyConstants.DateTypes.HOLIDAY));
        Assert.Equal(string.Empty, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.MIDDLE, DutyConstants.DateTypes.WORKDAY));
        Assert.Equal(string.Empty, DutyConstants.LineScopes.ForLine(DutyConstants.Groups.MIDDLE, DutyConstants.DateTypes.RESTDAY));

        // 6 份名单展开为 10 条有效轮转线
        var lines = DutyConstants.LineScopes.DisplayOrder.SelectMany(s =>
            DutyConstants.LineScopes.DateTypesFor(s).Select(dt => (DutyConstants.LineScopes.GroupCode(s), dt))).ToList();
        Assert.Equal(3 + 2 + 2 + 1 + 1 + 1, lines.Count);
        Assert.Equal(10, lines.Distinct().Count());
    }

    [Fact]
    public void SortingParser_ParsesSixListWorkbookAndSettingsSheet()
    {
        var file = Path.Combine(Path.GetTempPath(), $"duty-sorting-test-{Guid.NewGuid():N}.xlsx");
        try
        {
            ExcelPackage.License.SetNonCommercialOrganization("民政社会救助管理系统");
            using (var package = new ExcelPackage())
            {
                var ws = package.Workbook.Worksheets.Add("排序");
                ws.Cells[1, 1].Value = "排序";
                ws.Cells[2, 1].Value = "带班领导";
                ws.Cells[2, 3].Value = "工作日及周末";
                ws.Cells[2, 7].Value = "节假日";
                ws.Cells[2, 1, 2, 2].Merge = true;
                ws.Cells[2, 3, 2, 6].Merge = true;
                ws.Cells[2, 7, 2, 12].Merge = true;
                ws.Cells[3, 1].Value = "24小时";
                ws.Cells[3, 3].Value = "白班";
                ws.Cells[3, 5].Value = "夜班";
                ws.Cells[3, 7].Value = "24小时";
                ws.Cells[3, 9].Value = "白班";
                ws.Cells[3, 11].Value = "夜班";
                for (var p = 0; p < 6; p++)
                {
                    ws.Cells[4, p * 2 + 1].Value = "姓名";
                    ws.Cells[4, p * 2 + 2].Value = "手机号";
                }
                // 6 份名单各 2 人，姓名故意重复以验证跨名单允许、同名单不允许
                var rows = new (string Name, string Phone)[][]
                {
                    new[] { ("领导甲", "13800000001"), ("领导乙", "13800000002") }, // A/B 领导
                    new[] { ("白班甲", "13800000003"), ("白班乙", "13800000004") }, // C/D 工作日及周末白班
                    new[] { ("夜班甲", "13800000005"), ("夜班乙", "13800000006") }, // E/F 工作日及周末夜班
                    new[] { ("中层甲", "13800000007"), ("白班甲", "13800000003") }, // G/H 节假日24h
                    new[] { ("白班甲", "13800000003"), ("白班丙", "13800000008") }, // I/J 节假日白班
                    new[] { ("夜班甲", "13800000005"), ("夜班丙", "13800000009") }, // K/L 节假日夜班
                };
                for (var p = 0; p < 6; p++)
                {
                    for (var r = 0; r < rows[p].Length; r++)
                    {
                        ws.Cells[5 + r, p * 2 + 1].Value = rows[p][r].Name;
                        ws.Cells[5 + r, p * 2 + 2].Value = rows[p][r].Phone;
                    }
                }

                var settings = package.Workbook.Worksheets.Add("轮转设置");
                settings.Cells[1, 1].Value = "起始日期";
                settings.Cells[1, 2].Value = "2027-01-01";
                settings.Cells[5, 1].Value = "组名";
                settings.Cells[5, 2].Value = "工作日序列";
                settings.Cells[5, 3].Value = "休息日序列";
                settings.Cells[5, 4].Value = "法定节假日序列";
                settings.Cells[6, 1].Value = "领导组";
                settings.Cells[6, 2].Value = "领导甲";
                settings.Cells[7, 1].Value = "中层管理组";
                settings.Cells[7, 4].Value = "中层甲";
                settings.Cells[8, 1].Value = "男生组";
                settings.Cells[8, 2].Value = "夜班甲";
                settings.Cells[8, 4].Value = "夜班丙";
                settings.Cells[9, 1].Value = "女生组";
                settings.Cells[9, 3].Value = "白班乙";
                settings.Cells[9, 4].Value = "白班丙";
                package.SaveAs(new FileInfo(file));
            }

            var parsed = DutyRosterSortingParser.Parse(file);
            Assert.True(parsed.IsNewFormat);
            Assert.Empty(parsed.Errors);
            Assert.Equal(6, parsed.Rosters.Count);
            Assert.Equal(new[] { DutyConstants.LineScopes.LEADER, DutyConstants.LineScopes.FEMALE_REGULAR, DutyConstants.LineScopes.MALE_REGULAR, DutyConstants.LineScopes.MIDDLE_HOLIDAY, DutyConstants.LineScopes.FEMALE_HOLIDAY, DutyConstants.LineScopes.MALE_HOLIDAY },
                parsed.Rosters.Select(r => r.ScopeCode).ToArray());
            Assert.Equal("13800000001", parsed.Rosters[0].Entries[0].Phone);
            Assert.Equal(new[] { "白班甲", "白班乙" }, parsed.Rosters[1].Entries.Select(e => e.Name).ToArray());
            Assert.Equal(new[] { "白班甲", "白班丙" }, parsed.Rosters[4].Entries.Select(e => e.Name).ToArray());

            var byLine = parsed.GetEntriesByLine();
            Assert.Equal(10, byLine.Count);
            Assert.Equal(new[] { "白班甲", "白班乙" }, byLine[(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.WORKDAY)].Select(e => e.Name).ToArray());
            Assert.Equal(new[] { "白班甲", "白班乙" }, byLine[(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.RESTDAY)].Select(e => e.Name).ToArray());
            Assert.Equal(new[] { "白班甲", "白班丙" }, byLine[(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.HOLIDAY)].Select(e => e.Name).ToArray());
            Assert.Equal(new[] { "夜班甲", "夜班丙" }, byLine[(DutyConstants.Groups.MALE, DutyConstants.DateTypes.HOLIDAY)].Select(e => e.Name).ToArray());
            Assert.Equal(new[] { "中层甲", "白班甲" }, byLine[(DutyConstants.Groups.MIDDLE, DutyConstants.DateTypes.HOLIDAY)].Select(e => e.Name).ToArray());

            Assert.Equal(new DateTime(2027, 1, 1), parsed.AnchorDate);
            Assert.Equal("领导甲", parsed.CurrentSeqByLine[(DutyConstants.Groups.LEADER, DutyConstants.DateTypes.WORKDAY)]);
            Assert.Equal("夜班丙", parsed.CurrentSeqByLine[(DutyConstants.Groups.MALE, DutyConstants.DateTypes.HOLIDAY)]);
            Assert.Equal("白班丙", parsed.CurrentSeqByLine[(DutyConstants.Groups.FEMALE, DutyConstants.DateTypes.HOLIDAY)]);
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public void SortingParser_RejectsDuplicateNameWithinSameList()
    {
        var file = Path.Combine(Path.GetTempPath(), $"duty-sorting-dup-{Guid.NewGuid():N}.xlsx");
        try
        {
            ExcelPackage.License.SetNonCommercialOrganization("民政社会救助管理系统");
            using (var package = new ExcelPackage())
            {
                var ws = package.Workbook.Worksheets.Add("排序");
                for (var p = 0; p < 6; p++)
                {
                    ws.Cells[4, p * 2 + 1].Value = "姓名";
                    ws.Cells[4, p * 2 + 2].Value = "手机号";
                }
                ws.Cells[5, 1].Value = "张三";
                ws.Cells[6, 1].Value = "张三";
                package.SaveAs(new FileInfo(file));
            }
            var parsed = DutyRosterSortingParser.Parse(file);
            Assert.True(parsed.IsNewFormat);
            Assert.Contains(parsed.Errors, e => e.Contains("重复"));
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public void SortingParser_RealPublishedSortingFile_MatchesExpectedCountsAndOrders()
    {
        const string actualPath = @"D:\Projects\排序.xlsx";
        if (!File.Exists(actualPath)) return;

        var parsed = DutyRosterSortingParser.Parse(actualPath);
        Assert.True(parsed.IsNewFormat);
        Assert.Empty(parsed.Errors);
        Assert.Equal(new[] { 12, 25, 29, 11, 25, 31 }, parsed.Rosters.Select(r => r.MemberCount).ToArray());

        // 关键顺序抽查（与 1 月政务值班表发布稿反推一致）
        Assert.Equal("王鹏", parsed.Rosters[0].Entries[0].Name);
        Assert.Equal("13903632999", parsed.Rosters[0].Entries[0].Phone);
        Assert.Equal("关兴华", parsed.Rosters[1].Entries[0].Name);   // 工作日及周末白班
        Assert.Equal("18604535540", parsed.Rosters[1].Entries[0].Phone); // 文本格式手机号
        Assert.Equal("吴玉宝", parsed.Rosters[2].Entries[0].Name);   // 工作日及周末夜班
        Assert.Equal("刘宏馨", parsed.Rosters[3].Entries[0].Name);   // 节假日 24h 中层
        Assert.Equal("蔺虹", parsed.Rosters[4].Entries[4].Name);     // 节假日白班第 5 人
        Assert.Equal("杨广宏", parsed.Rosters[5].Entries[0].Name);   // 节假日夜班
        Assert.Equal("刘鹏飞", parsed.Rosters[5].Entries.Single(e => e.Name == "刘鹏飞").Name);
    }
}
