# DSP: чат-бот и голосовой ввод — руководство по коду

Справочник по текущей реализации на C#/.NET 10: архитектура, структура,
данные, запуск, настройки, поля состояния и точки расширения. Это описание
устройства и эксплуатации, а не история проекта. Пути указаны от корня репозитория.
Общий слой данных описан отдельно в
[документации БД](../dcp_project/Data/DATABASE_TECHNICAL.md).

В проекте реализован **speech-to-text (STT): речь → текст**. Озвучки ответов,
то есть **text-to-speech (TTS)**, нет. Whisper распознаёт речь отдельно от Ollama;
разговорная модель получает уже готовый текст.

## 1. Назначение и границы

Два клиента используют общую библиотеку `Dsp.Chatbot`:

- WPF `ChatWindow`: постоянные беседы, вложения, голосовой ввод, команды задач;
- `Chatbot/Terminal`: консольный клиент, история только в памяти процесса.

Модель работает локально в Ollama и не включается в репозиторий. Приложение
собирает контекст перед каждым запросом, но не обучает модель. Сохранение бесед
в SQLite не меняет веса и не создаёт неограниченную память.

## 1.1. Краткая справка о возможностях DSP

Этот заголовок — программный контракт: `DocumentationReader.Overview` ищет
строку с точным началом `## 1.1.` и читает до следующего заголовка `## `.
Не переименовывайте его без изменения читателя.

- Локальная модель Ollama выбирается через ⚙ в строке ввода. Там же обновление
  списка моделей и выбор микрофона.
- Список бесед слева. «Новый чат» создаёт отдельную беседу. Правый клик позволяет
  переименовать или удалить её. Удаление требует подтверждения.
- Переписки сохраняются локально и восстанавливаются при запуске. Модель получает
  недавний контекст; старая переписка остаётся в базе, но не всегда входит в запрос.
- «Автонаименование» сверху придумывает названия всем непустым беседам, включая
  беседы с ручными названиями. «Стоп» отменяет обработку оставшихся.
- Скрепка, Drag & Drop внутри ChatWindow и Ctrl+V добавляют вложения. Текстовые
  файлы разрешены текстовым моделям; PNG/JPEG — vision-моделям. Возможности
  определяются по данным Ollama. У потухших кнопок есть пояснение при наведении.
- В ленте видны вопрос и имена вложений. Полное содержимое получает модель и
  локальное хранилище, но оно не разворачивается в сообщении пользователя.
- Микрофон записывает речь. Повторный клик завершает запись и запускает
  распознавание русского. Результат появляется в поле ввода; отправка ручная.
- Исполняются `task.create/delete/list`, `schedule.create/delete/list` и чтение
  встроенной справки `dsp.docs.read`. Произвольного PowerShell/CMD у модели нет.
- В календаре задача может быть без дедлайна. Напоминание задаётся за N минут
  до срока или отдельной датой/временем. Вкладка «События» создаёт разовые события
  с началом, необязательным окончанием и напоминанием. События видны и в месяце.
- Чат → ⚙ → «Память и системные промпты»: создание, исправление, отключение
  и удаление фактов и инструкций. Активные записи подгружаются перед каждым запросом.
- Напоминания показываются отдельным окном при запущенном DSP. Пропущенные
  напоминания проверяются при следующем запуске; уже показанные не повторяются
  в одном процессе и после его перезапуска.
- Скрытие чата сохраняет его работу; полное завершение DSP отменяет операции.
- Плеер, буфер и персонаж — отдельные части основного интерфейса. Их собственный
  Drag & Drop не относится к вложениям чата. Управление плеером/буфером через
  модель не зарегистрировано. Голосового ответа (TTS) нет.

## 2. Требования, сборка и первый запуск

| Компонент | Конфигурация |
|---|---|
| WPF | `dcp_project/dcp_project.csproj`, `net10.0-windows`, `UseWPF=true` |
| Backend | `Chatbot/Backend/Chatbot.Backend.csproj`, `net10.0` |
| Terminal | `Chatbot/Terminal/Chatbot.Terminal.csproj`, `net10.0` |
| Markdown | Markdig `1.6.0` |
| SQLite | Microsoft.Data.Sqlite `11.0.0` |
| Запись звука | NAudio `2.2.1` |
| STT | Whisper.net `1.8.1`, Whisper.net.Runtime `1.8.1` (CPU) |
| Тесты | xUnit, Microsoft.NET.Test.Sdk, Xunit.StaFact; версии в тестовом `.csproj` |

Для WPF нужны Windows и .NET 10 SDK. Для нативного Whisper используйте Windows x64
с совместимым CPU и зависимостями native runtime. Наличие SDK само по себе
не гарантирует загрузку нативной библиотеки.

Команды из корня репозитория:

```powershell
dotnet restore dcp_project/dcp_project.csproj
dotnet build dcp_project/dcp_project.csproj
dotnet run --project dcp_project/dcp_project.csproj
```

NuGet восстанавливает пакеты автоматически; при первой установке нужен интернет.
Не добавляйте DLL из кэша пакетов вручную в исходники.

Если после обновления проекта сборка сообщает `CS0246` для `NAudio`, `Whisper`,
`IWaveIn`, `WaveFileWriter` или `WhisperFactory`, сначала восстановите зависимости.
Они уже указаны в `dcp_project.csproj`: `NAudio 2.2.1`, `Whisper.net 1.8.1`
и `Whisper.net.Runtime 1.8.1`. Старый `obj/project.assets.json` может ещё не
содержать эти пакеты, если IDE не выполнила восстановление после обновления.

Закройте запущенный DSP и выполните из корня репозитория в PowerShell или CMD:

```powershell
.\dcp_project\Build.cmd
```

Скрипт работает независимо от текущего каталога: принудительно пересчитывает
NuGet-зависимости (`dotnet restore --force --no-http-cache`), затем собирает Debug
без инкрементального пропуска компиляции. При ошибке восстановления сборка
не начинается. Глобальный кэш NuGet, переписки и настройки пользователя
не удаляются. Интернет нужен для недостающих пакетов. В Visual Studio откройте
`dcp_project/dcp_project.csproj`, выберите его запускаемым проектом и используйте F5;
`App.xaml.cs` — часть WPF-проекта, а не отдельная запускаемая программа.

