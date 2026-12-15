using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace Common.Calendar.UnitTests;

public sealed class NagerProviderTests
{
    [Theory]
    [InlineData(null, 1)]
    [InlineData("JM-02", 2)]
    [InlineData("JM-01", 1)]
    public async Task FetchesNationalAndApplicableRegionalPublicHolidays(string? region, int expected)
    {
        using var client = new HttpClient(new FixtureHandler());
        var records = await new NagerDateHolidayProvider(client).GetHolidaysAsync("jm", region, 2026, default);
        Assert.Equal(expected, records.Count);
        Assert.Contains(records, h => h.Name == "Independence Day" && h.Region is null && h.Date == new DateOnly(2026, 8, 6));
        Assert.DoesNotContain(records, h => h.Name == "Observance");
    }

    [Fact]
    public async Task CancellationDoesNotPromotePartialDownloads()
    {
        using var stop = new CancellationTokenSource();
        var calendar = new BusinessCalendar(Guid.NewGuid(), "Test", "JM", "America/Jamaica",
            [new(new(2020, 1, 1), [], HolidayOperatingPolicy.FollowSchedule)]);
        var store = new InMemoryCalendarStore();
        store.SetCalendar(calendar, []);
        var sync = new HolidaySynchronizer(store, TimeProvider.System, new(), []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sync.SynchronizeAsync(calendar, new CancelledProvider(stop), stop.Token));
        Assert.Empty(await store.GetHistoryAsync(calendar.Id, default));
        await using var lease = await store.TryAcquireAsync(calendar.Id, default);
        Assert.NotNull(lease);
    }

    private sealed class CancelledProvider(CancellationTokenSource stop) : IPublicHolidayProvider
    {
        public string Name => "Cancellation fixture";
        public Task<IReadOnlyList<PublicHoliday>> GetHolidaysAsync(string country, string? region, int year,
            CancellationToken cancellationToken)
        {
            stop.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<PublicHoliday>>([]);
        }
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://nagerholidays.com/api/v4/Holidays/JM/2026", request.RequestUri?.AbsoluteUri);
            var records = new[]
            {
                new { date = "2026-08-06", name = "Independence Day", countryCode = "JM", nationalHoliday = true,
                    subdivisionCodes = Array.Empty<string>(), holidayTypes = new[] { "Public" } },
                new { date = "2026-08-07", name = "Regional holiday", countryCode = "JM", nationalHoliday = false,
                    subdivisionCodes = new[] { "JM-02" }, holidayTypes = new[] { "Public" } },
                new { date = "2026-08-08", name = "Observance", countryCode = "JM", nationalHoliday = true,
                    subdivisionCodes = Array.Empty<string>(), holidayTypes = new[] { "Observance" } }
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(records) });
        }
    }
}
