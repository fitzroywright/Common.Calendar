namespace Common.Calendar;

public sealed class BusinessCalendarService
{
    public BusinessCalendarSnapshot CreateSnapshot(BusinessCalendar calendar, IEnumerable<PublicHoliday> holidays,
        IEnumerable<CalendarException> exceptions) => new(calendar, holidays, exceptions);
}

public sealed class BusinessCalendarSnapshot
{
    private const int SearchLimit = 3660;
    private readonly WeeklySchedule[] schedules;
    private readonly ILookup<DateOnly, PublicHoliday> holidays;
    private readonly Dictionary<DateOnly, CalendarException> exceptions;

    public BusinessCalendarSnapshot(BusinessCalendar calendar, IEnumerable<PublicHoliday> holidays,
        IEnumerable<CalendarException> exceptions)
    {
        if (calendar.Id == Guid.Empty || string.IsNullOrWhiteSpace(calendar.Name) ||
            calendar.CountryCode is not { Length: 2 } || !calendar.CountryCode.All(char.IsAsciiLetter))
            throw new ArgumentException("A calendar requires an ID, name and two-letter country code.");
        Zone = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId);
        ArgumentNullException.ThrowIfNull(calendar.Schedules);
        schedules = calendar.Schedules.OrderByDescending(s => s.EffectiveFrom).Select(s => s with
        {
            Periods = s.Periods.ToArray()
        }).ToArray();
        if (schedules.Length == 0 || schedules.Select(s => s.EffectiveFrom).Distinct().Count() != schedules.Length)
            throw new ArgumentException("Supply at least one schedule with unique effective dates.");
        foreach (var schedule in schedules)
        {
            if (schedule.HolidayPolicy is not (HolidayOperatingPolicy.FollowSchedule or HolidayOperatingPolicy.Closed))
                throw new ArgumentException("Choose an explicit holiday operating policy.");
            foreach (var day in schedule.Periods.GroupBy(p => p.Day))
            {
                if (!Enum.IsDefined(day.Key)) throw new ArgumentException("Choose a valid day of the week.");
                ValidatePeriods(day.Select(p => p.Hours));
            }
        }
        this.exceptions = exceptions.ToDictionary(e => e.Date, e =>
        {
            ValidatePeriods(e.Periods);
            if (string.IsNullOrWhiteSpace(e.Reason)) throw new ArgumentException("An exception requires a reason.");
            return e with { Periods = e.Periods.ToArray() };
        });
        this.holidays = holidays.Where(h => !h.Suppressed &&
            string.Equals(h.CountryCode, calendar.CountryCode, StringComparison.OrdinalIgnoreCase) &&
            (h.Region is null || string.Equals(h.Region, calendar.Region, StringComparison.OrdinalIgnoreCase)))
            .ToLookup(h => h.OperatingDate);
    }

    public TimeZoneInfo Zone { get; }
    public DateOnly GetLocalDate(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);
    public bool IsHoliday(DateOnly date) => holidays.Contains(date);
    public IReadOnlyList<PublicHoliday> GetHolidays(DateOnly date) => holidays[date].ToArray();
    public bool IsBusinessDay(DateOnly date) => GetDay(date).IsBusinessDay;

    public CalendarDay GetDay(DateOnly date)
    {
        if (exceptions.TryGetValue(date, out var exception))
            return new(date, CalendarDayKind.Exception, exception.Reason, exception.Periods.ToArray());
        var schedule = schedules.FirstOrDefault(s => s.EffectiveFrom <= date);
        var isHoliday = IsHoliday(date);
        var periods = schedule is null || isHoliday && schedule.HolidayPolicy == HolidayOperatingPolicy.Closed
            ? [] : schedule.Periods.Where(p => p.Day == date.DayOfWeek).Select(p => p.Hours).ToArray();
        return new(date, isHoliday ? CalendarDayKind.PublicHoliday : CalendarDayKind.WeeklySchedule,
            isHoliday ? string.Join(", ", holidays[date].Select(h => h.Name)) : null, periods);
    }

    public DateOnly? GetPreviousBusinessDay(DateOnly date) => Find(date, -1);
    public DateOnly? GetNextBusinessDay(DateOnly date) => Find(date, 1);

    public DateOnly? AddBusinessDays(DateOnly date, int count)
    {
        if (count == 0) return date;
        var remaining = Math.Abs((long)count);
        var direction = Math.Sign(count);
        for (var offset = 1; offset <= SearchLimit; offset++)
        {
            var candidate = date.DayNumber + direction * offset;
            if (!InRange(candidate)) return null;
            var day = DateOnly.FromDayNumber(candidate);
            if (IsBusinessDay(day) && --remaining == 0) return day;
        }
        return null;
    }

    public DateOnly? SubtractBusinessDays(DateOnly date, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return AddBusinessDays(date, -count);
    }

    public IEnumerable<DateOnly> GetBusinessDaysBetween(DateOnly start, DateOnly end)
    {
        for (var day = start.DayNumber; day <= end.DayNumber; day++)
        {
            var date = DateOnly.FromDayNumber(day);
            if (IsBusinessDay(date)) yield return date;
        }
    }

    public IReadOnlyList<OperatingInterval> GetOperatingHours(DateOnly date)
    {
        var intervals = new List<OperatingInterval>();
        foreach (var period in GetDay(date).Periods)
        {
            if (period.Overnight && date == DateOnly.MaxValue) continue;
            var opens = Resolve(date, period.Opens, opening: true);
            var endsNextDay = period.Overnight;
            var endDate = endsNextDay ? date.AddDays(1) : date;
            // An explicit next-date exception replaces carryover after midnight.
            var cutoff = endsNextDay && exceptions.ContainsKey(endDate);
            var closes = Resolve(endDate, cutoff ? TimeOnly.MinValue : period.Closes, opening: false);
            if (closes > opens) intervals.Add(new(opens, closes));
        }
        return intervals.OrderBy(i => i.Opens).ToArray();
    }

    public bool IsWithinOperatingHours(DateTimeOffset instant) =>
        NearbyIntervals(instant, 0).Any(i => i.Opens <= instant && instant < i.Closes);

    public DateTimeOffset? GetNextOpeningTime(DateTimeOffset instant) =>
        NextTransition(instant, opening: true);

    public DateTimeOffset? GetNextClosingTime(DateTimeOffset instant) =>
        NextTransition(instant, opening: false);

    private DateTimeOffset? NextTransition(DateTimeOffset instant, bool opening)
    {
        OperatingInterval? merged = null;
        foreach (var interval in NearbyIntervals(instant, SearchLimit).OrderBy(i => i.Opens))
        {
            if (merged is null)
            {
                merged = interval;
                continue;
            }
            if (interval.Opens <= merged.Closes)
            {
                if (interval.Closes > merged.Closes) merged = merged with { Closes = interval.Closes };
                continue;
            }
            var transition = opening ? merged.Opens : merged.Closes;
            if (transition > instant) return transition;
            merged = interval;
        }
        var final = opening ? merged?.Opens : merged?.Closes;
        return final > instant ? final : null;
    }

    private IEnumerable<OperatingInterval> NearbyIntervals(DateTimeOffset instant, int futureDays)
    {
        var date = GetLocalDate(instant);
        for (var offset = -1; offset <= futureDays; offset++)
        {
            var day = date.DayNumber + offset;
            if (!InRange(day)) continue;
            foreach (var interval in GetOperatingHours(DateOnly.FromDayNumber(day))) yield return interval;
        }
    }

    private DateOnly? Find(DateOnly date, int direction) => AddBusinessDays(date, direction);

    private static bool InRange(int day) => day >= 0 && day <= DateOnly.MaxValue.DayNumber;

    private DateTimeOffset Resolve(DateOnly date, TimeOnly time, bool opening)
    {
        var local = date.ToDateTime(time);
        if (Zone.IsInvalidTime(local))
        {
            var invalid = local;
            var valid = local;
            do { valid = valid.AddMinutes(1); } while (Zone.IsInvalidTime(valid));
            while (valid.Ticks - invalid.Ticks > 1)
            {
                var midpoint = invalid.AddTicks((valid.Ticks - invalid.Ticks) / 2);
                if (Zone.IsInvalidTime(midpoint)) invalid = midpoint;
                else valid = midpoint;
            }
            local = valid;
        }
        var offset = Zone.GetUtcOffset(local);
        if (Zone.IsAmbiguousTime(local))
        {
            var offsets = Zone.GetAmbiguousTimeOffsets(local);
            offset = opening ? offsets.Max() : offsets.Min();
        }
        return new(local, offset);
    }

    private static void ValidatePeriods(IEnumerable<OperatingPeriod> periods)
    {
        TimeSpan? end = null;
        foreach (var period in periods.OrderBy(p => p.Opens))
        {
            if (period.Opens == period.Closes || end > period.Opens.ToTimeSpan())
                throw new ArgumentException("Operating periods require distinct endpoints and must not overlap within an opening date.");
            end = period.Closes.ToTimeSpan() + (period.Overnight ? TimeSpan.FromDays(1) : TimeSpan.Zero);
        }
    }
}
