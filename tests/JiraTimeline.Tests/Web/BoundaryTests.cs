using System.Net;
using System.Reflection;
using System.Linq.Expressions;
using JiraTimeline.Application;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет границы страниц, прикладных контрактов и настроек сайта.</summary>
public class BoundaryTests
{
    /// <summary>Проверяет отсутствие технических типов хранения в публичных прикладных контрактах.</summary>
    [Fact]
    public void ApplicationContractsKeepStorageInternal()
    {
        // Arrange
        Assembly assembly = typeof(Dashboard).Assembly;
        Type[] application = assembly.GetExportedTypes();

        // Act
        Type[] forbidden = application.SelectMany(Signature).SelectMany(Expand).Where(IsStorage).Distinct().ToArray();

        // Assert
        Assert.Contains(typeof(IReportStore), application);
        Assert.Contains(typeof(Dashboard), application);
        Assert.Empty(forbidden);
    }

    /// <summary>Проверяет распознавание технических типов внутри асинхронных и коллекционных результатов.</summary>
    [Fact]
    public void DetectsNestedDatabaseTypes()
    {
        // Arrange
        Type violation = typeof(Task<IReadOnlyList<IQueryable<TimelineContext>>>);
        Type predicate = typeof(Expression<Func<int, bool>>);

        // Act
        Type[] forbidden = Expand(violation).Concat(Expand(predicate)).Where(IsStorage).ToArray();

        // Assert
        Assert.Contains(predicate, forbidden);
        Assert.Contains(typeof(IQueryable<TimelineContext>), forbidden);
        Assert.Contains(typeof(TimelineContext), forbidden);
    }

    /// <summary>Обработчики страниц используют прикладные сценарии без прямого доступа к данным и Jira.</summary>
    [Fact]
    public void PagesUseApplicationServices()
    {
        // Arrange
        Type[] pages = typeof(IndexModel).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(PageModel))).ToArray();

        // Act
        Type[] dependencies = pages.SelectMany(type => type.GetConstructors()).SelectMany(ctor => ctor.GetParameters())
            .SelectMany(parameter => Expand(parameter.ParameterType)).ToArray();

        // Assert
        Assert.Contains(typeof(IndexModel), pages);
        Assert.Contains(typeof(LoginModel), pages);
        Assert.Contains(typeof(Dashboard), dependencies);
        Assert.DoesNotContain(dependencies, IsStorage);
        Assert.DoesNotContain(dependencies, type => type.IsInterface && type.Assembly == typeof(Dashboard).Assembly);
    }

    /// <summary>Отклоняет неполный адрес сервера до попытки создания подключения.</summary>
    [Theory]
    [InlineData("Port=5432;Database=offline;Username=fixture")]
    [InlineData("Host=localhost;Database=offline;Username=fixture")]
    [InlineData("Host=localhost;Port=5432;Username=fixture")]
    [InlineData("Host=localhost;Port=5432;Database=offline")]
    public void RequiresExplicitDatabaseTarget(string input)
    {
        // Arrange
        Func<string> configure = () => PostgreSqlConnection.Configure(input);

        // Act
        Exception? error = Record.Exception(() => configure());

        // Assert
        Assert.IsType<InvalidOperationException>(error);
    }

    /// <summary>Неизвестный параметр фабрики не должен включать чтение рабочей конфигурации.</summary>
    [Fact]
    public void RejectsUnknownDesignTimeMode()
    {
        // Arrange
        TimelineContextFactory factory = new();

        // Act
        Exception? error = Record.Exception(() => factory.CreateDbContext(["--invalid"]));

        // Assert
        Assert.IsType<ArgumentException>(error);
    }

    /// <summary>Проверяет границы настроенной сети доверенных прокси.</summary>
    [Fact]
    public void RestrictsForwardingToConfiguredNetwork()
    {
        // Arrange
        ProxySettings settings = new() { Enabled = true, KnownNetworks = ["192.0.2.0/24"] };

        // Act
        ForwardedHeadersOptions options = settings.Build();

        // Assert
        IPNetwork network = Assert.Single(options.KnownIPNetworks);
        Assert.True(network.Contains(IPAddress.Parse("192.0.2.254")));
        Assert.False(network.Contains(IPAddress.Parse("192.0.3.0")));
        Assert.Empty(options.KnownProxies);
    }

    /// <summary>Возвращает типы аргументов, результатов и свойств публичного контракта.</summary>
    private static IEnumerable<Type> Signature(Type type)
    {
        MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly);
        IEnumerable<MethodBase> members = methods.Cast<MethodBase>().Concat(type.GetConstructors());

        return members.SelectMany(member => member.GetParameters()).Select(parameter => parameter.ParameterType)
            .Concat(methods.Select(method => method.ReturnType))
            .Concat(type.GetProperties().Select(property => property.PropertyType));
    }

    /// <summary>Рекурсивно раскрывает аргументы обобщённых типов и элементы массивов.</summary>
    private static IEnumerable<Type> Expand(Type type)
    {
        yield return type;

        if (type.GetElementType() is Type element)
        {
            foreach (Type child in Expand(element))
            {
                yield return child;
            }
        }

        foreach (Type argument in type.GetGenericArguments().SelectMany(Expand))
        {
            yield return argument;
        }
    }

    /// <summary>Распознаёт типы запросов, EF и адаптеры инфраструктуры.</summary>
    private static bool IsStorage(Type type)
    {
        if (typeof(IQueryable).IsAssignableFrom(type) || typeof(Expression).IsAssignableFrom(type)
            || typeof(DbContext).IsAssignableFrom(type))
        {
            return true;
        }

        string name = type.Namespace ?? "";

        return name.StartsWith("JiraTimeline.Infrastructure", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || name.StartsWith("EFCoreLibrary", StringComparison.Ordinal);
    }
}
