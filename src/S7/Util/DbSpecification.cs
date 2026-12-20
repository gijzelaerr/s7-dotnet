using System.Globalization;
using System.Numerics;

namespace S7.Util;

/// <summary>One member of a DB specification: name, index text (<c>4</c> or <c>0.3</c>) and type text.</summary>
public sealed record DbSpecEntry(string Name, string Index, string Type)
{
    /// <summary>Where Row.get_value reads this member: the byte and, for a BOOL, the bit; null when a BOOL index has no bit.</summary>
    public (BigInteger Byte, BigInteger? Bit)? RowOffset()
    {
        if (DbSpecification.AsciiUpper(Type) == "BOOL")
        {
            var parts = Index.Split('.');
            return parts.Length == 2 ? (Digits(parts[0]), Digits(parts[1])) : null;
        }
        return (Digits(new string(Index.TakeWhile(char.IsAsciiDigit).ToArray())), null);
    }

    private static BigInteger Digits(string s) => s.Length == 0 ? BigInteger.Zero : BigInteger.Parse(s, CultureInfo.InvariantCulture);
}

/// <summary>python-snap7's parse_specification: a DB layout as text, one member a line (<c>2  speed  INT</c>).</summary>
public static class DbSpecification
{
    internal static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\v' or '\f' or '\u001c' or '\u001d' or '\u001e' or '\u001f';

    internal static string AsciiUpper(string s) => new(s.Select(c => c is >= 'a' and <= 'z' ? (char)(c - 32) : c).ToArray());

    private static string Strip(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a]))
        {
            a++;
        }
        while (b > a && IsSpace(s[b - 1]))
        {
            b--;
        }
        return s[a..b];
    }

    private static DbSpecEntry? ParseLine(string line)
    {
        var firstNonBlank = line.SkipWhile(IsSpace).FirstOrDefault();
        if (line.Length == 0 || firstNonBlank == '#')
        {
            return null;
        }
        var s = Strip(line);
        var i = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
        }
        if (i == 0)
        {
            return null;
        }
        var index = s[..i];
        if (i < s.Length && s[i] == '.')
        {
            var j = i + 1;
            while (j < s.Length && char.IsAsciiDigit(s[j]))
            {
                j++;
            }
            if (j == i + 1)
            {
                return null;
            }
            index = s[..j];
            i = j;
        }
        var rest = s[i..];
        if (rest.Length == 0 || !IsSpace(rest[0]))
        {
            return null;
        }
        var typeStart = rest.Length;
        while (typeStart > 0 && !IsSpace(rest[typeStart - 1]))
        {
            typeStart--;
        }
        var type = rest[typeStart..];
        var before = rest[..typeStart];
        if (type.Length == 0)
        {
            return null;
        }
        if (before.All(IsSpace))
        {
            return before.Length >= 2 ? new DbSpecEntry("", index, type) : null;
        }
        return new DbSpecEntry(Strip(before), index, type);
    }

    /// <summary>The members in order; a later line with a known name replaces it in place, as a Python dict does.</summary>
    public static List<DbSpecEntry> Parse(string text)
    {
        var result = new List<DbSpecEntry>();
        foreach (var line in text.Split('\n'))
        {
            if (ParseLine(line) is not { } e)
            {
                continue;
            }
            var at = result.FindIndex(x => x.Name == e.Name);
            if (at >= 0)
            {
                result[at] = e;
            }
            else
            {
                result.Add(e);
            }
        }
        return result;
    }
}
