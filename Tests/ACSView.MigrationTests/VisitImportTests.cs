using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using ACS_View.Application.DTOs;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Entities.Health;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Services;
using ACS_View.Infrastructure.Data.SQLite;
using ACS_View.UseCases.Services;
using SQLite;

internal static class VisitImportTests
{
    public static async Task Run(string directory, Action<bool, string> check)
    {
        var connection = new SQLiteAsyncConnection(Path.Combine(directory, "visit-import.db"));
        try
        {
            var db = new DatabaseService(connection);
            await db.InitializeAsync();
            var context = new CurrentUserContext();
            context.SetCurrentUser(1);
            var service = new VisitImportService(db, context);
            var visits = new VisitsService(db, context);
            var today = DateTime.Today;
            var start = VisitHistoryPeriod.Start(today);
            var birth = new DateTime(1980, 4, 14);
            const string cns = "123456789012345";
            var person = new Patient { UserId = 1, Name = "Mária Silva", BirthDate = birth, SusNumber = cns };
            var other = new Patient { UserId = 2, Name = person.Name, BirthDate = birth, SusNumber = cns };
            await connection.InsertAsync(person);
            await connection.InsertAsync(other);
            await connection.InsertAsync(new PatientConditions { UserId = 1, PatientId = person.Id, Description = "Hipertensão arterial" });
            await connection.InsertAsync(new PatientConditions { UserId = 1, PatientId = person.Id, Description = HealthConditionCatalog.Diabetes });
            var batch = new VisitBatch { UserId = 1, VisitDate = today };
            await connection.InsertAsync(batch);
            await connection.InsertAsync(new Visits { UserId = 1, PatientId = person.Id, VisitDate = today, Date = today, Status = "Completed", BatchId = batch.Id });
            await connection.InsertAsync(new Visits { UserId = 1, PatientId = person.Id, VisitDate = today, Date = today, Status = "Absent" });
            await connection.InsertAsync(new Visits { UserId = 2, PatientId = other.Id, VisitDate = today, Date = today, Status = "Completed" });
            await connection.InsertAsync(new MonthlySnapshot { UserId = 1, Year = today.Year, Month = today.Month, Status = SnapshotStatus.Closed });

            using var workbook = Workbook(
                [ " TOTAL DE VISITAS ", "Paciente", "DATA DO ATENDIMENTO", "Desfecho", "CNS", "DATA NASCIMENTO", "Sexo", "Endereço" ],
                [ 2, "Maria Silva", today.ToOADate(), "Visita Realizada", 123456789012345L, birth.ToOADate(), "F", "" ],
                [ 1, "Mária Silva", Date(today), "Realizada", "12345678901", Date(birth), "F", "" ],
                [ 2, "Maria Silva", Date(today), "Ausente", cns, Date(birth), "F", "" ],
                [ 1, "Maria Silva", Date(today), "Recusada", cns, Date(birth), "F", "" ],
                [ 1, "Pessoa Nova", Date(start), "Realizada", "", Date(birth), "F", "Rua A" ],
                [ 1, "Pessoa Nova", Date(today), "Realizada", "123456789012346", Date(birth), "F", "Rua A" ],
                [ 1, "Pessoa Nova", Date(today), "Realizada", "123456789012346", Date(birth), "F", "Rua A" ],
                [ 1, "Pessoa Antiga", Date(start.AddDays(-1)), "Realizada", "", Date(birth), "", "" ],
                [ 1, "Futuro", Date(today.AddDays(1)), "Realizada", "", Date(birth), "", "" ],
                [ 1, "Data inválida", "31/02/2026", "Realizada", "", Date(birth), "", "" ],
                [ 0, "Zero", Date(today), "Realizada", "", Date(birth), "", "" ],
                [ 1.5, "Fração", Date(today), "Realizada", "", Date(birth), "", "" ],
                [ 1001, "Limite", Date(today), "Realizada", "", Date(birth), "", "" ],
                [ -1, "Negativo", Date(today), "Realizada", "", Date(birth), "", "" ],
                [ "inválido", "Texto", Date(today), "Realizada", "", Date(birth), "", "" ],
                [ "", "Nulo", Date(today), "Realizada", "", Date(birth), "", "" ],
                [ 1950, "", "Total", "", "", "", "", "" ],
                [ "", "", "Filtros aplicados:\nPeríodo selecionado", "", "", "", "", "" ]);

            var file = await service.ReadAsync(workbook, "histórico.xlsx", default);
            var preview = await service.EvaluateAsync(file, new Dictionary<int,int>(), false, default);
            check(preview.Report is { Rows: 16, Added: 7, Existing: 2, NewPatients: 0, ExternalVisits: 3, OutsidePeriod: 1, Inconsistent: 8, RepeatedRows: 1 }, "Visit import: preview reconciles outcomes and validates quantities and dates");
            var batchLinks = preview.UnmatchedVisits.ToDictionary(issue => issue.Line, _ => person.Id);
            var linkedPreview = await service.EvaluateAsync(file, batchLinks, false, default);
            check(batchLinks.Count == 3 && linkedPreview.UnmatchedVisits.Count == 0 &&
                linkedPreview.Report.ExternalVisits == 0 && linkedPreview.Report.AddedForExisting == 7,
                "Visit import: multiple source rows can be linked to a single existing patient");
            check(preview.Report.ClosedMonths.Length == 1, "Visit import: closed month identified");
            check(await connection.Table<Visits>().CountAsync() == 3 && await connection.Table<ImportHistory>().CountAsync() == 0,
                "Visit import: preview creates nothing");

            await connection.ExecuteAsync("CREATE TRIGGER RejectImport BEFORE INSERT ON Visits WHEN NEW.Source='Imported' BEGIN SELECT RAISE(ABORT,'synthetic'); END");
            try
            {
                await service.EvaluateAsync(file, new Dictionary<int,int>(), true, default);
                check(false, "Visit import: synthetic insertion failure expected");
            }
            catch (SQLiteException)
            {
                check(await connection.Table<Patient>().CountAsync() == 2 && await connection.Table<ImportHistory>().CountAsync() == 0 &&
                    await connection.Table<Visits>().CountAsync() == 3, "Visit import: transaction rolls patient and history back");
            }
            await connection.ExecuteAsync("DROP TRIGGER RejectImport");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                await service.EvaluateAsync(file, new Dictionary<int,int>(), true, cancelled.Token);
                check(false, "Visit import: cancellation expected");
            }
            catch (OperationCanceledException)
            {
                check(await connection.Table<ImportHistory>().CountAsync() == 0, "Visit import: cancellation writes no audit");
            }

            var concurrent = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => service.EvaluateAsync(file, new Dictionary<int,int>(), true, default)));
            check(concurrent.Select(item => item.Report.Added).Order().SequenceEqual([0, 7]), "Visit import: concurrent reimport adds only missing visits");
            var stored = await visits.GetAllVisitsAsync();
            var history = await connection.Table<ImportHistory>().Where(h => h.UserId == 1).ToListAsync();
            check(stored.Count == 9 && stored.Count(v => v.PatientId == person.Id && v.Status == "Completed") == 3 &&
                stored.Count(v => v.PatientId == person.Id && v.Status == "Absent") == 2 &&
                stored.Count(v => v.PatientId == person.Id && v.Status == "Refused") == 1, "Visit import: required 3/2/1 example");
            check(stored.Where(v => v.Source == "Imported").All(v => v.VisitDate.TimeOfDay == TimeSpan.Zero &&
                history.Any(h => h.Id == v.ImportHistoryId && h.ImportType == "Visits")), "Visit import: source traceability and date-only storage");
            var externalRows = stored.Where(v => v.PatientId == 0).ToArray();
            check(await connection.Table<Patient>().CountAsync(p => p.UserId == 1) == 1 &&
                externalRows.Length == 3 && externalRows.All(v => v.TerritoryAtVisit == PatientTerritoryStatus.OutOfArea &&
                    v.ExternalIdentityKey != null && v.ExternalName == "Pessoa Nova" && v.Address == null) &&
                externalRows.Select(v => v.ExternalIdentityKey).Distinct().Count() == 1,
                "Visit import: external visits are recorded without creating a patient");
            await connection.ExecuteAsync("UPDATE Visits SET ExternalName=NULL WHERE UserId=1 AND PatientId=0");
            var nameRestored = await service.EvaluateAsync(file, new Dictionary<int,int>(), true, default);
            check(nameRestored.Report.Added == 0 && (await visits.GetAllVisitsAsync()).Count(v => v.PatientId == 0 &&
                v.ExternalName == "Pessoa Nova") == 3, "Visit import: reimport fills old external names without duplicating visits");
            var overview = await visits.GetMonthlyOverviewAsync(today);
            check(overview.CareLines.GetValueOrDefault("Hypertension") == 2 && overview.CareLines.GetValueOrDefault("Diabetes") == 2,
                "Visit import: both chronic lines counted for completed imported visits");
            check(await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM VisitCareLine l JOIN Visits v ON v.Id=l.VisitId WHERE v.PatientId=0") == 0,
                "Visit import: unknown health has no inferred conditions");
            var summary = await visits.GetPatientVisitSummaryAsync(person.Id, today);
            check(summary.LastCompletedVisit?.Date == today && (await visits.GetVisitSuggestionsAsync(today)).All(s => s.PatientId == person.Id),
                "Visit import: imported evidence in patient history and unconfirmed patient excluded from suggestions");
            check(overview.TotalVisits == 6 && overview.VisitsBySex.Values.Sum() == 6,
                "Visit import: external imports stay out of general and demographic metrics");
            check(await connection.Table<MonthlyVisitSnapshot>().CountAsync() == 0, "Visit import: closed monthly snapshot untouched");

            foreach (var (reported, status, expected) in new[]
            {
                (1, VisitStatus.Completed, 0), (3, VisitStatus.Completed, 0),
                (1, VisitStatus.Refused, 0), (3, VisitStatus.Refused, 2), (5, VisitStatus.Absent, 3)
            })
            {
                var quantityFile = file with { Rows = [new(2, today, status, reported, person.Name, cns, birth, "", "")] };
                check((await service.EvaluateAsync(quantityFile, new Dictionary<int,int>(), false, default)).Report.Added == expected,
                    $"Visit import: quantity table ({reported} reported, {status}, {expected} missing)");
            }

            var overlap = file with { Rows = [new(2, today, VisitStatus.Completed, 1, person.Name, cns, birth, "", "")] };
            check((await service.EvaluateAsync(overlap, new Dictionary<int,int>(), true, default)).Report.Added == 0 &&
                (await visits.GetAllVisitsAsync()).Count == 9, "Visit import: lower overlapping quantity leaves excess untouched");

            var identityConflict = file with { Rows = [new(2, today, VisitStatus.Completed, 1, person.Name, "123456789012347", birth, "", "")] };
            var conflictPreview = await service.EvaluateAsync(identityConflict, new Dictionary<int,int>(), false, default);
            check(conflictPreview.Issues.Any(i => i.Candidates?.SequenceEqual([person.Id]) == true), "Visit import: conflicting CNS requires review");
            check((await service.EvaluateAsync(identityConflict, new Dictionary<int,int> { [2] = person.Id }, false, default)).Report.Existing == 1,
                "Visit import: explicit resolution reuses patient");

            var external = new Patient { Name = "Pessoa externa", BirthDate = birth, Sexo = "Masculino" };
            var externalId = await service.CreateExternalPatientAsync(external, 1, file.Session);
            await connection.InsertAsync(new PatientConditions { UserId = 1, PatientId = externalId, Description = HealthConditionCatalog.Diabetes });
            await service.RegisterExternalAsync(externalId, today, VisitStatus.Completed, "teste", 1, file.Session);
            check((await visits.GetAllVisitsAsync()).Any(v => v.PatientId == externalId && v.Source == "Manual" && v.Notes == "teste") &&
                (await visits.GetMonthlyOverviewAsync(today)).CareLines.GetValueOrDefault("Diabetes") == 3,
                "Visit import: external visits contribute known health and productivity");

            var patients = new PatientService(new SQLitePatientRepository(db, context));
            var houses = new HouseService(new SQLiteHouseRepository(db, context));
            var family = new FamilyService(db, context);
            var importer = new PatientImportService(patients, new OfflineCep(), new SQLiteConditionsRepository(db, context),
                new SQLitePatientBolsaFamiliaRepository(db, context), new RowsReader { Rows =
                [
                    ["Nome", "Data de nascimento", "CNS", "Diabetes"],
                    ["Pessoa externa", Date(birth), "", ""]
                ] }, new PatientFamilyLinkResolver(patients, houses, family),
                new ImportHistoryService(db, context), new PregnancyService(db, context));
            using var cadastralInput = new MemoryStream();
            var promoted = await importer.ImportAsync(cadastralInput, new PatientImportColumnMapDto());
            check(promoted.IdentifiedPatientIds.Contains(externalId) &&
                (await connection.FindAsync<Patient>(externalId)).TerritoryStatus == PatientTerritoryStatus.InArea &&
                await connection.Table<PatientConditions>().CountAsync(c => c.PatientId == externalId) == 1 &&
                (await visits.GetAllVisitsAsync()).Any(v => v.PatientId == externalId),
                "Visit import: subsequent cadastral import promotes the same patient and preserves health and visits");
            check((await visits.GetMonthlyOverviewAsync(today)).VisitsBySex.Values.Sum() == 7,
                "Visit import: demographic visit counts include all outcomes and territorial classifications");

            var groups = await visits.GetVisitRecordGroupsAsync(today, null);
            check(groups.SelectMany(g => g.Visits).Count(v => v.PatientId == 0 && v.PatientName == "Pessoa Nova" && v.OriginLabel.Contains("Fora de área")) == 2,
                "Visit import: visits without a patient appear separately in monthly history");
            check(groups.SelectMany(g => g.Visits).Any(v => v.PatientId == externalId && v.OriginLabel == "Fora de área"),
                "Visit import: historical external label survives territorial promotion");

            var homonym = new Patient { UserId = 1, Name = person.Name, BirthDate = birth };
            await connection.InsertAsync(homonym);
            var homonymFile = file with { Rows = [new(2, today, VisitStatus.Refused, 1, person.Name, "", birth, "", "")] };
            check((await service.EvaluateAsync(homonymFile, new Dictionary<int,int>(), false, default)).Issues.Any(i => i.Candidates?.Count == 2),
                "Visit import: homonym and shared birth require review");
            check(VisitImportService.ParseCns("123.456.789-012345") == cns &&
                  VisitImportService.ParseCns("1.23456789012345E+14") == cns,
                "Visit import: formatted and exact scientific notation preserve the 15 CNS digits");

            var pregnancy = new PatientPregnancy { LastMenstrualPeriod = today.AddDays(-120), EndedAt = today.AddDays(-5),
                Status = PregnancyStatus.Ended, EndType = PregnancyEndType.Birth };
            check(VisitsService.ResolveCareLines(person, today.AddDays(-10), true, [], [pregnancy], false).Contains(VisitCareLineType.Pregnancy) &&
                  VisitsService.ResolveCareLines(person, today, true, [], [pregnancy], false).Contains(VisitCareLineType.Postpartum) &&
                  VisitsService.ResolveCareLines(person, today.AddDays(-130), true, [], [pregnancy], false).Contains(VisitCareLineType.NoVulnerability),
                "Visit import: historical pregnancy and postpartum use the visit date");

            context.SetCurrentUser(2);
            try
            {
                await service.EvaluateAsync(file, new Dictionary<int,int>(), true, default);
                check(false, "Visit import: profile switch must reject stale preview");
            }
            catch (InvalidOperationException)
            {
                check((await visits.GetAllVisitsAsync()).Count == 1, "Visit import: stale preview cannot write to another profile");
            }
            check(VisitHistoryPeriod.Start(new DateTime(2024, 2, 29)) == new DateTime(2023, 2, 28),
                "Visit import: leap-year cutoff uses a civil year");
        }
        finally { await connection.CloseAsync(); }
    }

    private static string Date(DateTime value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static MemoryStream Workbook(params object[][] cells)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }

            Add("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Add("_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Add("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                <sheets><sheet name="Visitas" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Add("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = cells.Select((row, i) => new XElement(ns + "row", new XAttribute("r", i + 1),
                row.Select((value, j) => new XElement(ns + "c", new XAttribute("r", $"{(char)('A' + j)}{i + 1}"),
                    value is string text
                        ? new object[] { new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", text)) }
                        : new object[] { new XElement(ns + "v", Convert.ToString(value, CultureInfo.InvariantCulture)) }))));
            Add("xl/worksheets/sheet1.xml", new XElement(ns + "worksheet", new XElement(ns + "sheetData", rows)).ToString());
        }
        stream.Position = 0;
        return stream;
    }
}
