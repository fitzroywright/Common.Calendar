using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Common.Calendar;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCommonCalendar(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<BusinessCalendarService>();
        services.TryAddSingleton<HolidaySynchronizationPolicy>();
        services.TryAddScoped<HolidaySynchronizer>();
        return services;
    }
}
