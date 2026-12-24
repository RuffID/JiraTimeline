using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет выбор режима публикации без доступа к хранилищу.</summary>
public class PublicationPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly Issue Original = new("P-1", "First", "P", "Task", "Active", "Low", "u", "Alex",
        Now, null, false, []) { JiraId = "101" };

    /// <summary>Обновление одной задачи не меняет другой объект, расписание или контрольную точку.</summary>
    [Fact]
    public void RejectsInconsistentIssueChanges()
    {
        // Arrange
        Report report = new("site", Now, [Original], null);
        ImportBatch batch = new(report, [], Originals: [Original], IssueVersion: Guid.NewGuid());
        Issue different = Original with { JiraId = "102" };
        ImportBatch[] invalid =
        [
            batch with { Report = report with { Issues = [different] } },
            batch with { Report = report with { Issues = [Original, different] } },
            batch with { Report = report with { ScheduledFor = DateOnly.FromDateTime(Now.UtcDateTime) } },
            batch with { Checkpoint = new SyncCheckpoint(Now, Now, Now) },
            batch with { IssueVersion = Guid.Empty },
            batch with { IssueVersion = null },
            batch with { Originals = null }
        ];

        // Act
        Exception?[] errors = invalid.Select(item => Record.Exception(() => PublicationPolicy.Validate(item))).ToArray();

        // Assert
        Assert.All(errors, error => Assert.IsType<InvalidOperationException>(error));
    }

    /// <summary>Одна задача до первого импорта создаёт основу, последующие добавляются к существующей.</summary>
    [Fact]
    public void FirstWebhookCreatesSnapshotAndKeepsExpectedVersion()
    {
        // Arrange
        Guid expected = Guid.NewGuid();
        ImportBatch batch = new(new Report("site", Now, [Original], null), [], Originals: [], IssueVersion: expected);
        PublicationState empty = new(Guid.NewGuid(), null, false, null, null, 0, 0);
        PublicationState partial = empty with { Updated = Now, Warning = "partial", HasBackup = true, Tasks = 1 };

        // Act
        PublicationPolicy.Validate(batch);
        PublicationChange initial = PublicationPolicy.Plan(batch, empty);
        PublicationChange next = PublicationPolicy.Plan(batch, partial);

        // Assert
        Assert.True(initial.ReplaceAll);
        Assert.False(initial.PreserveBackup);
        Assert.False(next.ReplaceAll);
        Assert.True(next.PreserveBackup);
        Assert.Equal("partial", next.Warning);
        Assert.Equal(expected, next.Expected);
    }

    /// <summary>Для частичной загрузки порог сравнивается с размером всего снимка.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void CountsOnlyDeletedIssuesAgainstFullReport(int removed, bool warn)
    {
        // Arrange
        Issue[] originals = Enumerable.Range(1, removed)
            .Select(number => Original with { Key = $"P-{number}", JiraId = number.ToString() }).ToArray();
        Report report = new("site", Now, [], null) { Warning = "partial" };
        ImportBatch batch = new(report, [], new SyncCheckpoint(Now, Now, Now), originals, Now);
        PublicationState state = new(Guid.NewGuid(), null, false, Now, Now, 10, 0);

        // Act
        PublicationPolicy.Validate(batch);
        PublicationChange change = PublicationPolicy.Plan(batch, state);

        // Assert
        Assert.NotNull(change.Warning);
        Assert.StartsWith("partial", change.Warning);
        Assert.Equal(warn, change.Warning.Contains("30%", StringComparison.Ordinal));
        Assert.False(change.ReplaceAll);
        Assert.Equal(state.Version, change.Expected);
    }

    /// <summary>Приватное содержимое требует постоянного идентификатора Jira.</summary>
    [Fact]
    public void RejectsContentWithoutIdentity()
    {
        // Arrange
        Issue issue = Original with { JiraId = null, Content = new IssueContent(null, null, null, [], []) };
        ImportBatch batch = new(new Report("site", Now, [issue], []), []);

        // Act
        Exception? error = Record.Exception(() => PublicationPolicy.Validate(batch));

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    /// <summary>Только полный импорт может убрать ранее известную ссылку на аватар.</summary>
    [Fact]
    public void MissingAvatarIsPreservedOnlyForDiscussion()
    {
        // Arrange
        StoredProfile saved = new("id", "Old", "/avatar", false, "customer");
        JiraUser fresh = new("id", "Renamed", null);

        // Act
        JiraUser author = saved.Merge(fresh, false);
        JiraUser imported = saved.Merge(fresh, true);

        // Assert
        Assert.Equal(new JiraUser("id", "Renamed", "/avatar", false, "customer"), author);
        Assert.Equal(new JiraUser("id", "Renamed", null, false, "customer"), imported);
    }
}
