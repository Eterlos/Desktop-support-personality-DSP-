using System;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project;

/// <summary>
/// Точка регистрации всех реализованных API-методов менеджера задач.
/// Вызывается при старте приложения перед созданием ChatSession.
/// </summary>
public static class ApiMethodRegistration
{
    public static void RegisterAll(ApiMethodDispatcher dispatcher, DatabaseService database)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(database);

        dispatcher.Register(new TaskCreateApiMethod(database));
        dispatcher.Register(new TaskDeleteApiMethod(database));
        dispatcher.Register(new TaskListApiMethod(database));
    }
}
