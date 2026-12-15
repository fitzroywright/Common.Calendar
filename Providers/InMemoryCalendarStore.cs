using System.Collections.Concurrent;

namespace Common.Calendar;

public sealed class InMemoryCalendarStore : IBusinessCalendarStore, IPublicHolidayStore,
    ICalendarExceptionStore, IHolidaySynchronizationStore
{
    private readonly ConcurrentDictionary<Guid, State> states = new();

    public void SetCalendar(BusinessCalendar calendar, IReadOnlyList<CalendarException> exceptions)
    {
        var state = states.GetOrAdd(calendar.Id, _ => new());
        lock (state) (state.Calendar, state.Exceptions) = (calendar, exceptions.ToArray());
    }

    public void SaveManualHoliday(Guid calendarId, PublicHoliday holiday)
    {
        var state = states[calendarId];
        if (string.IsNullOrWhiteSpace(holiday.OverrideReason))
            throw new ArgumentException("Manual holidays require a reason.", nameof(holiday));
        lock (state) state.Manual[holiday.Key] = holiday;
    }

    public Task<IReadOnlyList<BusinessCalendar>> GetCalendarsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<BusinessCalendar>>(states.Values.Select(s =>
        {
            lock (s) return s.Calendar;
        }).OfType<BusinessCalendar>().ToArray());
    }

    public Task<IReadOnlyList<CalendarException>> GetExceptionsAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = states[id];
        lock (state) return Task.FromResult<IReadOnlyList<CalendarException>>(state.Exceptions.ToArray());
    }

    public Task<IReadOnlyList<PublicHoliday>> GetHolidaysAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = states[id];
        lock (state) return Task.FromResult(HolidayRecords.ApplyOverrides(state.Downloaded.Values.Concat(state.Manual.Values)));
    }

    public Task<IReadOnlyList<HolidaySyncRun>> GetHistoryAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = states[id];
        lock (state) return Task.FromResult<IReadOnlyList<HolidaySyncRun>>(state.History.ToArray());
    }

    public Task<IHolidaySynchronizationLease?> TryAcquireAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = states[id];
        lock (state)
        {
            if (state.Leased) return Task.FromResult<IHolidaySynchronizationLease?>(null);
            state.Leased = true;
            return Task.FromResult<IHolidaySynchronizationLease?>(new Lease(state));
        }
    }

    private sealed class State
    {
        internal BusinessCalendar? Calendar;
        internal CalendarException[] Exceptions = [];
        internal readonly Dictionary<(string Provider, string Key), PublicHoliday> Downloaded = [];
        internal readonly Dictionary<string, PublicHoliday> Manual = [];
        internal readonly List<HolidaySyncRun> History = [];
        internal bool Leased;
    }

    private sealed class Lease(State state) : IHolidaySynchronizationLease
    {
        private bool disposed;
        private bool completed;

        public Task CompleteAsync(HolidaySyncRun run, IReadOnlyList<PublicHoliday> holidays, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (state)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (completed) throw new InvalidOperationException("Synchronization was already recorded.");
                if (run.Succeeded)
                {
                    foreach (var key in state.Downloaded.Keys.Where(k => k.Provider == run.Provider &&
                        state.Downloaded[k].Date.Year >= run.FirstYear && state.Downloaded[k].Date.Year <= run.FirstYear + 2).ToArray())
                        state.Downloaded.Remove(key);
                    foreach (var holiday in holidays)
                        state.Downloaded[(run.Provider, holiday.Key)] = holiday;
                }
                state.History.Add(run);
                completed = true;
            }
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            lock (state)
            {
                if (!disposed) state.Leased = false;
                disposed = true;
            }
            return ValueTask.CompletedTask;
        }
    }
}
