using System.Globalization;
using System.Text;

namespace OpenPackager.Core.Services;

/// <summary>Part of a Windows Installer condition.</summary>
public abstract record ConditionNode
{
    public abstract bool Evaluate(Func<string, string?> lookup);
    /// <summary>The condition as Windows Installer reads it, always written the same way.</summary>
    public string Write() => Write(0);
    internal abstract string Write(int parent);
}

/// <summary>A property such as SERVER, a feature or component state such as &amp;Main, a "text" or a number.</summary>
public sealed record ConditionTerm(string Text, bool IsText = false) : ConditionNode
{
    public string? Value(Func<string, string?> lookup) => IsText || IsNumber(Text) ? Text : lookup(Text);
    internal static bool IsNumber(string? text) => int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    public override bool Evaluate(Func<string, string?> lookup) => !IsText && IsNumber(Text) ? int.Parse(Text, CultureInfo.InvariantCulture) != 0 : !string.IsNullOrEmpty(Value(lookup));
    internal override string Write(int parent) => IsText ? $"\"{Text}\"" : Text;
}

public sealed record ConditionNot(ConditionNode Inner) : ConditionNode
{
    public override bool Evaluate(Func<string, string?> lookup) => !Inner.Evaluate(lookup);
    internal override string Write(int parent) => "NOT " + Inner.Write(6);
}

/// <summary>Several parts joined by one operator: AND, OR, XOR, EQV or IMP.</summary>
public sealed record ConditionJoin(string Operator, IReadOnlyList<ConditionNode> Parts) : ConditionNode
{
    internal static readonly string[] Precedence = ["IMP", "EQV", "XOR", "OR", "AND"];
    public override bool Evaluate(Func<string, string?> lookup)
    {
        var values = Parts.Select(p => p.Evaluate(lookup)).ToList();
        return values.Skip(1).Aggregate(values[0], (a, b) => Operator switch { "AND" => a && b, "OR" => a || b, "XOR" => a != b, "EQV" => a == b, _ => !a || b });
    }
    internal override string Write(int parent)
    {
        var own = Array.IndexOf(Precedence, Operator) + 1;
        var text = string.Join($" {Operator} ", Parts.Select(p => p.Write(own)));
        // Brackets around every nested group, needed or not: they make the result easier to read.
        return parent > 0 ? $"({text})" : text;
    }
}

public sealed record ConditionCompare(ConditionTerm Left, string Operator, ConditionTerm Right, bool IgnoreCase) : ConditionNode
{
    public override bool Evaluate(Func<string, string?> lookup)
    {
        string a = Left.Value(lookup) ?? "", b = Right.Value(lookup) ?? "";
        bool aNumber = !Left.IsText && ConditionTerm.IsNumber(a), bNumber = !Right.IsText && ConditionTerm.IsNumber(b);
        if (aNumber && bNumber)
        {
            int x = int.Parse(a, CultureInfo.InvariantCulture), y = int.Parse(b, CultureInfo.InvariantCulture);
            return Operator switch { "=" => x == y, "<>" => x != y, ">" => x > y, ">=" => x >= y, "<" => x < y, "<=" => x <= y, "><" => (x & y) != 0, "<<" => (x >> 16) == y, _ => (x & 0xFFFF) == y };
        }
        // A number written in the condition never matches something that is not one.
        if ((!Left.IsText && ConditionTerm.IsNumber(Left.Text)) || (!Right.IsText && ConditionTerm.IsNumber(Right.Text))) return Operator == "<>";
        var kind = IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var order = string.Compare(a, b, kind);
        return Operator switch { "=" => order == 0, "<>" => order != 0, ">" => order > 0, ">=" => order >= 0, "<" => order < 0, "<=" => order <= 0, "><" => a.Contains(b, kind), "<<" => a.StartsWith(b, kind), _ => a.EndsWith(b, kind) };
    }
    internal override string Write(int parent) => $"{Left.Write(0)} {(IgnoreCase ? "~" : "")}{Operator} {Right.Write(0)}";
}

