# Common.Calendar

Common.Calendar provides date calculations, opening hours, calendar exceptions, holiday providers and storage contracts for Thinking Machines applications. It targets .NET 11, matching current Common and Studio builds. The core project is at the repository root. Hosted workers live in `Common.Calendar.Hosting` and behavioral tests in `Common.Calendar.UnitTests`.

Applications own calendar assignments, database migrations, administrator interfaces, authorization, financial workflows, secret resolution, and notification policy. The reserved Common.Scheduling library will cover appointments, staff and resource allocation, and scheduling conflicts.

## Registration and storage

Use the Common.Calendar package in the application. Add Common.Calendar.Hosting only when the application runs automatic synchronization. In a suite checkout, put the source alongside the other libraries under `Common/Common.Calendar`.

```csharp
services.AddCommonCalendar();
services.AddSingleton<IBusinessCalendarStore, ApplicationCalendarStore>();
services.AddSingleton<ICalendarExceptionStore, ApplicationExceptionStore>();
services.AddSingleton<IPublicHolidayStore, ApplicationHolidayStore>();
services.AddSingleton<IHolidaySynchronizationStore, ApplicationSynchronizationStore>();
// Enable only for eligible use of Nager's hosted service.
services.AddHttpClient<NagerDateHolidayProvider>();
services.AddTransient<IPublicHolidayProvider>(p => p.GetRequiredService<NagerDateHolidayProvider>());
services.AddCommonCalendarSynchronization(new CalendarSynchronizationOptions("Nager.Date"));
```

Application stores can use their existing database. Store calendar settings and exception records by calendar ID and persist weekly schedules by effective date. Load holiday records and exceptions into a `BusinessCalendarSnapshot`. A snapshot performs purely in-memory day and time calculations. Use `InMemoryCalendarStore` in tests.

For synchronization, acquire a database-wide lock scoped by calendar ID in `TryAcquireAsync`. Keep the lock until the lease is disposed. On success write the downloaded rows and run history in one transaction. Retain manual rows in a separate set and apply them using `HolidayRecords.ApplyOverrides`. On failure write only the run history. When overriding an imported occurrence, use its original `Key` as the manual record's `ExternalId` and set an `OverrideReason`. A suppressed override removes that occurrence from the effective view. Provide unique external identifiers per occurrence if the upstream API supplies them.

## Calendar rules

An explicit exception replaces all scheduled periods for its date. Supply zero periods for a closure or one or more periods for a special opening or altered hours. With no exception, use the schedule with the latest effective date at or before the requested day. A closed-on-holidays policy suppresses that date's schedule. An observed date replaces the actual date for operating decisions. Only national holidays and holidays matching the configured region apply.

Overnight periods belong to their opening date. A next-date exception ends carryover at local midnight. Times use the calendar zone and intervals include opening and exclude closing. For a daylight-saving gap the boundary moves to the first valid local time. When the clock repeats, opening takes the earlier occurrence and closing the later occurrence. A date can have multiple periods. The calendar validates period order, duplicate effective dates, holiday policy and zone. Neighbor and transition searches are bounded to 3,660 days and return null when the search finds no match. Consuming applications persist finalized day snapshots for historical reporting.

## Holiday sources

The Nager.Date provider uses the [v4 hosted REST endpoint](https://github.com/nager/Nager.Date/blob/main/doc/examples/rest-api.md), with national and first-level subdivision coverage. The Jamaica endpoint returned ten public records each for [2026](https://nagerholidays.com/api/v4/Holidays/JM/2026), [2027](https://nagerholidays.com/api/v4/Holidays/JM/2027), and [2028](https://nagerholidays.com/api/v4/Holidays/JM/2028). Examples include Ash Wednesday and Independence Day. The response has a single date per holiday. A separate observed or substitute date requires a manual correction where the provider supplies no separate occurrence. Compare the dates against authoritative local announcements before relying on them for closures.

Nager's hosted API is keyless. Commercial use requires active sponsorship. The provider gives no availability guarantee in the published terms. The offline Nager package and container have separate licensing. Calendarific also lists Jamaica and all fourteen parishes. Its v2 API requires a key and has plan-based limits starting at 500 monthly calls with attribution on the free plan. It is a possible alternative for applications that already have an appropriate subscription. [Nager terms](https://nagerholidays.com/legal/termsofservice) · [Calendarific Jamaica coverage](https://calendarific.com/supported-countries) · [Calendarific pricing](https://calendarific.com/pricing)

The synchronizer fetches the current year in the calendar zone and the two following years. The worker checks for an initial run, year rollover, then a thirty-day refresh by default. Manual runs use the same service and lease. Timeouts and retries apply to individual downloads. Failed, empty, or malformed downloads leave the last good data in place and are recorded without exposing request details. Register callers use only persisted data. Applications using a credentialed provider resolve credentials at the host boundary and pass the resolved values to that provider.

## Build, package and recover

```sh
dotnet restore Common.Calendar.slnx
dotnet build Common.Calendar.slnx -c Release --no-restore
dotnet test Common.Calendar.slnx -c Release --no-build
dotnet pack Common.Calendar.slnx -c Release --no-build --output artifacts/packages
```

Publish the core and hosting packages together through the suite feed. Pin the same release in each consumer. Roll back by restoring the previous shared-library revision and application deployment. Leave application-owned calendar and operational history in storage. See Studio's Business Calendar operations guide for its additive database migration, activation, and rollback procedure.
