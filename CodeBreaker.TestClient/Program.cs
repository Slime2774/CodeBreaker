using CodeBreaker.Shared.Contracts; // Интерфейсы IGameHubServer, IGameHubClient
using CodeBreaker.Shared.Models; // Модели DTO (RoomStateDto, JoinRoomResponse и т.д.)
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client; // Библиотека SignalR клиента
using System; // Базовые типы (Console, Exception)
using System.Linq; // Для LINQ методов (Select)
using System.Threading.Tasks; // Асинхронность (Task, await)

// Точка входа в приложение (Top-level statements)
if (args is ["--smoke", var endpoint])
{
    await SmokeTest.Run(endpoint);
    return;
}
await TestSignalRClientAsync();

/// <summary>
/// Основной метод тестирования SignalR хаба
/// </summary>
async Task TestSignalRClientAsync()
{
    // URL сервера (стандартный порт для ASP.NET Core при локальном запуске)
    const string serverUrl = "http://localhost:5000/gamehub";

    Console.WriteLine($"🚀 Попытка подключения к серверу: {serverUrl}");

    // === 1. СОЗДАНИЕ ПОДКЛЮЧЕНИЙ ДЛЯ 3 ИГРОКОВ ===

    // Создаем билдер для Alice
    var aliceConnection = new HubConnectionBuilder()
        .WithUrl(serverUrl)
        .WithAutomaticReconnect() // Автопереподключение при обрыве связи
        .Build();

    // Создаем билдер для Bob
    var bobConnection = new HubConnectionBuilder()
        .WithUrl(serverUrl)
        .WithAutomaticReconnect()
        .Build();

    // Создаем билдер для Charlie
    var charlieConnection = new HubConnectionBuilder()
        .WithUrl(serverUrl)
        .WithAutomaticReconnect()
        .Build();

    // === 2. ПОДПИСКА НА СОБЫТИЯ СЕРВЕРА (IGameHubClient) ===

    // Alice слушает обновление состояния комнаты
    aliceConnection.On<RoomStateDto>("RoomStateUpdated", state =>
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"\n[Alice] 🔄 Комната обновлена. Игроков: {state.Players.Count}");
        foreach (var p in state.Players)
            Console.WriteLine($"   - {p.Name} (Уровень: {p.CurrentLevel})");
        Console.ResetColor();
    });

    // Bob слушает уведомления о решении уровней
    bobConnection.On<string, int>("PlayerSolvedLevel", (playerName, levelId) =>
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"\n[Bob] 🎉 Игрок '{playerName}' решил уровень {levelId}!");
        Console.ResetColor();
    });

    // Charlie тоже слушает обновление комнаты (чтобы видеть, как кто-то выходит)
    charlieConnection.On<RoomStateDto>("RoomStateUpdated", state =>
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"\n[Charlie] 👥 Состав комнаты: {string.Join(", ", state.Players.Select(p => p.Name))}");
        Console.ResetColor();
    });

    // === 3. ЗАПУСК ПОДКЛЮЧЕНИЙ ===
    try
    {
        await aliceConnection.StartAsync();
        Console.WriteLine("✅ Alice подключена");

        await bobConnection.StartAsync();
        Console.WriteLine("✅ Bob подключен");

        await charlieConnection.StartAsync();
        Console.WriteLine("✅ Charlie подключен");
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"❌ КРИТИЧЕСКАЯ ОШИБКА: Не удалось подключиться к серверу.\n{ex.Message}");
        Console.WriteLine("Убедитесь, что сервер запущен (CodeBreaker.Server).");
        Console.ResetColor();
        return; // Прерываем выполнение, если нет связи
    }

    // Переменная для хранения ID комнаты
    string? roomId = null;

    // === 4. ПРОГОН СЦЕНАРИЯ (С ОБРАБОТКОЙ ЗАГЛУШЕК) ===

    // --- Шаг 1: Alice создает комнату ---
    try
    {
        Console.WriteLine("\n📌 Шаг 1: Alice вызывает CreateRoom...");

        // Используем InvokeAsync вместо CreateHubProxy
        // Имя метода "CreateRoom" должно совпадать с методом в GameHub на сервере
        var response = await aliceConnection.InvokeAsync<JoinRoomResponse>("CreateRoom", "Alice");

        if (response.Success)
        {
            roomId = response.RoomState?.RoomId;
            Console.WriteLine($"✅ Успех! RoomId: {roomId}");
        }
        else
        {
            Console.WriteLine($"❌ Ошибка сервера: {response.ErrorMessage}");
        }
    }
    catch (HubException hex)
    {
        // Это ожидаемая ошибка, пока Участник 2 не влил GameHub в dev
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] Метод CreateRoom еще не реализован на сервере: {hex.Message}");
        Console.ResetColor();
    }

    // --- Шаг 2: Bob и Charlie входят в комнату ---
    if (!string.IsNullOrEmpty(roomId))
    {
        try
        {
            Console.WriteLine($"\n📌 Шаг 2: Bob входит в комнату {roomId}...");
            var bobResp = await bobConnection.InvokeAsync<JoinRoomResponse>("JoinRoom", roomId, "Bob");
            Console.WriteLine(bobResp.Success ? "✅ Bob вошел" : $"❌ Bob ошибка: {bobResp.ErrorMessage}");

            Console.WriteLine($"📌 Шаг 2: Charlie входит в комнату {roomId}...");
            var charlieResp = await charlieConnection.InvokeAsync<JoinRoomResponse>("JoinRoom", roomId, "Charlie");
            Console.WriteLine(charlieResp.Success ? "✅ Charlie вошел" : $"❌ Charlie ошибка: {charlieResp.ErrorMessage}");

            // Даем время серверу разослать событие RoomStateUpdated
            await Task.Delay(500);
        }
        catch (HubException hex)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"⚠️ [ОЖИДАЕМО] Метод JoinRoom еще не реализован: {hex.Message}");
            Console.ResetColor();
        }
    }
    else
    {
        Console.WriteLine("\n⏭️ Пропуск шага 2, так как комната не была создана.");
    }

    // --- Шаг 3: Негативные тесты ---
    Console.WriteLine("\n📌 Шаг 3: Негативные тесты...");

    // 3a. Вход в несуществующую комнату
    try
    {
        var badResp = await bobConnection.InvokeAsync<JoinRoomResponse>("JoinRoom", "INVALID_ID", "Hacker");
        Console.WriteLine(!badResp.Success
            ? $"✅ Корректный отказ: {badResp.ErrorMessage}"
            : "❌ БАГ: Сервер пустил в несуществующую комнату!");
    }
    catch (HubException hex)
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] Негативный тест (не существующая комната): {hex.Message}");
        Console.ResetColor();
    }

    // 3b. Вход с занятым именем (если комната создана)
    if (!string.IsNullOrEmpty(roomId))
    {
        try
        {
            var dupResp = await charlieConnection.InvokeAsync<JoinRoomResponse>("JoinRoom", roomId, "Alice");
            Console.WriteLine(!dupResp.Success
                ? $"✅ Корректный отказ (имя занято): {dupResp.ErrorMessage}"
                : "❌ БАГ: Сервер разрешил дубликат имени!");
        }
        catch (HubException hex)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"⚠️ [ОЖИДАЕМО] Негативный тест (дубликат имени): {hex.Message}");
            Console.ResetColor();
        }
    }

    // --- Шаг 4: Bob покидает комнату ---
    try
    {
        Console.WriteLine("\n📌 Шаг 4: Bob вызывает LeaveRoom...");
        await bobConnection.InvokeAsync("LeaveRoom");
        Console.WriteLine("✅ Bob вышел. (Проверьте консоль Alice/Charlie на обновление списка)");

        // Ждем 1 секунду, чтобы увидеть событие RoomStateUpdated у других клиентов
        await Task.Delay(1000);
    }
    catch (HubException hex)
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"⚠️ [ОЖИДАЕМО] Метод LeaveRoom еще не реализован: {hex.Message}");
        Console.ResetColor();
    }

    // === 5. ЗАВЕРШЕНИЕ ===
    Console.WriteLine("\n🏁 Тестирование завершено.");
    Console.WriteLine("Нажмите любую клавишу для выхода...");
    Console.ReadKey();

    // Корректное закрытие соединений
    await aliceConnection.StopAsync();
    await bobConnection.StopAsync();
    await charlieConnection.StopAsync();

    await aliceConnection.DisposeAsync();
    await bobConnection.DisposeAsync();
    await charlieConnection.DisposeAsync();
}
