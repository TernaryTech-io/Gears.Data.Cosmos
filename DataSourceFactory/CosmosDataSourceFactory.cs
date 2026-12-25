using Microsoft.Extensions.Logging;

namespace Gears.Data.Cosmos;

/// <summary>Creates Cosmos DB data sources.</summary>
public sealed class CosmosDataSourceFactory : EFCoreDataSourceFactory
{
    /// <summary>Initializes a new Cosmos DB data source factory.</summary>
    /// <param name="services">The service provider.</param>
    /// <param name="options">The provider options.</param>
    /// <param name="logFactory">The logger factory.</param>
    public CosmosDataSourceFactory(IServiceProvider services, CosmosDataSourceOptions options, ILoggerFactory logFactory)
        : base(services, options, logFactory)
    {
    }
}