Цель `CheckSpeechPackageReferences` в `.csproj` проверяет разрешённые ссылки
на `NAudio.Core`, `NAudio.WinMM` и `Whisper.net` перед компиляцией XAML/C#.
Если ссылки отсутствуют, сборка останавливается с `DSP1001` и подсказкой
по восстановлению вместо каскада ошибок отсутствующих типов. При проектировании
окна (`DesignTimeBuild=true`) эта проверка не выполняется.
Подробности механизма — в [NuGet Package Restore](https://learn.microsoft.com/en-us/nuget/consume-packages/package-restore).

Установите Ollama и локальную модель, например:

```powershell
ollama pull qwen3:4b-instruct
ollama list
```

Это пример, не жёсткая привязка. Для картинок нужна поддержка `vision`.
DSP сам не скачивает разговорные модели.
WPF использует `LocalOllama.BaseUrl = "http://localhost:11434/v1/"`. Если сервер
не отвечает, `EnsureRunningAsync()` пытается скрыто запустить:

```text
%LOCALAPPDATA%/Programs/Ollama/ollama.exe serve
```

При другой установке запустите сервер вручную. DSP проверяет `/api/version`:
проба до 1 секунды; после запуска — до 30 попыток с интервалом 500 мс.
Это не строгий общий лимит 15 секунд: сами пробы занимают время.
При закрытии DSP сервер Ollama не останавливается.

Откройте «ЧАТ» в меню персонажа. Если модель одна, WPF выбирает её автоматически;
если несколько — выберите через ⚙. Перед пересборкой закройте DSP, если он
блокирует файлы `bin`, либо используйте отдельный выходной каталог:

```powershell
dotnet build dcp_project/dcp_project.csproj -o .local/build-check
```

## 3. Карта файлов и пространства имён

```text
Chatbot/
  TECHNICAL.md                 единственный справочник в папке Chatbot
  commands.json                разрешённые имена команд и схемы аргументов
  behavior.txt                 встроенный общий шаблон поведения
  Backend/
    Chatbot.Backend.csproj     EmbeddedResource и копирование commands.json
    IChatBackend.cs            ChatMessage, IChatBackend, ChatBackendException
    LocalChatBackend.cs        HTTP-транспорт в локальную Ollama
    OllamaModelCatalog.cs      список и фильтрация локальных моделей
    ChatSession.cs             сценарий запроса, IChatHistoryStore, RAM-история
    ChatRequest.cs             неизменный снимок запроса и общий snapshot-маркер
    ChatContextBuilder.cs      сборка ограниченного контекста без побочных эффектов
    ChatProfile.cs             IChatProfileSource, ChatProfile/ChatFact, сборка памяти
    CommandArguments.cs        проверка используемого подмножества схем команд
    CommandCatalog.cs          каталог, system prompt, JSON-конверт ответа
    IApiMethod.cs              контракт обработчика команды
    ApiMethodDispatcher.cs     регистрация/вызов методов, событие результата
    DocumentationReader.cs    встроенная справка, оглавление, поиск фрагмента
    UserInstructions.cs       личный файл поведения и ссылка на него
    ChatJournal.cs            один текстовый журнал запуска
  Terminal/
    Program.cs                консоль и её команды
    Chatbot.Terminal.csproj

dcp_project/
  Build.cmd                   принудительное восстановление NuGet и Debug-сборка
  dcp_project.csproj           зависимости, WPF и проверка ссылок DSP1001
  App.xaml, App.xaml.cs        composition root, общая БД, показ окна после готовности
  MainWindow.xaml.cs          получает ChatWindow и общую БД через конструктор
  ChatWindow.xaml             разметка, стили, popup настроек/вложений
  ChatWindow.xaml.cs          состояние окна, модель, отправка и завершение
  ChatWindow.Conversations.cs выбор/переименование/создание/удаление бесед
  ChatWindow.Attachments.cs   скрепка, clipboard, Drag & Drop и подписи
  ChatWindow.Voice.cs         настройки устройства и отображение STT
  ChatWindow.Naming.cs        UI последовательного автонаименования
  ChatController.cs           беседы, сессия, результаты команд без WPF-контролов
  ChatOperation.cs            взаимоисключающие состояния операций окна
  LocalOllama.cs              запуск, прогрев, список и capabilities моделей
  ChatAttachments.cs          ModelInputCapabilities, чтение/проверка вложений
  ChatTitleGenerator.cs       отдельный запрос краткого названия беседы
  MarkdownChatRenderer.cs     Markdown → WPF FlowDocument
  BehaviorFileLink.cs         открытие единственного разрешённого локального файла
  ApiMethodRegistration.cs    регистрация task.* и schedule.*
  TaskApiMethods.cs           создание/удаление/список задач
  ScheduleApiMethods.cs       создание/удаление/список событий
  CalendarInput.cs            даты UTC и валидация напоминаний
  UserContextStore.cs         адаптер фактов и системных промптов над DatabaseService
  UserContextWindow.xaml[.cs] редактирование фактов и инструкций пользователем
  ReminderService.cs          проверка сроков, сохранение ключей доставленных уведомлений
  ReminderWindow.xaml[.cs]    окно уведомления
  Styles/DarkFormControls.xaml общие читаемые шаблоны полей, списков и кнопок
  TaskCreateFallback.cs       строгий разбор русской команды создания задачи
  CalendarWindow.xaml.cs     потребитель task.*, отдельный UI задач
  Data/
    IConversationStore.cs     контракт постоянных бесед для контроллера
    SqliteChatHistoryStore.cs постоянные беседы и сообщения
    DatabaseService.cs        общие данные и миграция расписания
    DataBox.cs                неизменяемый снимок общих данных
    DataBoxProvider.cs        обновление снимка по событиям одного сервиса БД
    DATABASE_TECHNICAL.md     справочник слоя данных
  Speech/
    VoiceInputService.cs     оркестрация, лимит записи, IAudioRecorder/ISpeechRecognitionService
    MicrophoneRecorder.cs    запись микрофона, WAV, завершение/удаление файла
    SpeechRecognitionService.cs загрузка модели и распознавание Whisper

dcp_project.Tests/
  ChatPersistenceTests.cs    беседы, контекст, сохранение, отмена
  AttachmentTests.cs         capabilities, HTTP картинок, снимки, миграции
  FinalChatTests.cs          clipboard bitmap, названия, форматы, совместимость
  SpeechInputTests.cs        fake-микрофон, WAV/очистка, модель/отмена
  TaskCreateFallbackTests.cs строгий разбор команд
  RefactorCommandTests.cs    даты, типы, диапазоны, отмена и ошибки подписчиков
  ChatControllerTests.cs     операции с беседами, последовательность, истинные подтверждения
  VoiceInputServiceTests.cs  лимит без UI, отмена, завершение, Dispose
  WindowLifecycleTests.cs    настоящий XAML и закрытие окон в STA/WPF
  CalendarUiTests.cs         контраст рендера, три размера календаря, отсутствие наложений
  CalendarCreationTests.cs   создание задач/событий через API и реальные кнопки форм
  UserProfileTests.cs        состав контекста, обновление памяти и сохранение через UI
  ReminderTests.cs           время, перезапуск, дедупликация, отмена и окно уведомления
  UnitTest1.cs               пустая заготовка, не содержательная проверка
```

Namespace библиотеки — `Dsp.Chatbot`; приложения — `dcp_project`; голоса —
`dcp_project.Speech`; хранилища — `dcp_project.Data`. Backend не зависит от WPF,
NAudio и SQLite-пакета: соответствующие адаптеры находятся в приложении.

## 4. Архитектура и жизненный цикл

```mermaid
flowchart LR
    UI[ChatWindow] --> CTRL[ChatController]
    CTRL --> S[ChatSession]
    S --> CTX[ChatContextBuilder]
    T[Terminal] --> S
    S --> B[IChatBackend / LocalChatBackend]
    B --> O[Локальная Ollama]
    S --> H[IChatHistoryStore]
    H --> DB[SqliteChatHistoryStore в WPF]
    H --> RAM[MemoryChatHistoryStore в Terminal]
    S --> C[CommandCatalog и DocumentationReader]
    S --> D[ApiMethodDispatcher]
    D --> A[TaskApiMethods]
    A --> DS[DatabaseService]
    UI --> VOICE[VoiceInputService]
    VOICE --> R[MicrophoneRecorder]
    R --> W[Временный WAV]
    W --> STT[Whisper]
    STT --> INPUT[MessageInput без отправки]
    UI --> TITLE[ChatTitleGenerator]
    TITLE --> B
```

Разговорная модель Ollama и Whisper base multilingual — независимы. Первая
получает сообщения/картинки и возвращает ответ/команду; вторая получает WAV и
возвращает русский текст. Выбор модели чата не выбирает STT-язык или микрофон.
Отдельного процесса «чат-сервис» нет: это объекты внутри процесса DSP.

Порядок запуска:

1. `App.OnStartup` создаёт один DatabaseService и ожидает
   DataBoxProvider.CreateAsync(database). Провайдер сам инициализирует схему.
2. App регистрирует task.* и schedule.* с тем же database, создаёт UserContextStore,
   ChatController с транспортом, хранилищем бесед и журналом, а также VoiceInputService/Whisper.
3. ChatController и VoiceInputService передаются в ChatWindow через конструктор;
   тот же DatabaseService и ChatWindow передаются в MainWindow.
4. Главное окно показывается только после успешной инициализации общих данных.
   StartupUri убран. До показа действует OnExplicitShutdown, затем OnMainWindowClose.
   При ошибке App показывает причину и завершает запуск, не удаляя данные.
5. MainWindow_Loaded восстанавливает UI-состояние через переданный сервис,
   назначает владельца чата, подписывается на ApiMethodExecuted и запускает PrepareAsync.
6. ChatWindow.InitializeAsync через контроллер восстанавливает беседы,
   проверяет каталог/инструкции, Ollama и список моделей. LoadModelAsync
   прогревает модель и проверяет capabilities. Для пустой истории возможен greeting.
7. ReminderService проверяет сроки сразу после показа окна и раз в 15 секунд.
   MainWindow ожидает его остановку при завершении приложения перед закрытием чата.

Сервисы не создаются повторно в окнах. SqliteChatHistoryStore — отдельный адаптер
своих таблиц в том же файле, а не второй общий DatabaseService. Его соединения
по-прежнему открываются на операции; единый сервис не означает общее SQLite-
подключение для всех потоков. DataBoxProvider отписывается при App.OnExit.

PrepareAsync не начинает повторную подготовку при _shutdown, _busy, _ready.
Его вызывает и Loaded окна; подготовка может идти при скрытом ChatWindow.
GreetingRequest скрывается из ленты, но пара с ответом сохраняется. Непустая
история ставит _greetingAttempted=true. Создание пустой беседы само по себе
не вызывает приветствие: инициатор — загрузка модели через GreetOnceAsync.

× вызывает Hide, сворачивание меняет WindowState. OnClosing скрывает чат,
пока _shutdown=false. Полное закрытие MainWindow ожидает ShutdownAsync чата,
сохранение UI-состояния и лишь затем повторно планирует Close через Dispatcher,
чтобы не войти повторно в Closing при синхронном завершении SQLite async-методов.
ShutdownAsync отменяет _lifetime, ждёт _initialization/_sending/_voiceTask,
освобождает VoiceInputService и ChatController. Ошибка очистки логируется как
shutdown_error, не мешая освобождению остальных ресурсов и завершению окна.
Повторный ShutdownAsync использует
ту же _cleanup Task. Аварийный выход процесса всё ещё не гарантирует завершения
записи/очистки. Hide сам по себе не отменяет запрос/STT.

### ChatController

Контроллер не обращается к WPF-контролам и получает зависимости через конструктор:
IChatBackend, IConversationStore, ApiMethodDispatcher, ChatJournal, пути каталога
и behavior (необязательные). Model и ConversationId — свойства текущей сессии.

| Метод | Назначение |
|---|---|
| InitializeAsync | таблицы/active, выбор или создание первой беседы |
| SelectModelAsync | назначение модели текущей сессии |
| OpenAsync/CreateAsync/DeleteCurrentAsync | смена/создание/удаление беседы с сохранением выбранной модели |
| ReplyAsync(ChatRequest,ct) | единственный путь выполнения пользовательского хода |
| ListAsync/ReadAsync/ReadCurrentAsync/RenameAsync | доступ к данным для UI |
| GenerateTitleAsync | отдельный генератор названия без команд |
| Log/JournalError | журнал и его ошибка для UI |
| DisposeAsync | ждёт активную операцию, отписывает dispatcher и освобождает транспорт |

| Поле ChatController | Роль |
|---|---|
| _backend, _history | транспорт и IConversationStore |
| _apiDispatcher, _journal | команды и приватный журнал |
| _catalogPath, _behaviorPath | пути инструкций для создаваемых сессий |
| _session | текущая ChatSession, null до InitializeAsync |
| _gate | одна операция изменения состояния контроллера |
| _disposed, _disposeSync, _disposeTask | запрет новых операций и однократное ожидаемое освобождение |

_gate сериализует изменение текущей беседы, выбор модели, отправку и удаление.
Переключение не может увести незавершённый ответ в чужой чат. _session создаёт
ChatSession с formatter фактического результата task.create/delete и schedule.create/delete;
_profileSource передаётся каждой новой сессии для свежих инструкций и фактов.
ApiMethodExecuted пересылает события окна; NotificationFailed логирует сбой
подписчика, сохраняя исходный результат операции. _disposeTask/_disposeSync
делают повторное освобождение безопасным. Для ожидаемого завершения используйте
DisposeAsync, а не запускающий очистку без ожидания IDisposable.Dispose.

## 5. Контракты сообщений и HTTP

```csharp
public sealed record ChatMessage(
    string Role,
    string Content,
    IReadOnlyList<string>? Images = null,
    string? DisplayText = null);
```

| Поле | Смысл |
|---|---|
| Role | system, user, assistant |
| Content | полный текст модели/хранилища, включая снимки текстовых файлов |
| Images | data URL, например `data:image/png;base64,...` |
| DisplayText | видимая подпись UI вместо скрытого содержимого; в HTTP не отправляется |

Не заменяйте Content на DisplayText в обычном запросе — потеряется текст файлов.
Для автоназвания, напротив, используется видимая подпись.

```csharp
public interface IChatBackend
{
    Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default);
    Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken = default);
}
```

LocalChatBackend принимает `baseUrl`, необязательные `apiKey`, `HttpMessageHandler`,
`jsonResponses=false`. WPF/Terminal включают JSON-режим, ключ не передают.
Handler полезен для тестов; клиент владеет им и освобождает вместе с собой.
Адрес — HTTP/HTTPS loopback без UserInfo/query/fragment. Редиректы отключены,
таймаут 2 минуты. Облачный API через этот транспорт не поддерживается.

- `GET <baseUrl>/models` — список у общего транспорта;
- `POST <baseUrl>/chat/completions` — ответ модели.

```json
{
  "model": "локальная-модель",
  "messages": [{
    "role": "user",
    "content": [
      {"type": "text", "text": "Что на картинке?"},
      {"type": "image_url", "image_url": {"url": "data:image/png;base64,..."}}
    ]
  }],
  "stream": false,
  "response_format": {"type": "json_object"}
}
```

Без картинок content — строка. response_format добавляется при jsonResponses=true.
Использование chat/completions не означает вызов облачного GPT; SDK OpenAI нет.
Читается непустая строка `choices[0].message.content`. Нет SSE, потокового вывода,
автоматических повторов и передачи tools по native function calling.
HTTP-ошибки/плохой JSON/неправильная форма ответа дают ChatBackendException.
Пользовательская отмена — OperationCanceledException; таймаут без неё сообщает
про 2 минуты ожидания.

## 6. Ollama: список, прогрев, возможности

`OllamaModelCatalog.IsLocalModel()` разрешает запись `/api/tags`, если name
непустой, не заканчивается на `:cloud`/`-cloud`, remote_host/remote_model отсутствуют,
null или пусты, а `details.format == "gguf"`. Это фильтр метаданных, не анализ весов.
GetModelsAsync у этого класса используется терминалом; WPF имеет LocalOllama
с тем же фильтром. Оба обращаются к /api/tags на loopback-адресе.

| Метод LocalOllama | Действие |
|---|---|
| EnsureRunningAsync | /api/version, при необходимости ollama.exe serve |
| GetModelsAsync | /api/tags, фильтрация и сортировка |
| PrepareModelAsync | проверка наличия, POST /api/generate: пустой prompt, stream:false, keep_alive:"5m" |
| GetCapabilitiesAsync | POST /api/show с `{ "model": "имя" }` |

`ModelInputCapabilities.Parse()` читает capabilities: `completion` → Text=true,
`vision` → Vision=true. Поддержка TXT отдельно от текстового ввода не нужна:
DSP извлекает текст сам. Проверка повторяется при загрузке/смене модели,
постоянного кэша нет. Это заявление Ollama, а не тест качества распознавания.
При отсутствии метаданных обычный чат остаётся доступен, вложения блокируются:
_inputCapabilities=null, _capabilitiesError содержит пояснение. Подсказки
доступны у потухших кнопок через ToolTipService.ShowOnDisabled.

## 7. ChatSession: выполнение хода и контекст

```csharp
Task<string> ReplyAsync(ChatRequest request, CancellationToken cancellationToken = default);

public sealed record ChatRequest(string Text, string? AttachedText = null,
    IReadOnlyList<string>? Images = null, bool AllowHistoricalImages = true,
    string? DisplayText = null);
```

Строковая перегрузка ReplyAsync сохранена для Terminal и совместимости тестов;
она создаёт ChatRequest и вызывает основной метод. Images копируются перед
ожиданием; StoredText и AttachmentMarker находятся в ChatRequest.
ChatContextBuilder.Build создаёт вход без вызова команд и записи в историю.

SelectModelAsync назначает Model, не прогревает модель. ClearAsync делегирует
очистку адаптеру истории; смысл отличается у RAM и SQLite (раздел 9).

Обычный ход:

1. `gate.WaitAsync()` исключает одновременные операции внутри этой сессии.
2. Проверяются Model/каталог, читаются актуальные личные инструкции.
3. IChatProfileSource читает активные факты и инструкции из БД. ChatContextBuilder
   добавляет их к системному контексту, недавней истории и текущему тексту. В обычном режиме
   личный behavior также явно приложен к user-сообщению, чтобы его можно было обсуждать.
4. Если подключён строгий taskCreateFallback и запрос подходит, task.create
   выполняется без генерации; успешная пара сохраняется.
5. Иначе backend.ReplyAsync → CommandCatalog.ReadReply → допустимая команда.
6. Дополнительная генерация при необходимости объясняет результат; следующая
   команда из второго ответа не исполняется.
7. Сохраняются исходный user-текст и разобранный текст ответа, не сырой JSON.

Для вложений storedText содержит snapshot с маркером
`--- ВЛОЖЕННЫЕ ФАЙЛЫ (снимок содержимого) ---`. Вход отдельно помечает
`<user_attachments>`, перечисляет имена/содержимое и заканчивается вопросом.
Вместо полной справки/каталога используется короткая инструкция анализа файла;
behavior задаёт стиль. Это разделяет вложение и настройки DSP.
Для attachedText!=null fallback и команды отключены: из ответа используется
только текст. WPF формирует attachedText и для картинки с её подписью.

### Бюджет контекста

SQLite хранит всю переписку. В запрос выбираются последние **полные пары**,
пока сумма Content.Length не больше **24 000**. Выбор идёт от конца и
останавливается на первой не помещающейся паре; самую большую пару не сокращает.
Инструкции, новые файлы/вопрос и изображения считаются отдельно. Это не счётчик
токенов и не гарантия вместимости контекста конкретной модели.

В запросе до двух изображений: новые и наиболее недавние исторические,
помещающиеся в оставшийся бюджет. Лишние Images убираются с копий сообщений
только для запроса, не из БД. allowHistoricalImages=false убирает все старые
картинки (WPF так делает для текстовой модели).
Автопересказов, векторного поиска, retrieval из всех бесед и извлечения фактов
в UserFactMemory нет. Файл доступен модели, пока snapshot входит в контекст.
Имя/ссылка сами по себе не доказывают, что содержимое или картинка приложены.
Инструкция не выдумывать воспоминания не гарантирует отсутствие ошибок LLM.

### Поля и важные локальные переменные

| Имя | Роль |
|---|---|
| backend, historyStore | транспорт и адаптер истории |
| catalogPath, behaviorPath, journal | каталог, личный behavior, логгер |
| ConversationId | неизменный Id одной беседы |
| Model | выбранное имя, null до SelectModelAsync |
| gate | SemaphoreSlim(1,1) для последовательности |
| _apiDispatcher | необязательный исполнитель зарегистрированных методов |
| _taskCreateFallback | необязательный строгий разбор создания задачи |
| lastBehavior | последний текст для логирования behavior_loaded/updated |
| storedText, input | текст для хранения и фактически собираемое user-сообщение |
| recent, characters, imageCount | локальные переменные ChatContextBuilder: выборка истории и бюджеты |
| parsed | пара Text/Command из ответа |
| executedCommand | уже полученный результат API для отметки при прерывании |
| taskCreateExecuted | признак фактического task.create или schedule.create |
| commandResultFormatter | переданный контроллером formatter фактического create/delete-результата |
| saved | пара уже сохранена; защита от повторной вставки при ошибке |
| GreetingRequest | константа служебного приветствия |

## 8. Команды и интеграция с модулями

Это собственный протокол DSP: native tool calling модели не требуется.
Нужна способность достаточно хорошо соблюдать инструкцию о JSON.

```json
{
  "text": "Создаю задачу.",
  "command": {
    "name": "task.create",
    "arguments": {
      "title": "Подготовить отчёт",
      "deadline": "2026-12-15T09:30:00+03:00",
      "priority": 2
    }
  }
}
```

Для обычного ответа command:null. Если допустимая команда есть, а text нет,
подставляется «Модель запросила команду.». ReadReply не извлекает JSON из
Markdown-fence: плохой JSON или корень не object возвращается обычным текстом.

### Каталог и обработчики

commands.json: version=1, массив commands с уникальными name, description,
enabled и объектом parameters (JSON Schema). Загружается на каждом ReplyAsync
из runtime-пути рядом с исполняемым приложением, не обязательно из исходников.

| Команда | Аргументы и действие |
|---|---|
| dsp.docs.read | path обязателен; query/startLine/lineCount необязательны. Встроенная ветка ChatSession, без dispatcher |
| task.create | title обязателен; description/deadline/priority/remind_minutes/remind_at необязательны. Создаёт Pending-задачу |
| task.delete | целочисленный id; ответ `{id, deleted}` |
| task.list | from/to необязательны; четыре группы задач |
| schedule.create | title/start обязательны; description/end/remind_minutes необязательны |
| schedule.list | from/to необязательны; события, пересекающие диапазон |
| schedule.delete | положительный Int32 id; ответ `{id, deleted}` |

Каталог проверяет включённое имя и object arguments. Dispatcher дополнительно
вызывает CommandArguments.Validate: required, properties/type, запрет неизвестных
полей при additionalProperties=false, minimum/maximum чисел; поддержаны nullable-типы
через массив type, например `["string","null"]`. Это используемое
подмножество JSON Schema, не полный универсальный движок. Семантика даты,
непустого названия, Int32-идентификатора и порядка диапазона проверяется task-методами.

```csharp
public interface IApiMethod
{
    string Name { get; }
    string Description { get; }
    JsonElement ArgumentsSchema { get; }
    Task<object?> ExecuteAsync(JsonElement arguments,
        CancellationToken cancellationToken = default);
}
```

ApiMethodDispatcher держит словарь методов под _sync, отклоняет повтор имён,
до вызова проверяет отмену и arguments, вызывает метод и поднимает
MethodExecuted(Name, Arguments, Result). Каждый подписчик изолирован try/catch;
NotificationFailed сообщает об ошибке наблюдателя, не меняя результата команды.
Поздняя отмена после выполнения также не превращает успешное действие в отказ.
Фактическая WPF-регистрация — `ApiMethodRegistration.RegisterAll(dispatcher,database)`:
классы из TaskApiMethods.cs и ScheduleApiMethods.cs. Единственная точка регистрации
task.* и schedule.* — этот класс, вызываемый App. Terminal
не передаёт dispatcher в ChatSession и не исполняет эти команды.

### Возврат результата

dsp.docs.read и большинство API-результатов добавляются как system-данные,
затем модель вызывается второй раз для объяснения. Следующая команда не исполняется.
Для task.create/delete и schedule.create/delete в WPF повторная генерация не нужна: контроллер
передаёт в ChatSession formatter реального результата. Один и тот же текст
сохраняется в истории и возвращается UI. Ненайденная задача сообщает
«не найдена», даже если модель предложила текст «Удалено!». Самостоятельная
сессия без formatter сохраняет прежний fallback протокола.

ChatWindow.ApiMethodExecuted пересылается в MainWindow:
- task.list открывает календарь с диапазоном/группами;
- task.create/delete обновляют открытый календарь;
- schedule.list открывает вкладку «События»; schedule.create/delete обновляют открытый календарь;
- это не механизм обновления общего DataBoxProvider.

### Особенности task.* и fallback

task.create проверяет типы и непустое название. Переданный deadline обязан
разобраться в DateTimeOffset, сохраняется UTC; неправильная дата отклоняется,
а не превращается в отсутствие срока. Приоритет по умолчанию 1, допустимы только
целые 1–5. Некорректный Int32 id и отрицательные/нулевые идентификаторы
отклоняются task.delete. task.list отклоняет неправильные даты и from>to.
Все task- и schedule-обработчики проверяют отмену до действия; после SQL-записи отмена
не является откатом. Внутренние SQL-методы общего сервиса не переписывались.

task.list читает все статусы и группирует по UTC-сегодня: today_timed,
today_untimed, early_overdue, near_upcoming. Default диапазон — начало
UTC-сегодня минус два дня → конец UTC-сегодня плюс два дня. Это предел списка,
не разрешённых сроков создания. Местный календарный день может отличаться.

TaskCreateFallback.TryParse ищет «добавь/создай/запиши/запланируй» рядом со словом
«задача» и **название в кавычках**. «Не добавь/не создай…» отклоняет.
Поддержаны d.M.yyyy, dd.MM.yyyy, yyyy-MM-dd, «сегодня/завтра/послезавтра»,
время H:mm/HH:mm, «приоритет»/«важность» 1–5. Дата без времени даёт 23:59;
время без даты не разбирается; срок может отсутствовать полностью.
DeadlineLocal использует местное смещение на нужную дату. Request содержит
Arguments, Title, DeadlineLocal, Priority.

Пример: `Добавь задачу "Подготовить отчёт" на 15.12.2026 в 09:30, приоритет 2`.
Fallback не вызывается для вложений и запросов с напоминанием, чтобы не потерять
их параметры при упрощённом разборе. Если явная просьба создать задачу не была
исполнена, UI/сессия возвращают объяснение вместо выдуманного успеха.

### Создание задач, событий и напоминания

Во вкладке «Добавить задачу» снимите «Указать дедлайн», чтобы сохранить
`DeadLineAtUTC=null`. Неактивные поля даты при этом не проверяются. При включении
«Напоминание» для задачи со сроком задаются минуты до дедлайна, без срока —
отдельные дата и время. Значения сохраняются в `UserTask.RemindAtUTC`.

В `task.create` deadline можно пропустить или передать null. `remind_minutes`
и `remind_at` взаимоисключающие. Первый требует дедлайна; второй разрешён
и без дедлайна, а при наличии срока не может быть позже него. Интервал — целые
0–525600 минут; 0 означает напоминание в момент срока. CalendarInput вычисляет UTC.

Вкладка «События» показывает расписание и форму создания. `schedule.create`
пишет в существующую таблицу ScheduleEvent через AddScheduleEventAsync.
start обязателен; end не может быть раньше start. RemindMinutesTime — минуты
до начала. Все даты сохраняются в UTC, форма и подтверждения показывают местное время.
UI использует те же API-обработчики валидации, что и модель. Защита `_isSaving`
исключает повторное нажатие до завершения сохранения.

События отображаются в месяце; длительные события отмечаются на всех затронутых
днях. Интервал с окончанием ровно в полночь не занимает следующий день.
Удаление записи месяца выбирает DeleteTaskAsync или DeleteScheduleEventAsync
по её типу. «Удалить все задачи» не удаляет события. Создание/вычисление
повторяющихся событий через UI/API пока не реализовано.

ReminderService — объект внутри DSP, не служба Windows. Start запускает
проверку сразу и каждые 15 секунд; PollAsync(nowUtc,ct) доступен для тестов без
ожидания реальных часов. Берутся Pending-задачи с RemindAtUTC и события
с RemindMinutesTime. Выполненные, отменённые и удалённые задачи не уведомляют.
При запуске догоняются ещё не показанные напоминания, срок которых уже наступил.

Событие Due передаёт пачку ReminderNotice в App, который показывает
ReminderWindow в UI-потоке. Ключи `тип:ID:UTC ticks` сохраняются в Settings
под `DSP.Reminders.Delivered.v1`; там нет текста задач. Повторные проверки и
перезапуск не повторяют доставленную пачку. Перенос времени создаёт новый ключ.
Доступ сериализован `_gate`, ошибки наблюдателей изолированы.

Ключ сохраняется до передачи уведомления: авария между записью и показом может
привести к пропуску уведомления. Это защита от повторов, а не гарантированная
доставка. Синхронизации между несколькими одновременно запущенными DSP нет.
При полностью закрытом DSP проверок нет; DisposeAsync отменяет цикл и ожидает
текущую проверку. Ollama для напоминаний не нужна.

## 9. История и SQLite

```csharp
public interface IChatHistoryStore
{
    Task<IReadOnlyList<ChatMessage>> ReadAsync(string conversationId,
        CancellationToken cancellationToken = default);
    Task AppendTurnAsync(string conversationId, ChatMessage user, ChatMessage assistant,
        CancellationToken cancellationToken = default);
    Task ClearAsync(string conversationId, CancellationToken cancellationToken = default);
}
```

MemoryChatHistoryStore хранит histories под sync и очищает сообщения беседы.
SqliteChatHistoryStore.ClearAsync **удаляет беседу целиком**. Поэтому «Новый чат»
не вызывает Clear: создаётся новый Id. Удаление в WPF требует подтверждения.

База: `%LOCALAPPDATA%/DesktopSupportPersonality/desktop_support.db`. Общие таблицы
приложения и таблицы чата в одном файле, но создаются разными адаптерами.
Конструктор хранилища принимает отдельный путь для тестов.

| Таблица | Поля |
|---|---|
| ChatConversation | Id TEXT PK, Title TEXT NOT NULL, UpdatedAt TEXT NOT NULL |
| ChatHistoryMessage | Id INTEGER PK AUTOINCREMENT, ConversationId FK, Role, Content, CreatedAt; nullable ImagesJson, DisplayText |
| ChatPreference | Name TEXT PK, Value TEXT NOT NULL; active — выбранная беседа |

Даты — UTC ToString("O"). Нет отдельных полей Conversation.CreatedAt, имени
модели, статуса хода, вывода команд и токенов. Часть состояния представлена
обычным assistant-текстом отметки об ошибке/отмене.
ForeignKeys=true: удаление беседы каскадно удаляет сообщения. Индекс
IX_ChatHistoryMessage_Conversation(ConversationId,Id). Лента сортируется по Id,
беседы по UpdatedAt DESC,rowid DESC. Смена active/ручного имени не обновляет UpdatedAt.

| Член адаптера | Назначение |
|---|---|
| connectionString | строка подключения |
| InitializeAsync | CREATE таблиц/индекса, добавление ImagesJson/DisplayText к прежней схеме |
| CreateAsync | Guid и «Новый чат» |
| ListAsync | SavedConversation(Id,Title) |
| ReadAsync | сообщения, восстановление массива картинок из JSON |
| AppendTurnAsync | транзакция: обновление беседы и вставка пары |
| RenameAsync | пробелы по краям убираются, от 1 до 120 символов |
| GetActiveAsync/SetActiveAsync | ключ active |
| ClearAsync | DELETE беседы и каскад сообщений |
| OpenAsync | отдельное соединение на операцию, Dispose при ошибке открытия |

Первый обычный user-текст даёт исходное имя до 60 символов, если название ещё
«Новый чат» и прежнего обычного user-сообщения нет. Приветствие имя не задаёт.
Content хранит полный снимок текста, ImagesJson — data URL, DisplayText — подпись.
Запись атомарной пары не является потоковой фиксацией токенов; при аварии до
commit ход может потеряться. Аудио/исходные файлы в папку проекта не копируются.

RestoreConversationsAsync выбирает active, иначе первую по списку, иначе новую.
RenderHistoryAsync только читает и отображает, очищает черновик вложений,
сохраняет active и не исполняет исторические команды. При смене беседы ChatController создаёт
новую ChatSession с прежним именем модели. Снимки не перечитываются с диска:
удаление/изменение исходного файла не меняет переписку.
### Факты и системные промпты

В чате откройте ⚙ → «Память и системные промпты». UserContextWindow позволяет
добавлять, исправлять, отключать и удалять записи через UserContextStore.
Факты хранятся в UserFactMemory, инструкции — в SystemPrompt того же
`%LOCALAPPDATA%/DesktopSupportPersonality/desktop_support.db`. Код адаптера
использует существующие методы DatabaseService, отдельного SQL и новой схемы нет.

Перед каждым ReplyAsync интерфейс IChatProfileSource.ReadAsync получает
GetMemoryAsync(onlyActive:true) и GetPromptsAsync(onlyActive:true). Для чата берутся
только области Global и Chatbot; порядок промптов — SortOrder, затем Id.
Изменения вступают в силу со следующего запроса без перезапуска модели и без
сброса беседы. На текущий уже отправленный запрос редактирование не влияет.

```text
Системный контекст = правила DSP/каталог + behavior.local.txt
                    + активные SystemPrompt + активные UserFactMemory
Запрос = системный контекст + запрет повторять старые команды
         + недавняя история выбранной беседы + новое сообщение/вложения
```

ChatContextBuilder добавляет ChatProfile.BuildSystemContext к первому системному
сообщению (при отсутствии каталога создаёт отдельное). Факты передаются как JSON
с Id/Fact/Category/Source. User — сведения пользователя; Agent — предположения,
которые модели предписано уточнять. Редактор сохраняет факты с источником User.
Автоматического извлечения/сохранения фактов из ответов LLM нет: модель не может
объявить придуманное воспоминание записью в БД. Ошибочный факт исправляется или
удаляется пользователем. Удаление факта не удаляет старую переписку.

ChatProfile.MaxCharacters=12000 ограничивает собранный блок инструкций и фактов.
При превышении запрос останавливается с подсказкой сократить/отключить записи;
части фактов молча не обрезаются. Это символьный лимит, не лимит токенов.
История и факты — разные источники: факты общие для чата между беседами,
переписка остаётся привязана к выбранному разговору. Terminal не подключает
UserContextStore и по-прежнему не читает эту БД.

Совместимость расписания: DatabaseService.InitializeAsync переименовывает
EndAtUTC в EndsAtUTC с предварительным SQLite Backup рядом с базой:
`desktop_support.db.pre-endsatutc-<Guid>.db`. При ошибке backup переименование
не выполняется. Данные не удаляются, изменение однократное. **Удалять рабочую
базу для этого обновления не нужно.** Общей системы миграций всех схем пока нет.

## 10. Поведение и встроенная справка

Chatbot/behavior.txt — общий шаблон EmbeddedResource `DspDefaults/behavior.txt`.
UserInstructions.EnsureExists создаёт личную копию только при отсутствии файла.
Обновление шаблона в репозитории не перезаписывает существующий личный файл.

| Член UserInstructions | Назначение |
|---|---|
| FilePath | `%LOCALAPPDATA%/DesktopSupportPersonality/behavior.local.txt` |
| LinkUrl | `dsp://settings/behavior` |
| Read(path=null) | UTF-8-файл; если отсутствует — встроенный шаблон |
| EnsureExists(path=null) | создание копии, защита от одновременного создания |

Файл читается на каждом обычном ходе. FileSystemWatcher нет: сохранённые правки
действуют на следующий запрос, текущий использует прежний снимок. Перезапуск
и очистка не нужны. Следование характеру зависит от модели, это не строгая программа.
Ссылка «Инструкции поведения» и такая же ссылка в ответе DSP вызывают
BehaviorFileLink.Open: системный notepad.exe, один фиксированный личный путь.
Произвольные локальные ссылки модель открывать не умеет. Пользовательские
инструкции открыты владельцу: можно просить цитирование и объяснение.

### DocumentationReader

Список задаётся в Chatbot.Backend.csproj как EmbeddedResource:

- DspDocs/README.md;
- DspDocs/Chatbot/TECHNICAL.md;
- DspDocs/dcp_project/Data/DATABASE_TECHNICAL.md.

Documents — словарь строк из ресурсов; Prefix="DspDocs/"; Paths — допустимые пути;
Index — заголовки `## ` с номерами строк; Overview — раздел `## 1.1.`.
Это снимок **при сборке**: правка Markdown без пересборки не меняет справку
запущенного процесса. Автоматического поиска новых документов на диске нет.

Read(arguments) допускает только path/query/startLine/lineCount. Строки с 1;
по умолчанию startLine=1,lineCount=120, максимум 200. Query ищет первое совпадение
без учёта регистра, возвращает ближайший контекст до 35 строк. Отсутствие
совпадения не доказывает отсутствия функции. В результате
snapshot="documentation-at-build-time". Для нового справочника добавьте
EmbeddedResource, пересоберите и проверьте Paths/Index. Исходники и произвольные
файлы читателю недоступны. Каталог команд задаёт действия, behavior — стиль.

## 11. Вложения, вставка, Markdown

```csharp
public sealed record ChatAttachment(string Name, string? Text, string? Image);
```

Name — имя без полного пути, CR/LF заменяются пробелами. Text — извлечённый текст
или null для картинки; Image — data URL или null для текста.

| Член | Назначение |
|---|---|
| TextExtensions | белый список расширений |
| MaxTextCharacters=12000 | текст одного файла и суммарный UI-бюджет |
| SupportsFormat | расширение + capabilities, без чтения содержимого |
| ReadAsync | ограниченное чтение, байты/кодировка/сигнатура |
| FromClipboardImage | PNG в MemoryStream, без временного файла |
| VisibleText | DisplayText либо совместимое скрытие старого snapshot-маркера |

Текстовые форматы: txt, md, json, csv, tsv, cs, xaml, xml, yaml, yml, log, py,
js, ts, html, css. Изображения: png, jpg, jpeg. PDF/DOCX/архивы/аудио/другие
бинарные форматы не поддержаны: извлекателя для них нет.
Текст — строгий UTF-8 с распознаванием BOM; старые кодировки требуют
пересохранения. NUL запрещён. Для картинок проверяются сигнатура и метаданные декодера: повреждённый
PNG/JPEG и превышение 16 миллионов пикселей отклоняются до отправки. Числовые лимиты — в разделе 15.

Пути добавления:

- Скрепка → popup → TextAttachmentButton/ImageAttachmentButton → OpenFileDialog.
- PreviewDragOver/PreviewDrop в ChatWindow → CanDropAttachments → AddAttachmentsAsync.
- Ctrl+V/ApplicationCommands.Paste в MessageInput: картинка → PNG; FileDropList →
  файлы; обычный текст остаётся стандартной вставкой TextBox.

PreviewCanExecute нужен, потому что TextBox может не разрешать Paste, когда
буфер содержит только bitmap/файлы. PreviewExecuted перехватывает эти форматы,
не заменяет вставку текста. Картинка имеет приоритет перед FileDropList.
CanDropAttachments учитывает готовность, число файлов/картинок, их существование
и capabilities. Несовместимый набор показывает запрет переноса. Размер/содержимое
проверяются позже; подходящее расширение ещё не гарантирует успешного добавления.
AddAttachmentsAsync сначала читает весь набор в added, затем проверяет сумму
и добавляет целиком. Ошибка одного файла не даёт частичного добавления набора.

× очищает весь черновик. Смена/создание/удаление беседы тоже его очищает.
Перед отправкой WPF повторно проверяет уже подготовленные вложения, если модель
была сменена. Drag & Drop основного окна, буфера и плеера реализован отдельно
и не перенастраивается обработчиками ChatWindow.

UI формирует `displayText = вопрос + "📎 имена файлов"`; сессия сохраняет полный
snapshot отдельно. VisibleText скрывает содержимое и у старых сообщений без
DisplayText по специальному маркеру. Не передавайте модели вместо snapshot
лишь путь: она не умеет самостоятельно прочитать файл по нему.

### MarkdownChatRenderer

Append(document,author,text,markdown) создаёт Section. Для DSP markdown=true,
для пользователя/служебного текста — false. Поддержаны заголовки, абзацы,
жирный/курсив, списки, цитаты, код, разделители, ссылки. Pipeline Markdig —
DisableHtml(). Полного рендера таблиц, математики и HTML-виджетов нет.
HTTP/HTTPS открывает браузер; единственная локальная ссылка —
dsp://settings/behavior. Другие схемы не создают активную ссылку. Markdown-
картинки остаются текстом, не скачиваются и не открывают локальные файлы.
Это отдельно от входных vision-вложений. Inline-код имеет тёмный фон и явный светлый текст;
прочие блоки оформлены в renderer/XAML.

## 12. Голосовой ввод: как пользоваться

**МИКРОФОН ПРОВЕРЕН ПОЛЬЗОВАТЕЛЕМ И РАБОТАЕТ.**

Подтверждение работы реального микрофона получено от пользователя.
Автоматические тесты отдельно проверяют fake-устройство, WAV и отмену операций.

1. В ⚙ выберите устройство: -1 — системное по умолчанию; остальные Id — индексы
   WaveInEvent.GetCapabilities(i).
2. Нажмите иконку микрофона. Если Whisper base нет, подтвердите скачивание
   примерно 142 МиБ. Первая операция — только установка модели.
3. После загрузки снова нажмите микрофон и произнесите фразу.
4. Повторный клик завершает запись и запускает распознавание. Через 60 секунд
   запись завершается автоматически в VoiceInputService независимо от UI-таймера.
5. Текст дописывается к полю через пробел, не отправляется. Проверьте и отправьте вручную.
6. «Стоп» отменяет установку/запись/распознавание, не отправляя текст в чат.

Во время операции выбор модели/беседы/микрофона и поле ввода блокируются.
Микрофон доступен только на стадии записи, чтобы её завершить. Список устройств
обновляется при создании окна, открытии настроек и раскрытии списка. Выбор
отдельно не сохраняется между запусками. DSP не меняет разрешения микрофона Windows.
Нет постоянного прослушивания, wake word, автоматической отправки, озвучки,
голосового выбора модели и выбора языка в UI. На тишине, шуме, цифрах, именах
и датах распознаватель может ошибаться: проверяйте текст перед отправкой команды.

## 13. Голосовой ввод: классы, потоки и поля

### MicrophoneRecorder

Реализует IAsyncDisposable. Конструктор:
`MicrophoneRecorder(IWaveIn? device=null, int deviceNumber=-1)`.
Fake IWaveIn подставляется в тестах; в обычном режиме создаётся WaveInEvent.
PCM WAV: **16000 Гц, 16 бит, 1 канал**. Это микрофон, не захват системного звука.

```mermaid
sequenceDiagram
    participant UI as ChatWindow
    participant R as MicrophoneRecorder
    participant W as Whisper
    UI->>R: Start()
    R->>R: DataAvailable → WaveFileWriter.Write
    UI->>R: StopAsync / лимит / отмена
    R->>R: RecordingStopped → writer.Dispose
    R-->>UI: Completion; заголовок WAV готов
    UI->>W: RecognizeAsync(FilePath, ct)
    W-->>UI: русский текст
    UI->>UI: MessageInput.Text += результат
    UI->>R: DisposeAsync → удаление WAV
```

| Поле/метод | Назначение |
|---|---|
| input | IWaveIn: устройство/fake |
| writer | WaveFileWriter текущего WAV |
| stopped | TaskCompletionSource с RunContinuationsAsynchronously |
| stopRequested, disposed | Interlocked-защита повторной остановки/освобождения |
| recordingError | ошибка записи, передаваемая после RecordingStopped |
| FilePath | `%TEMP%/dsp-speech-<Guid>.wav` |
| Completion | Task завершения записи, не распознавания |
| Start | StartRecording; при немедленной ошибке освобождение/удаление файла |
| StopAsync | StopRecording и ожидание stopped.Task |
| DisposeAsync | остановка, Dispose input/writer, TryDelete |
| TryDelete | удалить WAV; IO/Unauthorized ошибки удаления подавляются |

DataAvailable пишет e.BytesRecorded, не всю длину буфера. RecordingStopped
закрывает writer: после этого WAV получает завершённый заголовок. Нельзя запускать
распознавание до Completion. При аварии/отказе удаления файл может остаться.
Минутный лимит находится в VoiceInputService, не внутри recorder или окна.

### SpeechRecognitionService

Конструктор `SpeechRecognitionService(string? modelPath=null)` позволяет подменить
путь в тесте. В UI выбора этого пути нет.

| Член | Назначение |
|---|---|
| ModelPath | `%LOCALAPPDATA%/DesktopSupportPersonality/Speech/ggml-base.bin` |
| IsInstalled | только File.Exists; не проверка целостности весов |
| InstallAsync(progress,ct) | загрузка и перенос в итоговый путь после окончания |
| RecognizeAsync(wavPath,ct) | Task.Run с локальным Whisper-процессором |

URL весов задан в коде:

```text
https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin
```

Это многоязычная base, не base.en. Загрузка идёт в
`<ModelPath>.<Guid>.download`; проверяются минимум 1 МиБ и совпадение размера
с Content-Length, если известен. Контрольной суммы/подписи нет. После окончания
File.Move(...,overwrite:true), finally удаляет недокачанный файл. При жёстком
выходе возможен остаток .download. IsInstalled не замечает повреждённые веса:
для повторной установки такой файл нужно отдельно заменить при закрытом DSP.

Timeout загрузочного HttpClient бесконечный, остановка через ct. Буфер — 81920
байт; received — байты, total — Content-Length, lastMegabyte ограничивает частоту
progress-сообщений примерно одним МиБ. После установки интернет для STT не нужен.

RecognizeAsync выполняет Task.Run, читает веса через File.ReadAllBytesAsync,
создаёт WhisperFactory.FromBuffer(model), затем
CreateBuilder().WithLanguage("ru").Build(). Managed-чтение поддерживает кириллицу
в пути. segment.Text обрезается по краям и соединяется пробелами в StringBuilder.
WhisperFactory кэшируется в _factory после первого распознавания, процессор
создаётся на каждый вызов. _gate исключает параллельный доступ к native engine
и освобождение во время обработки. DisposeAsync дожидается операции и освобождает
factory. Веса читаются целиком при первом вызове; RAM включает массив и native-
память. Для смены файла весов нужен новый экземпляр сервиса/перезапуск.

### VoiceInputService и независимость от UI

Сервис получает ISpeechRecognitionService и необязательные recorderFactory,
recordingLimit. IAudioRecorder описывает Start, StopAsync, Completion, FilePath
и DisposeAsync. Обычный лимит — 60 секунд, тест может задать миллисекунды.
CaptureAsync создаёт и запускает recorder в Task.Run, чтобы WaveIn не захватил
UI SynchronizationContext. Завершение ждётся через Task.WhenAny(Completion,
Task.Delay(limit,ct)); продолжения не требуют UI. При тайм-ауте сервис останавливает
устройство, дожидается завершённого WAV, затем вызывает STT. Progress<VoiceStage>
(Recording/Transcribing) служит только для отображения.

FinishRecordingAsync завершает текущую запись. _gate разрешает одну запись;
_recorder хранит активное устройство, _disposed запрещает новые операции.
await using гарантирует очистку устройства/временного файла при ошибке и отмене.
DisposeAsync освобождает сервис распознавания после завершения текущего CaptureAsync.
Сначала отменяйте токен активной операции, затем ожидайте освобождение.

ChatWindow.Voice.cs: VoiceInputAsync только подтверждает установку, выбирает device id,
запускает сервис, отображает Progress и вставляет готовый текст. Нет прямого
владения WaveIn/WAV из окна. Проверка токена после распознавания запрещает
вставку результата отменённого запроса. Поздние progress-сообщения после отмены
или окончания голосовой операции игнорируются. Hide не отменяет STT; полный
ShutdownAsync отменяет _lifetime и ждёт _voiceTask. Язык ru и URL весов задаются кодом.

## 14. Автонаименование

AutoTitleButton вызывает AutoTitleAsync(model): ListAsync → ReadAsync каждой
беседы → ChatTitleGenerator → RenameAsync. Пустые и содержащие только
приветствие пропускаются. **Ручные названия тоже заменяются.**

ChatTitleGenerator зависит от IChatBackend, не ChatSession/dispatcher.
Берёт до первых шести и до последних шести непересекающихся сообщений, каждое
до 450 UTF-16 единиц. GreetingRequest исключается. VisibleText предотвращает
отправку скрытых больших вложений; сырые картинки для названия не отправляются.
Отдельный запрос system/user ждёт JSON `{"title":"Планы на неделю"}`.
Title должен быть непустой строкой; whitespace сворачиваются, кавычки по краям
убираются, результат ограничивается 60 символами. Пожелание 2–5 слов задаётся
инструкцией, но отдельно не валидируется.

Генератор не исполняет команды и не добавляет ходов в историю. UI сохраняет
результат после проверки ct. renamed/failed/cancelled дают статус. При ошибке
беседы прежнее имя остаётся, следующие обрабатываются. Отмена сохраняет уже
полученные названия; отката серии нет. Повторный запуск снова обрабатывает
все непустые беседы.

## 15. Настройки, переменные UI и числовые лимиты

### Что реально настраивается

| Настройка | Где менять | Применение |
|---|---|---|
| Модель чата | ⚙ → ModelPicker | LoadModelAsync |
| Устройство записи | ⚙ → MicrophonePicker | следующая запись |
| Характер | личный behavior.local.txt | следующий запрос |
| Каталог команд | runtime commands.json | следующий ReplyAsync |
| Адрес/модель Terminal | DSP_CHAT_BASE_URL, DSP_CHAT_MODEL | запуск консоли |
| Адрес WPF | LocalOllama.BaseUrl в коде | пересборка |
| Язык STT, URL/тип весов | SpeechRecognitionService.cs | пересборка |
| Путь БД/Whisper в тесте | аргументы конструкторов адаптеров | создание объекта |

WPF не читает DSP_CHAT_BASE_URL/DSP_CHAT_MODEL. Переменные окружения
DSP_CHAT_API_KEY, пользовательского пути Whisper и лимитов в клиентах не
реализованы; не указывайте их в инструкции запуска как работающие.

### Поля состояния ChatWindow

| Поле | Роль |
|---|---|
| _chat | внедрённый ChatController, беседы/запросы/журнал |
| _voice | внедрённый VoiceInputService |
| _lifetime | CTS окна, общий источник отмены |
| _operation | ChatOperation — одна текущая операция |
| _busy | вычисляется как _operation!=Idle, собственного setter нет |
| _voiceRecording | вычисляется как Recording |
| _voiceActive | вычисляется из Recording/Transcribing/InstallingVoice |
| _ready | отдельно: модель готова; не равно поддержке vision |
| _updatingConversations, _updatingModels | подавление программных SelectionChanged |
| _attachments | неотправленные снимки вложений |
| _inputCapabilities, _capabilitiesError | поддержка форматов и пояснение |
| _elapsed, _timer | Stopwatch/UI-тик 16 мс только для отображения времени |
| _voiceTask | операция голоса для ожидаемого завершения |
| _request | CTS сообщения/голоса/автонаименования |
| _initialization, _sending | задачи подготовки и текущей отправки/работы с беседой |
| _cleanup | одна Task повторяемого ShutdownAsync |
| _shutdown | полное закрытие, отличает от Hide |
| _greetingAttempted | приветствие инициировано либо история непуста |

ChatOperation: Idle, LoadingModel, Generating, Naming, ReadingAttachments,
UpdatingConversations, InstallingVoice, Recording, Transcribing, Stopping.
Готовность модели хранится отдельно от операции. Несколько флагов «идёт запись»
и «идёт генерация» больше не могут независимо стать true. Взаимоисключающие
состояния выставляют обработчики; UpdateButtons вычисляет доступность из них.

Id журнала задаётся при создании графа сервисов App и не меняется вместе с active.
Время mm:ss.fff — Stopwatch с тиками UI, не обещание перерисовки каждую миллисекунду.
SetStatus подбирает цвет по началу строки («Готово», «Ошибка» и т. п.).

### Имена элементов XAML и обработчики

| Имя | Назначение / куда смотреть |
|---|---|
| ConversationPicker | список; ConversationPicker_SelectionChanged |
| ClearButton | «Новый чат»; Clear_Click → ClearHistoryAsync (не удаление истории) |
| Transcript | read-only RichTextBox/FlowDocument; Append/AppendMessage |
| MessageInput | вопрос; Enter → Send_Click, отдельного режима Shift+Enter нет |
| SendButton, CancelButton | ➤ отправка; ■ Cancel_Click |
| AttachmentButton, AttachmentPopup | скрепка / Attachment_Click |
| TextAttachmentButton, ImageAttachmentButton | тип файла / PickAttachment_Click |
| AttachmentStrip, AttachmentSummary, ClearAttachmentsButton | подписи / очистка черновика |
| MicrophoneButton | MDL2 E720; при записи E73B, tooltip поясняет действие |
| MicrophoneSettingsButton, MicrophoneSettingsPopup | общие настройки, несмотря на старые имена |
| ModelPicker, RefreshButton | модель / ModelPicker_SelectionChanged, Refresh_Click |
| MicrophonePicker | AudioInputDevice(Id,Name), default=-1 |
| AutoTitleButton | AutoTitle_Click → AutoTitleAsync |
| StatusText, StatusIndicator, ElapsedText | состояние и длительность |

UpdateButtons — единая точка блокировок. _busy запрещает отправку, смену
беседы/модели и настройки; при записи сохраняет возможность закончить её кнопкой
микрофона. «Стоп» включён, пока _request!=null. Не меняйте доступность только
в одном обработчике: следующий UpdateButtons снова применит общие правила.

### Поля других компонентов

| Компонент | Поля и ответственность |
|---|---|
| LocalChatBackend | client — HttpClient; baseUri — проверенный адрес; apiKey — необязательный ключ; jsonResponses — добавлять response_format |
| MemoryChatHistoryStore | histories — словарь списков по ConversationId; sync — lock |
| SqliteChatHistoryStore | connectionString — путь и ForeignKeys; соединения на каждую операцию |
| ApiMethodDispatcher | _methods — словарь IApiMethod; _sync — lock регистрации/поиска; NotificationFailed — изолированный отчёт об ошибке подписчика |
| Task*ApiMethod | _db — общий переданный DatabaseService; CommandArguments и семантическая проверка перед записью |
| CommandCatalog | Version, Commands; Options — строгие настройки десериализации каталога |
| DocumentationReader | Documents, Paths, Index, Overview, Prefix, CommandName |
| ChatJournal | Sync, Options; conversationId, initialized; FilePath, LastError |
| TaskCreateFallback | regex AddBeforeTask/AddAfterTask/NegatedAdd/QuotedTitle/NumericDate/Time/Priority |
| MarkdownChatRenderer | Pipeline — MarkdownPipeline с DisableHtml |
| ChatTitleGenerator | backend — отдельные запросы названия; состояния беседы внутри нет |

### Литералы и их место

| Значение | Где | Ограничение |
|---|---|---|
| 24000 | ChatContextBuilder.MaxHistoryCharacters | Content.Length старых полных пар |
| 2 | ChatContextBuilder.MaxImages / ChatWindow | картинки в запросе / новые картинки |
| 4 | ChatWindow | всего файлов в черновике |
| 12000 | ChatAttachment.MaxTextCharacters | текст файла / сумма текста файлов |
| 256 × 1024 | ReadAsync | байты текстового файла |
| 4 × 1024 × 1024 | ChatAttachment | байты изображения до base64 |
| 16000000 | ChatAttachment | пиксели clipboard и PNG/JPEG-файлов |
| 60 секунд | VoiceInputService | запись, независимо от UI |
| 16000,16,1 | MicrophoneRecorder | Гц, биты, каналы |
| ru | SpeechRecognitionService | язык |
| 2 минуты | HTTP-клиенты Ollama | ожидание |
| бесконечный timeout | InstallAsync | остановка установки токеном |
| 5m | PrepareModelAsync | keep_alive при прогреве |
| 120 | RenameAsync | ручное название |
| 60 | ChatTitleGenerator / AppendTurnAsync | автоназвание / исходное имя из первого сообщения |
| 6+6, по 450 | ChatTitleGenerator | фрагменты истории |
| 120/200/35 строк | DocumentationReader | default/максимум/query-фрагмент |

Это в основном литералы кода, не пользовательские настройки. Меняя лимит,
обновляйте согласованно UI, backend, подсказки, тесты и справочник.

## 16. Терминальный клиент

```powershell
$env:DSP_CHAT_BASE_URL = "http://localhost:11434/v1/"
$env:DSP_CHAT_MODEL = "qwen3:4b-instruct"
dotnet run --project Chatbot/Terminal/Chatbot.Terminal.csproj
```

Если переменные пусты, клиент спрашивает адрес/модель. Ollama уже должна работать:
Terminal не вызывает WPF EnsureRunningAsync. Перед приветствием/сообщением модель
проверяется по локальному списку /api/tags.

| Ввод | Действие |
|---|---|
| /models | список локальных моделей |
| /model <имя> | смена модели без стирания RAM-истории |
| /clear | очистка in-memory сессии |
| /exit, EOF | выход |
| Ctrl+C | отмена общего токена; выход после возврата управления |

Console.ReadLine синхронный; общий токен не делает его асинхронным чтением.
Нет SQLite-бесед, скрепки, clipboard-изображений, STT и auto-title UI. Поведение
и справка общие, но dispatcher/fallback не подключены. task.* и schedule.* в каталоге не
означает возможность выполнять задачи из Terminal. Консоль пишет в тот же
стандартный dsp-work.txt: второй процесс может сбросить или смешать журнал.

## 17. Отмена, ошибки и сохранение

Cancel_Click отменяет _request, пишет stop_requested, запрещает повторный клик.
Это не транзакционный откат: уже созданная задача не исчезает от «Стоп».
Отмена HTTP не гарантирует немедленного прекращения вычислений Ollama.

ChatSession.SaveInterruptedAsync пытается сохранить user-текст и assistant-
отметку ошибки/отмены. Если API-результат уже получен в основной ветке, добавляется
его текст. Пары пишутся с CancellationToken.None, чтобы отменённый токен не
уничтожил саму отметку. saved защищает от дублирования. Ошибка этого пути
логируется как history_save_failed.

Это не журнал транзакций модулей и не exactly-once. Действие может выполниться,
а возврат результата/уведомление — упасть. Автоповтора нет, но ручной повтор
может создать дубликат. Уже отменённый токен проверяется dispatcher и task.* до действия. После
успешной записи результат сохраняется; отмена ожидания не откатывает SQL.
NotificationFailed отделяет сбой обновления UI от результата операции.

Служебные статусы окна не все сохраняются в SQLite. При повторном открытии
показывается отметка сессии, а не обязательно тот же текст UI. Незавершённая
генерация после аварийного выхода не восстанавливается автоматически.

## 18. Локальные файлы, журнал и Git

| Путь | Содержимое |
|---|---|
| `%LOCALAPPDATA%/DesktopSupportPersonality/desktop_support.db` | общая SQLite, переписки/имена/картинки |
| рядом `*.pre-endsatutc-<Guid>.db` | backup до миграции расписания |
| там же behavior.local.txt | личные инструкции |
| там же dsp-work.txt | один журнал, сбрасывается конструктором ChatJournal |
| там же Speech/ggml-base.bin | веса STT |
| рядом с весами *.download | незавершённая установка |
| `%TEMP%/dsp-speech-<Guid>.wav` | запись, штатно удаляется после операции |
| AppContext.BaseDirectory/commands.json | runtime-каталог, копируется сборкой |
| Chatbot.Backend.dll | встроенная справка и общий behavior.txt |

ChatJournal.Sync синхронизирует только один процесс. Reset стирает прежний лог,
Write(kind,data) добавляет время UTC и JSON. LastError содержит ошибку файла.
В журнале могут быть тексты сообщений, инструкций и base64; он приватный и
может быть большим. Не используется как память модели, не показывает её
скрытые «мысли», не обеспечивает архив при нескольких одновременных DSP.

События: model_selected, behavior_loaded/updated, request, model_response,
command_started/completed, command_proposed_not_executed,
request_handled_without_model, cancelled, error, history_save_failed,
stop_requested, fallback_task_create, title_generation_failed/title_refresh_failed, shutdown_error.

Git: исходники, csproj, commands.json, behavior.txt, TECHNICAL.md, тесты.
Не Git: переписки/БД/журнал/записи/веса/личный behavior. Реальные данные вне
проекта. .gitignore дополнительно исключает .local/, data/, models/, *.db
и sidecar, перечисленные sqlite-форматы, dsp-work.txt, behavior.local.txt,
логи, сборки и ggml-*.bin. Это не снимает файл, который уже отслеживался.

```powershell
git status --short
git ls-files '*.db' '*.sqlite' '*.sqlite3' '*.log' '*dsp-work*' '*behavior.local*'
git check-ignore .local/report.txt desktop_support.db desktop_support.db-wal models/ggml-base.bin
```

Не удаляйте рабочую БД ради проверки. Используйте отдельный тестовый путь или
backup; не публикуйте содержимое базы/журнала в issue без просмотра.

## 19. Проверки, ограничения, диагностика

```powershell
dotnet test dcp_project.Tests/dcp_project.Tests.csproj
dotnet build Chatbot/Terminal/Chatbot.Terminal.csproj
```

Если рабочая сборка занята, выводите тестовую в отдельную игнорируемую папку:

```powershell
dotnet test dcp_project.Tests/dcp_project.Tests.csproj -o .local/test-check `
  --logger "trx;LogFileName=chat-tests.trx" --results-directory .local/test-results
```

SQLite-тесты используют временные файлы и закрывают pools перед очисткой.
Fake IWaveIn проверяет WAV/очистку, не физический микрофон. Новые тесты
проверяют тайм-аут при заблокированном UI-контексте, отмену до/во время STT,
истинное подтверждение команд, сериализацию смены беседы и завершение окон
с настоящей WPF-очередью, но без живого управления рабочим столом. STA-тест bitmap
проверяет PNG, не реальный Ctrl+V. HTTP-заглушки не заменяют vision-модель.
На проверенной реализации проходят 86 штатных тестов; один — пустой UnitTest1.
CalendarUiTests воспроизводили исходные ошибки до исправления и проверяют
фактический контраст отрисованных полей/пунктов списка, размеры 600/820/1100,
раздельные границы номера дня и счётчика. Новые проверки проходят реальные
обработчики кнопок форм и сохранение в временную SQLite. UserProfileTests
проверяет обновление фактов между запросами, фильтры, порядок и CRUD через UI;
ReminderTests — момент уведомления, перенос, перезапуск и отсутствие повторов.
PNG рендера сохраняются только при заданном DSP_UI_TEST_OUTPUT; это тестовые
артефакты, а не снимки пользовательского рабочего стола.
Число зелёных тестов не означает, что каждая кнопка и аппаратный сценарий проверены.
Локальные стресс-прогоны и приватные логи не являются частью сборки/репозитория.

### Границы готовности

- Нет TTS, потоковой генерации, постоянного прослушивания, автоотправки STT.
- Нет чтения исходников моделью, произвольных shell-команд и доступа ко всему диску.
- Нет автоматического извлечения фактов моделью, поиска по всем беседам
  и бесконечного контекста. Активные UserFactMemory/SystemPrompt подключены;
  LLM всё ещё может ошибаться и повторяться.
- App создаёт общий сервис и ожидает первый DataBox до показа UI; API задач и календарь используют тот же экземпляр.
- Проверяется подмножество JSON Schema, используемое командами; гарантии exactly-once нет.
- Неверная дата, тип, диапазон и уже отменённая task.* отклоняются до действия;
  повторное явное поручение пользователя всё ещё может создавать дубликат.
- MethodExecuted изолирует исключения UI-подписчиков. Общий DatabaseService.DataChanged
  остаётся контрактом слоя данных: посторонний ошибочный подписчик может бросить
  исключение после записи. Это вне выполненного рефакторинга чат-бота/UI.
- UI/API событий отклоняют конец раньше начала; прямой DatabaseService
  сам по себе такого бизнес-ограничения не гарантирует.
  Проверка путей удаления треков относится к общему сервису БД, не вложениям.
- Полного живого прогона всех кнопок и vision нет; работа микрофона подтверждена пользователем.
- Таймаут параллельной Ollama может быть вызван очередью, нагрузкой или холодным
  запуском; сам по себе не локализует ошибку DSP.

### Быстрая диагностика

| Симптом | Куда смотреть |
|---|---|
| Нет моделей | Ollama, /api/tags, gguf/cloud-фильтр |
| Сервер не стартует | путь ollama.exe; запуск вручную при иной установке |
| Скрепка/картинка потухла | /api/show, ModelInputCapabilities, _capabilitiesError |
| Файл не добавляется | расширение, число файлов, символы/байты, кодировка/BOM |
| Ответ про behavior вместо файла | attachedText, отдельный system prompt анализа, Content не заменён подписью |
| В ленте раскрывается файл | DisplayText/VisibleText при отправке и RenderHistoryAsync |
| Нет сохранённой беседы | путь БД, active, транзакции AppendTurnAsync, права |
| Задача есть, UI её не видит | общий сервис, DataBoxProvider.Current или события календаря |
| «Стоп» не убрал задачу | запись могла завершиться; отмена не откат |
| Нет микрофона | устройство Windows, доступ приложения, список WaveInEvent |
| STT-файл есть, но не грузится | IsInstalled не проверяет целостность; runtime/CPU, путь, RAM |
| Микрофон недоступен при распознавании | завершать можно только запись; отмена через ■ |
| Whisper медленный | CPU и первый запуск с загрузкой весов; фабрика кэшируется, GPU не подключён |
| Большой журнал | полные request/model_response, включая base64; это не архив |
| HTTP 400 на длинной беседе | общий контекст модели, не только лимит истории 24000 |

## 20. Где изменять код

| Задача | Точки изменения и проверки |
|---|---|
| Новый UI-элемент | XAML, обработчик, UpdateButtons, доступность/tooltip и горячие клавиши |
| Новая команда модуля | отдельный IApiMethod, реальная регистрация, commands.json, ручная валидация, отмена/ошибка/идемпотентность |
| Общая БД | App — единственное создание DatabaseService, dependency injection в окна, порядок показа/Dispose |
| Новый формат | извлекатель, SupportsFormat/ReadAsync, file dialog, лимиты/capabilities |
| Схема сообщений | ChatMessage, HTTP, SQLite миграция, Read/Append, DisplayText/VisibleText, тест старой БД |
| Долговременные факты | UserContextStore → IChatProfileSource → ChatProfile/ChatContextBuilder; не замена SQLite-истории |
| Язык/модель STT | SpeechRecognitionService, настройки/сохранение выбора, загрузка весов/совместимость |
| Кэш Whisper | _factory/_gate в SpeechRecognitionService; процессор на вызов, ожидание Dispose |
| TTS | отдельный интерфейс/реализация воспроизведения, не смешивать со STT-recorder |
| Новый справочник | EmbeddedResource в Backend.csproj, пересборка, Paths/Index |
| Контекст | ChatSession, бюджет картинок, тест сохранения исходников и отсутствия повторного выполнения |

Для UI проверяйте повторный запуск с непустой базой, новый/выбранный чат,
смену модели, отмену и закрытие во время операции. Ограничения соседнего модуля,
описанные здесь, не являются указанием переделывать его без согласования.
