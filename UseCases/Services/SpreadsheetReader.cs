using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Globalization;
using System.Text;
using ExcelDataReader;

namespace ACS_View.UseCases.Services;

internal sealed class SpreadsheetReader : ISpreadsheetReader
{
    private static readonly XNamespace SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public List<List<string>> ReadWorksheetRows(Stream fileStream)
    {
        if (!fileStream.CanSeek)
        {
            using var buffer = new MemoryStream();
            fileStream.CopyTo(buffer);
            buffer.Position = 0;
            return ReadWorksheetRows(buffer);
        }

        var position = fileStream.Position;
        var first = fileStream.ReadByte();
        var second = fileStream.ReadByte();
        fileStream.Position = position;
        // Detect contents rather than relying on a file extension. Keep the existing
        // OpenXML handling, including physical row numbers, for XLSX and XLSM.
        if (first == 'P' && second == 'K') return ReadOpenXmlRows(fileStream);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (HtmlSpreadsheetReader.TryRead(fileStream, out var htmlRows)) return htmlRows;
        if (first != 0xD0 && first != 0x09)
            throw new InvalidDataException("Formato de planilha não reconhecido. Selecione um arquivo Excel, HTML ou MHTML com a tabela de dados.");
        using var reader = ExcelReaderFactory.CreateBinaryReader(fileStream, new ExcelReaderConfiguration { LeaveOpen = true });
        var rows = new List<List<string>>();
        // As with OpenXML imports, only the first worksheet is imported.
        while (reader.Read())
        {
            var values = new List<string>();
            for (var column = 0; column < reader.FieldCount; column++)
            {
                var value = reader.GetValue(column);
                values.Add(value switch
                {
                    null or DBNull => string.Empty,
                    DateTime date => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                    bool boolean => boolean ? "1" : "0",
                    double number => number.ToString("G17", CultureInfo.InvariantCulture),
                    IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
                    _ => value.ToString() ?? string.Empty
                });
            }
            rows.Add(values);
        }
        return rows;
    }

    internal static (List<List<string>> Rows, bool Uses1904DateSystem) ReadBoundedXlsxRows(Stream input, CancellationToken ct, bool allowImplicitCellReferences = false)
    {
        ct.ThrowIfCancellationRequested();
        const int maxFileBytes = 16 * 1024 * 1024;
        using var buffer = input.CanSeek && input.Position == 0 ? null : new MemoryStream();
        var workbook = input;
        if (buffer is not null)
        {
            var bytes = new byte[64 * 1024];
            int size;
            while ((size = input.Read(bytes, 0, bytes.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (buffer.Length + size > maxFileBytes)
                    throw new InvalidDataException("A planilha excede 16 MB.");
                buffer.Write(bytes, 0, size);
            }
            workbook = buffer;
            workbook.Position = 0;
        }
        if (workbook.Length > maxFileBytes)
            throw new InvalidDataException("A planilha excede 16 MB.");

        bool uses1904DateSystem;
        using (var archive = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true))
        {
            var workbookEntry = archive.GetEntry("xl/workbook.xml");
            if (workbookEntry == null || archive.Entries.Count > 1024 ||
                archive.Entries.Sum(entry => entry.Length) > 64 * 1024 * 1024)
                throw new InvalidDataException("Arquivo XLSX inválido ou grande demais.");
            using var workbookStream = workbookEntry.Open();
            var metadata = XDocument.Load(workbookStream);
            uses1904DateSystem = metadata.Root?.Element(SpreadsheetNamespace + "workbookPr")?.Attribute("date1904")?.Value is "1" or "true";
        }
        workbook.Position = 0;
        if (allowImplicitCellReferences) return (ReadOpenXmlRows(workbook, ct, bounded: true), uses1904DateSystem);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = ExcelReaderFactory.CreateOpenXmlReader(workbook, new ExcelReaderConfiguration { LeaveOpen = true });
        var rows = new List<List<string>>();
        if (reader.FieldCount > 128 || reader.RowCount > 50_000)
            throw new InvalidDataException("A primeira aba excede 50.000 linhas ou 128 colunas.");
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var cells = new List<string>(reader.FieldCount);
            for (var column = 0; column < reader.FieldCount; column++)
            {
                cells.Add(reader.GetValue(column) switch
                {
                    DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    double number => number.ToString("R", CultureInfo.InvariantCulture),
                    IFormattable value => value.ToString(null, CultureInfo.InvariantCulture) ?? "",
                    string value => value,
                    _ => ""
                });
            }
            rows.Add(cells);
        }
        return (rows, uses1904DateSystem);
    }

