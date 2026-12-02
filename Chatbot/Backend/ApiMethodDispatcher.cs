using System.Collections.Generic;
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dsp.Chatbot;

/// <summary>
/// Реестр и точка вызова реализованных API-методов бота.
/// Хранит методы по имени и выполняет запрошенную команду.
/// </summary>
public sealed class ApiMethodDispatcher
{
    private readonly object _sync = new();
    private readonly Dictionary<string, IApiMethod> _methods = new(StringComparer.Ordinal);

    /// <summary>Raised after a registered API method completes successfully.</summary>
    public event EventHandler<ApiMethodExecutedEventArgs>? MethodExecuted;

    /// <summary>Чтение словаря зарегистрированных методов.</summary>
    public IReadOnlyDictionary<string, IApiMethod> Methods
    {
        get
        {
            lock (_sync)
            {
                return new Dictionary<string, IApiMethod>(_methods, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>Регистрирует один API-метод.</summary>
    public void Register(IApiMethod method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (string.IsNullOrWhiteSpace(method.Name))
            throw new ArgumentException("Имя API-метода не может быть пустым.", nameof(method));

        lock (_sync)
        {
            if (!_methods.TryAdd(method.Name, method))
                throw new InvalidOperationException(
                    $"API-метод с именем \"{method.Name}\" уже зарегистрирован.");
        }
    }

    /// <summary>Регистрирует несколько API-методов.</summary>
    public void RegisterRange(IEnumerable<IApiMethod> methods)
    {
        ArgumentNullException.ThrowIfNull(methods);
        foreach (var method in methods)
            Register(method);
    }

    /// <summary>Пытается получить метод по имени.</summary>
    public bool TryGet(string name, out IApiMethod? method)
    {
        lock (_sync)
        {
            return _methods.TryGetValue(name, out method);
        }
    }

    /// <summary>
    /// Выполняет зарегистрированный API-метод по имени.
    /// </summary>
    /// <param name="name">Имя команды.</param>
    /// <param name="arguments">Аргументы команды в формате JSON-объекта.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат выполнения метода.</returns>
    public Task<object?> ExecuteAsync(string name, JsonElement arguments,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Имя команды не может быть пустым.", nameof(name));
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Аргументы должны быть JSON-объектом.", nameof(arguments));

        IApiMethod? method;
        lock (_sync)
        {
            if (!_methods.TryGetValue(name, out method) || method is null)
                throw new ChatBackendException($"API-метод \"{name}\" не зарегистрирован.");
        }

        return ExecuteAndNotifyAsync(method, name, arguments, cancellationToken);
    }

    private async Task<object?> ExecuteAndNotifyAsync(IApiMethod method, string name, JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var result = await method.ExecuteAsync(arguments, cancellationToken);
        MethodExecuted?.Invoke(this, new ApiMethodExecutedEventArgs(name, arguments, result));
        return result;
    }
}

/// <summary>API method name, arguments and result for application UI integrations.</summary>
public sealed class ApiMethodExecutedEventArgs : EventArgs
{
    public string Name { get; }
    public JsonElement Arguments { get; }
    public object? Result { get; }

    public ApiMethodExecutedEventArgs(string name, JsonElement arguments, object? result)
    {
        Name = name;
        Arguments = arguments;
        Result = result;
    }
}
