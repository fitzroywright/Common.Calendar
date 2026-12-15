using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Common.Calendar.Hosting;

public sealed record CalendarSynchronizationOptions(string Provider)
{
    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(30);
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromHours(6);
}

public static class CalendarHostingExtensions
{
    public static IServiceCollection AddCommonCalendarSynchronization(this IServiceCollection services,
        CalendarSynchronizationOptions options)
    {
        if (options.Interval <= TimeSpan.Zero || options.CheckInterval <= TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(options.Provider))
            throw new ArgumentException("Choose a provider and positive synchronization intervals.", nameof(options));
        services.AddCommonCalendar();
        services.TryAddSingleton(options);
        services.AddHostedService<HolidaySynchronizationWorker>();
        return services;
    }
}

internal sealed class HolidaySynchronizationWorker(IServiceScopeFactory scopes, TimeProvider clock,
    CalendarSynchronizationOptions options, ILogger<HolidaySynchronizationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.CheckInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var calendarStore = services.GetRequiredService<IBusinessCalendarStore>();
                var historyStore = services.GetRequiredService<IHolidaySynchronizationStore>();
                var provider = services.GetServices<IPublicHolidayProvider>().Single(p => p.Name == options.Provider);
                foreach (var calendar in await calendarStore.GetCalendarsAsync(stoppingToken))
                {
                    var history = await historyStore.GetHistoryAsync(calendar.Id, stoppingToken);
                    var latest = history.Where(h => h.Provider == provider.Name).MaxBy(h => h.CompletedAt);
                    var year = TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
                        TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId)).Year;
                    if (latest is null || clock.GetUtcNow() - latest.CompletedAt >=
                        (latest.Succeeded ? options.Interval : options.CheckInterval) ||
                        latest.Succeeded && latest.FirstYear < year)
                        await services.GetRequiredService<HolidaySynchronizer>()
                            .SynchronizeAsync(calendar, provider, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Calendar synchronization worker failed ({FailureType}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
