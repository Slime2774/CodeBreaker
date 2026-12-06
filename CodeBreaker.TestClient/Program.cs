// Подключаем необходимые пространства имен для SignalR клиента и моделей
using CodeBreaker.Shared.Contracts; // Интерфейсы IGameHubServer и IGameHubClient
using CodeBreaker.Shared.Models; // DTO модели (RoomStateDto, PlayerDto и др.)
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client; // Библиотека SignalR-клиента для .NET
using Microsoft.AspNetCore.SignalR.Client;
using System; // Базовые типы Console, Exception
using System.Threading.Tasks; // Асинхронность Task, await

// TODO: Укажи актуальный порт из CodeBreaker.Server/Properties/launchSettings.json
const string HubUrl = "http://localhost:5000/gamehub";

// Точка входа в консольное приложение
await TestSignalRClientAsync(); // Запускаем основной асинхронный метод теста

// Основной метод, содержащий всю логику тестирования хаба
async Task TestSignalRClientAsync()
{
    // URL сервера (по умолчанию для локальной разработки ASP.NET Core)
    const string serverUrl = "http://localhost:5000/gamehub"; // Адрес SignalR-хаба

    // Создаем три отдельных подключения для эмуляции разных игроков
    var aliceConnection = new HubConnectionBuilder() // Строитель подключения для Alice
        .WithUrl(serverUrl) // Указываем URL хаба
        .WithAutomaticReconnect() // Включаем автопереподключение при разрыве связи
        .Build(); // Собираем экземпляр HubConnection

    var bobConnection = new HubConnectionBuilder() // Строитель подключения для Bob
        .WithUrl(serverUrl) // Тот же URL хаба
        .WithAutomaticReconnect() // Автопереподключение
        .Build(); // Сборка подключения

    var charlieConnection = new HubConnectionBuilder() // Строитель подключения для Charlie
        .WithUrl(serverUrl) // Тот же URL хаба
        .WithAutomaticReconnect() // Автопереподключение
        .Build(); // Сборка подключения

    // === ПОДПИСКА НА СОБЫТИЯ СЕРВЕРА (IGameHubClient) ===

    // Подписываем Alice на обновление состояния комнаты
    aliceConnection.On<RoomStateDto>("RoomStateUpdated", state => // Обработчик события RoomStateUpdated
    {
        Console.ForegroundColor = ConsoleColor.Green; // Зеленый цвет для обновлений комнаты
        Console.WriteLine($"[Alice] Комната {state.RoomId} обновлена. Игроков: {state.Players.Count}"); // Вывод ID комнаты и кол-ва игроков
        foreach (var player in state.Players) // Перебор всех игроков в комнате
        {
            Console.WriteLine($"  - {player.Name} | Уровень: {player.CurrentLevel} | Попыток: {player.Attempts}"); // Детали по каждому игроку
        }
        Console.ResetColor(); // Сброс цвета консоли
    });

    // Подписываем Bob на уведомление о решении уровня кем-либо
    bobConnection.On<string, int>("PlayerSolvedLevel", (playerName, levelId) => // Обработчик PlayerSolvedLevel
    {
        Console.ForegroundColor = ConsoleColor.Yellow; // Желтый цвет для уведомлений о решениях
        Console.WriteLine($"[Bob] 🎉 Игрок '{playerName}' решил уровень {levelId}!"); // Вывод уведомления
        Console.ResetColor(); // Сброс цвета
    });

    // Подписываем Charlie на обновление состояния комнаты (аналогично Alice)
    charlieConnection.On<RoomStateDto>("RoomStateUpdated", state => // Обработчик для Charlie
    {
        Console.ForegroundColor = ConsoleColor.Cyan; // Голубой цвет для Charlie
        Console.WriteLine($"[Charlie] Состав комнаты обновился: {string.Join(", ", state.Players.Select(p => p.Name))}"); // Список имен через запятую
        Console.ResetColor(); // Сброс цвета
    });

    // === ЗАПУСК ПОДКЛЮЧЕНИЙ ===
    try
    {
        await aliceConnection.StartAsync(); // Установка соединения Alice с сервером
        Console.WriteLine("✅ Alice подключена"); // Подтверждение подключения
        await bobConnection.StartAsync(); // Установка соединения Bob
        Console.WriteLine("✅ Bob подключен"); // Подтверждение
        await charlieConnection.StartAsync(); // Установка соединения Charlie
        Console.WriteLine("✅ Charlie подключен"); // Подтверждение
    }
    catch (Exception ex) when (ex is not HubException) // Ловим ошибки сети, но НЕ HubException
    {
        Console.ForegroundColor = ConsoleColor.Red; // Красный для критических ошибок
        Console.WriteLine($"❌ Ошибка подключения к серверу: {ex.Message}"); // Сервер не запущен или недоступен
        Console.ResetColor(); // Сброс цвета
        return; // Прерываем выполнение — без сервера тесты бессмысленны
    }

    // === ПРОГОН СЦЕНАРИЯ ЧЕРЕЗ IGameHubServer ===

    // Получаем строго типизированные прокси для вызова методов сервера
    var aliceHub = aliceConnection.CreateHubProxy<IGameHubServer>(); // Прокси для Alice
    var bobHub = bobConnection.CreateHubProxy<IGameHubServer>(); // Прокси для Bob
    var charlieHub = charlieConnection.CreateHubProxy<IGameHubServer>(); // Прокси для Charlie

    string? roomId = null; // Переменная для хранения ID созданной комнаты

    // --- Шаг 1: Alice создает комнату ---
    try
    {
        Console.WriteLine("\n📌 Шаг 1: Alice создает комнату..."); // Маркер шага
        var response = await aliceHub.CreateRoom("Alice"); // Вызов CreateRoom на сервере
        if (response.Success) // Проверяем флаг успеха
        {
            roomId = response.RoomState?.RoomId; // Сохраняем RoomId для последующих JoinRoom
            Console.WriteLine($"✅ Комната создана: {roomId}"); // Успешное создание
        }
        else
        {
            Console.WriteLine($"❌ Не удалось создать комнату: {response.ErrorMessage}"); // Сервер вернул ошибку
        }
    }
    catch (HubException hex) // Перехватываем HubException (NotImplementedException на текущей стадии)
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow; // Темно-желтый для ожидаемых заглушек
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] CreateRoom ещё не реализован: {hex.Message}"); // Это нормально до влития dev
        Console.ResetColor(); // Сброс цвета
    }

    // --- Шаг 2: Bob и Charlie входят в комнату ---
    if (roomId != null) // Входим только если комната была успешно создана
    {
        try
        {
            Console.WriteLine($"\n📌 Шаг 2: Bob входит в комнату {roomId}..."); // Маркер шага
            var bobResponse = await bobHub.JoinRoom(roomId, "Bob"); // Bob присоединяется
            Console.WriteLine(bobResponse.Success ? "✅ Bob вошёл" : $"❌ Bob: {bobResponse.ErrorMessage}"); // Результат входа

            Console.WriteLine($"📌 Шаг 2: Charlie входит в комнату {roomId}..."); // Маркер шага
            var charlieResponse = await charlieHub.JoinRoom(roomId, "Charlie"); // Charlie присоединяется
            Console.WriteLine(charlieResponse.Success ? "✅ Charlie вошёл" : $"❌ Charlie: {charlieResponse.ErrorMessage}"); // Результат входа
        }
        catch (HubException hex) // Ожидаемая заглушка
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow; // Цвет для заглушки
            Console.WriteLine($"⚠️ [ОЖИДАЕМО] JoinRoom ещё не реализован: {hex.Message}"); // Информационное сообщение
            Console.ResetColor(); // Сброс цвета
        }
    }

    // --- Шаг 3: Негативные тесты ---
    Console.WriteLine("\n📌 Шаг 3: Негативные тесты..."); // Маркер секции негативных тестов

    // Тест 3a: Вход в несуществующую комнату
    try
    {
        var badRoomResponse = await bobHub.JoinRoom("ZZZZZZ", "TestUser"); // Пытаемся войти в фейковую комнату
        Console.WriteLine(!badRoomResponse.Success // Проверяем что Success == false
            ? $"✅ Корректно отклонён вход в несуществующую комнату: {badRoomResponse.ErrorMessage}" // Ожидаемое поведение
            : "❌ БАГ: Сервер разрешил вход в несуществующую комнату!"); // Неожиданный успех
    }
    catch (HubException hex) // Заглушка ещё не реализована
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow; // Цвет заглушки
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] Негативный тест (несуществующая комната): {hex.Message}"); // Info
        Console.ResetColor(); // Сброс
    }

    // Тест 3b: Вход с занятым именем "Alice"
    try
    {
        var duplicateNameResponse = await charlieHub.JoinRoom(roomId ?? "FAKE", "Alice"); // Пытаемся зайти как Alice
        Console.WriteLine(!duplicateNameResponse.Success // Проверяем отказ
            ? $"✅ Корректно отклонено дублирующее имя 'Alice': {duplicateNameResponse.ErrorMessage}" // Ожидаемый отказ
            : "❌ БАГ: Сервер разрешил дублирующее имя!"); // Баг если пустило
    }
    catch (HubException hex) // Заглушка
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow; // Цвет заглушки
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] Негативный тест (дубликат имени): {hex.Message}"); // Info
        Console.ResetColor(); // Сброс
    }

    // --- Шаг 4: Bob покидает комнату ---
    try
    {
        Console.WriteLine("\n📌 Шаг 4: Bob покидает комнату..."); // Маркер шага
        await bobHub.LeaveRoom(); // Вызов LeaveRoom
        Console.WriteLine("✅ Bob вышел из комнаты (проверьте вывод RoomStateUpdated у Alice и Charlie выше)"); // Напоминание проверить событие
        // Даём время на доставку события RoomStateUpdated остальным клиентам
        await Task.Delay(1000); // Ждём 1 секунду для получения broadcast-события
    }
    catch (HubException hex) // Заглушка
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow; // Цвет заглушки
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] LeaveRoom ещё не реализован: {hex.Message}"); // Info
        Console.ResetColor(); // Сброс
    }

    // === ЗАВЕРШЕНИЕ ===
    Console.WriteLine("\n🏁 Тестирование завершено. Нажмите любую клавишу для выхода..."); // Финальное сообщение
    Console.ReadKey(true); // Ожидание нажатия клавиши чтобы окно не закрылось мгновенно

    // Корректное закрытие всех подключений
    await aliceConnection.StopAsync(); // Остановка подключения Alice
    await bobConnection.StopAsync(); // Остановка Bob
    await charlieConnection.StopAsync(); // Остановка Charlie
    await aliceConnection.DisposeAsync(); // Освобождение ресурсов Alice
    await bobConnection.DisposeAsync(); // Освобождение Bob
    await charlieConnection.DisposeAsync(); // Освобождение Charlie
}