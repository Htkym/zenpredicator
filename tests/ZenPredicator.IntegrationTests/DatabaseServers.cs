using Docker.DotNet.Models;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace ZenPredicator.IntegrationTests;

internal static class DatabaseServers
{
    public static PostgreSqlContainer PostgreSql() => new PostgreSqlBuilder("postgres:17-alpine")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .WithCreateParameterModifier(BindLoopback)
        .Build();

    public static MsSqlContainer SqlServer() => new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
        .WithPassword(Guid.NewGuid().ToString("N") + "A9!a")
        .WithCreateParameterModifier(BindLoopback)
        .Build();

    private static void BindLoopback(CreateContainerParameters container)
    {
        var ports = container.HostConfig?.PortBindings ?? throw new InvalidOperationException("Missing test database port binding.");
        foreach (var port in ports.Values.SelectMany(x => x))
        {
            port.HostIP = "127.0.0.1";
        }
    }
}
