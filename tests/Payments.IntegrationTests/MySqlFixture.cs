using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MySql.Data.MySqlClient;
using Payments.Application;
using Payments.Infrastructure;
using Testcontainers.MySql;

namespace Payments.IntegrationTests;

/// <summary>
/// Um MySQL 8.4 real (Testcontainers), com a tabela legada payments criada pelo MESMO script do docker-compose.
/// As tabelas do event store (es_*) são criadas pela Marraia.EventSourcing no startup. Exige Docker rodando.
/// </summary>
public sealed class MySqlFixture : IAsyncLifetime
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4")
        .WithDatabase("payments")
        .WithUsername("payments")
        .WithPassword("payments")
        .Build();

    public ServiceProvider Services { get; private set; } = null!;
    public string ConnectionString { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString().TrimEnd(';') + ";SslMode=Disabled;AllowPublicKeyRetrieval=True";

        await using (var connection = new MySqlConnection(ConnectionString))
            await connection.ExecuteAsync(await File.ReadAllTextAsync(LegacyInitScript()));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Payments"] = ConnectionString,
                ["LegacyCapture:Enabled"] = "false",          // os testes chamam a reconciliação quando querem
                ["LegacyCapture:AutoImportBaseline"] = "true", // carga inicial no startup, como na API
            })
            .Build();

        Services = new ServiceCollection()
            .AddLogging()
            .AddApplication()
            .AddInfrastructure(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // Startup da biblioteca: cria o schema es_*, valida a tabela mapeada e faz a carga inicial.
        foreach (var hosted in Services.GetServices<IHostedService>())
            await hosted.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await Services.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>Executa o serviço num escopo próprio, como numa requisição HTTP.</summary>
    public async Task<TResult> RunAsync<T, TResult>(Func<T, Task<TResult>> action) where T : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<T>());
    }

    /// <summary>Executa SQL direto na tabela, como faria um processo legado.</summary>
    public async Task<int> LegacySqlAsync(string sql, object? args = null)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        return await connection.ExecuteAsync(sql, args);
    }

    public async Task<T?> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        return await connection.ExecuteScalarAsync<T>(sql, args);
    }

    private static string LegacyInitScript()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Payments.slnx")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada."),
            "docker", "mysql", "init", "01-legacy-payments.sql");
    }
}

[CollectionDefinition(nameof(MySqlCollection))]
public sealed class MySqlCollection : ICollectionFixture<MySqlFixture>;
