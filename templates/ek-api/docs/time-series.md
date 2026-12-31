# Time series

Readings are measurements from sensors or devices over time (a temperature, a speed, a battery
level), stored in a TimescaleDB hypertable. The code is in `Features/Readings`.

| Endpoint | Does |
| --- | --- |
| `POST /v1/readings` | Stores a batch of up to 1,000 readings: `{ "readings": [{ "sensorId": "t-1", "time": "2026-12-06T10:00:00Z", "value": 21.5 }] }`. Answers how many were received and how many were new |
| `GET /v1/readings/{sensorId}?from=&to=&limit=` | A sensor's readings in a range (31 days at most), oldest first |
| `GET /v1/readings/{sensorId}/buckets?from=&to=&bucketMinutes=` | Average, minimum, maximum and count per time bucket (60 minutes by default) |
| `GET /v1/readings/latest` | Each sensor's latest reading |

## Why TimescaleDB

A hypertable looks like one table but is split by time into chunks (one day each here,
`ReadingsDbContext.ChunkInterval`). That gives:

- **Fast recent queries.** A query with a time range reads only the chunks in it.
- **Cheap retention.** Old data goes a chunk at a time with `drop_chunks`, which removes files
  instead of deleting rows one by one: no dead rows, no vacuum.
- **`time_bucket`.** Groups readings into fixed slices for charts: a month of minute readings
  becomes 744 hourly points.

It stays PostgreSQL: the same connection, backups, EF Core context and SQL.

The first migration turns the table into a hypertable with
`migrationBuilder.CreateHypertable("Readings", "Time", TimeSpan.FromDays(1))`
(`Features/Readings/Hypertables.cs`), because EF Core knows nothing of hypertables. Keep that line if
you ever make the migration again.

### A time-series table of your own

Add the entity and its configuration to `ReadingsDbContext` (or a context of its own), with the time
column in the primary key, then add the migration and call the helper after `CreateTable`:

```bash
dotnet ef migrations add Measurements --project src/MyProject.Api --context ReadingsDbContext --output-dir Data/Migrations/Readings
```

```csharp
migrationBuilder.CreateTable(name: "Measurements", /* as EF Core wrote it */);
migrationBuilder.CreateHypertable("Measurements", "Time", TimeSpan.FromDays(1));
```

Pick the chunk size you would delete at once: retention drops whole chunks. Queries on it follow the
same rules as readings: a time range on every one, parameters for every value.

## Ingestion

Devices often resend a batch when they did not see the answer. The key is the sensor and the time
(and the organization, with organizations), and ingestion is one `INSERT ... SELECT unnest(...) ON CONFLICT DO NOTHING`, so a repeat stores nothing twice and
the answer's `stored` says how many were new. This is hand-written SQL because EF Core has no
`ON CONFLICT`; it passes the values as array parameters, never as text.
<!--#if (UseTenancy) -->
Hand-written SQL skips the tenant query filter, so each such query names the organization itself.
<!--#endif -->

Readings are never updated and carry no audit columns: they are facts about a moment.

## Retention

`ReadingsRetentionLoop` drops chunks older than `Readings:RetentionDays` (90; 0 keeps everything)
every `Readings:RetentionIntervalMinutes`. Readings sent with an older time are dropped at the next
run.

## Licences

TimescaleDB comes in two parts. The Apache-2 part (hypertables, `time_bucket`, `drop_chunks`) is all
this code uses. Compression, continuous aggregates and the background retention policies are under
the Timescale License: free to use in your own product, but not open source, and not allowed in a
database you offer as a service. Using them is your choice to make.

<!--#if (UseGeo) -->
Compose and the tests run `timescale/timescaledb-ha`, the only official image with both
TimescaleDB and PostGIS. It contains the Timescale License part too; nothing here calls it.
<!--#else -->
Compose and the tests run `timescale/timescaledb:*-oss`, the Apache-2 part only. Managed
services: Timescale Cloud, or any PostgreSQL that allows the `timescaledb` extension.
<!--#endif -->
