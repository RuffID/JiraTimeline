using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Без аргументов строит только модель. Пользователь включает чтение конфигурации для применения миграций.</summary>
public class TimelineContextFactory : IDesignTimeDbContextFactory<TimelineContext>
{
    /// <inheritdoc />
    public TimelineContext CreateDbContext(string[] args)
    {
        DbContextOptionsBuilder<TimelineContext> builder = new();
        if (args is ["--configured"])
        {
            IConfigurationRoot config = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("Config/config.json", optional: false)
                .Build();
            string connection = config.GetConnectionString("PostgreSQL")
                ?? throw new InvalidOperationException("Не задана ConnectionStrings.PostgreSQL.");
            builder.UseNpgsql(PostgreSqlConnection.Configure(connection));
        }
        else if (args.Length == 0)
        {
            builder.UseNpgsql();
        }
        else
        {
            throw new ArgumentException("Неизвестный параметр design-time контекста.", nameof(args));
        }

        return new TimelineContext(builder.Options);
    }
}
