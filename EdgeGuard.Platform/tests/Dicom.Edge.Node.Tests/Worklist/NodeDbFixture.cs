using System.Reflection;
using Dicom.Edge.Abstractions.Persistence;
using Dicom.Edge.Node.Persistence.Context;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Dicom.Edge.Node.Tests.Worklist;

/// <summary>
/// Base SQLite en memoria con el modelo real del nodo. La conexión se mantiene abierta
/// toda la prueba porque una base en memoria de SQLite desaparece al cerrarse.
/// </summary>
internal sealed class NodeDbFixture : IDbContextFactory<EdgeNodeDbContext>, IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<EdgeNodeDbContext> _options;

    public NodeDbFixture()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<EdgeNodeDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var ctx = CreateDbContext();
        ctx.Database.EnsureCreated();
    }

    public EdgeNodeDbContext CreateDbContext() => new(_options);

    public void Dispose() => _connection.Dispose();
}

/// <summary>
/// Doble mínimo para interfaces de las que la prueba no observa nada: las tareas
/// terminan, lo demás devuelve el valor por defecto. Evita escribir a mano interfaces
/// grandes (la de ajustes del nodo tiene 14 miembros) para usar uno solo.
/// </summary>
internal class InertProxy : DispatchProxy
{
    internal Func<MethodInfo, object?>? Override { get; set; }

    public static T Create<T>(Func<MethodInfo, object?>? @override = null) where T : class
    {
        var proxy = Create<T, InertProxy>();
        ((InertProxy)(object)proxy).Override = @override;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        if (Override?.Invoke(targetMethod) is { } value)
            return value;

        var type = targetMethod.ReturnType;
        if (type == typeof(void)) return null;
        if (type == typeof(Task)) return Task.CompletedTask;
        if (type == typeof(ValueTask)) return ValueTask.CompletedTask;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            // Una tarea nula haría fallar el await del código bajo prueba por el doble, no
            // por lo que se prueba.
            var result = type.GetGenericArguments()[0];
            var fallback = result.IsValueType ? Activator.CreateInstance(result) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(result).Invoke(null, [fallback]);
        }
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}

internal static class NodeSettingsStub
{
    /// <summary>Ajustes del nodo con el tiempo de inactividad que decide cuándo se completa un estudio.</summary>
    public static INodeSettingsService WithCompletionTimeout(int seconds) =>
        InertProxy.Create<INodeSettingsService>(m =>
            m.Name == nameof(INodeSettingsService.GetDicomConfigAsync)
                ? Task.FromResult(new DicomConfig(false, [], 10, 11112, "EDGE", seconds))
                : null);
}
