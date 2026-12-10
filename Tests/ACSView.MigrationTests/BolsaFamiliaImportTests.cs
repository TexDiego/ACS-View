using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Services;
using ACS_View.UseCases.Services;
using SQLite;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using System.Text;
using System.Net;
using MimeKit;
using ACS_View.Application.Interfaces;

internal static class BolsaFamiliaImportTests
{
    public static async Task Run(string directory, Action<bool, string> check)
    {
        await DuplicateConflictTests(directory, check);
        await DualIdentityTests(directory, check);
        var c = new SQLiteAsyncConnection(Path.Combine(directory, "bolsa-import.db"));
        try
        {
            var db = new DatabaseService(c); await db.InitializeAsync();
            var context = new CurrentUserContext(); context.SetCurrentUser(1);
            var service = new BolsaFamiliaImportService(db, context, new SpreadsheetReader());
            var older = new Patient { UserId = 1, Name = "MARIA ÁVILA", BirthDate = new(1960, 5, 1), Observacao = "Preservar" };
            var child = new Patient { UserId = 1, Name = "Ana", BirthDate = new(2000, 1, 2) };
            var twinA = new Patient { UserId = 1, Name = "José", BirthDate = new(1980, 2, 3), SusNumber = "111111111111111" };
            var twinB = new Patient { UserId = 1, Name = "José", BirthDate = twinA.BirthDate, SusNumber = "222222222222222" };
            var absent = new Patient { UserId = 1, Name = "Ausente", BirthDate = new(1970, 1, 1) };
            var other = new Patient { UserId = 2, Name = child.Name, BirthDate = child.BirthDate };
            foreach (var p in new[] { older, child, twinA, twinB, absent, other }) await c.InsertAsync(p);
            await c.InsertAsync(new PatientSusNumber { UserId = 1, PatientId = twinB.Id, Number = "333333333333333" });
            await c.InsertAsync(new PatientBolsaFamilia { UserId = 1, PatientId = child.Id, ResponsiblePatientId = child.Id, NisNumber = "12345678900" });
            await c.InsertAsync(new PatientBolsaFamilia { UserId = 1, PatientId = absent.Id, ResponsiblePatientId = absent.Id });
            await c.InsertAsync(new PatientBolsaFamilia { UserId = 2, PatientId = other.Id, ResponsiblePatientId = other.Id });
            var patientsBefore = JsonSerializer.Serialize(await c.Table<Patient>().OrderBy(p => p.Id).ToListAsync());
            await MarkerAndNisTests(service, c, older, child, twinB, check);
            var data = new[] {
                Family("00001"), Person("  maria avila ", "01/05/1960"), Person("Ana", "02/01/2000"),
                Person("Ana", "02/01/2000"), Person("Não cadastrada", "01/01/1950"),
                Family("00002"), Person("Jose", "03/02/1980", "333.333.333.333.333") };
            using var stream = Workbook(data);
            var preview = await service.PrepareAsync(stream);
            check(preview.MatchedCount == 3 && preview.AddedCount == 2 && preview.UpdatedCount == 1 && preview.RemovedCount == 1 && preview.UnmatchedCount == 1,
                "Bolsa import: normalized name + birth, duplicate deduplication, CNS disambiguation, absent removal preview");
            check(await c.Table<PatientBolsaFamilia>().CountAsync() == 3, "Bolsa import: preview writes nothing");
            var xlsBytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "bolsa-familia-biff8.xls"));
            using (var xls = new MemoryStream(xlsBytes))
            {
                var legacyRows = new SpreadsheetReader().ReadWorksheetRows(xls);
                check(legacyRows[2][2] == "2 - MARIA ÁVILA" && legacyRows[2][3] == "01/05/1960" &&
                    legacyRows[6][1] == "333333333333333" && legacyRows[6][2] == "2 - José" && legacyRows[4].All(string.IsNullOrEmpty),
                    "Bolsa XLS: real BIFF8 preserves accents, typed dates, numeric CNS and blank rows");
                check(xls.CanRead && legacyRows.Count == 7, "Bolsa XLS: caller stream remains open and second worksheet is ignored");
                xls.Position = 0;
                var legacyPreview = await service.PrepareAsync(xls);
                check(legacyPreview.MatchedCount == preview.MatchedCount && legacyPreview.AddedCount == preview.AddedCount &&
                    legacyPreview.RemovedCount == preview.RemovedCount && legacyPreview.UpdatedCount == preview.UpdatedCount && legacyPreview.AmbiguousCount == 0,
                    "Bolsa XLS: binary map uses same patient matching, family responsibility and absent removal rules as XLSX");
            }
            using (var nonSeekable = new NonSeekableStream(xlsBytes))
                check(new SpreadsheetReader().ReadWorksheetRows(nonSeekable)[6][2] == "2 - José" && nonSeekable.CanRead,
                    "Bolsa XLS: non-seekable picker stream is buffered and remains open");
            var html = HtmlMap(data);
            using (var htmlStream = new MemoryStream(Encoding.GetEncoding(1252).GetBytes(html)))
            {
                var htmlPreview = await service.PrepareAsync(htmlStream);
                check(htmlPreview.Summary == preview.Summary && htmlStream.CanRead,
                    "Bolsa HTML: Windows-1252, entities, merged family cells and line breaks preserve XLSX matching rules");
            }
            using (var mhtml = Mhtml(html))
            {
                var mhtmlPreview = await service.PrepareAsync(mhtml);
                check(mhtmlPreview.Summary == preview.Summary && mhtml.CanRead,
                    "Bolsa MHTML: MIME quoted-printable and frame selection ignore tab strip and other worksheet");
            }
            using (var merged = new MemoryStream(Encoding.UTF8.GetBytes("<table><tr><td rowspan='2'>A</td><td>B</td></tr><tr><td>C</td></tr></table>")))
            {
                var mergedRows = new SpreadsheetReader().ReadWorksheetRows(merged);
                check(mergedRows[0].SequenceEqual(new[] { "A", "B" }) && mergedRows[1].SequenceEqual(new[] { "", "C" }),
                    "Bolsa HTML: rowspan preserves physical column positions");
            }
            var exportedPath = Environment.GetEnvironmentVariable("ACS_BOLSA_HTML");
            if (!string.IsNullOrEmpty(exportedPath))
            {
                using var exported = File.OpenRead(exportedPath);
                var exportedRows = new SpreadsheetReader().ReadWorksheetRows(exported);
                check(exportedRows.Count > 4 && exportedRows[3][2].Trim() == "Nome" && exportedRows[4][0].StartsWith("15 -"),
                    "Bolsa MHTML: actual export opens with header and family columns aligned");
                exported.Position = 0;
                var exportPreview = await service.PrepareAsync(exported);
                check(exportPreview.UnmatchedCount > 0 && await c.Table<PatientBolsaFamilia>().CountAsync() == 3,
                    "Bolsa MHTML: actual export completes analysis without changing database or applying real data");
                var liveDatabase = Environment.GetEnvironmentVariable("ACS_BOLSA_DATABASE");
                if (!string.IsNullOrEmpty(liveDatabase))
                {
                    var readOnly = new SQLiteAsyncConnection(liveDatabase, SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex);
                    try
                    {
                        var profile = new CurrentUserContext();
                        profile.SetCurrentUser(int.Parse(Environment.GetEnvironmentVariable("ACS_BOLSA_USER_ID")!));
                        var diagnostic = new BolsaFamiliaImportService(new ReadOnlyDatabase(readOnly), profile, new SpreadsheetReader());
                        exported.Position = 0;
                        var plan = await diagnostic.PrepareAsync(exported);
                        check(plan.MatchedCount > 0 && plan.Benefits.All(b => NisNumberRules.IsValid(b.NisNumber)),
                            "Bolsa live diagnostic: actual file and read-only database identify existing patients with valid imported NIS");
                        var linked = plan.Benefits.Count(b => b.ResponsiblePatientId != b.PatientId);
                        check(linked > 0, "Bolsa live diagnostic: actual families produce non-self responsible links in preview");
                        Console.WriteLine($"Bolsa read-only analysis: {plan.MatchedCount} matched; {linked} non-self responsible links; {plan.Benefits.Count(b => b.NisNumber.Length > 0)} NIS; {plan.UnmatchedCount} unmatched. Nothing applied.");
                    }
                    finally { await readOnly.CloseAsync(); }
                }
            }
            await service.ApplyAsync(preview, "synthetic.xlsx");
            var benefits = await c.Table<PatientBolsaFamilia>().Where(b => b.UserId == 1).ToListAsync();
            check(benefits.Count == 3 && benefits.Single(b => b.PatientId == child.Id).ResponsiblePatientId == older.Id,
                "Bolsa import: oldest matched family member responsible, including self");
            check(benefits.Single(b => b.PatientId == twinB.Id).ResponsiblePatientId == twinB.Id && benefits.All(b => b.PatientId != twinA.Id),
                "Bolsa import: secondary CNS selects correct homonym; separate families stay separate");
            check(benefits.Single(b => b.PatientId == child.Id).NisNumber == "12345678900", "Bolsa import: existing NIS preserved");
            check(await c.Table<Patient>().CountAsync() == 6 && patientsBefore == JsonSerializer.Serialize(await c.Table<Patient>().OrderBy(p => p.Id).ToListAsync()),
                "Bolsa import: no patients created or demographic, address, household or family data changed");
            check(await c.Table<PatientBolsaFamilia>().Where(b => b.UserId == 2 && b.PatientId == other.Id).CountAsync() == 1,
                "Bolsa import: other profile unchanged");
            var history = (await c.Table<ImportHistory>().ToListAsync()).Single();
            var report = JsonSerializer.Deserialize<PatientImportResultDto>(history.ReportJson)!;
            check(report.Entries.Count == 6 && report.Entries.Any(e => e.RecordId == absent.Id && e.Reason.StartsWith("Removido")), "Bolsa import: history compatible with report viewer and records changed patients");
            using var repeatStream = Workbook(data);
            var repeat = await service.PrepareAsync(repeatStream);
            check(repeat.AddedCount == 0 && repeat.UpdatedCount == 0 && repeat.RemovedCount == 0, "Bolsa import: repeated import is semantically idempotent");

