using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;

var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.InputEncoding = utf8NoBom;
Console.OutputEncoding = utf8NoBom;

var protocolOut = Console.Out;
var protocolError = Console.Error;

try
{
    var rawJson = (await Console.In.ReadToEndAsync()).TrimStart('\uFEFF');
    if (string.IsNullOrWhiteSpace(rawJson))
    {
        await WriteResultAsync(protocolOut, Error("WorkerError", "Пустой входной поток stdin."));
        return;
    }

    SandboxRequest? request;
    try
    {
        request = JsonSerializer.Deserialize<SandboxRequest>(rawJson, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
    }
    catch (JsonException ex)
    {
        await WriteResultAsync(protocolOut, Error("ProtocolError", $"Некорректный JSON запроса: {ex.Message}"));
        return;
    }

    if (request is null)
    {
        await WriteResultAsync(protocolOut, Error("WorkerError", "Не удалось десериализовать SandboxRequest."));
        return;
    }

    // Глушим Console.Out на время выполнения кода игрока, чтобы его вывод не ломал JSON-протокол
    Console.SetOut(TextWriter.Null);
    Console.SetError(TextWriter.Null);

    SandboxExecutionResult executionResult;
    try
    {
        executionResult = CompileAndRun(request);
    }
    finally
    {
        Console.SetOut(protocolOut);
        Console.SetError(protocolError);
    }

    await WriteResultAsync(protocolOut, executionResult);
}
catch (Exception ex)
{
    Console.SetOut(protocolOut);
    Console.SetError(protocolError);

    await WriteResultAsync(protocolOut, Error("WorkerError", $"Внутренняя ошибка воркера: {ex.GetType().Name} — {ex.Message}"));
}

static async Task WriteResultAsync(TextWriter writer, SandboxExecutionResult result)
{
    var json = JsonSerializer.Serialize(result);
    await writer.WriteLineAsync(json);
    await writer.FlushAsync();
}

static SandboxExecutionResult Error(
    string status,
    string message,
    IReadOnlyList<TestOutcomeDto>? outcomes = null) =>
    new(Success: false, Status: status, Message: message, Outcomes: outcomes ?? []);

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
    var (wrappedCode, lineOffset) = GenerateWrapperCode(request.PlayerCode, request.MethodSignature);
    var syntaxTree = CSharpSyntaxTree.ParseText(wrappedCode);

    // Гарантируем загрузку базовых сборок перед сбором ссылок для Roslyn
    _ = typeof(Enumerable).Assembly;
    _ = typeof(List<int>).Assembly;
    _ = typeof(JsonSerializer).Assembly;

    var references = AppDomain.CurrentDomain
        .GetAssemblies()
        .Append(typeof(LinkedList<>).Assembly)
        .Append(typeof(SortedSet<>).Assembly)
        .Distinct()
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
        var formattedErrors = emitResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => FormatDiagnostic(d, lineOffset));

        return Error("CompilationError", string.Join(Environment.NewLine, formattedErrors));
    }

    // Compilation has its own startup allowance in the parent process.
    using var deadline = new Timer(_ => Environment.Exit(124), null,
        request.TimeLimitMs > 0 ? request.TimeLimitMs : 3000, Timeout.Infinite);
    peStream.Seek(0, SeekOrigin.Begin);
    var loadContext = new AssemblyLoadContext($"SandboxCtx_{Guid.NewGuid():N}", isCollectible: true);

    try
    {
        var assembly = loadContext.LoadFromStream(peStream);
        var solutionType = assembly.GetType("Solution");
        if (solutionType is null)
            return Error("CompilationError", "Не найден публичный класс Solution.");

        var methodName = ExtractMethodName(request.MethodSignature);
        var solveMethod = solutionType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        if (solveMethod is null)
            return Error("CompilationError", $"В классе Solution не найден публичный метод {methodName}.");

        object? instance;
        try
        {
            instance = Activator.CreateInstance(solutionType);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            return Error(
                "RuntimeError",
                $"Ошибка в конструкторе Solution: {tie.InnerException.GetType().Name} — {tie.InnerException.Message}");
        }
        catch (Exception ex)
        {
            return Error("RuntimeError", $"Не удалось создать экземпляр Solution: {ex.GetType().Name} — {ex.Message}");
        }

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

            object?[] args;
            try
            {
                args = BindArguments(inputJson, parameters);
            }
            catch (Exception ex)
            {
                return Error(
                    "RuntimeError",
                    $"Не удалось сопоставить входные данные теста #{i + 1}: {ex.Message}",
                    outcomes);
            }

            object? rawOutput;
            try
            {
                rawOutput = solveMethod.Invoke(instance, args);
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                if (isHidden) return Error("RuntimeError", "Ошибка выполнения на скрытом тесте.", outcomes);
                var inner = tie.InnerException;
                var testLabel = isHidden ? $"скрытом тесте #{i + 1}" : $"тесте #{i + 1}";
                return Error(
                    "RuntimeError",
                    $"Ошибка выполнения на {testLabel}: {inner.GetType().Name} — {inner.Message}",
                    outcomes);
            }
            catch (Exception ex)
            {
                if (isHidden) return Error("RuntimeError", "Ошибка вызова на скрытом тесте.", outcomes);
                var testLabel = $"тесте #{i + 1}";
                return Error(
                    "RuntimeError",
                    $"Ошибка вызова {methodName} на {testLabel}: {ex.GetType().Name} — {ex.Message}",
                    outcomes);
            }

            var actualOutput = FormatOutput(rawOutput);
            var passed = request.CustomRun || JsonEquals(actualOutput, expectedOutput);

            outcomes.Add(new TestOutcomeDto(
                TestIndex: i,
                Passed: passed,
                IsHidden: isHidden,
                Input: isHidden ? null : inputJson,
                ActualOutput: isHidden ? null : actualOutput,
                ExpectedOutput: isHidden || request.CustomRun ? null : expectedOutput));
        }

        if (request.CustomRun)
            return new SandboxExecutionResult(true, "CustomOutput", "Выполнено без оценки.", outcomes);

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

