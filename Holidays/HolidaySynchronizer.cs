namespace Common.Calendar;

public sealed record HolidaySynchronizationPolicy
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);
    public int Attempts { get; init; } = 3;
}

public sealed class HolidaySynchronizer(IHolidaySynchronizationStore store, TimeProvider clock,
    HolidaySynchronizationPolicy policy, IEnumerable<IHolidaySynchronizationObserver> observers)
{
    public async Task<HolidaySyncRun?> SynchronizeAsync(BusinessCalendar calendar, IPublicHolidayProvider provider,
        CancellationToken cancellationToken = default)
    {
        if (policy.Attempts < 1 || policy.Timeout <= TimeSpan.Zero || policy.RetryDelay < TimeSpan.Zero)
            throw new InvalidOperationException("Invalid holiday synchronization policy.");

        await using var lease = await store.TryAcquireAsync(calendar.Id, cancellationToken);
        if (lease is null) return null;

        var started = clock.GetUtcNow();
        var year = TimeZoneInfo.ConvertTime(started, TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId)).Year;
        var records = new Dictionary<string, PublicHoliday>(StringComparer.Ordinal);
        string? error = null;
        try
        {
            for (var offset = 0; offset < 3; offset++)
            {
                foreach (var holiday in await DownloadAsync(calendar, provider, year + offset, cancellationToken))
                    records[holiday.Key] = holiday with { Source = provider.Name, SynchronizedAt = clock.GetUtcNow() };
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            error = ex is OperationCanceledException ? "Holiday provider timed out."
                : "Holiday provider did not return usable data.";
        }

        var run = new HolidaySyncRun(Guid.NewGuid(), calendar.Id, provider.Name, started,
            clock.GetUtcNow(), year, error is null, error);
        await lease.CompleteAsync(run, run.Succeeded ? records.Values.ToArray() : [], cancellationToken);
        foreach (var observer in observers)
            await observer.CompletedAsync(run, cancellationToken);
        return run;
    }

    private async Task<IReadOnlyList<PublicHoliday>> DownloadAsync(BusinessCalendar calendar,
        IPublicHolidayProvider provider, int year, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var timeout = new CancellationTokenSource(policy.Timeout, clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                var holidays = await provider.GetHolidaysAsync(calendar.CountryCode, calendar.Region, year, linked.Token);
                if (holidays.Count == 0 || holidays.Any(h => h.Date.Year != year ||
                    !string.Equals(h.CountryCode, calendar.CountryCode, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(h.Name)))
                    throw new InvalidDataException("Holiday dataset is empty or contains unexpected records.");
                return holidays;
            }
            catch (Exception ex) when (attempt < policy.Attempts && !cancellationToken.IsCancellationRequested &&
                (ex is HttpRequestException { StatusCode: null or System.Net.HttpStatusCode.TooManyRequests or >= System.Net.HttpStatusCode.InternalServerError }
                    or OperationCanceledException))
            {
                await Task.Delay(policy.RetryDelay, clock, cancellationToken);
            }
        }
    }
}
