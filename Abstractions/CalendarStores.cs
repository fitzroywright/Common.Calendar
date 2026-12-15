namespace Common.Calendar;

public interface IBusinessCalendarStore
{
    Task<IReadOnlyList<BusinessCalendar>> GetCalendarsAsync(CancellationToken cancellationToken);
}

public interface ICalendarExceptionStore
{
    Task<IReadOnlyList<CalendarException>> GetExceptionsAsync(Guid calendarId, CancellationToken cancellationToken);
}

public interface IPublicHolidayStore
{
    Task<IReadOnlyList<PublicHoliday>> GetHolidaysAsync(Guid calendarId, CancellationToken cancellationToken);
}

public interface IPublicHolidayProvider
{
    string Name { get; }
    Task<IReadOnlyList<PublicHoliday>> GetHolidaysAsync(string country, string? region, int year,
        CancellationToken cancellationToken);
}

public sealed record HolidaySyncRun(Guid Id, Guid CalendarId, string Provider, DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt, int FirstYear, bool Succeeded, string? Error);

public interface IHolidaySynchronizationStore
{
    Task<IHolidaySynchronizationLease?> TryAcquireAsync(Guid calendarId, CancellationToken cancellationToken);
    Task<IReadOnlyList<HolidaySyncRun>> GetHistoryAsync(Guid calendarId, CancellationToken cancellationToken);
}

public interface IHolidaySynchronizationLease : IAsyncDisposable
{
    // On success replace only this provider's downloaded years and record the run atomically.
    // On failure record the run and retain the previous download. Manual overrides always survive.
    Task CompleteAsync(HolidaySyncRun run, IReadOnlyList<PublicHoliday> holidays, CancellationToken cancellationToken);
}

public interface IHolidaySynchronizationObserver
{
    Task CompletedAsync(HolidaySyncRun run, CancellationToken cancellationToken);
}
