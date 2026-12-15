namespace Common.Calendar;

public static class HolidayRecords
{
    public static IReadOnlyList<PublicHoliday> ApplyOverrides(IEnumerable<PublicHoliday> records) =>
        records.GroupBy(h => h.Key, StringComparer.Ordinal)
            .Select(g => g.FirstOrDefault(h => h.OverrideReason is not null) ?? g.First())
            .Where(h => !h.Suppressed).ToArray();
}
