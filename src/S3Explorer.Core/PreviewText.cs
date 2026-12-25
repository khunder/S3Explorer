using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace S3Explorer.Core;

/// <summary>Turns the first bytes of a file into something readable.</summary>
public static class PreviewText
{
    public static bool LooksBinary(byte[] data) => !HasUtf16Mark(data) && Array.IndexOf(data, (byte)0) >= 0;

    private static bool HasUtf16Mark(byte[] d) => d is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];

    public static string Decode(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Indents JSON or XML. Returns the text unchanged when it is neither, or not valid.</summary>
    public static string Pretty(string text)
    {
        var start = text.TrimStart();
        try
        {
            if (start.StartsWith('{') || start.StartsWith('['))
            {
                using var json = JsonDocument.Parse(text);
                return JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            }
            if (start.StartsWith('<'))
            {
                // The file is untrusted, so document type definitions are refused.
                using var reader = XmlReader.Create(new StringReader(start), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                return XDocument.Load(reader).ToString();
            }
        }
        catch (Exception e) when (e is JsonException or XmlException) { }
        return text;
    }

    /// <summary>Parses delimited text, including quoted fields. The separator is taken from the first line.</summary>
    public static List<List<string>> Table(string text, int maxRows = 1000)
    {
        var firstLine = text.AsSpan(0, text.IndexOf('\n') is var n and >= 0 ? n : text.Length).ToString();
        var separator = new[] { ',', ';', '\t', '|' }.MaxBy(c => firstLine.Count(x => x == c));
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        void EndRow()
        {
            row.Add(field.ToString());
            field.Clear();
            if (row.Count > 1 || row[0] != "") rows.Add(row);
            row = [];
        }
        for (var i = 0; i < text.Length && rows.Count < maxRows; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && field.Length == 0) quoted = true;
            else if (c == separator) { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n') EndRow();
            else if (c != '\r') field.Append(c);
        }
        if (rows.Count < maxRows && (row.Count > 0 || field.Length > 0)) EndRow();
        return rows;
    }

    public static string Hex(byte[] data, int limit = 64 * 1024)
    {
        var text = new StringBuilder();
        for (var i = 0; i < Math.Min(data.Length, limit); i += 16)
        {
            var line = data.AsSpan(i, Math.Min(16, data.Length - i));
            text.Append($"{i:x8}  ");
            for (var j = 0; j < 16; j++) text.Append(j < line.Length ? $"{line[j]:x2} " : "   ").Append(j == 7 ? " " : "");
            text.Append(' ');
            foreach (var b in line) text.Append(b is >= 32 and < 127 ? (char)b : '.');
            text.Append('\n');
        }
        return text.ToString();
    }
}
