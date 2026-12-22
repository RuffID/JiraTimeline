namespace JiraTimeline.Application.Models;

/// <summary>Результат сценария без зависимости от HTTP.</summary>
public class ServiceResult<T> where T : notnull
{
    public T? Data { get; }
    public ServiceError? Error { get; }

    /// <summary>Сохраняет один из двух взаимоисключающих исходов.</summary>
    private ServiceResult(T? data, ServiceError? error)
    {
        Data = data;
        Error = error;
    }

    /// <summary>Создаёт успешный ответ с полезной нагрузкой.</summary>
    public static ServiceResult<T> Success(T data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new ServiceResult<T>(data, null);
    }

    /// <summary>Сохраняет тип отказа без данных отчёта.</summary>
    public static ServiceResult<T> Fail(ServiceError error)
    {
        return new ServiceResult<T>(default, error);
    }
}
