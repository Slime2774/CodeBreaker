# Курсовая работа — CodeBreaker v3.0 («Взлом алгоритмов»)

Многопользовательская соревновательная платформа для решения алгоритмических задач на C# с изолированной серверной песочницей, связью в реальном времени по SignalR и десктопным клиентом на WPF с Monaco Editor (WebView2)[cite: 2, 3, 4].

## Состав решения (`CodeBreaker.sln` / `CodeBreaker.slnx`)

- **CodeBreaker.Shared** (`net8.0`) — единые DTO, модели тестов, интерфейсы SignalR-хаба и песочницы[cite: 3, 7].
- **CodeBreaker.Server** (`net8.0`) — авторитетный сервер ASP.NET Core / SignalR (`GameHub`, комнаты, кулдауны, загрузка и самопроверка `levels.json`, оркестрация проверок)[cite: 3, 4, 10].
- **CodeBreaker.Sandbox** (`net8.0`) — статический анализатор кода (Roslyn AST), контроллер процессов и маскировка отчётов по правилу `S-05`[cite: 3, 4, 5, 10, 11].
- **CodeBreaker.Sandbox.Worker** (`net8.0`) — изолированный консольный воркер для запуска кода игрока с контролем времени и памяти[cite: 3, 4, 5].
- **CodeBreaker.Client** (`net8.0-windows`) — WPF-клиент с `LoginWindow`, `RoomWindow`, тёмной темой (`Themes/DarkTheme.xaml`) и Monaco Editor через WebView2[cite: 3, 4, 5, 15].
- **CodeBreaker.Tests** — модульные и security-тесты (xUnit, включая проверки `S-01`–`S-04`)[cite: 5, 9, 14, 18].

---

## Серверная часть (`CodeBreaker.Server`)

### Архитектура и взаимодействие

- **Хаб:** `GameHub : Hub<IGameHubClient>` (`CreateRoom`, `JoinRoom`, `SubmitCode`, `LeaveRoom`) и события `RoomStateUpdated`, `PlayerSolvedLevel`[cite: 4, 7, 9, 10].
- **Состояние:** потокобезопасные словари (`ConcurrentDictionary`) для комнат, игроков (`CurrentLevel`, `Attempts`, `LastSubmitTime`) и очистки пустых комнат[cite: 4, 9, 11].
- **Пайплайн `SubmitCode`:**
  - Проверка сессии, кулдауна (не менее 2 секунд) и размера кода (до 10 240 байт / 10 КБ)[cite: 4, 5, 10].
  - Проверка через Roslyn AST (`S-01`, `S-02`), компиляция и запуск `Sandbox.Worker` (`TimeLimitMs` по умолчанию 3000 мс, макс. 5000 мс; `WorkingSet64 <= 128 МБ` с проверкой каждые 50 мс)[cite: 4, 5, 10, 11].
  - Маскировка скрытых тестов по правилу `S-05` (`IsHidden = true`, скрытие входа и ожидаемого ответа для `HiddenTests`)[cite: 5, 10, 11].
  - При успехе — инкремент `CurrentLevel`, выдача следующего `LevelDto` отправителю и рассылка обновлений комнате; при ошибке диагностика уходит только отправителю[cite: 4, 10, 11].

```text
[CodeBreaker.Client (WPF + WebView2/Monaco)]
        |  SignalR (WebSockets, withAutomaticReconnect)
        v
[CodeBreaker.Server (ASP.NET Core 8.0, GameHub)]
   |          |
   |          +--> levels.json (загрузка + самопроверка TargetAlgorithm при старте)
   v
[CodeBreaker.Sandbox] ---> [CodeBreaker.Sandbox.Worker (изолированный процесс)]
```

### Схема `levels.json`

При старте сервер прогоняет `TargetAlgorithm` по всем тестам уровня; клиенту отправляются только `LevelId`, `Title`, `Description`, `MethodSignature`, `StarterCode` и `SampleTests` (`TargetAlgorithm` и `HiddenTests` наружу не отдаются)[cite: 4, 5, 6, 10].

```json
[
  {
    "LevelId": 1,
    "Title": "Сумма двух чисел",
    "Description": "Верните сумму двух целых чисел a и b.",
    "MethodSignature": "public static int Solve(int a, int b)",
    "StarterCode": "public static int Solve(int a, int b)\n{\n    // Ваш код\n    return 0;\n}",
    "SampleTests": [
      { "InputJson": "[1, 2]", "ExpectedOutputJson": "3" }
    ],
    "HiddenTests": [
      { "InputJson": "[100, -40]", "ExpectedOutputJson": "60" }
    ],
    "TargetAlgorithm": "public static int Solve(int a, int b) => a + b;",
    "TimeLimitMs": 3000,
    "MemoryLimitMb": 128
  }
]
```

### Добавление нового уровня

1. Добавьте объект с уникальным `LevelId` в `levels.json`[cite: 4, 10, 13].
2. Заполните `Title`, `Description`, `MethodSignature`, `StarterCode` и согласованный `TargetAlgorithm`[cite: 4, 10, 13].
3. Заполните `SampleTests` и `HiddenTests` в формате JSON-строк (`InputJson`, `ExpectedOutputJson`)[cite: 4, 6, 10, 13].
4. При необходимости настройте `TimeLimitMs` (до 5000 мс) и `MemoryLimitMb` (по умолчанию 128)[cite: 4, 5, 10, 13].
5. Перезапустите сервер и убедитесь, что стартовая самопроверка `TargetAlgorithm` прошла[cite: 4, 10, 13].

---

## Клиентская часть (`CodeBreaker.Client`)

- **Тёмная тема (`Themes/DarkTheme.xaml`):** единая палитра для `LoginWindow` и `RoomWindow`, согласованная с `vs-dark` в Monaco Editor[cite: 4, 11, 12, 15].
- **Безопасность WebView2 (`S-07`):** локальный Monaco монтируется через `https://monaco.local/` (`SetVirtualHostNameToFolderMapping`), доступ к `file://`, DevTools и внешние навигации отключены[cite: 4, 5, 10].
- **UX редактора:** тема `vs-dark`, режим `csharp`, подстановка `StarterCode` при смене уровня (с защитой от потери несохранённых правок) и индикатор состояния SignalR в шапке[cite: 11, 12].

---

## Проверка сборки и запуск

Требования для чистой машины: **.NET SDK** (с поддержкой WPF/Windows Desktop для клиента) и **Microsoft Edge WebView2 Runtime**[cite: 2, 4, 15].

```bash
# Сборка и тесты всего решения (используйте CodeBreaker.sln или CodeBreaker.slnx)
dotnet restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build

# Запуск сервера
dotnet run --project CodeBreaker.Server -c Release

# Запуск WPF-клиента
dotnet run --project CodeBreaker.Client -c Release
```

