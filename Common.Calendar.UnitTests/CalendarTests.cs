using Xunit;

namespace Common.Calendar.UnitTests;

public sealed class CalendarTests
{
    private static readonly OperatingPeriod Day = new(new(9, 0), new(17, 0));
    private static readonly DateOnly Effective = new(2020, 1, 1);

    private static BusinessCalendar Calendar(params WeeklyOperatingPeriod[] hours) =>
        new(Guid.NewGuid(), "Test", "JM", "America/Jamaica", [new(Effective, hours, HolidayOperatingPolicy.Closed)]);

    [Fact]
    public void WeekendHoursAndExceptionsTakePrecedenceOverObservedHolidays()
    {
        DateOnly saturday = new(2027, 1, 2), sunday = new(2027, 1, 3), friday = new(2027, 1, 1);
        var calendar = new BusinessCalendarSnapshot(Calendar(new(DayOfWeek.Saturday, Day), new(DayOfWeek.Sunday, Day)),
            [new("Observed", friday, "JM", "Public", "Manual", ObservedDate: saturday)],
            [new(saturday, "Special opening", [Day]), new(sunday, "Emergency closure", [])]);

        Assert.True(calendar.IsHoliday(saturday));
        Assert.False(calendar.IsHoliday(friday));
        Assert.True(calendar.IsBusinessDay(saturday));
        Assert.False(calendar.IsBusinessDay(sunday));
        Assert.Equal(saturday, calendar.GetPreviousBusinessDay(sunday));
        Assert.Equal(saturday, calendar.GetNextBusinessDay(friday));
        Assert.Equal(new DateOnly(2027, 1, 9), calendar.AddBusinessDays(friday, 2));
        Assert.Equal(saturday, calendar.SubtractBusinessDays(new(2027, 1, 9), 1));
        Assert.Equal([saturday], calendar.GetBusinessDaysBetween(friday, sunday));
    }

    [Fact]
    public void EffectiveSchedulesAndConsecutiveHolidaysCrossLeapDayAndYearEnd()
    {
        var calendar = Calendar(Enum.GetValues<DayOfWeek>().Select(day => new WeeklyOperatingPeriod(day, Day)).ToArray());
        var snapshot = new BusinessCalendarSnapshot(calendar,
            [new("Leap closure", new(2024, 2, 29), "JM", "Public", "Manual"),
             new("New Year", new(2025, 1, 1), "JM", "Public", "Manual"),
             new("Next day", new(2025, 1, 2), "JM", "Public", "Manual")], []);
        Assert.Equal(new DateOnly(2024, 3, 1), snapshot.GetNextBusinessDay(new(2024, 2, 28)));
        Assert.Equal(new DateOnly(2024, 12, 31), snapshot.GetPreviousBusinessDay(new(2025, 1, 3)));
        var updated = new BusinessCalendarSnapshot(calendar with
        {
            Schedules = [calendar.Schedules[0], new(new(2025, 1, 1), [], HolidayOperatingPolicy.Closed)]
        }, [], []);
        Assert.True(updated.IsBusinessDay(new(2024, 12, 31)));
        Assert.False(updated.IsBusinessDay(new(2025, 1, 1)));
        Assert.Null(updated.GetNextBusinessDay(new(2025, 1, 1)));
    }

