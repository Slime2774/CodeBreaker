using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

var protocolOut = Console.Out;
var protocolError = Console.Error;

try
{
    var rawJson = await Console.In.ReadToEndAsync();
    if (string.IsNullOrWhiteSpace(rawJson))
    {
        await WriteResultAsync(protocolOut, new SandboxExecutionResult(
            Success: false,
            Status: "WorkerError",
            Message: "Пустой входной поток stdin.",
            Outcomes: []));
        return;
    }

    var request = JsonSerializer.Deserialize<SandboxRequest>(rawJson, new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    });

    if (request is null)
    {
        await WriteResultAsync(protocolOut, new SandboxExecutionResult(
            Success: false,
            Status: "WorkerError",
            Message: "Не удалось десериализовать SandboxRequest.",
            Outcomes: []));
        return;
    }

    // Глушим Console.Out на время выполнения кода игрока, чтобы его вывод не ломал JSON-протокол
    Console.SetOut(TextWriter.Null);
    Console.SetError(TextWriter.Null);

    var executionResult = CompileAndRun(request);

    Console.SetOut(protocolOut);
    Console.SetError(protocolError);

    await WriteResultAsync(protocolOut, executionResult);
}
catch (Exception ex)
{
    Console.SetOut(protocolOut);
    Console.SetError(protocolError);

    await WriteResultAsync(protocolOut, new SandboxExecutionResult(
        Success: false,
        Status: "WorkerError",
        Message: $"Внутренняя ошибка воркера: {ex.Message}",
        Outcomes: []));
}

static async Task WriteResultAsync(TextWriter writer, SandboxExecutionResult result)
{
    var json = JsonSerializer.Serialize(result);
    await writer.WriteLineAsync(json);
    await writer.FlushAsync();
}

static string ExtractMethodName(string signature)
{
    if (string.IsNullOrWhiteSpace(signature)) return "Solve";
    var paren = signature.IndexOf('(');
    if (paren <= 0) return "Solve";
    var before = signature[..paren].Trim();
    var parts = before.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return parts.Length > 0 ? parts[^1] : "Solve";
}

static SandboxExecutionResult CompileAndRun(SandboxRequest request)
{
    // ГЕНЕРАЦИЯ КЛАССА-ОБЁРТКИ ВОКРУГ MethodSignature
    var wrappedCode = GenerateWrapperCode(request.PlayerCode, request.MethodSignature);
    var syntaxTree = CSharpSyntaxTree.ParseText(wrappedCode);

    // Гарантируем загрузку базовых сборок перед сбором ссылок для Roslyn
    _ = typeof(Enumerable).Assembly;
    _ = typeof(List<int>).Assembly;
    _ = typeof(JsonSerializer).Assembly;

    var references = AppDomain.CurrentDomain
        .GetAssemblies()
        .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location))
        .Select(a => MetadataReference.CreateFromFile(a.Location))
        .Cast<MetadataReference>()
        .ToList();

    var compilation = CSharpCompilation.Create(
        assemblyName: $"PlayerSubmission_{Guid.NewGuid():N}",
        syntaxTrees: [syntaxTree],
        references: references,
        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    using var peStream = new MemoryStream();
    var emitResult = compilation.Emit(peStream);

    if (!emitResult.Success)
    {
        var errors = emitResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.GetMessage());

        return new SandboxExecutionResult(
            Success: false,
            Status: "CompilationError",
            Message: string.Join(Environment.NewLine, errors),
            Outcomes: []);
    }

    peStream.Seek(0, SeekOrigin.Begin);
    var loadContext = new AssemblyLoadContext($"SandboxCtx_{Guid.NewGuid():N}", isCollectible: true);

    try
    {
        var assembly = loadContext.LoadFromStream(peStream);
        var solutionType = assembly.GetType("Solution");
        if (solutionType is null)
        {
            return new SandboxExecutionResult(
                Success: false,
                Status: "CompilationError",
                Message: "Не найден публичный класс Solution.",
                Outcomes: []);
        }

        var methodName = ExtractMethodName(request.MethodSignature);
        var solveMethod = solutionType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        if (solveMethod is null)
        {
            return new SandboxExecutionResult(
                Success: false,
                Status: "CompilationError",
                Message: "В классе Solution не найден публичный метод Solve.",
                Outcomes: []);
        }

        var instance = Activator.CreateInstance(solutionType);
        var parameters = solveMethod.GetParameters();
        var outcomes = new List<TestOutcomeDto>();

        var allTests = request.SampleTests
            .Select(t => (Test: t, IsHidden: false))
            .Concat(request.HiddenTests.Select(t => (Test: t, IsHidden: true)))
            .ToList();

        for (var i = 0; i < allTests.Count; i++)
        {
            var (testCase, isHidden) = allTests[i];
            var (inputJson, expectedOutput) = testCase;
            var args = BindArguments(inputJson, parameters);

            object? rawOutput;
            try
            {
                rawOutput = solveMethod.Invoke(instance, args);
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                return new SandboxExecutionResult(
                    Success: false,
                    Status: "RuntimeError",
                    Message: $"Ошибка выполнения на тесте #{i + 1}: {tie.InnerException.GetType().Name} — {tie.InnerException.Message}",
                    Outcomes: outcomes);
            }

            var actualOutput = FormatOutput(rawOutput);
            var passed = JsonEquals(actualOutput, expectedOutput);

            outcomes.Add(new TestOutcomeDto(
                TestIndex: i,
                Passed: passed,
                IsHidden: isHidden,
                Input: inputJson,
                ActualOutput: actualOutput,
                ExpectedOutput: expectedOutput));
        }

        var allPassed = outcomes.All(o => o.Passed);
        return new SandboxExecutionResult(
            Success: allPassed,
            Status: allPassed ? "Accepted" : "WrongAnswer",
            Message: allPassed ? "Все тесты пройдены." : "Неверный ответ на одном или нескольких тестах.",
            Outcomes: outcomes);
    }
    finally
    {
        loadContext.Unload();
    }
}

