using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.Infrastructure.Services;
using ACS_View.UseCases.Services;
using SQLite;

internal static class PhoneImportTests
{
    public static async Task Run(string directory, Action<bool, string> check)
    {
        var connection = new SQLiteAsyncConnection(Path.Combine(directory, "phone-import.db"));
        try
        {
            var database = new DatabaseService(connection);
            await database.InitializeAsync();
            var context = new CurrentUserContext();
            context.SetCurrentUser(1);
            var import = new PatientPhoneImportService(database, context);
            var birth = new DateTime(1980, 2, 3);
            var a = new Patient { UserId = 1, Name = "Ágata Fictícia", BirthDate = birth };
            var b = new Patient { UserId = 1, Name = "Pessoa de Recado", BirthDate = birth };
            var pending = new Patient { UserId = 1, Name = "Pessoa Sem Número", BirthDate = birth };
            var otherProfile = new Patient { UserId = 2, Name = "Pessoa de Outro Perfil", BirthDate = birth };
            foreach (var patient in new[] { a, b, pending, otherProfile }) await connection.InsertAsync(patient);
            await connection.InsertAsync(new PatientSusNumber { UserId = 1, PatientId = a.Id, Number = "123456789012345" });
            await connection.InsertAsync(new PatientPhone
            {
                UserId = 1, PatientId = a.Id, Number = "11911110000", NormalizedNumber = "11911110000",
                IsPrimary = true, Notes = "Preservar"
            });

            var rows = new string[][]
            {
                ["CIDADÃO NOME", "CIDADÃO DN", "CNS", "TEL. RESIDENCIAL", "TEL. CELULAR", "TEL. RECADO", "TEL. COMERCIAL"],
                ["Ágata Fictícia", "03/02/1980", "", "11 - 3111 - 0000", "", "11 - 91111 - 0000", ""],
                ["Nome alternativo", birth.ToOADate().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "999999999999999, 123456789012345", "", "11 - 92222 - 0000", "11 - 92222 - 0000", "1133330000"],
                ["Pessoa de Recado", "03/02/1980", "", "1131110000", "", "11933330000", ""],
                ["Pessoa Sem Número", "03/02/1980", "", "", "0 - 0 - 0000", "", ""],
                ["Pessoa de Outro Perfil", "03/02/1980", "", "", "", "", ""],
                ["Pessoa de Recado", "03/02/1980", "123456789012345", "", "11944440000", "", ""],
                ["Filtros aplicados:"]
            };
            using var stream = Workbook(rows);
            var report = await import.ImportAsync(stream, "ficticio.xlsx", default);
            check(report.UpdatedCount == 2 && report.IgnoredCount == 2 && report.Entries.Count(e => e.Status == "Pendência") == 1,
                "Phones: counts unique changed patients, unmatched/conflicting rows and missing numbers separately");
            check(await connection.Table<Patient>().CountAsync() == 4, "Phones: creates no patients");
            var contacts = await connection.Table<PatientPhone>().ToListAsync();
            check(contacts.Count == 6 && contacts.Single(p => p.PatientId == a.Id && p.IsPrimary).NormalizedNumber == "11922220000" &&
                  contacts.Single(p => p.PatientId == b.Id && p.IsPrimary).NormalizedNumber == "11933330000",
                "Phones: joins duplicate rows, prefers mobile then message, and deduplicates numbers");
            check(contacts.Any(p => p.PatientId == a.Id && !p.IsPrimary && p.Notes == "Preservar") &&
                  contacts.All(p => p.PatientId != otherProfile.Id && p.PatientId != pending.Id),
                "Phones: preserves existing contacts and profile boundaries");

            stream.Position = 0;
            report = await import.ImportAsync(stream, "ficticio.xlsx", default);
            check(report.UpdatedCount == 0 && report.Entries.Count(e => e.Status == "Sem alteração") == 2 &&
                  await connection.Table<PatientPhone>().CountAsync() == 6, "Phones: repeat import is idempotent");
            var history = await connection.Table<ImportHistory>().ToListAsync();
            check(history.Count == 2 && history.All(h => h.UserId == 1 && h.ImportType == "PatientPhones" &&
                  h.Status == "Concluída com pendências" && JsonSerializer.Deserialize<PatientImportResultDto>(h.ReportJson)!.Entries.Count == 5),
                "Phones: history records the full report for the active profile");
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    private static MemoryStream Workbook(IEnumerable<string[]> rows)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, XElement xml)
            {
                using var output = archive.CreateEntry(name).Open();
                xml.Save(output);
            }
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Add("xl/workbook.xml", new XElement(ns + "workbook"));
            // The source export omits explicit cell references and uses empty cells as column placeholders.
            Add("xl/worksheets/sheet1.xml", new XElement(ns + "worksheet", new XElement(ns + "sheetData",
                rows.Select(row => new XElement(ns + "row", row.Select(value => new XElement(ns + "c",
                    new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", value)))))))));
        }
        stream.Position = 0;
        return stream;
    }
}
