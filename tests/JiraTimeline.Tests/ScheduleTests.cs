using System.Security.Claims;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет минуту запуска без таймеров, реальной Jira и БД.</summary>
public class ScheduleTests
{
    /// <summary>Проверяет серверную дату, пропущенный запуск и повтор в ту же минуту.</summary>
    [Fact]
    public async Task RunsOncePerServerDayAfterEnabling()
    {
        // Arrange
        CancellationToken ct = TestContext.Current.CancellationToken;
        Clock clock = new();
        Store store = new();
        SyncQueue queue = new();
        ScheduleService service = new(store, queue, clock, NullLogger<ScheduleService>.Instance);
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));

        // Act
        await service.TickAsync(ct);
        bool disabled = queue.Current().Running;
        await service.SaveAsync(admin, true, "00:02", ct);
        await service.TickAsync(ct);
        bool missed = queue.Current().Running;
        await service.SaveAsync(admin, true, "00:03", ct);
        await service.TickAsync(ct);
        SyncState state = queue.Current();
        if (state.Running)
        {
            await queue.WaitAsync(ct);
            await store.MarkAsync(state.ScheduledFor!.Value, ct);
            queue.Complete(null);
        }
        await service.TickAsync(ct);

        // Assert
        Assert.False(disabled);
        Assert.False(missed);
        Assert.True(state.Running);
        Assert.True(state.Scheduled);
        Assert.False(state.ProjectsOnly);
        Assert.Equal(new DateOnly(2026, 12, 22), store.Value.LastRun);
        Assert.False(queue.Current().Running);
    }

    /// <summary>Не прерывает работу, уже запущенную вручную, и не ставит вторую команду.</summary>
    [Fact]
    public async Task SkipsBusyQueue()
    {
        // Arrange
        CancellationToken ct = TestContext.Current.CancellationToken;
        Store store = new();
        await store.SaveAsync(true, new TimeOnly(0, 3), ct);
        SyncQueue queue = new();
        queue.Start();
        ScheduleService service = new(store, queue, new Clock(), NullLogger<ScheduleService>.Instance);

        // Act
        await service.TickAsync(ct);

        // Assert
        Assert.True(queue.Current().Running);
        Assert.False(queue.Current().Scheduled);
        Assert.Null(store.Value.LastRun);
    }

    /// <summary>Не записывает данные гостя и неверный формат времени.</summary>
    [Fact]
    public async Task RejectsInvalidSchedule()
    {
        // Arrange
        CancellationToken ct = TestContext.Current.CancellationToken;
        Store store = new();
        ScheduleService service = new(store, new SyncQueue(), new Clock(), NullLogger<ScheduleService>.Instance);
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));

        // Act
        var denied = await service.SaveAsync(new ClaimsPrincipal(), true, "10:00", ct);
        var invalid = await service.SaveAsync(admin, true, "24:00", ct);
        var missing = await service.SaveAsync(admin, null, "10:00", ct);

        // Assert
        Assert.Equal(ServiceError.Unauthorized, denied.Error);
        Assert.Equal(ServiceError.InvalidSchedule, invalid.Error);
        Assert.Equal(ServiceError.InvalidSchedule, missing.Error);
        Assert.Equal(new TimeOnly(0, 3), store.Value.Time);
        Assert.False(store.Value.Enabled);
    }

    /// <summary>В локальном поясе сервера дата уже изменилась.</summary>
    private class Clock : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 21, 21, 3, 10, TimeSpan.Zero);
    }

    /// <summary>Изолированное хранилище на время проверки.</summary>
    private class Store : IScheduleStore
    {
        public DailySchedule Value { get; private set; } = new(false, new TimeOnly(0, 3), null);

        /// <inheritdoc />
        public Task<DailySchedule> ReadAsync(CancellationToken ct) => Task.FromResult(Value);

        /// <inheritdoc />
        public Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct)
        {
            Value = Value with { Enabled = enabled, Time = time, EnabledAt = new Clock().GetUtcNow() };
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task MarkAsync(DateOnly date, CancellationToken ct)
        {
            Value = Value with { LastRun = date, StartedAt = new Clock().GetUtcNow() };
            return Task.CompletedTask;
        }
    }
}
