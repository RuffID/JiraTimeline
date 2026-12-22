using System.IO.Compression;
using System.Text.Json;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Сохраняет граф строк вместе с комментариями, исключёнными из браузерного контракта.</summary>
public record ReportArchive(ImportRow Snapshot, List<JiraProject> Projects)
{
    /// <summary>Сжимает прежние задачи потоком без материализации второго полного графа.</summary>
    public static async Task<byte[]> PackAsync(string site, DateTimeOffset updated,
        IAsyncEnumerable<IssueRow> issues, List<JiraProject> projects, CancellationToken ct)
    {
        using MemoryStream buffer = new();
        await using (GZipStream gzip = new(buffer, CompressionLevel.Fastest, true))
        {
            var archive = new { Snapshot = new { Site = site, Updated = updated, Issues = issues }, Projects = projects };
            await JsonSerializer.SerializeAsync(gzip, archive, cancellationToken: ct);
        }

        return buffer.ToArray();
    }

    /// <summary>Проверяет принадлежность копии до замены снимка.</summary>
    public static ReportArchive Unpack(byte[] bytes, string site)
    {
        using MemoryStream buffer = new(bytes);
        using GZipStream gzip = new(buffer, CompressionMode.Decompress);
        ReportArchive archive = JsonSerializer.Deserialize<ReportArchive>(gzip)
            ?? throw new InvalidDataException("Пустая копия отчёта.");
        SiteBinding.EnsureSameSite(site, [archive.Snapshot.Site]);
        return archive;
    }
}
