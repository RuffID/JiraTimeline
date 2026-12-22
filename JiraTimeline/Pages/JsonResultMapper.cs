using JiraTimeline.Application.Models;
using Microsoft.AspNetCore.Mvc;

namespace JiraTimeline.Pages;

/// <summary>Сопоставляет ожидаемые отказы с единым JSON-контрактом.</summary>
public static class JsonResultMapper
{
    /// <summary>Возвращает данные или один безопасный текст ошибки.</summary>
    public static JsonResult ToJson<T>(this ServiceResult<T> result) where T : notnull
    {
        if (result.Error is null)
        {
            return new JsonResult(new { success = true, data = result.Data });
        }

        (int code, string message) = result.Error switch
        {
            ServiceError.Unauthorized => (401, "Войдите с логином и паролем администратора."),
            ServiceError.InvalidRange => (400, "Проверьте границы периода и страницу отчёта."),
            ServiceError.InvalidExport => (400, "Проверьте параметры выгрузки или выберите меньший период."),
            ServiceError.ExportFailed => (500, "Не удалось создать файл Excel. Повторите выгрузку позже."),
            ServiceError.Busy => (409, "Синхронизация уже выполняется."),
            ServiceError.StaleReport => (409, "Отчёт изменился. Обновите страницу и повторите действие."),
            ServiceError.InvalidSchedule => (400, "Укажите состояние расписания и время в формате ЧЧ:ММ."),
            ServiceError.MissingEntry => (404, "Списание отсутствует в текущем отчёте."),
            ServiceError.MissingIssue => (404, "Задача или страница отсутствует в текущем отчёте."),
            ServiceError.DiscussionUnavailable => (502, "Не удалось получить данные из Jira. Попробуйте ещё раз."),
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };

        return new JsonResult(new { success = false, message }) { StatusCode = code };
    }
}
