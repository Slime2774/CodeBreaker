# CodeBreaker.Server — документация серверной части

Серверный узел платформы **CodeBreaker «Взлом алгоритмов»** (.NET 8, ASP.NET Core, SignalR). Выступает авторитетным источником истины: управляет комнатами, загружает и проверяет уровни из `levels.json`, контролирует кулдауны и лимиты запросов, оркестрирует проверку кода через песочницу и рассылает обновления состояния участникам.

## Архитектура и взаимодействие

- **Входная точка:** `GameHub : Hub<IGameHubClient>` (`CreateRoom`, `JoinRoom`, `SubmitCode`, `LeaveRoom`) и события клиента `RoomStateUpdated`, `PlayerSolvedLevel`.
- **Состояние в памяти:** потокобезопасные словари (`ConcurrentDictionary`) для активных комнат, игроков (`CurrentLevel`, `Attempts`, `LastSubmitTime`) и очистки пустых комнат.
- **Пайплайн `SubmitCode`:**
  1. Проверка активной сессии, кулдауна (не менее 2 секунд с прошлой отправки) и размера кода (не более 10 240 байт / 10 КБ).
  2. Вызов песочницы (`ISandboxExecutor` / `Sandbox.Worker`): Roslyn AST-анализ (`S-01`, `S-02`), компиляция и запуск в отдельном процессе с контролем времени (`TimeLimitMs`, по умолчанию 3000 мс, макс. 5000 мс) и памяти (`WorkingSet64 <= 128 МБ` с проверкой каждые 50 мс).
  3. Маскировка отчёта по правилу `S-05`: для `SampleTests` открытые данные, для `HiddenTests` — `IsHidden = true` без раскрытия входа и ожидаемого ответа.
  4. При успехе — инкремент `CurrentLevel`, выдача следующего `LevelDto` отправителю и рассылка `PlayerSolvedLevel` / `RoomStateUpdated` комнате. При ошибке диагностика возвращается только отправителю.

### Схема взаимодействия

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

## Схема `levels.json`

Файл содержит массив объектов уровней. При старте сервер прогоняет `TargetAlgorithm` на всех тестах каждого уровня для проверки конфигурации; клиенту передаются только `LevelId`, `Title`, `Description`, `MethodSignature`, `StarterCode` и `SampleTests` (`TargetAlgorithm` и `HiddenTests` на клиент не отправляются).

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

## Как добавить новый уровень

1. Откройте `levels.json` (в каталоге конфигурации сервера) и добавьте новый объект с уникальным `LevelId` (по порядку без пропусков).
2. Заполните `Title`, `Description`, `MethodSignature` и `StarterCode` — сигнатура должна совпадать с `TargetAlgorithm`.
3. Добавьте открытые примеры в `SampleTests` и закрытые проверки в `HiddenTests` в формате JSON-строк (`InputJson`, `ExpectedOutputJson`).
4. При необходимости задайте `TimeLimitMs` (до 5000 мс) и `MemoryLimitMb` (по умолчанию 128).
5. Перезапустите сервер и убедитесь, что стартовая самопроверка `TargetAlgorithm` прошла без ошибок.

## Запуск сервера

```bash
# Из корня решения CodeBreaker.sln
dotnet restore
dotnet build CodeBreaker.sln -c Release
dotnet run --project CodeBreaker.Server
```

Для проверки тестов всего решения (как в CI на `windows-latest`):

```bash
dotnet test CodeBreaker.sln -c Release
```