            await c.InsertAsync(new PatientBolsaFamilia { UserId = 1, PatientId = twinA.Id, ResponsiblePatientId = twinA.Id });
            using var ambiguousStream = Workbook([Family("a"), Person("José", "03/02/1980"), Person("Ana", "02/01/2000")]);
            var ambiguous = await service.PrepareAsync(ambiguousStream);
            check(ambiguous.AmbiguousCount == 1 && ambiguous.MatchedCount == 1, "Bolsa import: unresolved ambiguity reported");
            await service.ApplyAsync(ambiguous, "ambiguity.xlsx");
            check(await c.Table<PatientBolsaFamilia>().Where(b => b.UserId == 1 && (b.PatientId == twinA.Id || b.PatientId == twinB.Id)).CountAsync() == 2,
                "Bolsa import: unresolved candidates retain their benefits");

            async Task Reject(Func<Task> action, string description)
            {
                var before = JsonSerializer.Serialize(await c.Table<PatientBolsaFamilia>().OrderBy(b => b.Id).ToListAsync());
                var count = await c.Table<ImportHistory>().CountAsync();
                var rejected = false;
                try { await action(); } catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OperationCanceledException or SQLiteException) { rejected = true; }
                check(rejected && before == JsonSerializer.Serialize(await c.Table<PatientBolsaFamilia>().OrderBy(b => b.Id).ToListAsync()) && count == await c.Table<ImportHistory>().CountAsync(), description);
            }
            using var invalidDate = Workbook([Family("a"), Person("Ana", "01/01/0001")]);
            await Reject(async () => { await service.PrepareAsync(invalidDate); }, "Bolsa import: anonymized template dates rejected without removal");
            using var empty = Workbook([Family("a")]);
            await Reject(async () => { await service.PrepareAsync(empty); }, "Bolsa import: empty map rejected");
            using var noFamily = Workbook([Person("Ana", "02/01/2000")]);
            await Reject(async () => { await service.PrepareAsync(noFamily); }, "Bolsa import: missing family rejected");
            using var conflicting = Workbook([Family("a"), Person("Ana", "02/01/2000"), Family("b"), Person("Ana", "02/01/2000")]);
            var familyConflict = await service.PrepareAsync(conflicting);
            check(familyConflict.DuplicateConflictCount == 1 && familyConflict.IgnoredDuplicateRowCount == 2 &&
                familyConflict.Benefits.Any(b => b.PatientId == child.Id),
                "Bolsa import: conflicting map families skip duplicate rows and preserve existing beneficiary");
            using var incomplete = Workbook([Family("a"), ["1 - 123", "1.1 -", "", "3 - 02/01/2000"]]);
            await Reject(async () => { await service.PrepareAsync(incomplete); }, "Bolsa import: incomplete beneficiary row rejected");
            using var noTable = new MemoryStream(Encoding.UTF8.GetBytes("<html><body>Exportação sem tabela</body></html>"));
            await Reject(async () => { await service.PrepareAsync(noTable); }, "Bolsa HTML: absent table fails without altering benefits");
            using var malformedMap = new MemoryStream(Encoding.UTF8.GetBytes(HtmlMap([Family("a"), Person("Ana", "data inválida")])));
            await Reject(async () => { await service.PrepareAsync(malformedMap); }, "Bolsa HTML: invalid date cannot cause absent-beneficiary removal");

            using var freshStream = Workbook(data);
            var fresh = await service.PrepareAsync(freshStream);
            context.SetCurrentUser(2);
            await Reject(() => service.ApplyAsync(fresh, "wrong-profile.xlsx"), "Bolsa import: profile switch rejects entire apply");
            context.SetCurrentUser(1);
            await Reject(() => service.ApplyAsync(fresh, "cancelled.xlsx", new CancellationToken(true)), "Bolsa import: cancellation writes nothing");
            older.Name = "Nome alterado"; await c.UpdateAsync(older);
            await Reject(() => service.ApplyAsync(fresh, "stale.xlsx"), "Bolsa import: changed patient snapshot rejects stale preview");

            using var rollbackStream = Workbook([Family("a"), Person("Ana", "02/01/2000")]);
            var rollback = await service.PrepareAsync(rollbackStream);
            await c.ExecuteAsync("CREATE TRIGGER RejectBolsaHistory BEFORE INSERT ON ImportHistory BEGIN SELECT RAISE(ABORT, 'synthetic failure'); END");
            await Reject(() => service.ApplyAsync(rollback, "rollback.xlsx"), "Bolsa import: write failure rolls back removals and history");
            await c.ExecuteAsync("DROP TRIGGER RejectBolsaHistory");

            var templatePath = Environment.GetEnvironmentVariable("ACS_BOLSA_TEMPLATE");
            if (!string.IsNullOrEmpty(templatePath))
            {
                using var template = File.OpenRead(templatePath);
                var templateRows = new SpreadsheetReader().ReadWorksheetRows(template);
                check(templateRows[3][2] == "Nome" && templateRows[4][0].StartsWith("15 -"), "Bolsa import: supplied XLSX layout read by production reader");
                template.Position = 0;
                await Reject(async () => { await service.PrepareAsync(template); }, "Bolsa import: supplied anonymized model is not applied as real beneficiary data");
            }
        }
        finally { await c.CloseAsync(); }
    }

    private static string[] Family(string code) => [$"15 - Código Familiar:\n{code}", "16 - Endereço:\nNão importar"];
    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
    private sealed class ReadOnlyDatabase(SQLiteAsyncConnection connection) : IDatabaseService
    {
        public SQLiteAsyncConnection Connection => connection;
        public Task InitializeAsync() => Task.CompletedTask;
        public Task ClaimLegacyDataForUserAsync(int userId) => throw new NotSupportedException();
        public Task<User?> GetUserByUsernameAsync(string username) => throw new NotSupportedException();
        public Task<User?> GetUserByIdAsync(int id) => throw new NotSupportedException();
        public Task<int> InsertUserAsync(User user) => throw new NotSupportedException();
        public Task<int> UpdateUserAsync(User user) => throw new NotSupportedException();
    }
    private static string[] Person(string name, string date, string cns = "") => ["1 - NIS", "1.1 -" + cns, "2 - " + name, "3 -" + date];

    private static async Task MarkerAndNisTests(BolsaFamiliaImportService service, SQLiteAsyncConnection c,
        Patient older, Patient child, Patient homonym, Action<bool, string> check)
    {
        // Restore this synthetic fixture after exercising persistence so the existing
        // regression scenarios still start from their original state.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var original = await c.Table<PatientBolsaFamilia>().ToListAsync();
        var history = await c.Table<ImportHistory>().ToListAsync();
        string Nis(string seed)
        {
            var sum = seed.Zip(new[] { 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 }).Sum(p => (p.First - '0') * p.Second);
            var digit = 11 - sum % 11;
            return seed + (digit >= 10 ? 0 : digit);
        }
        var olderNis = Nis("1234567890");
        var childNis = Nis("2234567890");
        var homonymNis = Nis("3234567890");
        string[] WithNis(string name, string birth, string nis, string cns = "") => ["1 - " + nis, "1.1 - " + cns, "2 - " + name, "3 - " + birth];
        var content = new[] { Family("marked"), WithNis("MARIA ÁVILA(O)", "01/05/1960", olderNis),
            WithNis("Ana (O) (G)", "02/01/2000", childNis), Family("other"),
            WithNis("José(O)", "03/02/1980", homonymNis, "333333333333333") };
        using var input = Mhtml(HtmlMap(content));
        var marked = await service.PrepareAsync(input);
        check(marked.MatchedCount == 3 && marked.AmbiguousCount == 0 && marked.UnmatchedCount == 0,
            "Bolsa markers: (O), (G) and combined suffixes removed before name/birth and CNS disambiguation");
        check(marked.Benefits.Single(b => b.PatientId == child.Id).ResponsiblePatientId == older.Id &&
            marked.Benefits.Single(b => b.PatientId == older.Id).ResponsiblePatientId == older.Id,
            "Bolsa responsibility: previously skipped annotated oldest member becomes family's responsible");
        await service.ApplyAsync(marked, "markers-and-nis.xls");
        var stored = await c.Table<PatientBolsaFamilia>().Where(b => b.UserId == 1).ToListAsync();
        check(stored.Single(b => b.PatientId == older.Id).NisNumber == olderNis &&
            stored.Single(b => b.PatientId == child.Id).NisNumber == childNis &&
            stored.Single(b => b.PatientId == homonym.Id).NisNumber == homonymNis,
            "Bolsa NIS: inserts and updates each member's own valid NIS from MHTML");
        check(stored.Single(b => b.PatientId == child.Id).ResponsiblePatientId == older.Id &&
            stored.Single(b => b.PatientId == homonym.Id).ResponsiblePatientId == homonym.Id,
            "Bolsa responsibility: non-self link persists and other family stays independent");
        var updatedNis = Nis("4234567890");
        using var nisOnly = Workbook([Family("marked"), WithNis("Maria Avila(O)", "01/05/1960", olderNis),
            WithNis("Ana(G)", "02/01/2000", updatedNis), Family("other"), WithNis("José", "03/02/1980", homonymNis, "333333333333333")]);
        var nisPreview = await service.PrepareAsync(nisOnly);
        check(nisPreview.UpdatedCount == 1 && nisPreview.AddedCount == 0 && nisPreview.RemovedCount == 0,
            "Bolsa NIS: NIS-only change counted even when responsible is unchanged");
        await service.ApplyAsync(nisPreview, "nis-update.xlsx");
        check((await c.Table<PatientBolsaFamilia>().Where(b => b.PatientId == child.Id).FirstAsync()).NisNumber == updatedNis,
            "Bolsa NIS: NIS-only change is actually persisted");
        using var invalid = Workbook([Family("marked"), WithNis("Maria Avila", "01/05/1960", ""),
            WithNis("Ana", "02/01/2000", "11111111111"), Family("other"), WithNis("José", "03/02/1980", "", "333333333333333")]);
        var invalidPreview = await service.PrepareAsync(invalid);
        check(invalidPreview.Benefits.Single(b => b.PatientId == child.Id).NisNumber == updatedNis &&
            invalidPreview.Benefits.Single(b => b.PatientId == older.Id).NisNumber == olderNis && invalidPreview.Issues.Any(i => i.Contains("NIS inválido")),
            "Bolsa NIS: invalid or blank imported NIS preserves existing values and reports invalid input");
        using var conflict = Workbook([Family("a"), WithNis("Ana", "02/01/2000", childNis), WithNis("Ana(O)", "02/01/2000", updatedNis)]);
        var duplicate = await service.PrepareAsync(conflict);
        check(duplicate.DuplicateConflictCount == 1 && duplicate.IgnoredDuplicateRowCount == 2 &&
            duplicate.Benefits.Single(b => b.PatientId == child.Id).NisNumber == updatedNis,
            "Bolsa NIS: conflicting duplicate rows are skipped without arbitrarily choosing or overwriting a NIS");
        using var genuineMismatch = Workbook([Family("a"), WithNis("Jose Nome Divergente(O)", "03/02/1980", "", "333333333333333")]);
        var mismatch = await service.PrepareAsync(genuineMismatch);
        check(mismatch.MatchedCount == 1 && mismatch.CnsOnlyMatchedCount == 1 && mismatch.Benefits.Single().PatientId == homonym.Id,
            "Bolsa matching: different surname is identified independently by unique secondary CNS");
        await c.RunInTransactionAsync(conn =>
        {
            conn.Execute("DELETE FROM PatientBolsaFamilia");
            foreach (var benefit in original) conn.Insert(benefit);
            conn.Execute("DELETE FROM ImportHistory");
            foreach (var entry in history) conn.Insert(entry);
        });
    }

    private static async Task DuplicateConflictTests(string directory, Action<bool, string> check)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var c = new SQLiteAsyncConnection(Path.Combine(directory, "bolsa-duplicate-conflicts.db"));
        try
        {
            var db = new DatabaseService(c); await db.InitializeAsync();
            var context = new CurrentUserContext(); context.SetCurrentUser(1);
            var service = new BolsaFamiliaImportService(db, context, new SpreadsheetReader());
            var preserved = new Patient { UserId = 1, Name = "Beneficiário Anterior", BirthDate = new(1960, 1, 1), SusNumber = "111111111111111" };
            var valid = new Patient { UserId = 1, Name = "Beneficiário Válido", BirthDate = new(2000, 1, 1) };
            var skipped = new Patient { UserId = 1, Name = "Duplicata Nova", BirthDate = new(1980, 1, 1), SusNumber = "333333333333333" };
            var absent = new Patient { UserId = 1, Name = "Ausente", BirthDate = new(1970, 1, 1) };
            var foreign = new Patient { UserId = 2, Name = "Outro Perfil", BirthDate = new(1970, 1, 1) };
            foreach (var p in new[] { preserved, valid, skipped, absent, foreign }) await c.InsertAsync(p);
            var oldBenefit = new PatientBolsaFamilia { UserId = 1, PatientId = preserved.Id, ResponsiblePatientId = preserved.Id, NisNumber = "12345678900" };
            await c.InsertAsync(oldBenefit);
            await c.InsertAsync(new PatientBolsaFamilia { UserId = 1, PatientId = absent.Id, ResponsiblePatientId = absent.Id });
            await c.InsertAsync(new PatientBolsaFamilia { UserId = 2, PatientId = foreign.Id, ResponsiblePatientId = foreign.Id });
            string Nis(string seed)
            {
                var sum = seed.Zip(new[] { 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 }).Sum(p => (p.First - '0') * p.Second);
                var digit = 11 - sum % 11;
                return seed + (digit >= 10 ? 0 : digit);
            }
            var firstNis = Nis("2234567890");
            var secondNis = Nis("3234567890");
            var validNis = Nis("4234567890");
            string[] WithNis(string name, string date, string nis, string cns = "") => ["1 - " + nis, "1.1 - " + cns, "2 - " + name, "3 - " + date];
            var content = new[] { Family("A"), WithNis(preserved.Name, "01/01/1960", firstNis),
                WithNis(valid.Name, "01/01/2000", validNis), WithNis(preserved.Name, "01/01/1960", secondNis),
                Family("B"), WithNis("Nome de Casamento", "01/01/1960", firstNis, preserved.SusNumber),
                Family("C"), WithNis(skipped.Name, "01/01/1980", firstNis),
                Family("D"), WithNis("Outro Sobrenome", "01/01/1980", secondNis, skipped.SusNumber) };
            using var input = Workbook(content);
            var plan = await service.PrepareAsync(input);
            check(plan.DuplicateConflictCount == 2 && plan.IgnoredDuplicateRowCount == 5 && plan.MatchedCount == 1 &&
                plan.AddedCount == 1 && plan.RemovedCount == 1,
                "Bolsa duplicates: all conflicting occurrences skipped while valid beneficiary and true absence are processed");
            check(plan.Benefits.All(b => b.PatientId != skipped.Id) && plan.Benefits.Single(b => b.PatientId == valid.Id).ResponsiblePatientId == valid.Id,
                "Bolsa duplicates: no new benefit for unresolved duplicate and responsible chosen from valid family members");
            check(plan.DuplicateWarnings.Count == 2 && plan.Issues[0] == plan.DuplicateWarnings[0] &&
                plan.DuplicateWarnings.All(w => w.Contains(firstNis) && w.Contains(secondNis) && w.Contains("Linhas")),
                "Bolsa duplicates: prioritized warnings identify patient, source rows and conflicting NIS");
            // Reverse both NIS order and which family occurs first. No first/last row wins.
            using var reverse = Mhtml(HtmlMap(new[] { Family("B"), content[5], Family("A"), content[3], content[2], content[1],
                Family("D"), content[9], Family("C"), content[7] }));
            var reversePlan = await service.PrepareAsync(reverse);
            check(reversePlan.Summary == plan.Summary &&
                reversePlan.Benefits.Single(b => b.PatientId == preserved.Id).NisNumber == oldBenefit.NisNumber,
                "Bolsa duplicates: HTML/MHTML and reordered rows produce same non-blocking outcome");
            await service.ApplyAsync(plan, "official-duplicates.xlsx");
            var stored = await c.Table<PatientBolsaFamilia>().Where(b => b.UserId == 1).ToListAsync();
            var kept = stored.Single(b => b.PatientId == preserved.Id);
            check(kept.Id == oldBenefit.Id && kept.NisNumber == oldBenefit.NisNumber && kept.ResponsiblePatientId == oldBenefit.ResponsiblePatientId,
                "Bolsa duplicates: previous benefit, NIS, responsible and row identity remain intact");
            check(stored.Count == 2 && stored.Single(b => b.PatientId == valid.Id).NisNumber == validNis && stored.All(b => b.PatientId != absent.Id),
                "Bolsa duplicates: valid beneficiary commits despite conflicts; truly absent beneficiary loses benefit");
            var history = (await c.Table<ImportHistory>().Where(h => h.UserId == 1).ToListAsync()).Single();
            var report = JsonSerializer.Deserialize<PatientImportResultDto>(history.ReportJson)!;
            check(history.Status == "Concluído com pendências" && report.IgnoredCount == 5 && report.Entries.Count(e => e.Status == "Ignorado" && e.Reason.Contains("duplicata conflitante")) == 2 &&
                report.Entries.Any(e => e.Reason.Contains("Duplicatas conflitantes: 2 pacientes (5 linhas ignoradas)")),
                "Bolsa duplicates: completed history persists duplicate counts and diagnostics alongside successful changes");
            check(await c.Table<Patient>().CountAsync() == 5 && await c.Table<PatientBolsaFamilia>().Where(b => b.UserId == 2 && b.PatientId == foreign.Id).CountAsync() == 1,
                "Bolsa duplicates: other profile and registered patient data stay intact");
            using var repeat = Workbook(content);
            var repeatPlan = await service.PrepareAsync(repeat);
            check(repeatPlan.AddedCount == 0 && repeatPlan.UpdatedCount == 0 && repeatPlan.RemovedCount == 0 && repeatPlan.DuplicateConflictCount == 2,
                "Bolsa duplicates: repeated official file remains importable and keeps warning without modifying protected records");
            using var identical = Workbook([Family("A"), WithNis(valid.Name, "01/01/2000", validNis), WithNis(valid.Name, "01/01/2000", validNis)]);
            var identicalPlan = await service.PrepareAsync(identical);
            check(identicalPlan.MatchedCount == 1 && identicalPlan.DuplicateConflictCount == 0,
                "Bolsa duplicates: identical repeated NIS is deduplicated normally");
        }
        finally { await c.CloseAsync(); }
    }

    private static async Task DualIdentityTests(string directory, Action<bool, string> check)
    {
        var c = new SQLiteAsyncConnection(Path.Combine(directory, "bolsa-dual-identity.db"));
        try
        {
            var db = new DatabaseService(c); await db.InitializeAsync();
            var context = new CurrentUserContext(); context.SetCurrentUser(1);
            var service = new BolsaFamiliaImportService(db, context, new SpreadsheetReader());
            var first = new Patient { UserId = 1, Name = "Maria Solteira", BirthDate = new(1970, 1, 1), SusNumber = "111111111111111" };
            var second = new Patient { UserId = 1, Name = "Ana Silva", BirthDate = new(2000, 1, 1), SusNumber = "222222222222222; 666666666666666" };
            var homonym = new Patient { UserId = 1, Name = first.Name, BirthDate = first.BirthDate, SusNumber = "333333333333333" };
            var foreign = new Patient { UserId = 2, Name = "Outro Perfil", BirthDate = new(1980, 1, 1), SusNumber = "444444444444444" };
            foreach (var patient in new[] { first, second, homonym, foreign }) await c.InsertAsync(patient);
            await c.InsertAsync(new PatientSusNumber { UserId = 1, PatientId = first.Id, Number = "555555555555555" });
            foreach (var patient in new[] { first, second })
                await c.InsertAsync(new PatientBolsaFamilia { UserId = 1, PatientId = patient.Id, ResponsiblePatientId = patient.Id });
            async Task<BolsaFamiliaImportPreviewDto> Plan(params string[][] people)
            {
                using var input = Workbook(new[] { Family("same") }.Concat(people));
                return await service.PrepareAsync(input);
            }
            var married = await Plan(Person("Maria Casada", "01/01/1970", "111.111.111.111.111"));
            check(married.MatchedCount == 1 && married.CnsOnlyMatchedCount == 1 && married.Benefits.Single().PatientId == first.Id,
                "Bolsa dual identity: unique primary CNS identifies married surname without matching name");
            var additional = await Plan(Person("Maria Casada", "01/01/1971", "555555555555555"), Person("Ana Silva", "01/01/2000"));
            check(additional.MatchedCount == 2 && additional.CnsOnlyMatchedCount == 1 && additional.Benefits.Single(b => b.PatientId == second.Id).ResponsiblePatientId == first.Id,
                "Bolsa dual identity: additional CNS works independently of name and birth; recovered oldest member becomes responsible");
            await service.ApplyAsync(additional, "dual-identity.xlsx");
            var unchanged = await c.Table<Patient>().Where(p => p.Id == first.Id).FirstAsync();
            check(unchanged.Name == first.Name && unchanged.BirthDate == first.BirthDate &&
                (await c.Table<PatientBolsaFamilia>().Where(b => b.PatientId == second.Id).FirstAsync()).ResponsiblePatientId == first.Id,
                "Bolsa dual identity: benefit links persist without changing registered name or birth");
            var legacy = await Plan(Person("Ana Casada", "01/01/2000", "666666666666666"));
            check(legacy.MatchedCount == 1 && legacy.Benefits.Single().PatientId == second.Id,
                "Bolsa dual identity: legacy additional CNS searched across all patients");
            var nameOnly = await Plan(Person("Ana Silva", "01/01/2000", "999999999999999"));
            check(nameOnly.MatchedCount == 1 && nameOnly.CnsOnlyMatchedCount == 0,
                "Bolsa dual identity: unique name and birth remain sufficient when CNS is not found");
            var consistent = await Plan(Person(first.Name, "01/01/1970", "333333333333333"));
            check(consistent.MatchedCount == 1 && consistent.Benefits.Single().PatientId == homonym.Id,
                "Bolsa dual identity: CNS still disambiguates homonyms with equal birth");
            var conflict = await Plan(Person(second.Name, "01/01/2000", "111111111111111"));
            check(conflict.MatchedCount == 0 && conflict.AmbiguousCount == 1 && conflict.Issues.Any(i => i.Contains("conflito")) &&
                conflict.Benefits.Select(b => b.PatientId).Order().SequenceEqual(new[] { first.Id, second.Id }.Order()),
                "Bolsa dual identity: conflicting strategies preserve existing benefits of both patients");
            await service.ApplyAsync(conflict, "conflict.xlsx");
            check(await c.Table<PatientBolsaFamilia>().CountAsync() == 2,
                "Bolsa dual identity: applying unresolved conflict does not delete involved beneficiaries");
            await c.InsertAsync(new PatientSusNumber { UserId = 1, PatientId = homonym.Id, Number = "111111111111111" });
            var shared = await Plan(Person("Nome Divergente", "01/01/1970", "111111111111111"));
            check(shared.MatchedCount == 0 && shared.AmbiguousCount == 1 && shared.Benefits.Any(b => b.PatientId == first.Id),
                "Bolsa dual identity: shared CNS does not arbitrarily select a patient with divergent surname");
            await c.InsertAsync(new PatientSusNumber { UserId = 1, PatientId = first.Id, Number = "666666666666666" });
            var intersection = await Plan(Person(second.Name, "01/01/2000", "666666666666666"));
            check(intersection.MatchedCount == 1 && intersection.Benefits.Single().PatientId == second.Id,
                "Bolsa dual identity: unique intersection resolves duplicated CNS using name and birth");
            var isolated = await Plan(Person("Outro Nome", "01/01/1980", "444444444444444"));
            check(isolated.MatchedCount == 0 && isolated.UnmatchedCount == 1,
                "Bolsa dual identity: CNS search never crosses profile boundaries");
        }
        finally { await c.CloseAsync(); }
    }

    private static string HtmlMap(IEnumerable<string[]> data)
    {
        static string Text(string text) => WebUtility.HtmlEncode(text).Replace("\n", "<br>");
        var html = new StringBuilder("<html><head><meta charset='windows-1252'></head><body><table>");
        html.Append("<tr><td colspan=8>Mapa</td><td colspan=7></td></tr><tr><td colspan=15></td></tr>");
        html.Append("<tr><td>1</td><td>1.1</td><td>2</td><td>3</td></tr><tr><td>NIS</td><td>CNS</td><td>Nome</td><td>Data de nascimento</td></tr>");
        foreach (var row in data)
        {
            html.Append("<tr>");
            foreach (var (text, index) in row.Select((text, index) => (text, index)))
                html.Append(row[0].StartsWith("15 -") && index == 1 ? "<td colspan=4>" : "<td>").Append(Text(text)).Append("</td>");
            html.Append("</tr>");
        }
        return html.Append("</table></body></html>").ToString();
    }

    private static MemoryStream Mhtml(string html)
    {
        using var message = new MimeMessage();
        var parts = new Multipart("related");
        void Add(string name, string text)
        {
            var part = new TextPart("html") { ContentLocation = new Uri("file:///export/" + name), ContentTransferEncoding = ContentEncoding.QuotedPrintable };
            part.SetText(Encoding.GetEncoding(1252), text);
            parts.Add(part);
        }
        Add("book.htm", "<html><frameset><frame name='frSheet' src='sheet001.htm'></frameset></html>");
        Add("tabs.htm", "<html><table><tr><td>Planilha1</td></tr></table></html>");
        Add("sheet001.htm", html);
        Add("sheet002.htm", "<html><table><tr><td>Outra</td></tr><tr><td>Aba</td></tr></table></html>");
        message.Body = parts;
        var stream = new MemoryStream();
        message.WriteTo(stream);
        stream.Position = 0;
        return stream;
    }

    // Minimal XLSX fixture exercises the same ZIP/XML reader as the application.
    private static MemoryStream Workbook(IEnumerable<string[]> content)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = new[] { new[] { "Mapa" }, ["NIS", "CNS", "Nome", "Data de nascimento "] }.Concat(content).ToArray();
        var document = new XDocument(new XElement(ns + "worksheet", new XElement(ns + "sheetData",
            rows.Select((row, i) => new XElement(ns + "row", new XAttribute("r", i + 1),
                row.Select((value, col) => new XElement(ns + "c", new XAttribute("r", $"{(char)('A' + col)}{i + 1}"), new XAttribute("t", "inlineStr"),
                    new XElement(ns + "is", new XElement(ns + "t", value)))))))));
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open()) document.Save(output);
        stream.Position = 0;
        return stream;
    }
}