    internal static DateTime? ParseDate(string value, bool uses1904DateSystem)
    {
        if (DateTime.TryParseExact(value, ["d/M/yyyy", "dd/MM/yyyy HH:mm:ss", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date.Date;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
        {
            if (uses1904DateSystem && serial >= 0) serial += 1462;
            if (serial is >= 1 and < 2958466 && Math.Floor(serial) != 60)
                return DateTime.FromOADate(Math.Floor(serial) + (serial < 60 ? 1 : 0));
        }
        return null;
    }

    private static List<List<string>> ReadOpenXmlRows(Stream fileStream, CancellationToken ct = default, bool bounded = false)
    {
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: true);
        var sharedStrings = ReadSharedStrings(archive);
        var worksheetEntry = GetFirstWorksheetEntry(archive)
            ?? throw new InvalidDataException("Nao foi possivel encontrar a primeira aba da planilha.");

        using var worksheetStream = worksheetEntry.Open();
        var rows = new List<List<string>>();

        foreach (var rowElement in ReadElements(worksheetStream, "row"))
        {
            ct.ThrowIfCancellationRequested();
            var hasPhysicalRow = int.TryParse(rowElement.Attribute("r")?.Value, out var physicalRow);
            if (bounded && (rows.Count >= 50_000 || physicalRow > 50_000))
                throw new InvalidDataException("A primeira aba excede 50.000 linhas.");
            if (hasPhysicalRow)
                while (rows.Count < physicalRow - 1) rows.Add([]);
            var values = new List<string>();
            var nextColumnIndex = 0;

            foreach (var cell in rowElement.Elements(SpreadsheetNamespace + "c"))
            {
                var cellReference = cell.Attribute("r")?.Value ?? string.Empty;
                var columnIndex = TryGetColumnIndex(cellReference) ?? nextColumnIndex;

                if (columnIndex < nextColumnIndex && HasValueAt(values, columnIndex))
                {
                    columnIndex = nextColumnIndex;
                }

                if (bounded && columnIndex >= 128)
                    throw new InvalidDataException("A primeira aba excede 128 colunas.");
                while (values.Count <= columnIndex)
                {
                    values.Add(string.Empty);
                }

                values[columnIndex] = ReadCellValue(cell, sharedStrings);
                nextColumnIndex = columnIndex + 1;
            }

            rows.Add(values);
        }

        return rows;
    }

    private static ZipArchiveEntry? GetFirstWorksheetEntry(ZipArchive archive)
    {
        var workbookEntry = archive.GetEntry("xl/workbook.xml");
        var relationshipsEntry = archive.GetEntry("xl/_rels/workbook.xml.rels");

        if (workbookEntry is null || relationshipsEntry is null)
        {
            return archive.GetEntry("xl/worksheets/sheet1.xml");
        }

        using var workbookStream = workbookEntry.Open();
        using var relationshipsStream = relationshipsEntry.Open();
        var workbook = XDocument.Load(workbookStream);
        var relationships = XDocument.Load(relationshipsStream);
        var firstSheet = workbook.Descendants(SpreadsheetNamespace + "sheet").FirstOrDefault();
        var relationshipId = firstSheet?.Attribute(XName.Get("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships"))?.Value;

        if (string.IsNullOrWhiteSpace(relationshipId))
        {
            return archive.GetEntry("xl/worksheets/sheet1.xml");
        }

        var relationship = relationships.Root?
            .Elements()
            .FirstOrDefault(element => element.Attribute("Id")?.Value == relationshipId);
        var target = relationship?.Attribute("Target")?.Value;

        if (string.IsNullOrWhiteSpace(target))
        {
            return archive.GetEntry("xl/worksheets/sheet1.xml");
        }

        var normalizedTarget = target.Replace('\\', '/').TrimStart('/');
        var worksheetPath = normalizedTarget.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)
            ? normalizedTarget
            : $"xl/{normalizedTarget}";

        return archive.GetEntry(worksheetPath) ?? archive.GetEntry("xl/worksheets/sheet1.xml");
    }

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var sharedStringsEntry = archive.GetEntry("xl/sharedStrings.xml");
        if (sharedStringsEntry is null)
        {
            return [];
        }

        using var stream = sharedStringsEntry.Open();

        return ReadElements(stream, "si")
            .Select(item => string.Concat(item.Descendants(SpreadsheetNamespace + "t").Select(text => text.Value)))
            .ToList();
    }

    private static IEnumerable<XElement> ReadElements(Stream stream, string localName)
    {
        // Retain one XML element at a time. The caller still owns the row table
        // required by the existing import reconciliation.
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true });
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != localName ||
                reader.NamespaceURI != SpreadsheetNamespace.NamespaceName) continue;

            XElement element;
            using (var subtree = reader.ReadSubtree())
                element = XElement.Load(subtree);
            yield return element;
        }
    }

    private static string ReadCellValue(XElement cell, IReadOnlyList<string> sharedStrings)
    {
        var type = cell.Attribute("t")?.Value;

        if (type == "inlineStr")
        {
            return string.Concat(cell.Descendants(SpreadsheetNamespace + "t").Select(text => text.Value));
        }

        var rawValue = cell.Element(SpreadsheetNamespace + "v")?.Value ?? string.Empty;
        if (type == "s" && int.TryParse(rawValue, out var sharedStringIndex) && sharedStringIndex < sharedStrings.Count)
        {
            return sharedStrings[sharedStringIndex];
        }

        return rawValue;
    }

    private static bool HasValueAt(IReadOnlyList<string> values, int index)
    {
        return index >= 0 && index < values.Count && !string.IsNullOrWhiteSpace(values[index]);
    }

    private static int? TryGetColumnIndex(string cellReference)
    {
        var letters = Regex.Match(cellReference, "^[A-Z]+", RegexOptions.IgnoreCase).Value.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(letters))
        {
            return null;
        }

        var columnIndex = 0;

        foreach (var letter in letters)
        {
            columnIndex *= 26;
            columnIndex += letter - 'A' + 1;
        }

        return Math.Max(0, columnIndex - 1);
    }
}