// ГЕНЕРАЦИЯ КЛАССА-ОБЁРТКИ ВОКРУГ MethodSignature
static string GenerateWrapperCode(string playerCode, string methodSignature)
{
    // Если код игрока уже содержит класс Solution — используем его как есть
    if (playerCode.Contains("class Solution", StringComparison.Ordinal))
        return playerCode;

    // Извлекаем usings из кода игрока
    var lines = playerCode.Replace("\r\n", "\n").Split('\n');
    var usings = lines.Where(l => l.TrimStart().StartsWith("using ", StringComparison.Ordinal));
    var body = lines.Where(l => !l.TrimStart().StartsWith("using ", StringComparison.Ordinal));

    // Формируем сигнатуру метода (если в метод-сигнатуре не указан модификатор, добавляем public)
    var signature = methodSignature.Trim();
    if (!signature.StartsWith("public", StringComparison.OrdinalIgnoreCase))
        signature = "public " + signature;

    return $$"""
        using System;
        using System.Collections.Generic;
        using System.Linq;
        {{string.Join(Environment.NewLine, usings)}}

        public class Solution
        {
            {{signature}}
            {
                {{string.Join(Environment.NewLine, body)}}
            }
        }
        """;
}

static object?[] BindArguments(string jsonInput, ParameterInfo[] parameters)
{
    if (parameters.Length == 0 || string.IsNullOrWhiteSpace(jsonInput))
        return [];

    using var doc = JsonDocument.Parse(jsonInput);
    var root = doc.RootElement;
    var args = new object?[parameters.Length];
    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

    if (root.ValueKind == JsonValueKind.Object)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var paramName = parameters[i].Name ?? string.Empty;
            if (root.TryGetProperty(paramName, out var prop))
                args[i] = JsonSerializer.Deserialize(prop.GetRawText(), parameters[i].ParameterType, options);
        }
        return args;
    }

    if (root.ValueKind == JsonValueKind.Array)
    {
        var idx = 0;
        foreach (var item in root.EnumerateArray())
        {
            if (idx >= parameters.Length)
                break;

            args[idx] = JsonSerializer.Deserialize(item.GetRawText(), parameters[idx].ParameterType, options);
            idx++;
        }
        return args;
    }

    if (parameters.Length == 1)
        args[0] = JsonSerializer.Deserialize(root.GetRawText(), parameters[0].ParameterType, options);

    return args;
}

static string FormatOutput(object? value)
{
    if (value is null)
        return "null";

    return JsonSerializer.Serialize(value);
}

static bool JsonEquals(string? actual, string? expected)
{
    if (string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(expected))
        return false;

    try
    {
        using var docA = JsonDocument.Parse(actual);
        using var docE = JsonDocument.Parse(expected);
        return JsonElement.DeepEquals(docA.RootElement, docE.RootElement);
    }
    catch
    {
        return actual.Trim() == expected.Trim();
    }
}