    [Fact]
    public void SplitAndOvernightHoursRespectNextDayEmergencyClosure()
    {
        var calendar = Calendar(new(DayOfWeek.Saturday, new(new(9, 0), new(12, 0))),
            new(DayOfWeek.Saturday, new(new(21, 0), new(2, 0))));
        var saturday = new DateOnly(2026, 12, 19);
        var snapshot = new BusinessCalendarSnapshot(calendar, [], []);
        Assert.Equal(2, snapshot.GetOperatingHours(saturday).Count);
        Assert.False(snapshot.IsWithinOperatingHours(new(2026, 12, 19, 20, 0, 0, TimeSpan.Zero)));
        var overnight = new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);
        Assert.True(snapshot.IsWithinOperatingHours(overnight));
        Assert.Equal(overnight.AddHours(1), snapshot.GetNextClosingTime(overnight));
        var emergency = new BusinessCalendarSnapshot(calendar, [], [new(saturday.AddDays(1), "Emergency", [])]);
        Assert.False(emergency.IsWithinOperatingHours(overnight));
    }

    [Fact]
    public void DaylightSavingTransitionsResolveGapAndFold()
    {
        var calendar = Calendar(new WeeklyOperatingPeriod(DayOfWeek.Sunday, new(new(2, 30), new(4, 0))))
            with { TimeZoneId = "America/New_York" };
        var snapshot = new BusinessCalendarSnapshot(calendar, [], []);
        var spring = Assert.Single(snapshot.GetOperatingHours(new(2026, 3, 8)));
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), spring.Opens);
        var fold = new BusinessCalendarSnapshot(calendar, [],
            [new(new(2026, 11, 1), "Special", [new(new(1, 15), new(1, 45))])]);
        Assert.Equal(TimeSpan.FromMinutes(90), Assert.Single(fold.GetOperatingHours(new(2026, 11, 1))).Closes -
            Assert.Single(fold.GetOperatingHours(new(2026, 11, 1))).Opens);
        Assert.Equal(new DateOnly(2025, 12, 31), snapshot.GetLocalDate(new(2026, 1, 1, 2, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void InvalidCalendarsFailAndEmptySchedulesHaveBoundedSearch()
    {
        var calendar = Calendar();
        Assert.Null(new BusinessCalendarSnapshot(calendar, [], []).GetNextBusinessDay(new(2026, 1, 1)));
        Assert.Throws<ArgumentException>(() => new BusinessCalendarSnapshot(calendar with { Schedules = [] }, [], []));
        Assert.Throws<ArgumentException>(() => new BusinessCalendarSnapshot(Calendar(new WeeklyOperatingPeriod(DayOfWeek.Monday,
            new(new(9, 0), new(9, 0)))), [], []));
        Assert.Throws<ArgumentException>(() => new BusinessCalendarSnapshot(Calendar(new(DayOfWeek.Monday, Day),
            new(DayOfWeek.Monday, Day)), [], []));
    }

    [Fact]
    public async Task SynchronizationDeduplicatesAndRetainsOverridesAndLastGoodData()
    {
        var calendar = Calendar(new WeeklyOperatingPeriod(DayOfWeek.Monday, Day));
        var provider = new TestProvider();
        var store = new InMemoryCalendarStore();
        store.SetCalendar(calendar, []);
        var sync = new HolidaySynchronizer(store, TimeProvider.System, new() { Attempts = 1 }, []);
        Assert.True((await sync.SynchronizeAsync(calendar, provider))!.Succeeded);
        var downloaded = await store.GetHolidaysAsync(calendar.Id, default);
        Assert.Equal(3, downloaded.Count);
        var holiday = downloaded[0];
        store.SaveManualHoliday(calendar.Id, holiday with { OverrideReason = "Correction", Suppressed = true });
        Assert.True((await sync.SynchronizeAsync(calendar, provider))!.Succeeded);
        provider.Fail = true;
        Assert.False((await sync.SynchronizeAsync(calendar, provider))!.Succeeded);
        Assert.Equal(2, (await store.GetHolidaysAsync(calendar.Id, default)).Count);
        Assert.Equal(3, (await store.GetHistoryAsync(calendar.Id, default)).Count);
    }

    [Fact]
    public async Task ASecondSynchronizationCannotAcquireAnActiveLease()
    {
        var calendar = Calendar(new WeeklyOperatingPeriod(DayOfWeek.Monday, Day));
        var store = new InMemoryCalendarStore();
        store.SetCalendar(calendar, []);
        await using var held = await store.TryAcquireAsync(calendar.Id, default);
        Assert.NotNull(held);
        Assert.Null(await new HolidaySynchronizer(store, TimeProvider.System, new(), [])
            .SynchronizeAsync(calendar, new TestProvider()));
    }

    private sealed class TestProvider : IPublicHolidayProvider
    {
        public string Name => "Fixture";
        public bool Fail { get; set; }
        public Task<IReadOnlyList<PublicHoliday>> GetHolidaysAsync(string country, string? region, int year, CancellationToken token)
        {
            if (Fail) throw new HttpRequestException("Fixture unavailable");
            var holiday = new PublicHoliday("Holiday", new(year, 1, 1), country, "Public", Name, region);
            return Task.FromResult<IReadOnlyList<PublicHoliday>>([holiday, holiday]);
        }
    }
}
