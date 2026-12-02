using System.Text.Json;
using System.Threading;

namespace Dsp.Chatbot;

/// <summary>
/// Контракт для одного API-метода чат-бота.
/// Каждый метод реализует одну команду, которую модель может предложить,
/// а диспетчер может выполнить по имени.
/// </summary>
public interface IApiMethod
{
    /// <summary>Уникальное имя команды (например, <c>task.create</c>).</summary>
    string Name { get; }

    /// <summary>Описание метода — предназначение и порядок использования.</summary>
    string Description { get; }

    /// <summary>
    /// Описание допустимых аргументов в формате JSON Schema (объект).
    /// Используется для инструктажа модели и валидации вызова.
    /// </summary>
    JsonElement ArgumentsSchema { get; }

    /// <summary>
    /// Выполняет команду с переданными аргументами.
    /// </summary>
    /// <param name="arguments">Аргументы команды в формате JSON-объекта.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат выполнения команды в виде объекта.</returns>
    Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default);
}
