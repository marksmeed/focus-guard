using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FocusGuard.WordsTool;

/// <param name="Key">One sentence as the files of words have it, with {0}, {1}... for its values.</param>
internal sealed record Found(string Key, string File, int Line, int LastLine, string Where);

/// <summary>Reads the sentences out of the code. One made from pieces, such as "was turned " + (on ? "on" : "off"), is given in each form it can take.</summary>
internal static class Texts
{
    private const int MostForms = 3000;
    private const char Value = '\u0001';

    public static IEnumerable<Found> In(IReadOnlyList<string> folders)
    {
        var files = folders.SelectMany(f => Directory.GetFiles(f, "*.cs")).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (Name: Path.GetFileName(f), Root: CSharpSyntaxTree.ParseText(File.ReadAllText(f), new CSharpParseOptions(LanguageVersion.Latest)).GetRoot())).ToList();
        // A sentence can have a constant of the code in it.
        var constants = files.SelectMany(f => f.Root.DescendantNodes().OfType<FieldDeclarationSyntax>())
            .Where(f => f.Modifiers.Any(SyntaxKind.ConstKeyword)).SelectMany(f => f.Declaration.Variables).Where(v => v.Initializer is not null)
            .GroupBy(v => Class(v) + "." + v.Identifier.Text).ToDictionary(g => g.Key, g => g.First().Initializer!.Value);

        foreach (var (name, root) in files)
        {
            var seen = new HashSet<SyntaxNode>();
            foreach (var node in root.DescendantNodes().Where(n => n is InterpolatedStringExpressionSyntax || (n is LiteralExpressionSyntax && n.IsKind(SyntaxKind.StringLiteralExpression))))
            {
                var whole = Whole(node);
                if (!seen.Add(whole)) continue;
                var where = Where(node, whole);
                var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                foreach (var key in Forms(whole, constants, 0).SelectMany(Sentences).Distinct()) yield return new Found(key, name, line, whole.GetLocation().GetLineSpan().EndLinePosition.Line + 1, where);
            }
        }
    }

    /// <summary>The largest expression this text is a part of.</summary>
    private static SyntaxNode Whole(SyntaxNode node)
    {
        while (true)
        {
            var parent = node.Parent;
            var up = parent switch
            {
                ParenthesizedExpressionSyntax => parent,
                BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression) || b.IsKind(SyntaxKind.CoalesceExpression) => parent,
                ConditionalExpressionSyntax c when c.Condition != node => parent,
                SwitchExpressionArmSyntax a when a.Expression == node => parent.Parent,
                InterpolationSyntax => parent.Parent,
                _ => null,
            };
            if (up is null) return node;
            node = up;
        }
    }

    private static string Where(SyntaxNode node, SyntaxNode whole)
    {
        if (node.Ancestors().Any(a => a is AttributeSyntax)) return "attribute";
        if (whole.Parent is ConstantPatternSyntax or CaseSwitchLabelSyntax) return "pattern";
        if (whole.Parent is BinaryExpressionSyntax b && (b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression))) return "compared";
        var call = whole.Ancestors().TakeWhile(a => a is not StatementSyntax and not LambdaExpressionSyntax).FirstOrDefault(a => a is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax);
        return call switch
        {
            InvocationExpressionSyntax i => i.Expression.ToString().Split('.').Last(),
            ObjectCreationExpressionSyntax o => "new " + o.Type,
            _ => "",
        };
    }

    /// <summary>What an expression can give: texts with a mark for each value.</summary>
    private static List<string> Forms(SyntaxNode node, Dictionary<string, ExpressionSyntax> constants, int depth)
    {
        List<string> made;
        switch (node)
        {
            case LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression): return [l.Token.ValueText.Replace("\r", "")];
            case LiteralExpressionSyntax l when l.IsKind(SyntaxKind.NullLiteralExpression): return [""];
            case ParenthesizedExpressionSyntax p: return Forms(p.Expression, constants, depth);
            case ConditionalExpressionSyntax c: made = [.. Forms(c.WhenTrue, constants, depth), .. Forms(c.WhenFalse, constants, depth)]; break;
            case SwitchExpressionSyntax s: made = s.Arms.SelectMany(a => Forms(a.Expression, constants, depth)).ToList(); break;
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.CoalesceExpression): made = [.. Forms(b.Left, constants, depth), .. Forms(b.Right, constants, depth)]; break;
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression): made = Join(Forms(b.Left, constants, depth), Forms(b.Right, constants, depth)); break;
            case InterpolatedStringExpressionSyntax i:
                made = [""];
                foreach (var part in i.Contents)
                    made = Join(made, part is InterpolatedStringTextSyntax t ? [t.TextToken.ValueText.Replace("\r", "")] : ((InterpolationSyntax)part).FormatClause is not null ? [Value.ToString()] : Forms(((InterpolationSyntax)part).Expression, constants, depth));
                break;
            case ThrowExpressionSyntax: return [];
            case IdentifierNameSyntax when depth < 3 && constants.TryGetValue(Class(node) + "." + node, out var value): return Forms(value, constants, depth + 1);
            case MemberAccessExpressionSyntax when depth < 3 && constants.TryGetValue(string.Join('.', node.ToString().Split('.').TakeLast(2)), out var value): return Forms(value, constants, depth + 1);
            default: return [Value.ToString()];
        }
        return made.Distinct().ToList();
    }

    private static string Class(SyntaxNode node) => node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text ?? "";

    private static List<string> Join(List<string> before, List<string> after)
    {
        if (before.Count * after.Count <= MostForms) return before.SelectMany(b => after.Select(a => b + a)).ToList();
        throw new InvalidOperationException($"A sentence can take more than {MostForms} forms, near “{before[^1]}”. Make it from fewer pieces.");
    }

    // The same as Words.cs has.
    private static readonly Regex Ends = new(@"(?<=[.!?…”])\s+(?=[\p{Lu}“\d\u0001])|\n+", RegexOptions.CultureInvariant);
    // A value between two sentences, without a space of its own, is a sentence by itself or nothing.
    private static readonly Regex Between = new(@"(?<=[.!?…”])\u0001(?=\s|$)|(?<=^|\s)\u0001(?=\p{Lu}\p{Ll}* )", RegexOptions.CultureInvariant);

    private static IEnumerable<string> Sentences(string text)
    {
        foreach (var part in Ends.Split(Between.Replace(Regex.Replace(text, Value + "{2,}", Value.ToString()), " ")))
        {
            var sentence = part.Trim(' ', '\n');
            if (!sentence.Any(char.IsLetter)) continue;
            var (made, n) = (new StringBuilder(), 0);
            foreach (var c in sentence) made.Append(c == Value ? $"{{{n++}}}" : c.ToString());
            yield return made.ToString();
        }
    }
}
