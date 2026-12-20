using NewCosmos.Services.Utilities;
using Xunit;

namespace NewCosmos.Tests.Helpers;

/// <summary>
/// B/A 线相邻月份周期连续性回归锁：
/// 周期终点遇周末/法定节假日提前后，下月起点必须紧接上月实际终点 + 1 天，不能留下日期空缺。
/// </summary>
public class BusinessTimelineContinuityTests
{
    private sealed class FakeHolidayService : IHolidayService
    {
        public HashSet<DateOnly> LegalHolidays { get; } = new();
        public HashSet<DateOnly> MakeupWorkdays { get; } = new();

        public bool IsHoliday(DateTime date)
            => IsLegalHoliday(date)
               || (IsWeekend(date) && !MakeupWorkdays.Contains(DateOnly.FromDateTime(date)));

        public bool IsWorkDay(DateTime date) => !IsHoliday(date);

        public DateTime GetNextWorkDay(DateTime date)
        {
            var next = date.AddDays(1);
            while (!IsWorkDay(next)) next = next.AddDays(1);
            return next;
        }

        public DateTime GetPreviousWorkDay(DateTime date)
        {
            var prev = date.AddDays(-1);
            while (!IsWorkDay(prev)) prev = prev.AddDays(-1);
            return prev;
        }

        public bool IsWeekend(DateTime date)
            => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

        public bool IsLegalHoliday(DateTime date)
            => LegalHolidays.Contains(DateOnly.FromDateTime(date));

        public bool IsMakeupWorkday(DateTime date)
            => MakeupWorkdays.Contains(DateOnly.FromDateTime(date));

        public void ReplaceSnapshot(
            IReadOnlyCollection<DateOnly> legalHolidays,
            IReadOnlyCollection<DateOnly> makeupWorkdays,
            IReadOnlyDictionary<DateOnly, string>? legalHolidayNames = null)
        {
            LegalHolidays.Clear();
            foreach (var d in legalHolidays) LegalHolidays.Add(d);
            MakeupWorkdays.Clear();
            foreach (var d in makeupWorkdays) MakeupWorkdays.Add(d);
        }

        public string? GetLegalHolidayName(DateTime date) => null;

        public bool IsUsingFallbackSnapshot => false;
    }

    [Fact]
    public void B线_结算日遇周末_周期完整覆盖至结算日()
    {
        var holiday = new FakeHolidayService();

        var dec = BusinessTimelineService.CalculateBLineCore(2026, 12, 20, holiday);
        var jan = BusinessTimelineService.CalculateBLineCore(2027, 1, 20, holiday);

        // 2026-12-20 周日：周末不提前，12 月周期终点仍为 12-20。
        Assert.Equal(new DateTime(2026, 11, 21), dec.CycleStartDate);
        Assert.Equal(new DateTime(2026, 12, 20), dec.CycleEndDate);
        // 2027-01 起点紧接 12-20 的次日。
        Assert.Equal(new DateTime(2026, 12, 21), jan.CycleStartDate);
        Assert.Equal(new DateTime(2027, 1, 20), jan.CycleEndDate);

        // 赵生业 stop_date=2026-12-19：属于 12 月周期，完整覆盖。
        var stopDate = new DateTime(2026, 12, 19);
        Assert.True(stopDate >= dec.CycleStartDate && stopDate <= dec.CycleEndDate);
        Assert.False(stopDate >= jan.CycleStartDate && stopDate <= jan.CycleEndDate);
    }

    [Fact]
    public void B线_相邻月份严格首尾相接_无空缺无重叠()
    {
        var holiday = new FakeHolidayService();

        for (var year = 2026; year <= 2027; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                var current = BusinessTimelineService.CalculateBLineCore(year, month, 20, holiday);
                var nextMonth = month == 12 ? 1 : month + 1;
                var nextYear = month == 12 ? year + 1 : year;
                var next = BusinessTimelineService.CalculateBLineCore(nextYear, nextMonth, 20, holiday);

                Assert.Equal(current.CycleEndDate.AddDays(1), next.CycleStartDate);
                Assert.True(current.CycleStartDate <= current.CycleEndDate);
            }
        }
    }

    [Fact]
    public void B线_法定节假日提前后下月起点紧接实际终点()
    {
        var holiday = new FakeHolidayService();
        holiday.LegalHolidays.Add(new DateOnly(2026, 12, 17));

        var dec = BusinessTimelineService.CalculateBLineCore(2026, 12, 20, holiday);
        var jan = BusinessTimelineService.CalculateBLineCore(2027, 1, 20, holiday);

        Assert.True(dec.IsHolidayAffected);
        Assert.Equal(new DateTime(2026, 12, 15), dec.CycleEndDate);
        Assert.Equal(new DateTime(2026, 12, 16), jan.CycleStartDate);
    }

    [Fact]
    public void A线_结算日遇周末_相邻周期连续()
    {
        var holiday = new FakeHolidayService();

        var jan = BusinessTimelineService.CalculateALineCore(2027, 1, holiday);
        var feb = BusinessTimelineService.CalculateALineCore(2027, 2, holiday);

        // 2027-01-10 周日 → 1 月终点提前到 1-08（周五）；2 月起点紧接 1-09。
        Assert.Equal(new DateTime(2027, 1, 8), jan.CycleEndDate);
        Assert.Equal(new DateTime(2027, 1, 9), feb.CycleStartDate);
        Assert.Equal(jan.CycleEndDate.AddDays(1), feb.CycleStartDate);
    }

    [Fact]
    public void A线_相邻月份严格首尾相接_无空缺无重叠()
    {
        var holiday = new FakeHolidayService();

        for (var year = 2026; year <= 2027; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                var current = BusinessTimelineService.CalculateALineCore(year, month, holiday);
                var nextMonth = month == 12 ? 1 : month + 1;
                var nextYear = month == 12 ? year + 1 : year;
                var next = BusinessTimelineService.CalculateALineCore(nextYear, nextMonth, holiday);

                Assert.Equal(current.CycleEndDate.AddDays(1), next.CycleStartDate);
                Assert.True(current.CycleStartDate <= current.CycleEndDate);
            }
        }
    }
}
