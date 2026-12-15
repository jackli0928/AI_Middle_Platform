using System.Globalization;
using System.Text;

namespace AiBot.Infrastructure;

// Bounded text-only RTF reader: no embedded objects, field instructions or external resources.
internal static class MailRtfPreview
{
    public static string Read(byte[] data)
    {
        if (data.Length > 8 * 1024 * 1024) return "";
        var text = Encoding.Latin1.GetString(data);
        if (!text.StartsWith("{\\rtf", StringComparison.Ordinal)) return "";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(1252);
        var output = new StringBuilder(); var bytes = new List<byte>();
        var groups = new Stack<(bool Skip, int UnicodeFallback)>();
        var skip = false; var uc = 1; var fallback = 0;
        void Flush() { if (!skip && bytes.Count > 0) output.Append(encoding.GetString(bytes.ToArray())); bytes.Clear(); }
        for (var i = 0; i < text.Length && output.Length < 24000; i++)
        {
            var c = text[i];
            if (c == '{') { Flush(); if (groups.Count >= 128) return ""; groups.Push((skip, uc)); continue; }
            if (c == '}') { Flush(); if (groups.Count == 0) return ""; (skip, uc) = groups.Pop(); continue; }
            if (c is '\r' or '\n') continue;
            if (c != '\\') { if (fallback > 0) fallback--; else if (!skip) bytes.Add((byte)c); continue; }
            if (++i >= text.Length) break;
            c = text[i];
            if (c == '\'')
            {
                if (i + 2 >= text.Length || !byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return "";
                if (fallback > 0) fallback--; else if (!skip) bytes.Add(value); i += 2; continue;
            }
            if (!char.IsAsciiLetter(c))
            {
                if (c == '*') { Flush(); skip = true; }
                else if (c is '\\' or '{' or '}' or '~' or '_')
                { if (fallback > 0) fallback--; else if (!skip) bytes.Add((byte)(c == '~' ? ' ' : c == '_' ? '-' : c)); }
                continue;
            }
            Flush();
            var start = i;
            while (i < text.Length && char.IsAsciiLetter(text[i])) i++;
            var word = text[start..i]; var numberStart = i;
            if (i < text.Length && text[i] == '-') i++;
            while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
            var hasNumber = int.TryParse(text.AsSpan(numberStart, i - numberStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number);
            if (i < text.Length && text[i] == ' ') i++;
            i--;
            if (word is "fonttbl" or "colortbl" or "stylesheet" or "info" or "pict" or "object" or "fldinst" or "datastore" or "listtable" or "listoverridetable" or "header" or "footer") { skip = true; continue; }
            if (word == "bin") { if (!hasNumber || number < 0 || number > text.Length - i - 1) return ""; i += number; continue; }
            if (word == "ansicpg" && hasNumber)
            { try { encoding = Encoding.GetEncoding(number); } catch (ArgumentException) { return ""; } continue; }
            if (word == "uc" && hasNumber) { if (number is < 0 or > 16) return ""; uc = number; continue; }
            if (word == "u" && hasNumber)
            { if (!skip) output.Append((char)(number & 0xffff)); fallback = uc; continue; }
            if (skip) continue;
            if (word is "par" or "line" or "row") output.Append('\n');
            else if (word is "tab" or "cell") output.Append('\t');
            else if (word is "emdash" or "endash") output.Append('-');
            else if (word is "lquote" or "rquote") output.Append('\'');
            else if (word is "ldblquote" or "rdblquote") output.Append('"');
        }
        Flush();
        return output.ToString()[..Math.Min(24000, output.Length)];
    }
}
