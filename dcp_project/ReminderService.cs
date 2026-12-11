using System.Diagnostics;
using System.Text.Json;
using dcp_project.Data;
using dcp_project.Data.Components;

namespace dcp_project;

public sealed record ReminderNotice(string Key, string Title, string Message, DateTime DueAtUtc);

/// <summary>Local reminders while DSP is running. Delivered keys survive application restarts.</summary>
public sealed class ReminderService(DatabaseService database) : IDisposable, IAsyncDisposable
{
    private const string SettingKey = "DSP.Reminders.Delivered.v1";
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private HashSet<string>? _delivered;
    private Task? _worker;
    private int _disposed;
    public bool IsStopping => _stop.IsCancellationRequested;
    public event Action<IReadOnlyList<ReminderNotice>>? Due;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        _worker ??= Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            try
            {
                do
                {
                    try { await PollAsync(DateTime.UtcNow, _stop.Token); }
                    catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
                    catch (Exception error) { Debug.WriteLine($"Напоминания DSP: {error.Message}"); }
                } while (await timer.WaitForNextTickAsync(_stop.Token));
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        });
    }

    public async Task PollAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_delivered is null)
            {
                var settings = await database.GetSettingsAsync();
                _delivered = settings.TryGetValue(SettingKey, out var saved)
                    ? JsonSerializer.Deserialize<HashSet<string>>(saved) ?? [] : [];
            }
            var tasks = await database.GetTasksAsync();
            var events = await database.GetScheduleAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = tasks.Where(task => task.RemindAtUTC.HasValue).Select(task => new ReminderNotice(
                $"task:{task.Id}:{task.RemindAtUTC!.Value.Ticks}", task.Title,
                task.DeadLineAtUTC is { } deadline ? $"Задача. Дедлайн: {deadline.ToLocalTime():dd.MM.yyyy HH:mm}" : "Задача без дедлайна.",
                task.RemindAtUTC!.Value)).ToList();
            foreach (var item in events)
            {
                if (item.RemindMinutesTime is not (>= 0 and <= CalendarInput.MaxReminderMinutes)) continue;
                try
                {
                    var due = CalendarInput.ReminderAt(item.StartsAtUTC, item.RemindMinutesTime)!.Value;
                    candidates.Add(new($"event:{item.Id}:{due.Ticks}", item.Title,
                        $"Событие. Начало: {item.StartsAtUTC.ToLocalTime():dd.MM.yyyy HH:mm}", due));
                }
                catch (Dsp.Chatbot.ChatBackendException error) { Debug.WriteLine(error.Message); }
            }
            var validKeys = candidates.Select(item => item.Key).ToHashSet();
            var next = _delivered.Where(validKeys.Contains).ToHashSet();
            var pendingTaskIds = tasks.Where(task => task.Status == UserTaskStatus.Pending).Select(task => task.Id).ToHashSet();
            var eligibleTaskKeys = tasks.Where(task => pendingTaskIds.Contains(task.Id) && task.RemindAtUTC.HasValue)
                .Select(task => $"task:{task.Id}:{task.RemindAtUTC!.Value.Ticks}").ToHashSet();
            var dueNow = candidates.Where(item => item.DueAtUtc <= nowUtc && !next.Contains(item.Key) &&
                (!item.Key.StartsWith("task:", StringComparison.Ordinal) || eligibleTaskKeys.Contains(item.Key)))
                .OrderBy(item => item.DueAtUtc).ToArray();
            foreach (var item in dueNow) next.Add(item.Key);
            if (!next.SetEquals(_delivered))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Persist before publishing: a restart must not replay an already published reminder.
                await database.SetSettingAsync(SettingKey, JsonSerializer.Serialize(next));
                _delivered = next;
            }
            if (dueNow.Length == 0) return;
            foreach (var handler in Due?.GetInvocationList() ?? [])
            {
                try { ((Action<IReadOnlyList<ReminderNotice>>)handler)(dueNow); }
                catch (Exception error) { Debug.WriteLine($"Окно напоминаний: {error.Message}"); }
            }
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    { if (Interlocked.Exchange(ref _disposed, 1) == 0) _stop.Cancel(); }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        if (_worker is not null) await _worker;
        await _gate.WaitAsync();
        _gate.Release();
    }
}
