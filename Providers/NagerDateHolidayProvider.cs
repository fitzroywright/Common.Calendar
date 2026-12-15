using System.Net.Http.Json;

namespace Common.Calendar;

public sealed class NagerDateHolidayProvider(HttpClient client) : IPublicHolidayProvider
{
    public string Name => "Nager.Date";

    public async Task<IReadOnlyList<PublicHoliday>> GetHolidaysAsync(string country, string? region, int year,
        CancellationToken cancellationToken)
    {
        if (country is not { Length: 2 } || !country.All(char.IsAsciiLetter))
            throw new ArgumentException("Use an ISO 3166-1 alpha-2 country code.", nameof(country));
        ArgumentOutOfRangeException.ThrowIfLessThan(year, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, 9999);
        var payload = await client.GetFromJsonAsync<NagerHoliday[]>(
            new Uri($"https://nagerholidays.com/api/v4/Holidays/{country.ToUpperInvariant()}/{year}"), cancellationToken)
            ?? throw new InvalidDataException("Nager returned an empty response.");

        List<PublicHoliday> result = [];
        foreach (var holiday in payload)
        {
            if (holiday is null || holiday.Date == default || string.IsNullOrWhiteSpace(holiday.Name) ||
                !string.Equals(holiday.CountryCode, country, StringComparison.OrdinalIgnoreCase) ||
                holiday.HolidayTypes is null)
                throw new InvalidDataException("Nager returned an incomplete holiday.");
            if (!holiday.HolidayTypes.Contains("Public", StringComparer.OrdinalIgnoreCase)) continue;
            if (holiday.NationalHoliday)
                result.Add(new(holiday.Name, holiday.Date, holiday.CountryCode, "Public", Name));
            else if (region is not null && holiday.SubdivisionCodes?.Contains(region, StringComparer.OrdinalIgnoreCase) == true)
                result.Add(new(holiday.Name, holiday.Date, holiday.CountryCode, "Public", Name, region));
        }
        return result;
    }

    private sealed record NagerHoliday(DateOnly Date, string Name, string CountryCode, bool NationalHoliday,
        string[]? SubdivisionCodes, string[] HolidayTypes);
}
