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
        private readonly ISandboxExecutor _executor = WorkerFixture.Create();

        /// <summary>
        /// Тест 1: Корректный алгоритм должен выполняться успешно.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_ValidAlgorithm_ReturnsSuccess()
        {
            // Arrange (Подготовка)
            var validCode = "return a + b;";
            var request = new SandboxRequest(
                PlayerCode: validCode,
                MethodSignature: "int Solve(int a, int b)",
                SampleTests: new List<TestCaseDto> { new TestCaseDto("[1,2]", "3") },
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
            var infiniteLoopCode = "public class Solution { public void Solve() { while(true) { } } }";
            var request = new SandboxRequest(
                PlayerCode: infiniteLoopCode,
                MethodSignature: "void Solve()",
                SampleTests: [new TestCaseDto("[]", "null")],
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

        [Fact]
        public async Task HiddenOutcome_HidesAllValues()
        {
            var request = new SandboxRequest("return x;", "int Solve(int x)", [],
                [new TestCaseDto("[101]", "202")]);
            var report = await _executor.ExecuteAsync(request, CancellationToken.None);
            Assert.Equal("WrongAnswer", report.Status);
            var outcome = Assert.Single(report.Outcomes);
            Assert.True(outcome.IsHidden);
            Assert.Null(outcome.Input);
            Assert.Null(outcome.ActualOutput);
            Assert.Null(outcome.ExpectedOutput);
        }

        /// <summary>
        /// Тест 3: Использование System.IO должно блокироваться.
        /// </summary>
        [Fact]
        public async Task ExecuteAsync_ForbiddenApi_ReturnsSecurityViolation()
        {
            // Arrange
            var maliciousCode = @"
                using System.IO;
                public void Solve() {  }";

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
            Assert.Contains("запрещ", result.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
