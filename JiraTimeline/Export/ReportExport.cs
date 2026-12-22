using System.Security.Claims;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Export;

/// <summary>Проверяет доступность выгрузки и возвращает готовое содержимое файла.</summary>
public class ReportExport(ExportSelection selection, ILogger<ReportExport> logger)
{
    /// <summary>Формирует файл в памяти, не раскрывая содержимое отчёта в журнале.</summary>
    public async Task<ServiceResult<byte[]>> CreateAsync(ClaimsPrincipal user, ExportQuery? query, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return Reject(ServiceError.Unauthorized);
        }

        try
        {
            if (query is null || query.Keys is null || query.Keys.Length > ReportWorkbook.MAX_ROWS ||
                query.Entries > ReportWorkbook.MAX_ROWS || string.IsNullOrWhiteSpace(query.TimeZone) ||
                !TimeZoneInfo.TryFindSystemTimeZoneById(query.TimeZone, out TimeZoneInfo? zone))
            {
                return Reject(ServiceError.InvalidExport);
            }

            ServiceResult<Report> result = await selection.ReadAsync(user, query, ct);
            if (result.Error is ServiceError error)
            {
                return Reject(error);
            }

            ct.ThrowIfCancellationRequested();
            ReportWorkbook workbook = new(result.Data!, query, zone);
            byte[] data = workbook.Create(ct);
            ct.ThrowIfCancellationRequested();
            logger.LogInformation("Excel сформирован для bootstrap. Задач {Issues}, списаний {Entries}, байт {Bytes}",
                query.Keys.Length, query.Entries, data.Length);
            return ServiceResult<byte[]>.Success(data);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Выгрузка Excel для bootstrap отменена");
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Ошибка выгрузки Excel для bootstrap. Тип {ErrorType}", exception.GetType().Name);
            return ServiceResult<byte[]>.Fail(ServiceError.ExportFailed);
        }
    }

    /// <summary>Записывает только код ожидаемого отказа.</summary>
    private ServiceResult<byte[]> Reject(ServiceError error)
    {
        logger.LogWarning("Выгрузка Excel отклонена. Причина {Reason}", error);
        return ServiceResult<byte[]>.Fail(error);
    }
}
