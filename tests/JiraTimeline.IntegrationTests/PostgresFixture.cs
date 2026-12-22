using Testcontainers.PostgreSql;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Предоставляет тестам класса временный PostgreSQL и удаляет его после прогона.</summary>
public class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine")
        .WithDatabase("timeline_tests")
        .Build();

    /// <summary>Возвращает параметры только что созданного контейнера.</summary>
    public string Connection => _container.GetConnectionString();

    /// <summary>Запускает контейнер и освобождает его при ошибке подготовки.</summary>
    public async ValueTask InitializeAsync()
    {
        try
        {
            await _container.StartAsync(TestContext.Current.CancellationToken);
        }
        catch
        {
            await _container.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        return _container.DisposeAsync();
    }
}
