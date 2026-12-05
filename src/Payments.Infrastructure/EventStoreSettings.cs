using Microsoft.Extensions.Configuration;

namespace Payments.Infrastructure;

/// <summary>
/// Onde o histórico (event store) fica, lido de <c>EventStore:Mode</c>:
/// <c>SameDatabase</c> (padrão) ou <c>SeparateDatabase</c> (com <c>ConnectionStrings:EventStore</c>).
/// </summary>
public sealed record EventStoreSettings(bool IsSeparate, string StateDatabase, string EventLogDatabase, string? EventLogConnectionString)
{
    public const string SameDatabase = "SameDatabase";
    public const string SeparateDatabase = "SeparateDatabase";

    public static EventStoreSettings From(IConfiguration configuration)
    {
        var state = configuration.GetConnectionString("Payments")
            ?? throw new InvalidOperationException("ConnectionStrings:Payments não configurada.");
        var mode = configuration.GetValue("EventStore:Mode", SameDatabase);

        if (string.Equals(mode, SameDatabase, StringComparison.OrdinalIgnoreCase))
            return new EventStoreSettings(false, Describe(state), Describe(state), null);

        if (!string.Equals(mode, SeparateDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"EventStore:Mode inválido: '{mode}'. Use {SameDatabase} ou {SeparateDatabase}.");

        var log = configuration.GetConnectionString("EventStore")
            ?? throw new InvalidOperationException("EventStore:Mode = SeparateDatabase exige ConnectionStrings:EventStore.");
        return new EventStoreSettings(true, Describe(state), Describe(log), log);
    }

    /// <summary>"servidor/banco", sem usuário nem senha, para mostrar na tela.</summary>
    private static string Describe(string connectionString)
    {
        var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim().ToLowerInvariant(), p => p[1].Trim());
        var server = parts.GetValueOrDefault("server") ?? parts.GetValueOrDefault("host") ?? "?";
        var database = parts.GetValueOrDefault("database") ?? "?";
        return $"{server}/{database}";
    }
}
