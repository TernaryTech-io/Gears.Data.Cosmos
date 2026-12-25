using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Net;

namespace Gears.Data.Cosmos;

/// <summary>Creates and deletes the databases and containers used by a Cosmos data source.</summary>
/// <typeparam name="TData">The Cosmos data source type.</typeparam>
[DataSourceProvider(DataSourceProvider.Cosmos)]
public sealed class CosmosDataSourceBuilder<TData> : EFCoreDataSourceBuilder<TData>
    where TData : DbContext, IDatabaseSource
{
    /// <summary>Initializes a new Cosmos data source builder.</summary>
    /// <param name="logger">The builder logger.</param>
    /// <param name="factory">The Cosmos data source factory.</param>
    public CosmosDataSourceBuilder(ILogger<CosmosDataSourceBuilder<TData>> logger, CosmosDataSourceFactory factory)
        : base(logger, factory)
    {
    }

    /// <summary>Creates no schema: Cosmos has databases and containers only.</summary>
    public override BuildResult CreateSchema()
        => BuildResult.NoChanges("Azure Cosmos DB has no schemas.");

    /// <summary>Creates no schema: Cosmos has databases and containers only.</summary>
    public override BuildResult UpdateSchema()
        => BuildResult.NoChanges("Azure Cosmos DB has no schemas.");

    /// <summary>Drops this data source's containers.</summary>
    public override BuildResult DeleteSchema()
        => DeleteTables();

    /// <summary>Drops this data source's Cosmos database.</summary>
    public override BuildResult DeleteDatabase()
    {
        if (!Settings.AllowsDestructiveChanges)
            return Refuse(DeleteRefusedMessage);

        try
        {
            using var db = OpenDataSource();
            try
            {
                db.Database.GetCosmosClient()
                    .GetDatabase(db.Database.GetCosmosDatabaseId())
                    .DeleteAsync()
                    .GetAwaiter()
                    .GetResult();
                Logger.LogInformation("Deleted the Cosmos database of {DataSource}.", typeof(TData).Name);
                return BuildResult.Success($"Deleted the database of {typeof(TData).Name}.");
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return BuildResult.NoChanges($"The database of {typeof(TData).Name} didn't exist; there was nothing to delete.");
            }
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to delete the database of {typeof(TData).Name}.");
        }
    }

    /// <summary>
    /// Creates the database and every missing container in the data source model, with the
    /// throughput the model configures (<c>HasAutoscaleThroughput</c>/<c>HasManualThroughput</c> on
    /// the model or an entity, through the options action). Without one, a provisioned account
    /// gives each new container its default dedicated throughput, unless the database shares its own.
    /// </summary>
    public override BuildResult CreateTables()
    {
        try
        {
            using var db = OpenDataSource();
            var client = db.Database.GetCosmosClient();
            var databaseName = db.Database.GetCosmosDatabaseId();
            client.CreateDatabaseIfNotExistsAsync(databaseName, db.Model.GetThroughput()).GetAwaiter().GetResult();
            var database = client.GetDatabase(databaseName);
            var containers = Containers(db);
            var created = 0;

            foreach (var (container, throughput) in containers)
            {
                var response = database.CreateContainerIfNotExistsAsync(container, throughput).GetAwaiter().GetResult();
                if (response.StatusCode is HttpStatusCode.Created)
                    created++;
            }

            Logger.LogInformation("Ensured {Count} Cosmos containers for {DataSource}.", created, typeof(TData).Name);
            return created == 0
                ? BuildResult.NoChanges($"The {containers.Count} containers of {typeof(TData).Name} already exist.")
                : BuildResult.Success($"Created {created} missing containers for {typeof(TData).Name}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to create the Cosmos containers of {typeof(TData).Name}.");
        }
    }

    /// <summary>Creates the missing containers in the data source model.</summary>
    public override BuildResult UpdateTables()
        => CreateTables();

    /// <summary>Creates the missing containers in the data source model.</summary>
    public override BuildResult UpdateDatabase()
        => CreateTables();

    /// <summary>Drops only the containers mapped by this data source.</summary>
    public override BuildResult DeleteTables()
    {
        if (Settings.Mode == DataSourceMode.ExistingDatabase)
            return Refuse($"Refusing to drop containers: {typeof(TData).Name} is configured as an existing database.");

        try
        {
            using var db = OpenDataSource();
            var database = db.Database.GetCosmosClient().GetDatabase(db.Database.GetCosmosDatabaseId());
            var deleted = 0;
            foreach (var (container, _) in Containers(db))
            {
                try
                {
                    database.GetContainer(container.Id).DeleteContainerAsync().GetAwaiter().GetResult();
                    deleted++;
                }
                catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                }
            }

            return deleted == 0
                ? BuildResult.NoChanges($"None of the containers of {typeof(TData).Name} existed.")
                : BuildResult.Success($"Dropped {deleted} containers of {typeof(TData).Name}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to drop the Cosmos containers of {typeof(TData).Name}.");
        }
    }

    /// <inheritdoc/>
    public override BuildResult CreateMigration()
        => BuildResult.NotSupported("Azure Cosmos DB has no EF Core migrations.");

    /// <inheritdoc/>
    public override BuildResult CreateMigration(string migrationName)
        => BuildResult.NotSupported("Azure Cosmos DB has no EF Core migrations.");

    /// <inheritdoc/>
    public override BuildResult ApplyMigrations()
        => BuildResult.NotSupported("Azure Cosmos DB has no EF Core migrations.");

    /// <inheritdoc/>
    public override Dictionary<string, string> ListMigrations()
        => [];

    /// <inheritdoc/>
    public override BuildResult DeleteMigration(string migrationName, bool force = false)
        => BuildResult.NotSupported("Azure Cosmos DB has no EF Core migrations.");

    /// <summary>
    /// Describes what <see cref="CreateTables"/> creates, since Cosmos has no DDL: the database,
    /// and each container with its partition key, throughput and the record types stored in it.
    /// </summary>
    public override string GenerateCreateScript()
    {
        using var db = OpenDataSource();
        var text = new System.Text.StringBuilder();
        text.Append("-- Azure Cosmos DB for NoSQL: database ").Append(db.Database.GetCosmosDatabaseId());
        AppendThroughput(text, db.Model.GetThroughput());
        text.AppendLine();
        foreach (var (container, throughput) in Containers(db))
        {
            var records = db.Model.GetEntityTypes()
                .Where(entity => !entity.IsOwned() && (entity.GetContainer() ?? entity.ClrType.Name) == container.Id)
                .Select(entity => entity.ClrType.Name);
            text.Append("container ").Append(container.Id)
                .Append(" (partition key ").Append(string.Join(", ", container.PartitionKeyPaths)).Append(')');
            AppendThroughput(text, throughput);
            text.Append(": ").AppendLine(string.Join(", ", records));
        }
        text.AppendLine("-- Every record's TimeStamp is the document's _etag; [DbIndex] attributes are ignored.");
        return text.ToString();
    }

    private static void AppendThroughput(System.Text.StringBuilder text, ThroughputProperties? throughput)
    {
        if (throughput is null)
            return;
        text.Append(throughput.AutoscaleMaxThroughput is { } max
            ? $", autoscale up to {max} RU/s"
            : $", {throughput.Throughput} RU/s");
    }

    /// <inheritdoc/>
    public override BuildResult GenerateMigrationScript(string? start = "0", string? end = null, bool idempotent = false)
        => BuildResult.NotSupported("Azure Cosmos DB has no EF Core migrations.");

    /// <summary>
    /// The model's containers, each with its partition key and configured throughput.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A container has no partition key, or record types sharing it have different ones (a container
    /// has exactly one partition key).
    /// </exception>
    private static IReadOnlyList<(ContainerProperties Container, ThroughputProperties? Throughput)> Containers(DbContext db)
        => db.Model.GetEntityTypes()
            .Where(entity => !entity.IsOwned())
            .GroupBy(entity => entity.GetContainer() ?? entity.ClrType.Name, StringComparer.Ordinal)
            .Select(group =>
            {
                var keys = group
                    .Select(entity => (Entity: entity, Paths: entity.GetPartitionKeyProperties()
                        .Select(property => "/" + CosmosPropertyExtensions.GetJsonPropertyName(property))
                        .ToList()))
                    .ToList();
                var partitionKeyPaths = keys[0].Paths;
                if (partitionKeyPaths.Count == 0)
                    throw new InvalidOperationException($"Cosmos container {group.Key} has no partition key.");
                if (keys.FirstOrDefault(k => !k.Paths.SequenceEqual(partitionKeyPaths)) is { Entity: not null } other)
                    throw new InvalidOperationException(
                        $"Cosmos container {group.Key} is shared by {keys[0].Entity.ClrType.Name} (partition key {string.Join(", ", partitionKeyPaths)}) "
                        + $"and {other.Entity.ClrType.Name} (partition key {string.Join(", ", other.Paths)}); a container has one partition key.");
                var container = partitionKeyPaths.Count == 1
                    ? new ContainerProperties(group.Key, partitionKeyPaths[0])
                    : new ContainerProperties(group.Key, partitionKeyPaths);
                return (container, group.Select(entity => entity.GetThroughput()).FirstOrDefault(t => t is not null));
            })
            .ToList();
}