/// <summary>Reads conditions with the grammar of Windows Installer.</summary>
public static class MsiCondition
{
    /// <summary>Returns null for an empty condition, which is always true. Throws <see cref="FormatException"/> with a readable message.</summary>
    public static ConditionNode? Parse(string text)
    {
        var tokens = Split(text);
        if (tokens.Count == 0) return null;
        var position = 0;
        var node = Join(0);
        if (position < tokens.Count) throw new FormatException(tokens[position].Text == ")" ? "There is a closing bracket too many." : $"Something is missing before '{tokens[position].Text}', such as AND or OR.");
        return node;

        ConditionNode Join(int level)
        {
            if (level == ConditionJoin.Precedence.Length) return Not();
            var parts = new List<ConditionNode> { Join(level + 1) };
            while (IsWord(ConditionJoin.Precedence[level])) { position++; parts.Add(Join(level + 1)); }
            return parts.Count == 1 ? parts[0] : new ConditionJoin(ConditionJoin.Precedence[level], parts);
        }
        ConditionNode Not()
        {
            if (IsWord("NOT")) { position++; return new ConditionNot(Not()); }
            if (position < tokens.Count && tokens[position] is { Kind: 'o', Text: "(" })
            {
                position++;
                var inner = Join(0);
                if (position >= tokens.Count || tokens[position] is not { Kind: 'o', Text: ")" }) throw new FormatException("A closing bracket is missing.");
                position++;
                return inner;
            }
            var left = Term();
            if (position >= tokens.Count || tokens[position] is not { Kind: 'o' } op || op.Text is "(" or ")") return left;
            position++;
            return new ConditionCompare(left, op.Text.TrimStart('~'), Term(), op.Text[0] == '~');
        }
        ConditionTerm Term()
        {
            if (position >= tokens.Count) throw new FormatException(position == 0 ? "The condition is empty." : $"Something is missing after '{tokens[^1].Text}'.");
            var token = tokens[position];
            if (token.Kind == 'o' || token.Kind == 'w' && (ConditionJoin.Precedence.Contains(token.Text.ToUpperInvariant()) || IsWord("NOT"))) throw new FormatException($"A property or value is missing before '{token.Text}'.");
            position++;
            return new(token.Text, token.Kind == 't');
        }
        bool IsWord(string word) => position < tokens.Count && tokens[position].Kind == 'w' && tokens[position].Text.Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns what is wrong with a condition, or null.</summary>
    public static string? Check(string text)
    {
        try { Parse(text); return null; }
        catch (FormatException ex) { return ex.Message; }
    }

    // Kinds: w for words and numbers, t for quoted text, o for operators and brackets.
    private static List<(char Kind, string Text)> Split(string text)
    {
        var tokens = new List<(char, string)>();
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '"')
            {
                var end = text.IndexOf('"', i + 1);
                if (end < 0) throw new FormatException("A closing quote is missing.");
                tokens.Add(('t', text[(i + 1)..end]));
                i = end + 1;
                continue;
            }
            if (c is '(' or ')') { tokens.Add(('o', c.ToString())); i++; continue; }
            if (c is '=' or '<' or '>' or '~')
            {
                var start = i;
                if (c == '~' && ++i >= text.Length) throw new FormatException("'~' must be followed by a comparison such as =.");
                var two = i + 1 < text.Length ? text.Substring(i, 2) : "";
                if (two is "<>" or ">=" or "<=" or "><" or "<<" or ">>") i += 2;
                else if (text[i] is '=' or '<' or '>') i++;
                else throw new FormatException("'~' must be followed by a comparison such as =.");
                tokens.Add(('o', text[start..i]));
                continue;
            }
            var from = i;
            if (c is '$' or '?' or '&' or '!' or '%' or '-') i++;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.')) i++;
            var word = text[from..i];
            if (word.Length == 0 || word.Length == 1 && !char.IsLetterOrDigit(c) && c != '_') throw new FormatException(c == '[' ? "Write property names without square brackets." : c == '\'' ? "Use double quotes around text." : $"'{c}' cannot be used here.");
            if ((char.IsDigit(word[0]) || word[0] == '-') && !ConditionTerm.IsNumber(word)) throw new FormatException($"'{word}' is not a whole number. Put text and version numbers in double quotes.");
            tokens.Add(('w', word));
        }
        return tokens;
    }
}
