using Kaban.Worker.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kaban.Tests.Infrastructure.Fixtures;

internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _name = "kaban_qa_" + Guid.NewGuid().ToString("N");
    private readonly string _adminConnection = new NpgsqlConnectionStringBuilder(
        Environment.GetEnvironmentVariable("KABAN_TEST_POSTGRES"))
    {
        Pooling = false,
        Timeout = 10,
        CommandTimeout = 20
    }.ConnectionString;

    private bool _created;

    public string ConnectionString => new NpgsqlConnectionStringBuilder(_adminConnection)
    {
        Database = _name
    }.ConnectionString;

    public KabanDatabaseContext OpenContext() => new(new DbContextOptionsBuilder<KabanDatabaseContext>()
        .UseNpgsql(ConnectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    public async Task InitializeAsync()
    {
        await ExecuteAdminAsync($"CREATE DATABASE {_name}");
        _created = true;
        await using var db = OpenContext();
        await db.Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (!_created)
            return;

        await ExecuteAdminAsync($"DROP DATABASE {_name} WITH (FORCE)");
        _created = false;
    }

    private async Task ExecuteAdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync();
    }
}
