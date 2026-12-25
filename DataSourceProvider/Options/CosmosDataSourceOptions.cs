using Microsoft.EntityFrameworkCore;

namespace Gears.Data.Cosmos;

/// <summary>Cosmos DB provider options: settings and EF Core configuration.</summary>
public sealed class CosmosDataSourceOptions : EntityFrameworkProviderOptions<DbContextOptionsBuilder>
{
}
