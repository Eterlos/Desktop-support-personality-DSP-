using System.Collections.Generic;

namespace Dsp.Chatbot;

/// <summary>
/// Точка регистрации реализованных API-методов бота.
/// Другой разработчик может добавлять свои классы-обработчики здесь,
/// не вникая в логику ChatSession и диспетчера.
/// </summary>
public static class ApiMethodRegistry
{
    /// <summary>
    /// Заполняет переданный диспетчер всеми известными API-методами.
    /// Вызывается один раз при старте приложения (WPF или Terminal).
    /// </summary>
    /// <param name="dispatcher">Целевой диспетчер для регистрации.</param>
    public static void RegisterAll(ApiMethodDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        // Здесь регистрируйте реализованные API-методы.
        // Пример:
        // dispatcher.Register(new TaskApiMethod());
        // dispatcher.Register(new ScheduleApiMethod());
        // dispatcher.Register(new MemoryApiMethod());
        //
        // Каждый новый метод — отдельный класс, реализующий IApiMethod,
        // расположенный, например, в папке Chatbot/Backend/ApiMethods/.
    }
}