static string FormatDiagnostic(Diagnostic diagnostic, int lineOffset)
{
    var span = diagnostic.Location.GetLineSpan();
    if (!span.IsValid)
        return $"[{diagnostic.Id}] {diagnostic.GetMessage()}";

    var line = Math.Max(1, span.StartLinePosition.Line + 1 - lineOffset);
    var column = span.StartLinePosition.Character + 1;
    return $"Строка {line}, столбец {column} [{diagnostic.Id}]: {diagnostic.GetMessage()}";
}

// ГЕНЕРАЦИЯ КЛАССА-ОБЁРТКИ ВОКРУГ MethodSignature
static (string Code, int LineOffset) GenerateWrapperCode(string playerCode, string methodSignature)
{
    // Если код уже содержит класс Solution — добавляем только недостающие базовые using
    if (playerCode.Contains("class Solution", StringComparison.Ordinal))
    {
        var defaultUsings = new[] { "using System;", "using System.Collections.Generic;", "using System.Linq;" };
        var missingUsings = defaultUsings
            .Where(u => !playerCode.Contains(u, StringComparison.Ordinal))
            .ToList();

        if (missingUsings.Count == 0)
            return (playerCode, 0);

        var prefix = string.Join(Environment.NewLine, missingUsings) + Environment.NewLine;
        return (prefix + playerCode, missingUsings.Count);
    }

    // Извлекаем usings из кода игрока
    var lines = playerCode.Replace("\r\n", "\n").Split('\n');
    var usings = lines.Where(l => l.TrimStart().StartsWith("using ", StringComparison.Ordinal)).ToList();
    var body = lines.Where(l => !l.TrimStart().StartsWith("using ", StringComparison.Ordinal)).ToList();

    // Формируем сигнатуру метода (если в метод-сигнатуре не указан модификатор, добавляем public)
    var signature = methodSignature.Trim();
    if (!signature.StartsWith("public", StringComparison.OrdinalIgnoreCase))
        signature = "public " + signature;

    var sb = new StringBuilder();
    sb.AppendLine("using System;");
    sb.AppendLine("using System.Collections.Generic;");
    sb.AppendLine("using System.Linq;");

    foreach (var u in usings)
        sb.AppendLine(u);

    sb.AppendLine();
    sb.AppendLine("public class Solution");
    sb.AppendLine("{");
    sb.AppendLine($"    {signature}");
    sb.AppendLine("    {");

    // 3 стандартных using + добавленные using + пустая строка + class Solution + { + signature + {
    var lineOffset = 3 + usings.Count + 5;

    foreach (var b in body)
        sb.AppendLine($"        {b}");

    sb.AppendLine("    }");
    sb.AppendLine("}");

    return (sb.ToString(), lineOffset);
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
        if (root.GetArrayLength() != parameters.Length)
            throw new JsonException($"Ожидалось аргументов: {parameters.Length}. Передано: {root.GetArrayLength()}.");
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
