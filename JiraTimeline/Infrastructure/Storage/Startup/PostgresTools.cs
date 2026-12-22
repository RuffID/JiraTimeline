using System.Globalization;
using EFCoreLibrary.Maintenance.Abstractions;
using EFCoreLibrary.Maintenance.Backup;
using EFCoreLibrary.Maintenance.Coordination;
using EFCoreLibrary.Maintenance.Errors;
using EFCoreLibrary.Maintenance.Models;
using EFCoreLibrary.Maintenance.Options;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace JiraTimeline.Infrastructure.Storage.Startup;

/// <summary>Определяет major из рукопожатия Npgsql. Не ищет программы в текущем каталоге и PATH.</summary>
public class PostgresTools(TimelineContext db, IBackupProcessRunner runner, ILogger<PostgresTools> logger) : IPostgresTools
{
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public async Task<DumpOptions> DetectAsync(string directory, CancellationToken ct)
    {
        NpgsqlConnectionStringBuilder settings = new(db.Database.GetConnectionString())
        {
            Pooling = false
        };
        DumpSupport.Host(settings.Host ?? "");
        int version;
        try
        {
            version = await ReadVersionAsync(settings, ct);
        }
        catch (PostgresException failure) when (failure.SqlState == PostgresErrorCodes.InvalidCatalogName)
        {
            // До первого CREATE целевой БД ещё нет. Служебная база расположена на том же сервере.
            settings.Database = "postgres";
            version = await ReadVersionAsync(settings, ct);
        }

        string major = version.ToString(CultureInfo.InvariantCulture);
        string executable = await FindAsync(version, ct);
        logger.LogInformation("Проверены PostgreSQL и pg_dump версии {Major}", version);
        return new DumpOptions(executable, directory, major, CleanupTimeout);
    }

    /// <summary>Читает версию без SQL-запросов и не меняет соединение контекста EF.</summary>
    private static async Task<int> ReadVersionAsync(NpgsqlConnectionStringBuilder settings, CancellationToken ct)
    {
        await using NpgsqlConnection connection = new(settings.ConnectionString);

        await connection.OpenAsync(ct);
        return connection.PostgreSqlVersion.Major;
    }

    /// <summary>Сверяет фактическую версию, включая установку через системный пакет Linux.</summary>
    private async Task<string> FindAsync(int version, CancellationToken ct)
    {
        using MaintenanceBudget budget = new(TimeSpan.FromSeconds(30), ct);

        foreach (string path in Candidates(version).Where(File.Exists))
        {
            ProcessCommand command = new(path, ["--version"], new Dictionary<string, string> { ["LC_ALL"] = "C" });
            ProcessResult result = await runner.RunAsync(command, budget, CleanupTimeout);
            try
            {
                DumpSupport.ValidateVersion(result, @"^pg_dump \(PostgreSQL\) ([0-9]+)(?:\.|\s|$)",
                    version.ToString(CultureInfo.InvariantCulture));
                return path;
            }
            catch (MaintenanceException failure) when (failure.Code == MaintenanceError.UnsupportedCapability)
            {
                logger.LogWarning("Установленный pg_dump не подходит для PostgreSQL {Major}", version);
            }
        }

        logger.LogCritical("Не найден совместимый pg_dump для PostgreSQL {Major}. Установите клиент на узле сайта.", version);
        throw new MaintenanceException(MaintenanceError.UnsupportedCapability);
    }

    /// <summary>Версионные каталоги имеют приоритет перед системными ссылками.</summary>
    public static IEnumerable<string> Candidates(int version)
    {
        if (version < 10)
        {
            throw new MaintenanceException(MaintenanceError.UnsupportedCapability);
        }

        string major = version.ToString(CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows())
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (Path.IsPathFullyQualified(programs))
            {
                yield return Path.Combine(programs, "PostgreSQL", major, "bin", "pg_dump.exe");
            }

            yield return Path.Combine(@"D:\Programs\PostgreSQL", major, "bin", "pg_dump.exe");
            yield break;
        }

        yield return $"/usr/lib/postgresql/{major}/bin/pg_dump";
        yield return $"/usr/pgsql-{major}/bin/pg_dump";
        yield return "/usr/local/bin/pg_dump";
        yield return "/usr/bin/pg_dump";
    }
}
