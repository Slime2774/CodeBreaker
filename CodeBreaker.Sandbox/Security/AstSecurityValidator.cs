using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeBreaker.Sandbox.Security;

public sealed class AstSecurityValidator
{
    // Запрещённые пространства имён (по ТЗ S-01: IO, Net, Reflection, Diagnostics и системные API)
    private static readonly HashSet<string> ForbiddenNamespaces = new(StringComparer.Ordinal)
    {
        "System.IO",
        "System.Net",
        "System.Reflection",
        "System.Diagnostics",
        "System.Runtime.InteropServices",
        "System.Environment",
        "System.AppDomain",
        "System.Activator"
    };

    // Запрещённые типы (по ТЗ S-01, S-02)
    private static readonly HashSet<string> ForbiddenTypes = new(StringComparer.Ordinal)
    {
        "File",
        "FileInfo",
        "Directory",
        "DirectoryInfo",
        "Path",
        "FileStream",
        "StreamWriter",
        "StreamReader",
        "WebClient",
        "HttpClient",
        "Socket",
        "TcpClient",
        "UdpClient",
        "Assembly",
        "Type",
        "Environment",
        "AppDomain",
        "Process",
        "ProcessStartInfo"
    };

    // Запрещённые ключевые слова (по ТЗ S-02)
    private static readonly HashSet<string> ForbiddenKeywords = new(StringComparer.Ordinal)
    {
        "unsafe",
        "stackalloc",
        "fixed",
        "extern",
        "dynamic"
    };

    /// <summary>
    /// Проверяет исходный код на наличие запрещённых конструкций.
    /// </summary>
    /// <returns>Результат проверки с флагом IsSafe и сообщением об ошибке.</returns>
    public static (bool IsSafe, string? ErrorMessage) Validate(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return (true, null);
        }

        var tree = CSharpSyntaxTree.ParseText(code);
        var root = tree.GetCompilationUnitRoot();

        // 1. Проверка запрещённых ключевых слов (unsafe, stackalloc, fixed, extern, dynamic)
        var keywordTokens = root.DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken) || t.IsKeyword())
            .Where(t => ForbiddenKeywords.Contains(t.Text));

        foreach (var token in keywordTokens)
        {
            var line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            return (false, $"Запрещённое ключевое слово: '{token.Text}' (строка {line}).");
        }

        // 2. Проверка директив using (включая using static и псевдонимы)
        foreach (var usingDir in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            var name = usingDir.Name?.ToString() ?? string.Empty;
            if (IsForbiddenNamespace(name))
            {
                var line = usingDir.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                return (false, $"Запрещённая директива using: '{name}' (строка {line}).");
            }
        }

        // 3. Проверка прямых обращений к запрещённым пространствам имён без using (например, System.Net.Dns.GetHostName())
        foreach (var memberAccess in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            var expr = memberAccess.ToString();
            if (IsForbiddenNamespace(expr))
            {
                var line = memberAccess.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                return (false, $"Запрещённый вызов API: '{expr}' (строка {line}).");
            }
        }

        // 4. Проверка запрещённых типов и полных имён типов (File, Assembly, System.IO.BinaryReader и т.д.)
        foreach (var typeNode in root.DescendantNodes().OfType<TypeSyntax>())
        {
            var typeName = typeNode.ToString();
            if (IsForbiddenNamespace(typeName))
            {
                var line = typeNode.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                return (false, $"Запрещённый тип из системного пространства имён: '{typeName}' (строка {line}).");
            }

            var shortTypeName = typeName.Split('.').Last();
            if (ForbiddenTypes.Contains(shortTypeName))
            {
                var line = typeNode.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                return (false, $"Запрещённый тип: '{typeName}' (строка {line}).");
            }
        }

        return (true, null);
    }

    private static bool IsForbiddenNamespace(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return ForbiddenNamespaces.Any(ns =>
            value.Equals(ns, StringComparison.Ordinal) ||
            value.StartsWith(ns + ".", StringComparison.Ordinal));
    }
}