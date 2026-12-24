using System.Linq.Expressions;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace JiraTimeline.Tests.Architecture;

/// <summary>Проверяет вызовы в собранных методах, включая сгенерированные тела async и лямбд.</summary>
public class StorageBoundaryTests
{
    /// <summary>Только технический UoW отправляет изменения EF и управляет транзакцией провайдера.</summary>
    [Fact]
    public void StorageDelegatesPersistenceToUnitOfWork()
    {
        // Arrange
        using ModuleDefinition module = ModuleDefinition.ReadModule(typeof(CommentCache).Assembly.Location);
        TypeDefinition[] storage = module.Types.Where(type => IsStorage(type.Namespace)).ToArray();

        // Act
        string[] violations = storage.SelectMany(Violations).ToArray();

        // Assert
        Assert.Contains(storage, type => type.FullName == typeof(CommentCache).FullName);
        Assert.Contains(storage, type => type.FullName == typeof(WebhookInbox).FullName);
        Assert.Contains(storage, type => type.FullName == typeof(TimelineUnitOfWork).FullName);
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    /// <summary>Композиция SQL не входит в открытый API хранилищ.</summary>
    [Fact]
    public void StorageKeepsQueryCompositionInternal()
    {
        // Arrange
        Type[] stores = typeof(ReportStore).Assembly.GetExportedTypes()
            .Where(type => IsStorage(type.Namespace)).ToArray();

        // Act
        string[] exposed = stores.SelectMany(type => type.GetMethods())
            .Where(method => method.DeclaringType?.Assembly == typeof(ReportStore).Assembly)
            .Where(method => method.GetParameters().Select(parameter => parameter.ParameterType)
                .Append(method.ReturnType).Any(ExposesQuery))
            .Select(method => $"{method.DeclaringType!.Name}.{method.Name}").ToArray();

        // Assert
        Assert.Contains(typeof(ReportStore), stores);
        Assert.Contains(typeof(ReportWriter), stores);
        Assert.Empty(exposed);
    }

    /// <summary>Включает подпространства имён, чтобы перенос репозитория не отключал проверку.</summary>
    private static bool IsStorage(string? name)
    {
        string root = typeof(ReportStore).Namespace!;

        return name == root || name?.StartsWith(root + ".", StringComparison.Ordinal) == true;
    }

    /// <summary>Учитывает запросы и выражения внутри асинхронных и составных результатов.</summary>
    private static bool ExposesQuery(Type type)
    {
        return typeof(IQueryable).IsAssignableFrom(type) || typeof(Expression).IsAssignableFrom(type)
            || type.GetGenericArguments().Any(ExposesQuery);
    }

    /// <summary>Проверяет обнаружение обычного вызова и вызова через UoW после await.</summary>
    [Fact]
    public void DetectsBothSyncAndAsyncSaves()
    {
        // Arrange
        using ModuleDefinition module = ModuleDefinition.ReadModule(typeof(InvalidStore).Assembly.Location);
        TypeDefinition sample = module.GetTypes().Single(type => type.Name == nameof(InvalidStore));

        // Act
        string[] violations = Violations(sample).ToArray();

        // Assert
        Assert.Contains(violations, call => call.EndsWith(".SaveChanges", StringComparison.Ordinal));
        Assert.Contains(violations, call => call.EndsWith(".SaveChangesAsync", StringComparison.Ordinal));
    }

    /// <summary>Находит сохранение и прямой доступ к транзакции БД вне технической реализации.</summary>
    private static IEnumerable<string> Violations(TypeDefinition type)
    {
        if (type.FullName == typeof(TimelineUnitOfWork).FullName)
        {
            yield break;
        }

        foreach (MethodDefinition method in type.Methods.Where(method => method.HasBody))
        {
            foreach (Instruction instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.FlowControl != FlowControl.Call || instruction.Operand is not MethodReference target)
                {
                    continue;
                }

                if (target.DeclaringType.FullName == typeof(IUnitOfWorkScope).FullName
                    || target.DeclaringType.FullName == typeof(ITransaction).FullName
                    || target.Name is "SaveChanges" or "SaveChangesAsync" or "TrySaveInsertAsync"
                    or "BeginSnapshotAsync" or "Commit" or "CommitAsync" or "Rollback" or "RollbackAsync"
                    or "BeginTransaction" or "BeginTransactionAsync"
                    or "CommitTransaction" or "CommitTransactionAsync" or "RollbackTransaction" or "RollbackTransactionAsync")
                {
                    yield return $"{type.FullName}.{method.Name} -> {target.DeclaringType.Name}.{target.Name}";
                }
            }
        }

        foreach (string violation in type.NestedTypes.SelectMany(Violations))
        {
            yield return violation;
        }
    }

    /// <summary>Примеры запрещённых вызовов для анализа сборки без выполнения кода.</summary>
    private class InvalidStore
    {
        /// <summary>Имитирует прямую запись через EF.</summary>
        public void Write(DbContext context)
        {
            context.SaveChanges();
        }

        /// <summary>Имитирует самостоятельную запись через прикладной контракт.</summary>
        public async Task WriteAsync(IUnitOfWorkScope unit, CancellationToken ct)
        {
            await Task.Yield();
            await unit.SaveChangesAsync(ct);
        }
    }
}
