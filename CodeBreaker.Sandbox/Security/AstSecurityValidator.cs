using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeBreaker.Sandbox.Security;

public sealed class AstSecurityValidator
{
    // Запрещённые пространства имён (по ТЗ S-01: IO, Net, Reflection, Diagnostics)
    private static readonly HashSet<string> ForbiddenNamespaces = new(StringComparer.OrdinalIgnoreCase)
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
    private static readonly HashSet<string> ForbiddenTypes = new(StringComparer.OrdinalIgnoreCase)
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
    private static readonly HashSet<string> ForbiddenKeywords = new(StringComparer.OrdinalIgnoreCase)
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
        var keywordNodes = root.DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken) || t.IsKeyword())
            .Where(t => ForbiddenKeywords.Contains(t.Text));

        foreach (var token in keywordNodes)
        {
            return (false, $"Запрещённое ключевое слово: '{token.Text}' (строка {token.GetLocation().GetLineSpan().StartLinePosition.Line + 1}).");
        }

        // 2. Проверка директив using (System.IO, System.Net и т.д.)
        var usingDirectives = root.DescendantNodes().OfType<UsingDirectiveSyntax>();
        foreach (var usingDir in usingDirectives)
        {
            var name = usingDir.Name?.ToString() ?? string.Empty;

            // Проверяем, не начинается ли using с запрещённого пространства имён
            if (ForbiddenNamespaces.Any(ns => name.Equals(ns, StringComparison.OrdinalIgnoreCase) ||
                                              name.StartsWith(ns + ".", StringComparison.OrdinalIgnoreCase)))
            {
                var line = usingDir.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                return (false, $"Запрещённая директива using: '{name}' (строка {line}).");
            }
        }

        // 3. Проверка запрещённых типов (File, Assembly, Type и т.д.)
        var typeNodes = root.DescendantNodes().OfType<TypeSyntax>();
        foreach (var typeNode in typeNodes)
        {
            var typeName = typeNode.ToString();

            // Убираем возможную квалификацию пространства имён (например, System.IO.File -> File)
            var shortTypeName = typeName.Split('.').Last();

            if (ForbiddenTypes.Contains(shortTypeName))
            {
                var line = typeNode.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                return (false, $"Запрещённый тип: '{typeName}' (строка {line}).");
            }
        }

        return (true, null);
    }
}