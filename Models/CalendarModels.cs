namespace Common.Calendar;

public enum HolidayOperatingPolicy { Unspecified, FollowSchedule, Closed }
public enum CalendarDayKind { WeeklySchedule, PublicHoliday, Exception }

public sealed record OperatingPeriod(TimeOnly Opens, TimeOnly Closes)
{
    public bool Overnight => Closes < Opens;
}

public sealed record WeeklyOperatingPeriod(DayOfWeek Day, OperatingPeriod Hours);

public sealed record WeeklySchedule(DateOnly EffectiveFrom, IReadOnlyList<WeeklyOperatingPeriod> Periods,
    HolidayOperatingPolicy HolidayPolicy);

public sealed record BusinessCalendar(Guid Id, string Name, string CountryCode, string TimeZoneId,
    IReadOnlyList<WeeklySchedule> Schedules, string? Region = null, string? Description = null);

public sealed record CalendarException(DateOnly Date, string Reason, IReadOnlyList<OperatingPeriod> Periods);

public sealed record PublicHoliday(string Name, DateOnly Date, string CountryCode, string Classification,
    string Source, string? Region = null, DateOnly? ObservedDate = null, string? ExternalId = null,
    DateTimeOffset? SynchronizedAt = null, string? OverrideReason = null, bool Suppressed = false)
{
    public DateOnly OperatingDate => ObservedDate ?? Date;
    public string Key => ExternalId ?? $"{CountryCode.ToUpperInvariant()}|{Region?.ToUpperInvariant()}|{Date:yyyy-MM-dd}|{Name.Trim().ToUpperInvariant()}";
}

public sealed record CalendarDay(DateOnly Date, CalendarDayKind Kind, string? Reason,
    IReadOnlyList<OperatingPeriod> Periods)
{
    public bool IsBusinessDay => Periods.Count > 0;
}

public sealed record OperatingInterval(DateTimeOffset Opens, DateTimeOffset Closes);
