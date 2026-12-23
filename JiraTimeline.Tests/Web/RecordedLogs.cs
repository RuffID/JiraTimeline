using Microsoft.Extensions.Logging;

namespace JiraTimeline.Tests.Web;

/// <summary>Сохраняет уровень и итоговый текст каждой записи проверяемого обработчика.</summary>
internal class RecordedLogs<T> : ILogger<T>
{
    public List<(LogLevel Level, string Text)> Entries { get; } = [];

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        return null;
    }

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception) + exception));
    }
}
