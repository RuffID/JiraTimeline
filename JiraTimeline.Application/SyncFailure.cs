using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JiraTimeline.Application;

/// <summary>Передаёт в журнал только причины проверок приложения и проверенную ссылку на задачу.</summary>
public static class SyncFailure
{
    private static readonly object ReasonKey = new();
    private static readonly object IssueKey = new();
    private static readonly object UnstableIssueKey = new();

    /// <summary>Отмечает расхождение данных одной задачи, требующее перечитывания всей карточки.</summary>
    public static void MarkUnstableIssue(InvalidDataException failure)
    {
        failure.Data[UnstableIssueKey] = true;
    }

    /// <summary>Разрешает отложить только нестабильную задачу, исключая ошибки справочников и повреждённые записи.</summary>
    public static bool CanDefer(InvalidDataException failure)
    {
        return failure.Data[UnstableIssueKey] is true;
    }

    /// <summary>Сохраняет тип ошибки данных и помечает постоянный текст проверки как безопасный.</summary>
    public static InvalidDataException Invalid([ConstantExpected] string reason, string? key = null)
    {
        return Create(reason, key);
    }

    /// <summary>Указывает имя поля из контракта, не включая его значение.</summary>
    public static InvalidDataException MissingField([ConstantExpected] string field)
    {
        return Create($"Нет обязательного поля Jira {field}.", null);
    }

    /// <summary>Отделяет тексты собственных проверок от сообщений сторонних исключений того же типа.</summary>
    private static InvalidDataException Create(string reason, string? key)
    {
        InvalidDataException failure = new(reason);
        failure.Data[ReasonKey] = reason;
        SetIssue(failure, key);
        return failure;
    }

    /// <summary>Привязывает сбой к текущей задаче, не сохраняя произвольный текст из Jira.</summary>
    public static void SetIssue(Exception failure, string? key, string? id = null)
    {
        if (key is { Length: <= 64 } && Regex.IsMatch(key, @"\A[A-Z][A-Z0-9_]*-[1-9][0-9]*\z"))
        {
            failure.Data[IssueKey] = key;
        }
        else if (IssueId(id) is string label)
        {
            failure.Data[IssueKey] = label;
        }
    }

    /// <summary>Возвращает только идентификатор, прошедший проверку формата.</summary>
    public static string Issue(Exception failure, string? fallbackId = null)
    {
        return failure.Data[IssueKey] as string ?? IssueId(fallbackId) ?? "—";
    }

    /// <summary>Показывает числовой ID, когда Jira не передала ключ.</summary>
    private static string? IssueId(string? id)
    {
        if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0)
        {
            return "ID " + number.ToString(CultureInfo.InvariantCulture);
        }

        return null;
    }

    /// <summary>Не раскрывает сообщения библиотек, которые могут содержать запрос или ответ сервера.</summary>
    public static string Reason(Exception failure)
    {
        if (failure.Data[ReasonKey] is string reason)
        {
            return reason;
        }

        return failure switch
        {
            JsonException => "Не удалось разобрать JSON.",
            FormatException => "Некорректный формат значения.",
            KeyNotFoundException => "Отсутствует ожидаемое поле или ключ.",
            InvalidDataException => "Некорректные данные.",
            _ => "Подробности недоступны."
        };
    }
}
