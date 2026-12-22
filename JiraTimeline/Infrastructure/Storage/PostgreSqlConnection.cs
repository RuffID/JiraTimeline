using Npgsql;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Единая настройка Npgsql для сайта и явно запрошенной работы tooling с конфигурацией узла.</summary>
public static class PostgreSqlConnection
{
    /// <summary>Подключается к локальному PostgreSQL без TLS, если режим не задан явно.</summary>
    public static string Configure(string connection)
    {
        NpgsqlConnectionStringBuilder settings = new(connection);
        if (string.IsNullOrWhiteSpace(settings.Host) || !settings.ShouldSerialize("Port")
            || string.IsNullOrWhiteSpace(settings.Database) || string.IsNullOrWhiteSpace(settings.Username))
        {
            throw new InvalidOperationException("В ConnectionStrings.PostgreSQL нужны Host, Port, Database и Username.");
        }

        if (!settings.ShouldSerialize("SSL Mode"))
        {
            settings.SslMode = SslMode.Disable;
        }

        return settings.ConnectionString;
    }
}
