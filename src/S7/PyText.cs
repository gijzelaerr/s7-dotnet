namespace S7;

/// <summary>Python's string helpers where python-snap7's parsers depend on their exact behaviour.</summary>
internal static class PyText
{
    /// <summary>Python's str.isspace for one UTF-16 unit (BMP whitespace only; no non-BMP character is whitespace).</summary>
    public static bool IsSpace(char c) => c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u001c' or '\u001d' or '\u001e'
        or '\u001f' or '\u0085' or '\u00a0' or '\u1680' or (>= '\u2000' and <= '\u200a') or '\u2028' or '\u2029' or '\u202f'
        or '\u205f' or '\u3000';

    /// <summary>Python's str.strip() with no arguments.</summary>
    public static string Strip(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsSpace(s[start]))
        {
            start++;
        }
        while (end > start && IsSpace(s[end - 1]))
        {
            end--;
        }
        return s[start..end];
    }

    /// <summary>Python's str.upper(), with the special casings that change a character into several.</summary>
    public static string Upper(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            switch (c)
            {
                case 'ß':
                    sb.Append("SS");
                    break;
                case 'ŉ':
                    sb.Append("ʼN");
                    break;
                case 'ﬀ':
                    sb.Append("FF");
                    break;
                case 'ﬁ':
                    sb.Append("FI");
                    break;
                case 'ﬂ':
                    sb.Append("FL");
                    break;
                case 'ﬃ':
                    sb.Append("FFI");
                    break;
                case 'ﬄ':
                    sb.Append("FFL");
                    break;
                case 'ﬅ':
                case 'ﬆ':
                    sb.Append("ST");
                    break;
                default:
                    sb.Append(char.ToUpperInvariant(c));
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>True when every character is an ASCII digit and there is at least one.</summary>
    public static bool IsAsciiNumber(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

    /// <summary>int() of an ASCII digit string, throwing <see cref="ArgumentException"/> when it does not fit a long.</summary>
    public static long ParseLong(string s)
    {
        if (!IsAsciiNumber(s) || !long.TryParse(s, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            throw new ArgumentException($"invalid number '{s}'");
        }
        return v;
    }
}
