using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net;
using System.Reflection;

namespace Gears.Data.Cosmos;

/// <summary>
/// The base for Azure Cosmos DB data sources. Records are stored in containers with
/// <see cref="Key"/>-based document ids and id partition keys, owned values embedded in
/// documents, and <see cref="IRecord.TimeStamp"/> mapped to the server-managed ETag.
/// </summary>
/// <typeparam name="TData">The concrete Cosmos data source type.</typeparam>
/// <typeparam name="TRecord">The record interface served by the data source.</typeparam>
[DataSourceProvider(DataSourceProvider.Cosmos)]
public abstract class CosmosDataSource<TData, TRecord>
    : EFCoreDataSource<TData, TRecord, Key>, IDatabaseSource, IDataSource
    where TData : DbContext, IDatabaseSource<TRecord, Key>
    where TRecord : IRecord
{
    private HashSet<string> _sharedContainers = [];

    /// <summary>Initializes a new Cosmos data source.</summary>
    /// <param name="settings">The database settings.</param>
    /// <param name="options">The EF Core options.</param>
    /// <param name="logger">The data source logger.</param>
    protected CosmosDataSource(DatabaseSettings settings, DbContextOptions options, ILogger logger)
        : base(settings, options, logger)
    {
    }

    /// <summary>
    /// Whether the account answers and the database exists. A missing database, a refused key, or
    /// an unreachable endpoint is <see langword="false"/> (and logged), as <c>CanConnect</c> is
    /// for the relational providers.
    /// </summary>
    /// <inheritdoc/>
    public override bool TestConnection()
        => TestConnectionAsync().GetAwaiter().GetResult();

    /// <inheritdoc cref="TestConnection"/>
    public override async Task<bool> TestConnectionAsync(CancellationToken token = default)
    {
        try
        {
            await Database.GetCosmosClient()
                .GetDatabase(Database.GetCosmosDatabaseId())
                .ReadAsync(cancellationToken: token);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            Logger.LogInformation("The Cosmos database of {DataSource} doesn't exist.", GetType().Name);
            return false;
        }
        catch (Exception ex) when (ex is CosmosException or HttpRequestException
            || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "Couldn't reach the Cosmos account of {DataSource}: {Message}", GetType().Name, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Stores dates and times as fixed-width UTC text (<c>2026-11-26T10:00:00.0000000Z</c>) and
    /// times of day as <c>HH:mm:ss.fffffff</c>. Cosmos compares strings as text, and EF's default
    /// trims trailing zeros (<c>…00Z</c>, <c>…00.12Z</c>), which then sort out of time order
    /// (<c>.</c> sorts before <c>Z</c>), so ranges and <c>OrderBy</c> on dates went wrong.
    /// A date and time without a kind is taken as UTC; a local one is converted to UTC.
    /// </summary>
    /// <inheritdoc/>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeTextConverter>();
        configurationBuilder.Properties<TimeOnly>().HaveConversion<TimeOfDayTextConverter>();
    }

    /// <inheritdoc/>
    protected override void AutoBuildModel(ModelBuilder builder)
    {
        var recordInterface = GetType().RecordInterfaceType()
            ?? throw new InvalidOperationException("The Cosmos data source does not declare a record interface.");
        var recordTypes = recordInterface.Assembly.GetTypesByInterface(recordInterface)
            .Where(IsValidType)
            .ToList();
        _sharedContainers = recordTypes
            .GroupBy(ContainerName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        base.AutoBuildModel(builder);
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder ConfigureKey(EntityTypeBuilder builder)
    {
        builder.HasKey(nameof(IRecord.Id));
        builder.Property(nameof(IRecord.Id))
            .ToJsonProperty("id")
            .HasConversion(new KeyStringConverter().ToValueConverter())
            .HasValueGenerator<KeyValueGenerator>()
            .ValueGeneratedOnAdd();
        builder.HasPartitionKey(nameof(IRecord.Id));
        return builder;
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder ConfigureExternalKey(EntityTypeBuilder builder, Type recordType)
    {
        var properties = ExternalKeys.Properties(recordType);
        if (properties.Count != 1 || properties[0].PropertyType != typeof(string))
            throw new NotSupportedException(
                $"{recordType.Name} needs exactly one string [Key] for Cosmos external records; Cosmos external containers must be partitioned on /id.");

        base.ConfigureExternalKey(builder, recordType);
        var key = properties[0].Name;
        builder.Property(key)
            .ToJsonProperty("id")
            .ValueGeneratedNever();
        builder.HasPartitionKey(key);
        return builder;
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildEntity(ModelBuilder modelBuilder, Type recordType)
    {
        var builder = base.BuildEntity(modelBuilder, recordType);
        builder.ToContainer(ContainerName(recordType));
        if (_sharedContainers.Contains(ContainerName(recordType)))
            builder.HasDiscriminator();
        else
            builder.HasNoDiscriminator();
        return builder;
    }

    /// <inheritdoc/>
    protected override PropertyBuilder BuildProperty(EntityTypeBuilder builder, PropertyInfo property)
    {
        var propertyBuilder = base.BuildProperty(builder, property);
        var isExternalKey = property.DeclaringType is { } declaringType
            && ExternalKeys.IsExternal(declaringType)
            && ExternalKeys.Properties(declaringType).Any(key => key.Name == property.Name);
        if (property.Name != nameof(IRecord.Id) && !isExternalKey)
        {
            var name = Settings.Naming.ColumnName(property.Name, property.GetCustomAttribute<DbColumnAttribute>()?.Name);
            if (name != property.Name)
                propertyBuilder.ToJsonProperty(name);
        }

        if (property.PropertyType == typeof(Key))
            propertyBuilder.HasConversion(new KeyStringConverter().ToValueConverter());

        if (property.VersionAttribute() is not null)
        {
            propertyBuilder
                .ToJsonProperty("_etag")
                .HasConversion(new ValueConverter<object?, string?>(
                    value => value as string,
                    value => value))
                .IsETagConcurrency();
        }
        return propertyBuilder;
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildIndexes(EntityTypeBuilder builder, Type type)
    {
        var indexed = type.GetProperties()
            .Select(property => (Property: property, Index: property.GetCustomAttribute<DbIndexAttribute>()))
            .Where(p => p.Index is not null)
            .ToList();
        // One warning per index: a property of its own, or a group sharing a GroupId.
        var indexes = indexed.Where(p => p.Index!.GroupId < 0).Select(p => new[] { p })
            .Concat(indexed.Where(p => p.Index!.GroupId >= 0).GroupBy(p => p.Index!.GroupId).Select(g => g.ToArray()));
        foreach (var index in indexes)
        {
            Logger.LogWarning(
                "{Entity}: ignored DbIndex {Index} on ({Properties}); Cosmos does not provide secondary unique indexes.",
                type.Name,
                index.Select(p => p.Index!.Name).FirstOrDefault(name => !string.IsNullOrEmpty(name)) ?? "(unnamed)",
                string.Join(", ", index.Select(p => p.Property.Name)));
        }
        return builder;
    }

    /// <inheritdoc/>
    protected override IndexBuilder BuildIndex(EntityTypeBuilder builder, IGrouping<long, PropertyInfo> group)
        => throw new NotSupportedException("Cosmos DB indexes are not configured through DbIndexAttribute.");

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildOwnsOne(EntityTypeBuilder builder, Type recordType, PropertyInfo property)
    {
        builder.OwnsOne(property.PropertyType, property.Name, owned =>
            ConfigureOwned(owned, property, property.PropertyType));
        return builder;
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildOwnsMany(EntityTypeBuilder builder, Type recordType, PropertyInfo property)
    {
        if (!property.PropertyType.IsEnumerableOrCollection())
            throw new ArgumentException("A property marked with DbOwnsMany must be a collection type.");

        var elementType = property.PropertyType.GetCollectionTypeVariable();
        builder.OwnsMany(elementType, property.Name, owned =>
            ConfigureOwned(owned, property, elementType));
        return builder;
    }

    /// <inheritdoc/>
    protected override void BuildPrimitiveCollection(EntityTypeBuilder builder, PropertyInfo property)
    {
        var collection = builder.PrimitiveCollection(property.PropertyType, property.Name);
        var name = Settings.Naming.ColumnName(property.Name, property.GetCustomAttribute<DbColumnAttribute>()?.Name);
        if (name != property.Name)
            collection.ToJsonProperty(name);
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildHasOne(EntityTypeBuilder builder, Type recordType, PropertyInfo property)
    {
        builder.Ignore(property.Name);
        return builder;
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildHasMany(EntityTypeBuilder builder, Type recordType, PropertyInfo property)
    {
        if (property.GetCustomAttribute<DbHasManyAttribute>()?.StoreAsCollection == true)
            return base.BuildHasMany(builder, recordType, property);
        builder.Ignore(property.Name);
        return builder;
    }

    /// <summary>A date and time as fixed-width UTC ISO 8601 text, which sorts in time order.</summary>
    internal sealed class UtcDateTimeTextConverter : ValueConverter<DateTime, string>
    {
        public UtcDateTimeTextConverter()
            : base(
                value => ToUtc(value).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
                text => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal))
        {
        }

        private static DateTime ToUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Local => value.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            _ => value
        };
    }

    /// <summary>A time of day as fixed-width text, which sorts in time order.</summary>
    internal sealed class TimeOfDayTextConverter : ValueConverter<TimeOnly, string>
    {
        public TimeOfDayTextConverter()
            : base(
                value => value.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                text => TimeOnly.Parse(text, CultureInfo.InvariantCulture))
        {
        }
    }

    private string ContainerName(Type type)
        => Settings.Naming.TableName(type.Name, type.TableAttribute()?.Name);

    private static void ConfigureOwned(OwnedNavigationBuilder owned, PropertyInfo navigation, Type type)
    {
        var navigationName = navigation.GetCustomAttribute<DbColumnAttribute>()?.Name;
        if (navigationName is not null)
            owned.ToJsonProperty(navigationName);

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.Ignore())
            {
                owned.Ignore(property.Name);
                continue;
            }
            if (property.GetCustomAttribute<DbOwnsOneAttribute>() is not null)
            {
                owned.OwnsOne(property.PropertyType, property.Name, inner =>
                    ConfigureOwned(inner, property, property.PropertyType));
                continue;
            }
            if (property.GetCustomAttribute<DbOwnsManyAttribute>() is not null && property.PropertyType.IsEnumerableOrCollection())
            {
                var elementType = property.PropertyType.GetCollectionTypeVariable();
                owned.OwnsMany(elementType, property.Name, inner =>
                    ConfigureOwned(inner, property, elementType));
                continue;
            }
            if (property.GetCustomAttribute<DbRelationAttribute>() is not null)
            {
                owned.Ignore(property.Name);
                continue;
            }
            var name = property.GetCustomAttribute<DbColumnAttribute>()?.Name;
            if (name is not null)
                owned.Property(property.PropertyType, property.Name).ToJsonProperty(name);
        }
    }
}
