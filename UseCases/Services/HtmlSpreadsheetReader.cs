using HtmlAgilityPack;
using MimeKit;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ACS_View.UseCases.Services;

// Reads exported worksheet tables as data only: no scripts, links or external resources run.
internal static class HtmlSpreadsheetReader
{
    public static bool TryRead(Stream stream, out List<List<string>> rows)
    {
        rows = [];
        var position = stream.Position;
        using var textReader = new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true);
        var buffer = new char[4096];
        var length = textReader.ReadBlock(buffer, 0, buffer.Length);
        var prefix = new string(buffer, 0, length).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        stream.Position = position;
        if (Regex.IsMatch(prefix.Split("\n\n", 2)[0], @"^(MIME-Version|Content-Type|X-Document-Type):", RegexOptions.IgnoreCase | RegexOptions.Multiline))
        {
            using var message = MimeMessage.Load(stream);
            var pages = message.BodyParts.OfType<TextPart>().Where(p => p.IsHtml).ToList();
            // Excel framesets identify the initial worksheet. Ignore tab-strip tables.
            foreach (var page in pages)
            {
                var document = Document(page.Text);
                var frame = document.DocumentNode.SelectSingleNode("//frame[translate(@name,'ABCDEFGHIJKLMNOPQRSTUVWXYZ','abcdefghijklmnopqrstuvwxyz')='frsheet']");
                if (frame is null) continue;
                var source = frame.GetAttributeValue("src", "").Replace('\\', '/').Split('/').Last();
                var selected = pages.FirstOrDefault(p => source.Length > 0 &&
                    (p.ContentLocation?.OriginalString.Replace('\\', '/').EndsWith("/" + source, StringComparison.OrdinalIgnoreCase) == true ||
                     string.Equals(p.ContentLocation?.OriginalString, source, StringComparison.OrdinalIgnoreCase)));
                if (selected is not null)
                {
                    rows = ReadTable(Document(selected.Text));
                    return true;
                }
            }
            foreach (var page in pages)
            {
                var candidate = ReadTable(Document(page.Text));
                if (candidate.Count < 2) continue;
                rows = candidate;
                return true;
            }
            throw new InvalidDataException("A exportação MHTML não contém uma tabela de planilha legível.");
        }
        if (!Regex.IsMatch(prefix, @"^(?:<!doctype\s+html|<html\b|<table\b|<\?xml[\s\S]*?<html\b)", RegexOptions.IgnoreCase)) return false;
        var charset = Regex.Match(prefix, @"charset\s*=\s*[""']?([\w-]+)", RegexOptions.IgnoreCase);
        Encoding encoding;
        try { encoding = charset.Success ? Encoding.GetEncoding(charset.Groups[1].Value) : new UTF8Encoding(false, true); }
        catch (ArgumentException) { throw new InvalidDataException("Codificação do HTML não reconhecida."); }
        string html;
        try { html = ReadText(stream, position, encoding); }
        catch (DecoderFallbackException) { html = ReadText(stream, position, Encoding.GetEncoding(1252)); }
        rows = ReadTable(Document(html));
        if (rows.Count == 0) throw new InvalidDataException("O HTML não contém uma tabela de planilha legível.");
        return true;
    }

    private static string ReadText(Stream stream, long position, Encoding encoding)
    {
        stream.Position = position;
        using var reader = new StreamReader(stream, encoding, true, 4096, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private static HtmlDocument Document(string html)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        return document;
    }

    private static List<List<string>> ReadTable(HtmlDocument document)
    {
        var tables = document.DocumentNode.SelectNodes("//table[not(ancestor::table)]");
        if (tables is null) return [];
        // Prefer the worksheet-sized table over layout or navigation tables.
        var table = tables.OrderByDescending(t => t.SelectNodes(".//tr")?.Count ?? 0).First();
        var tableRows = table.SelectNodes(".//tr");
        if (tableRows is null) return [];
        var rows = new List<List<string>>();
        var occupied = new Dictionary<(int Row, int Column), string>();
        foreach (var tr in tableRows.Where(r => r.Ancestors("table").FirstOrDefault() == table))
        {
            var rowIndex = rows.Count;
            var column = 0;
            var cells = tr.SelectNodes("./th|./td") ?? new HtmlNodeCollection(tr);
            foreach (var cell in cells)
            {
                while (occupied.ContainsKey((rowIndex, column))) column++;
                var colspan = Span(cell, "colspan");
                var rowspan = Span(cell, "rowspan");
                var text = CellText(cell);
                for (var r = 0; r < rowspan; r++)
                    for (var c = 0; c < colspan; c++)
                    {
                        if (!occupied.TryAdd((rowIndex + r, column + c), r == 0 && c == 0 ? text : ""))
                            throw new InvalidDataException("A tabela HTML contém células mescladas sobrepostas.");
                    }
                column += colspan;
            }
            var width = occupied.Keys.Where(k => k.Row == rowIndex).Select(k => k.Column + 1).DefaultIfEmpty().Max();
            var values = new List<string>();
            for (var c = 0; c < width; c++) values.Add(occupied.GetValueOrDefault((rowIndex, c), ""));
            rows.Add(values);
            foreach (var key in occupied.Keys.Where(k => k.Row == rowIndex).ToList()) occupied.Remove(key);
        }
        return rows;
    }

    private static int Span(HtmlNode cell, string attribute)
    {
        if (!int.TryParse(cell.GetAttributeValue(attribute, "1"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var span) || span < 1 || span > 1024)
            throw new InvalidDataException("A tabela HTML contém uma mesclagem de células inválida.");
        return span;
    }

    private static string CellText(HtmlNode cell)
    {
        var text = new StringBuilder();
        void Append(HtmlNode node)
        {
            if (node.Name is "script" or "style") return;
            if (node.Name == "br") { text.Append('\n'); return; }
            if (node.NodeType == HtmlNodeType.Text) text.Append(HtmlEntity.DeEntitize(node.InnerText));
            else foreach (var child in node.ChildNodes) Append(child);
        }
        Append(cell);
        return text.ToString().Replace('\u00a0', ' ').Trim();
    }
}
