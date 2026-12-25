using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Gears.Data.Cosmos;

/// <summary>Dependency-injection registration helpers for Azure Cosmos DB.</summary>
public static class CosmosBuilderExtensions
{
    /// <summary>Registers a Cosmos data source using settings configured in code.</summary>
    public static IServiceCollection UseCosmosDataSource<TInterface>(
        this IServiceCollection services,
        Action<DatabaseSettings> configureSettings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseCosmosDataSource(
            typeof(TInterface),
            DependenctInjectionExtentions.CreateSettings(configureSettings),
            configureProvider);

    /// <inheritdoc cref="UseCosmosDataSource{TInterface}(IServiceCollection, Action{DatabaseSettings}, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseCosmosDataSource<TInterface>(
        this IServiceCollection services,
        Action<DatabaseSettings> configureSettings,
        Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseCosmosDataSource<TInterface>(
            configureSettings,
            DependenctInjectionExtentions.Adapt(configureOptions));

    /// <summary>Registers a Cosmos data source for a record interface resolved at runtime.</summary>
    public static IServiceCollection UseCosmosDataSource(
        this IServiceCollection services,
        Type interfaceType,
        Action<DatabaseSettings> configureSettings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.UseCosmosDataSource(
            interfaceType,
            DependenctInjectionExtentions.CreateSettings(configureSettings),
            configureProvider);

    /// <summary>Registers a Cosmos data source using existing settings.</summary>
    public static IServiceCollection UseCosmosDataSource<TInterface>(
        this IServiceCollection services,
        DatabaseSettings settings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseCosmosDataSource(typeof(TInterface), settings, configureProvider);

    /// <inheritdoc cref="UseCosmosDataSource{TInterface}(IServiceCollection, DatabaseSettings, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseCosmosDataSource<TInterface>(
        this IServiceCollection services,
        DatabaseSettings settings,
        Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseCosmosDataSource(
            typeof(TInterface),
            settings,
            DependenctInjectionExtentions.Adapt(configureOptions));

    /// <summary>Registers a Cosmos data source for a runtime record interface using existing settings.</summary>
    public static IServiceCollection UseCosmosDataSource(
        this IServiceCollection services,
        Type interfaceType,
        DatabaseSettings settings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.AddDataSource<CosmosDataSourceOptions, DbContextOptionsBuilder>(
            interfaceType,
            DataSourceProvider.Cosmos,
            settings,
            ApplyDefaults,
            configureProvider);

    /// <summary>Registers a named Cosmos data source from configuration.</summary>
    public static IServiceCollection UseCosmosDataSource<TInterface>(
        this IServiceCollection services,
        IConfiguration configuration,
        string name,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseCosmosDataSource(
            typeof(TInterface),
            DependenctInjectionExtentions.ReadSettings(configuration, name),
            configureProvider);

    /// <inheritdoc cref="UseCosmosDataSource{TInterface}(IServiceCollection, IConfiguration, string, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseCosmosDataSource<TInterface>(
        this IServiceCollection services,
        IConfiguration configuration,
        string name,
        Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseCosmosDataSource<TInterface>(
            configuration,
            name,
            DependenctInjectionExtentions.Adapt(configureOptions));

    /// <summary>Registers a named Cosmos data source for a runtime record interface.</summary>
    public static IServiceCollection UseCosmosDataSource(
        this IServiceCollection services,
        Type interfaceType,
        IConfiguration configuration,
        string name,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.UseCosmosDataSource(
            interfaceType,
            DependenctInjectionExtentions.ReadSettings(configuration, name),
            configureProvider);

    /// <summary>Applies the connection string, required database name, timeout and synchronous-call policy.</summary>
    /// <exception cref="TernaryDataSettingsException">The Cosmos database name is missing.</exception>
    public static void ApplyDefaults(DatabaseSettings settings, DbContextOptionsBuilder options)
    {
        if (string.IsNullOrWhiteSpace(settings.DatabaseName))
            throw new TernaryDataSettingsException(
                nameof(CosmosBuilderExtensions),
                [new(SettingsSeverity.Error, nameof(DatabaseSettings.DatabaseName), "Azure Cosmos DB requires a database name.")]);

        options
            .UseCosmos(
                settings.ConnectionString,
                settings.DatabaseName,
                cosmos => cosmos.RequestTimeout(TimeSpan.FromSeconds(settings.ExecutionTimeout)))
            .ConfigureWarnings(warnings => warnings.Ignore(CosmosEventId.SyncNotSupported));
    }
}
