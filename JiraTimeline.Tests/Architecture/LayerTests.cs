using System.Reflection;
using System.Xml.Linq;
using EFCoreLibrary.Abstractions.Database;
using JiraTimeline.Application;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Domain;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Startup;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.Tests.Architecture;

/// <summary>Сверяет фактические сборки и границы, заданные в проектах решения.</summary>
public class LayerTests
{
    /// <summary>Запрещает обратные ссылки, включая ссылки, пока не используемые кодом.</summary>
    [Fact]
    public void ReferencesPointInward()
    {
        // Arrange
        Assembly domain = typeof(DailySchedule).Assembly;
        Assembly application = typeof(Dashboard).Assembly;
        Assembly infrastructure = typeof(TimelineContext).Assembly;
        Assembly web = typeof(SiteRegistration).Assembly;
        Dictionary<Assembly, string[]> graph = new()
        {
            [domain] = [],
            [application] = ["JiraTimeline.Domain"],
            [infrastructure] = ["JiraTimeline.Application", "JiraTimeline.Domain"],
            [web] = ["JiraTimeline.Application", "JiraTimeline.Infrastructure"]
        };

        // Act
        foreach ((Assembly layer, string[] expected) in graph)
        {
            XDocument project = ReadProject(layer);
            string[] declared = project.Descendants("ProjectReference")
                .Select(reference => Path.GetFileNameWithoutExtension(Include(reference).Replace('\\', '/')))
                .Order(StringComparer.Ordinal).ToArray();
            string[] actual = layer.GetReferencedAssemblies().Select(reference => reference.Name!)
                .Where(name => name.StartsWith("JiraTimeline", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).ToArray();

            // Assert
            Assert.Equal(expected, declared);
            Assert.Equal(expected, actual);
        }

        Assert.Same(domain, typeof(Publication).Assembly);
        Assert.Same(application, typeof(ReportPublisher).Assembly);
        Assert.Same(infrastructure, typeof(ReportWriter).Assembly);
    }

    /// <summary>Внутренние слои используют только стандартную библиотеку и разрешённые абстракции.</summary>
    [Theory]
    [InlineData(typeof(DailySchedule))]
    [InlineData(typeof(Dashboard))]
    public void CoreHasNoExternalAdapters(Type marker)
    {
        // Arrange
        Assembly assembly = marker.Assembly;
        XDocument project = ReadProject(assembly);
        HashSet<string> allowed = [];
        if (marker == typeof(Dashboard))
        {
            allowed.Add("JiraTimeline.Domain");
            allowed.Add("Microsoft.Extensions.Logging.Abstractions");
        }

        // Act
        IEnumerable<string> declared = project.Descendants()
            .Where(item => item.Name.LocalName is "PackageReference" or "Reference" or "FrameworkReference")
            .Select(Include);
        IEnumerable<string> used = assembly.GetReferencedAssemblies().Select(reference => reference.Name!)
            .Where(name => !name.StartsWith("System.", StringComparison.Ordinal));

        // Assert
        Assert.Empty(project.Descendants("Import"));
        Assert.Empty(declared.Concat(used).Except(allowed));
    }

    /// <summary>Не допускает общего контейнера репозиториев и прямого внедрения контекста в хранилища.</summary>
    [Fact]
    public void StorageUsesLibraryAndScopeDoesNotExposeRepositories()
    {
        // Arrange
        Type[] contracts = typeof(IUnitOfWorkScope).Assembly.GetTypes();
        Type[] adapters = typeof(TimelineContext).Assembly.GetTypes();
        Type[] allowed = [
            typeof(TimelineContext), typeof(TimelineContextFactory),
            typeof(PostgresTools), typeof(DatabaseStartupInitializer)
        ];

        // Act
        Type[] direct = adapters.Except(allowed).Where(type => type.GetConstructors()
            .SelectMany(ctor => ctor.GetParameters()).Any(parameter => IsDirectContext(parameter.ParameterType))).ToArray();
        Type[] units = contracts.Where(type => type.IsInterface && type.Name.Contains("UnitOfWork", StringComparison.Ordinal))
            .ToArray();
        Type[] stores = adapters.Where(type => type.IsClass && !type.IsAbstract)
            .Where(type => type.Namespace == typeof(ReportStore).Namespace)
            .Where(type => type.GetInterfaces().Any(contract => contract.Assembly == typeof(IReportStore).Assembly))
            .ToArray();

        // Assert
        Assert.Empty(direct);
        Assert.Contains(typeof(IUnitOfWorkScope), units);
        Assert.DoesNotContain(units, type => type.Name == "IUnitOfWork");
        Assert.All(units, type => Assert.True(typeof(IUnitOfWorkScope).IsAssignableFrom(type)));
        Assert.Empty(typeof(IUnitOfWorkScope).GetProperties());
        Assert.Contains(typeof(ReportStore), stores);
        Assert.Contains(typeof(ReportWriter), stores);
        Assert.Contains(typeof(ProfileWriter), stores);
        Assert.All(stores, store => Assert.Contains(store.GetConstructors().SelectMany(ctor => ctor.GetParameters()),
            parameter => parameter.ParameterType.Assembly == typeof(IUnitOfWorkContext<>).Assembly));
    }

    /// <summary>Распознаёт прямой контекст даже внутри фабрики или коллекции зависимостей.</summary>
    private static bool IsDirectContext(Type type)
    {
        if (typeof(DbContext).IsAssignableFrom(type) || typeof(IAppDbContext).IsAssignableFrom(type))
        {
            return true;
        }

        // В контрактах библиотеки TimelineContext служит ключом, а не зависимостью от DbContext.
        if (type.Assembly == typeof(IUnitOfWorkContext<>).Assembly)
        {
            return false;
        }

        return type.GetGenericArguments().Any(IsDirectContext);
    }

    /// <summary>Проверяет, что правило различает ключ контекста и прямую фабрику DbContext.</summary>
    [Fact]
    public void DetectsDirectContextButAcceptsLibraryKey()
    {
        // Arrange
        Type violation = typeof(Func<TimelineContext>);
        Type adapter = typeof(IUnitOfWorkContext<TimelineContext>);

        // Act
        bool direct = IsDirectContext(violation);
        bool keyed = IsDirectContext(adapter);

        // Assert
        Assert.True(direct);
        Assert.False(keyed);
    }

    /// <summary>Находит файл проекта в решении, из которого запущена тестовая сборка.</summary>
    private static XDocument ReadProject(Assembly assembly)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "JiraTimeline.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        string name = assembly.GetName().Name!;

        return XDocument.Load(Path.Combine(root.FullName, name, name + ".csproj"));
    }

    /// <summary>Требует явного имени проверяемой зависимости.</summary>
    private static string Include(XElement element)
    {
        return element.Attribute("Include")?.Value ?? throw new InvalidOperationException("Ссылка без Include.");
    }
}
