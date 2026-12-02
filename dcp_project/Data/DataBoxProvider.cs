using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace dcp_project.Data;

//ДЕРЖИТ АКТУАЛЬНЫЙ DataBox!!! (то есть DataBox после любого изменения) + оповещение по интерфейсу
public sealed class DataBoxProvider : IDisposable
{
    /* ссылка на источник данных от DatabaseService (вызывает GetStartupDataAsync для перезагрузки данных в DataBox, 
      подписки на оповещения изменения данных и отписки */
    private readonly DatabaseService _database;
    private readonly SynchronizationContext? _uiContext; //UI-контекст для поднятия оповещения об изменении данных в UI-потоке
    private readonly SemaphoreSlim _reloadLock = new(1, 1); //семафор для ограничения числа потоков перезагрузки данных (может выполняться только одна)
    private DataBox _current; //актуальный снимок DataBox (читается через Volatile.Read, чтобы потоки видели актуальную ссылку)

    private DataBoxProvider(DatabaseService database, DataBox first, SynchronizationContext? uiContext)
    {
        _database = database;
        _current = first;
        _uiContext = uiContext;
        _database.DataChanged += OnDataChanged; //теперь провайдер будет уведомляться при каждом изменении данных
    }

    //считывает значение ссылки из памяти — нельзя сохранять в поле (во избежание подмены ссылки); его брать при каждом обращении
    public DataBox Current => Volatile.Read(ref _current);

    //вызывается после каждой перезагрузки данных в DataBox (оповещение для тех, у кого подписка к провайдеру)
    public event Action<DataBox>? Changed;

    //создание провайдера
    public static async Task<DataBoxProvider> CreateAsync(DatabaseService database)
    {
        SynchronizationContext? context = SynchronizationContext.Current; //контекст потока интерфейса запоминается до первого await
        DataBox first = await database.GetStartupDataAsync(); //получает снимок данных DataBox
        return new DataBoxProvider(database, first, context); //возвращает объект провайдера из DatabaseService с первым снимком и захваченным контекстом
    }

    //перезагрузка
    public async Task ReloadAsync()
    {
        await _reloadLock.WaitAsync(); //поставить поток в очередь
        try
        {
            DataBox fresh = await _database.GetStartupDataAsync(); //перечитывает БД
            Volatile.Write(ref _current, fresh); //перезаписывает текущий актуальный снимок _current на новый через изменение ссылки на DataBox
            RaiseChanged(fresh); //оповещает подписчиков об изменении
        }
        finally
        {
            _reloadLock.Release(); //отпустить семафор
        }
    }

    //обработчик события базы данных (исключения с ошибками пишутся в дебаг)
    private async void OnDataChanged()
    {
        try
        {
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Не удалось обновить DataBox: {ex}");
        }
    }
    //оповещение подписчиков об изменении
    private void RaiseChanged(DataBox box)
    {
        Action<DataBox>? handler = Changed; //копия события с фиксацией подписчиков (всех методов изменения)
        if (handler == null)
            return;
        //нужно поставить его в очередь для UI-потока, если UI-поток непустой 
        if (_uiContext != null)
            _uiContext.Post(_ => handler(box), null);
        else
            handler(box);
    }

    //снятие подписки — чтобы ссылка от DatabaseService на DataBoxProvider не держалась бесконечно (иначе утечка)
    public void Dispose()
    {
        _database.DataChanged -= OnDataChanged;
    }
}
