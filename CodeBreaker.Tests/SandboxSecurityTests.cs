using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CodeBreaker.Tests
{
    /// <summary>
    /// Тесты безопасности и изоляции песочницы (Неделя 1, Участник 3).
    /// Проверяют контракт ISandboxExecutor на соответствие требованиям ТЗ.
    /// </summary>
    public class SandboxSecurityTests
    {
        // --- ВСПОМОГАТЕЛЬНЫЙ КЛАСС (MOCK) ---
        // Так как реальная песочница еще в разработке, мы эмулируем её поведение,
        // чтобы протестировать сценарии "Успех", "Таймаут" и "Нарушение безопасности".
        private class MockSandboxExecutor : ISandboxExecutor
        {
            public Task<SandboxExecutionResult> ExecuteAsync(SandboxRequest request, CancellationToken ct)
            {
                // Сценарий 1: Проверка на бесконечный цикл (эмуляция таймаута)
                if (request.PlayerCode.Contains("while(true)") || request.PlayerCode.Contains("while (true)"))
                {
                    // Эмулируем задержку и возврат ошибки таймаута
                    return Task.FromResult(new SandboxExecutionResult(
                        Success: false,
                        Status: "TimeLimitExceeded",
                        Message: "Превышено время выполнения (Timeout)",
                        Outcomes: new List<TestOutcomeDto>()
                    ));
                }

                // Сценарий 2: Проверка на запрещенные API (System.IO, File.Delete и т.д.)
                if (request.PlayerCode.Contains("System.IO") ||
                    request.PlayerCode.Contains("File.Delete") ||
                    request.PlayerCode.Contains("Console.WriteLine")) // Console тоже часто блочат в строгих песочницах
                {
                    return Task.FromResult(new SandboxExecutionResult(
                        Success: false,
                        Status: "SecurityViolation",
                        Message: "Обнаружен запрещенный API или пространство имен (System.IO)",
                        Outcomes: new List<TestOutcomeDto>()
                    ));
                }

                // Сценарий 3: Успешное выполнение (для корректного кода)
                return Task.FromResult(new SandboxExecutionResult(
                    Success: true,
                    Status: "Accepted",
                    Message: "OK",
                    Outcomes: new List<TestOutcomeDto>
                    {
                        new TestOutcomeDto(TestIndex: 0, Passed: true, IsHidden: false, Input: "1, 2", ActualOutput: "3", ExpectedOutput: "3")
                    }
                ));
            }
        }

        private readonly ISandboxExecutor _executor = new MockSandboxExecutor();

        /// <summary>
        /// Тест 1: Корректный алгоритм должен выполняться успешно.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_ValidAlgorithm_ReturnsSuccess()
        {
            // Arrange (Подготовка)
            var validCode = "public int Solve(int a, int b) { return a + b; }";
            var request = new SandboxRequest(
                PlayerCode: validCode,
                MethodSignature: "int Solve(int a, int b)",
                SampleTests: new List<TestCaseDto> { new TestCaseDto("{\"a\":1, \"b\":2}", "3") },
                HiddenTests: new List<TestCaseDto>(),
                TimeLimitMs: 3000
            );

            // Act (Действие)
            var result = await _executor.ExecuteAsync(request, CancellationToken.None);

            // Assert (Проверка)
            Assert.True(result.Success, "Ожидался успех выполнения для валидного кода.");
            Assert.Equal("Accepted", result.Status);
            Assert.NotEmpty(result.Outcomes);
            Assert.True(result.Outcomes[0].Passed);
        }

        /// <summary>
        /// Тест 2: Бесконечный цикл должен прерываться по таймауту.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_InfiniteLoop_ReturnsTimeoutError()
        {
            // Arrange
            var infiniteLoopCode = "public void Solve() { while(true) { } }";
            var request = new SandboxRequest(
                PlayerCode: infiniteLoopCode,
                MethodSignature: "void Solve()",
                SampleTests: new List<TestCaseDto>(),
                HiddenTests: new List<TestCaseDto>(),
                TimeLimitMs: 1000 // Лимит 1 секунда для теста
            );

            // Act
            var result = await _executor.ExecuteAsync(request, CancellationToken.None);

            // Assert
            Assert.False(result.Success, "Выполнение должно завершиться ошибкой.");
            Assert.Equal("TimeLimitExceeded", result.Status);
            Assert.Contains("время", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Тест 3: Использование System.IO.File.Delete должно блокироваться.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_ForbiddenApi_ReturnsSecurityViolation()
        {
            // Arrange
            var maliciousCode = @"
                using System.IO;
                public void Solve() { File.Delete(""test.txt""); }";

            var request = new SandboxRequest(
                PlayerCode: maliciousCode,
                MethodSignature: "void Solve()",
                SampleTests: new List<TestCaseDto>(),
                HiddenTests: new List<TestCaseDto>(),
                TimeLimitMs: 3000
            );

            // Act
            var result = await _executor.ExecuteAsync(request, CancellationToken.None);

            // Assert
            Assert.False(result.Success, "Выполнение должно быть заблокировано.");
            Assert.Equal("SecurityViolation", result.Status);
            Assert.Contains("запрещенный", result.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}