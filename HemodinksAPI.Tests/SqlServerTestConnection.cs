using Microsoft.Data.SqlClient;

namespace HemodinksAPI.Tests;

internal static class SqlServerTestConnection
{
    private const string ConnectionStringEnvironmentVariable = "HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING";

    public static void RequireConfigured()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable))
            && Environment.GetEnvironmentVariable("HEMODINKS_TEST_LOCALDB") != "1")
            Assert.Skip("Configure an isolated SQL Server with HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING or opt in to disposable LocalDB with HEMODINKS_TEST_LOCALDB=1.");
    }

    // #471: a migration Baseline cria índices de texto completo e falha (THROW 51000) sem Full-Text Search, como no
    // LocalDB. Sem FTS o teste é ignorado com o motivo; no CI, onde a imagem tem FTS, roda e o gate não aceita skip.
    public static async Task RequireFullTextSearchAsync(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(FULLTEXTSERVICEPROPERTY('IsFullTextInstalled') AS int)";
        if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
            Assert.Skip("SQL Server de teste sem Full-Text Search: as migrations criam índices de texto completo. "
                + "Use a imagem local hemodinks-sqlserver:2022-fts (PRIMEIRA_EXECUCAO.md).");
    }

    // #475: a migration Baseline (DDL + catálogo full-text) no SQL Server recém-criado do CI, com o runner ocupado pela
    // suíte em paralelo, passava dos 30 s padrão. Mesmo limite que FullMigrationReplaySqlServerTests já usa.
    private const int MigrationCommandTimeoutSeconds = 120;

    public static string Create(string databaseName)
    {
        var configuredConnectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configuredConnectionString))
        {
            var builder = new SqlConnectionStringBuilder(configuredConnectionString)
            {
                InitialCatalog = databaseName,
                CommandTimeout = MigrationCommandTimeoutSeconds
            };

            return builder.ConnectionString;
        }

        return $"Server=(localdb)\\MSSQLLocalDB;Database={databaseName};Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True;Command Timeout={MigrationCommandTimeoutSeconds}";
    }
}
