using JiraTimeline.Hosting;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет границы конфигурации без подключения к реальным узлам.</summary>
public class ConfigurationTests
{
    /// <summary>Для обычного токена достаточно адреса сайта, почты и токена.</summary>
    [Fact]
    public void UsesDirectCloudEndpoint()
    {
        // Arrange
        JiraOptions settings = new()
        {
            Site = "https://example.atlassian.net",
            Email = "person@example.org",
            ApiToken = "test"
        };

        // Act
        Uri site = settings.ApiBase();

        // Assert
        Assert.True(settings.IsValid());
        Assert.Equal("https://example.atlassian.net/rest/api/3/", site.AbsoluteUri);
    }

    /// <summary>Не допускает отправки токена постороннему серверу.</summary>
    [Theory]
    [InlineData("http://example.atlassian.net")]
    [InlineData("https://example.atlassian.net.invalid")]
    [InlineData("https://example.atlassian.net@other.test")]
    [InlineData("https://example.atlassian.net/other")]
    public void RejectsUntrustedTargets(string site)
    {
        // Arrange
        JiraOptions settings = new()
        {
            Site = site,
            Email = "person@example.org",
            ApiToken = "test"
        };

        // Act
        bool valid = settings.IsValid();

        // Assert
        Assert.False(valid);
    }

    /// <summary>Неверные учётные данные не устанавливают cookie даже при совпадении одного поля.</summary>
    [Theory]
    [InlineData("admin", "wrong")]
    [InlineData("unknown", "Example1!")]
    [InlineData(null, null)]
    public async Task DeniesInvalidLogin(string? login, string? password)
    {
        // Arrange
        BootstrapOptions settings = new() { Login = "admin", Password = "Example1!" };
        AdminSession admin = new(Options.Create(settings), NullLogger<AdminSession>.Instance, TimeProvider.System);
        DefaultHttpContext context = new();

        // Act
        ServiceResult<string> result = await admin.LoginAsync(context, login, password);

        // Assert
        Assert.Null(result.Data);
        Assert.NotNull(result.Error);
        Assert.False(context.Response.Headers.ContainsKey("Set-Cookie"));
    }

    /// <summary>Проверяет перевод проекции провайдером PostgreSQL без выполнения запроса.</summary>
    [Fact]
    public void OmitsPrivateFieldsFromReportQuery()
    {
        // Arrange
        using TimelineContext context = new TimelineContextFactory().CreateDbContext([]);

        // Act
        string query = context.Set<ImportRow>().AsNoTracking()
            .Select(ReportStore.Summary(null)).AsSingleQuery().ToQueryString();

        // Assert
        Assert.Contains("StatusColor", query);
        Assert.Contains("PriorityColor", query);
        Assert.Contains("TypeId", query);
        Assert.Contains("StatusId", query);
        Assert.Contains("Worklogs", query);
        Assert.DoesNotContain("Comment", query);
        Assert.DoesNotContain("AuthorAvatars", query);
        Assert.DoesNotContain("JiraIcons", query);
    }

    /// <summary>Читает только метаданные модели без строки подключения и сетевых вызовов.</summary>
    [Fact]
    public void BuildsPostgresModelOffline()
    {
        // Arrange
        TimelineContextFactory factory = new();
        using TimelineContext context = factory.CreateDbContext([]);

        // Act
        string[] migrations = context.Database.GetMigrations().ToArray();
        string? name = context.Model.FindEntityType(typeof(EntryRow))?.GetTableName();
        var users = context.Model.FindEntityType(typeof(AvatarRow));

        // Assert
        Assert.Contains(migrations, id => id.EndsWith("_InitialTimeline", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_AddProjectCatalog", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_DashboardDetailsAndSchedule", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_IssuePriorityColor", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_IssueTypeId", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_AddJiraIcons", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_StoreJiraUsers", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_TrackReportPublication", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_StoreJiraAccountType", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_CacheViewedComments", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_TrackAllIssueStatuses", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_StoreIssueContent", StringComparison.Ordinal));
        Assert.Contains(migrations, id => id.EndsWith("_StoreImageVersions", StringComparison.Ordinal));
        Assert.True(context.Model.FindEntityType(typeof(IssueRow))?.FindProperty(nameof(IssueRow.Resolved))?.IsNullable);
        Assert.True(context.Model.FindEntityType(typeof(PublicationRow))?.FindProperty(nameof(PublicationRow.Version))?.IsConcurrencyToken);
        Assert.NotNull(context.Model.FindEntityType(typeof(ScheduleRow))?.FindProperty(nameof(ScheduleRow.LastSuccess)));
        Assert.True(users?.FindProperty(nameof(AvatarRow.Active))?.IsNullable);
        Assert.True(users?.FindProperty(nameof(AvatarRow.AccountType))?.IsNullable);
        Assert.False(users?.FindProperty(nameof(AvatarRow.Retry))?.IsNullable);
        Assert.NotNull(users?.FindProperty(nameof(AvatarRow.DisplayName)));
        Assert.True(users.FindProperty(nameof(AvatarRow.Url))?.IsNullable);
        Assert.Equal("JiraIcons", context.Model.FindEntityType(typeof(IconRow))?.GetTableName());
        Assert.Equal("AuthorAvatars", users.GetTableName());
        Assert.Equal("SyncSchedule", context.Model.FindEntityType(typeof(ScheduleRow))?.GetTableName());
        Assert.Equal("Projects", context.Model.FindEntityType(typeof(ProjectRow))?.GetTableName());
        Assert.Equal("ProjectCatalog", context.Model.FindEntityType(typeof(ProjectCatalogRow))?.GetTableName());
        Assert.Equal("Worklogs", name);
        Assert.Null(context.Database.GetConnectionString());
        Assert.False(context.Database.HasPendingModelChanges());
    }
}
