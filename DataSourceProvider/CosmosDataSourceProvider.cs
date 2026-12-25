using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Gears.Data.Cosmos;

/// <summary>The base data source provider for Azure Cosmos DB data sources.</summary>
/// <typeparam name="TData">The concrete Cosmos data source type.</typeparam>
/// <typeparam name="TRecord">The record interface served by the data source.</typeparam>
/// <remarks>
/// CRUD behavior is the base <see cref="DataSourceProvider{TData, TRecord, TKey}"/>'s, whose
/// async methods stay async end to end (Cosmos refuses blocking I/O unless told otherwise).
/// </remarks>
[DataSourceProvider(DataSourceProvider.Cosmos)]
public abstract class CosmosDataSourceProvider<TData, TRecord> : DataSourceProvider<TData, TRecord, Key>
    where TData : DbContext, IDatabaseSource<TRecord, Key>
    where TRecord : IRecord
{
    /// <summary>Initializes a new Cosmos DB provider.</summary>
    /// <param name="logger">The provider logger.</param>
    /// <param name="factory">The Cosmos data source factory.</param>
    protected CosmosDataSourceProvider(ILogger logger, CosmosDataSourceFactory factory)
        : base(logger, factory)
    {
    }

    /// <summary>Cosmos DB has no built-in Gears.Data file store.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override IFileStore OpenFileStore()
        => throw new NotSupportedException("Azure Cosmos DB doesn't provide an IFileStore in Gears.Data.Cosmos.");
}
