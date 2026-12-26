# Gears.Data.Cosmos

Azure Cosmos DB for NoSQL provider for Gears.Framework, built on Microsoft's EF Core Cosmos
provider.

## Install and configure

Reference `Gears.Data.Cosmos`, derive a data source and provider for the record interface,
then register it:

```csharp
public sealed class CustomerDb : CosmosDataSource<CustomerDb, ICustomerRecord>
{
    public CustomerDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
        : base(settings, options, logger)
    {
    }
}

public sealed class CustomerProvider
    : CosmosDataSourceProvider<CustomerDb, ICustomerRecord>
{
    public CustomerProvider(
        ILogger<CustomerProvider> logger,
        CosmosDataSourceFactory factory)
        : base(logger, factory)
    {
    }
}

services.UseCosmosDataSource<ICustomerRecord>(settings =>
{
    settings.ConnectionString = "<AccountEndpoint=...;AccountKey=...>";
    settings.DatabaseName = "Customers";
});
```

`DatabaseName` is required. The connection string is passed to the official EF Core Cosmos
provider unchanged. Do not commit account keys. The provider options callback can replace the
default connection configuration with an endpoint plus `TokenCredential`:

```csharp
services.UseCosmosDataSource<ICustomerRecord>(
    settings,
    options => options.UseCosmos(endpoint, credential, settings.DatabaseName!));
```

Settings validation still requires a `ConnectionString`; with Entra ID, set it to
`AccountEndpoint=<endpoint>;` (no key). The callback runs after the defaults, so its
`UseCosmos` replaces their connection while keeping the request timeout and sync-call policy.
This path hasn't been tested against a real account yet.

Throughput is also configured in that callback, through EF's Cosmos model API (for example
`HasAutoscaleThroughput` in `OnModelCreating` of a derived data source). The builder creates the
database and containers with the throughput the model configures. Without any, a provisioned
account gives every new container its default dedicated throughput (a cost per container),
unless the database has shared throughput; serverless accounts ignore it.

## Mapping and behavior

- Ternary `Key` values are lowercase 24-digit hex strings in Cosmos `id`.
- gears-owned records use `/id` as their partition key. Fetching a record by key is a point
  read; broader `Find` queries are cross-partition and consume additional request units.
- Record containers come from `[DbTable]` or naming settings. Multiple record types mapped to
  one container use an EF discriminator.
- Owned one/many values and primitive collections are stored as embedded JSON.
- `DateTime` values are stored as fixed-width UTC text (`2026-11-26T10:00:00.0000000Z`) and
  `TimeOnly` values as `HH:mm:ss.fffffff`, so Cosmos's text comparisons sort and filter them in
  time order. (EF's own format trims trailing zeros, which sorts `…00.12Z` before `…00Z`.) A
  `DateTime` without a kind is stored as UTC, a local one converted to UTC; values read back are
  UTC. `DateOnly` is `yyyy-MM-dd`. `DateTimeOffset` keeps EF's format, so its range filters
  compare as text.
- `[DbVersion]` maps `TimeStamp` to the server-managed `_etag`; stale writes throw
  `DbUpdateConcurrencyException`.
- `[DbIndex]` is logged and ignored. Cosmos containers index paths, but EF's model cannot
  declare secondary unique keys through these attributes.
- `DbHasOne`/`DbHasMany` navigations are not stored. Model a reference property explicitly.
  Inline primitive collections with `StoreAsCollection = true` are supported.
- External records must have exactly one string `[Key]`, which maps to `id`; the existing
  container must be partitioned on `/id`. Non-string and composite external keys, and
  non-`/id` partition keys, are unsupported in v1.
- Updating an external or owned document writes the mapped document. Fields unknown to the
  model may be lost; preserve and merge them in the application if required.
- There are no EF migrations. Builders create/delete databases and only the containers in the
  data source's model; `GenerateCreateScript` describes them (containers, partition keys,
  throughput) instead of returning SQL. Record types sharing a container must share its
  partition key. `ExistingDatabase` refuses destructive drops.
- `TestConnection` is `false` when the database is missing or the account can't be reached
  (the reason is logged), as `CanConnect` is for the relational providers.
- There is no Cosmos `IFileStore` in v1. Use a separate storage provider for cataloged content.

## Synchronous calls

The provider suppresses EF's `CosmosEventId.SyncNotSupported` diagnostic so the
`IDataSource` synchronous surface and save-on-dispose behavior continue to work. Synchronous
calls block; prefer the async CRUD/query methods in request-oriented workloads. The provider's
async methods (generic and the non-generic ones the REST API uses) are async end to end:
they save with `SaveChangesAsync` before the data source is disposed, which the tests check with
the sync diagnostic turned back into an error.

## Testing

Set `TERNARY_COSMOS` to an account endpoint/key connection string to run against a real
account. Otherwise the tests start the Linux Cosmos emulator with Testcontainers when Docker
is available. Emulator Gateway mode and certificate handling are configured by the test
host only.

```bash
dotnet test tests/Gears.Data.Cosmos.Tests --filter "Category!=Performance"
```

## Dependency notice

`Microsoft.EntityFrameworkCore.Cosmos`, `Microsoft.Azure.Cosmos` and their Azure support
packages are MIT-licensed. See `THIRD-PARTY-NOTICES.md` for the pinned direct dependencies.

## License

The Gears.Framework Cosmos adapter is MPL-2.0 licensed. Dependencies retain their own licenses.
