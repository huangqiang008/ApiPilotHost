using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace TestPilot.Api.Services.Executions.Engine;

/// <summary>只在内存中解析下载。表格首行为表头，后续非空行用 A、B 等列名定位。</summary>
internal static class AttachmentReader
{
    private const int MaxBytes = 12_000_000;

    internal static JsonObject Read(AttachmentSpec spec, byte[] bytes)
    {
        try
        {
            if (spec.Format == "csv") return Csv(bytes);
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (archive.Entries.Count > 500 || archive.Entries.Sum(e => e.Length) > MaxBytes ||
                archive.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != archive.Entries.Count)
                throw new InvalidDataException();
            if (spec.Format == "xlsx") return Excel(archive, spec.Sheet);
            if (spec.Format != "zip") throw new InvalidDataException();
            var entries = new JsonArray();
            foreach (var entry in archive.Entries.Where(e => e.Name.Length > 0))
            {
                var data = Unpack(entry);
                entries.Add(new JsonObject
                {
                    ["name"] = entry.FullName, ["size"] = data.Length,
                    ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(data))
                });
            }
            return new JsonObject { ["entries"] = entries, ["count"] = entries.Count };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or InvalidOperationException or
            MalformedLineException or ArgumentException or NotSupportedException or OverflowException)
        {
            throw new InvalidDataException($"无法检查 {spec.Format} 附件，请检查格式、工作表和解析上限。");
        }
    }

    private static byte[] Unpack(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxBytes) throw new InvalidDataException();
        var buffer = new byte[checked((int)entry.Length)];
        using var stream = entry.Open();
        stream.ReadExactly(buffer);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return buffer;
    }

    private static string Column(int n) => n <= 0 ? "" : Column((n - 1) / 26) + (char)('A' + (n - 1) % 26);

    private static JsonObject Table(IEnumerable<JsonObject> source, string? sheet = null)
    {
        var rows = new JsonArray();
        JsonObject? headers = null;
        var cells = 0;
        foreach (var row in source)
        {
            if (row.Count == 0) continue;
            if ((cells += row.Count) > 100_000 || rows.Count >= 10_000 || row.Count > 512) throw new InvalidDataException();
            if (headers == null) headers = row;
            else rows.Add(row);
        }
        return new JsonObject { ["sheet"] = sheet, ["headers"] = headers ?? throw new InvalidDataException(),
            ["rows"] = rows, ["rowCount"] = rows.Count };
    }

    private static JsonObject Csv(byte[] bytes)
    {
        using var reader = new TextFieldParser(new MemoryStream(bytes), new UTF8Encoding(false, true), true)
        { TrimWhiteSpace = false, HasFieldsEnclosedInQuotes = true };
        reader.SetDelimiters(",");
        IEnumerable<JsonObject> Rows()
        {
            while (reader.ReadFields() is { } fields)
            {
                if (fields.Length > 512) throw new InvalidDataException();
                var row = new JsonObject();
                for (var i = 0; i < fields.Length; i++) row[Column(i + 1)] = fields[i];
                yield return row;
            }
        }
        return Table(Rows());
    }

    private static JsonObject Excel(ZipArchive archive, string? sheet)
    {
        XElement Load(string path)
        {
            var bytes = Unpack(archive.GetEntry(path) ?? throw new InvalidDataException());
            using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes });
            return XElement.Load(reader);
        }
        var book = Load("xl/workbook.xml");
        var ns = book.Name.Namespace;
        var selected = book.Descendants(ns + "sheet").FirstOrDefault(s => sheet == null || (string?)s.Attribute("name") == sheet)
            ?? throw new InvalidDataException();
        var id = selected.Attributes().First(a => a.Name.LocalName == "id").Value;
        var rel = Load("xl/_rels/workbook.xml.rels").Elements().Single(e => (string?)e.Attribute("Id") == id);
        var target = rel.Attribute("Target")?.Value ?? throw new InvalidDataException();
        var page = Load(target.StartsWith('/') ? target[1..] : "xl/" + target);
        string Text(XElement e) => string.Concat(e.Descendants(ns + "t").Select(t => t.Value));
        var strings = archive.GetEntry("xl/sharedStrings.xml") == null ? [] :
            Load("xl/sharedStrings.xml").Elements(ns + "si").Select(Text).ToArray();
        IEnumerable<JsonObject> Rows()
        {
            foreach (var r in page.Element(ns + "sheetData")?.Elements(ns + "row") ?? throw new InvalidDataException())
            {
                var row = new JsonObject();
                foreach (var cell in r.Elements(ns + "c"))
                {
                    var col = new string((cell.Attribute("r")?.Value ?? "").TakeWhile(char.IsAsciiLetterUpper).ToArray());
                    var raw = cell.Element(ns + "v")?.Value;
                    var type = (string?)cell.Attribute("t");
                    if (col.Length is < 1 or > 3 || row.Count >= 512) throw new InvalidDataException();
                    if (type == "inlineStr") row.Add(col, Text(cell));
                    else if (type == "s")
                    {
                        if (!int.TryParse(raw, out var i) || i < 0 || i >= strings.Length) throw new InvalidDataException();
                        row.Add(col, strings[i]);
                    }
                    else if (raw != null) row.Add(col, raw);
                }
                yield return row;
            }
        }
        return Table(Rows(), (string?)selected.Attribute("name"));
    }
}
