using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Entities.Health;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Data.Migrations;
using SQLite;

namespace ACS_View.UseCases.Services;

public sealed class VisitImportService(IDatabaseService database, ICurrentUserContext user)
{
    private const int MaxVisits = 100_000;
    private const int MaxPerRow = 1_000;
    private static readonly string[] Headers = ["data do atendimento", "cns", "paciente", "data de nascimento", "sexo", "desfecho", "endereco", "total de visitas"];

    internal Task<VisitImportFile> ReadAsync(Stream stream, string name, CancellationToken ct)
    {
        var owner = user.RequireCurrentUserId();
        var session = DataChangeTracker.SessionVersion;
        return Task.Run(() => Parse(stream, name, owner, session, ct), ct);
    }

    private VisitImportFile Parse(Stream stream, string name, int owner, int session, CancellationToken ct)
    {
        var started = DateTimeOffset.Now.ToString("O");
        var (sheet, uses1904DateSystem) = SpreadsheetReader.ReadBoundedXlsxRows(stream, ct);
        var header = sheet.FindIndex(row => row.Select(NormalizeColumn).Count(Headers.Contains) >= 2);
        if (header < 0) throw new InvalidDataException("Cabeçalhos de visitas não encontrados na primeira aba.");
        var map = Headers.Select(key => sheet[header].FindIndex(value => NormalizeColumn(value) == key)).ToArray();
        var missing = new[] { 0, 2, 5, 7 }.Where(index => map[index] < 0).Select(index => Headers[index]).ToArray();
        if (missing.Length > 0 || (map[1] < 0 && map[3] < 0))
            throw new InvalidDataException($"Cabeçalhos obrigatórios ausentes: {string.Join(", ", missing.Concat(map[1] < 0 && map[3] < 0 ? ["CNS ou data de nascimento"] : Array.Empty<string>()))}.");
        var rows = new List<VisitImportRow>();
        var issues = new List<VisitImportIssue>();
        var fingerprints = new HashSet<string>();
        var repeated = new List<int>();
        var count = 0;
        var represented = 0;
        for (var index = header + 1; index < sheet.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var cells = sheet[index];
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            string Cell(int column) => map[column] >= 0 && map[column] < cells.Count ? cells[map[column]].Trim() : "";
            var dateText = Header(Cell(0));
            if ((dateText is "total" or "total geral" ||
                 dateText.StartsWith("filtros aplicados:", StringComparison.Ordinal)) &&
                Cell(1).Length == 0 && Cell(2).Length == 0 && Cell(5).Length == 0)
                continue;
            count++;
            var line = index + 1;
            var date = ParseDate(Cell(0), uses1904DateSystem);
            var birth = ParseDate(Cell(3), uses1904DateSystem);
            var cns = ParseCns(Cell(1));
            var outcome = Header(Cell(5)) switch
            {
                "realizada" or "visita realizada" => VisitStatus.Completed,
                "ausente" or "visita ausente" => VisitStatus.Absent,
                "recusada" or "visita recusada" => VisitStatus.Refused,
                _ => VisitStatus.NoVisit
            };
            if (!decimal.TryParse(Cell(7), NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var amount) || amount < 1 || amount > MaxPerRow || amount != decimal.Truncate(amount))
            {
                issues.Add(new(line, $"Total de visitas inválido. Informe um inteiro entre 1 e {MaxPerRow}."));
                continue;
            }
            represented += (int)amount;
            if (represented > MaxVisits) throw new InvalidDataException($"A planilha ultrapassa {MaxVisits:N0} visitas. Divida o arquivo em períodos menores.");
            if (date == null || outcome == VisitStatus.NoVisit ||
                Cell(3).Length > 0 && (birth == null || birth > date || birth.Value.Year < 1900))
            {
                issues.Add(new(line, "Data, nascimento ou desfecho inválido."));
                continue;
            }
            if (!fingerprints.Add(JsonSerializer.Serialize(cells))) repeated.Add(line);
            var sex = Header(Cell(4)) switch
            {
                "f" or "feminino" => "Feminino",
                "m" or "masculino" => "Masculino",
                _ => "Indeterminado"
            };
            rows.Add(new(line, date.Value, outcome, (int)amount, Cell(2), cns, birth, sex, Cell(6)));
        }
        return new(Path.GetFileName(name), started, owner, session, count, represented, rows, issues, repeated.ToArray());
    }

    private static string Header(string value) => SearchTextNormalizer.Normalize(value).ToLowerInvariant();
    private static string NormalizeColumn(string value) => Header(value) switch
    {
        "data nascimento" => "data de nascimento",
        var header => header
    };

    internal static string IdentityName(string? value) => SearchTextNormalizer.Normalize(value);
    internal static string ParseCns(string value)
    {
        value = value.Trim();
        if (Regex.IsMatch(value, @"^[0-9 .-]+$"))
        {
            var digits = Regex.Replace(value, @"[^0-9]", "");
            if (digits.Length == 15) return digits;
        }
        var exponentIndex = value.IndexOfAny(['E', 'e']);
        if (exponentIndex >= 0 && value[..exponentIndex].Count(char.IsAsciiDigit) < 15) return "";
        if (Regex.IsMatch(value, @"^[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?$") &&
            decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            number is >= 100000000000000m and <= 999999999999999m && number == decimal.Truncate(number))
            return number.ToString("0", CultureInfo.InvariantCulture);
        return "";
    }

    private static DateTime? ParseDate(string value, bool uses1904DateSystem)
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

    internal async Task<VisitImportPreview> EvaluateAsync(VisitImportFile file, IReadOnlyDictionary<int, int> resolutions,
        bool persist, CancellationToken ct)
    {
        await database.InitializeAsync();
        VisitImportPreview? result = null;
        var namesUpdated = false;
        await database.Connection.RunInTransactionAsync(c => result = Evaluate(c, file, resolutions, persist, ct, out namesUpdated));
        if (persist && (result!.Report.Added > 0 || namesUpdated))
        {
            DataChangeTracker.MarkVisitsChanged();
        }
        return result!;
    }

    private void CheckSession(VisitImportFile file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireSession(file.Owner, file.Session);
    }

    private VisitImportPreview Evaluate(SQLiteConnection c, VisitImportFile file, IReadOnlyDictionary<int, int> resolutions,
        bool persist, CancellationToken ct, out bool namesUpdated)
    {
        namesUpdated = false;
        CheckSession(file, ct);
        var owner = file.Owner;
        var today = DateTime.Today;
        var cutoff = VisitHistoryPeriod.Start(today);
        var patients = LoadPatients(c, owner);
        var byId = patients.ToDictionary(p => p.Id);
        var byCns = patients.SelectMany(p => p.SusNumbers.Select(n => (n, p))).ToLookup(x => x.n, x => x.p);
        var byIdentity = patients.Where(p => p.BirthDate != default).ToLookup(p => (IdentityName(p.Name), p.BirthDate.Date));
        var issues = file.Issues.ToList();
        var unmatched = new List<VisitImportIssue>();
        var eligible = file.Rows.Where(r => r.Date >= cutoff && r.Date <= today).ToArray();
        var sourceCns = eligible.Where(r => r.Cns != "" && r.Birth.HasValue && r.Name.Length > 0)
            .ToLookup(r => r.Cns, r => (IdentityName(r.Name), r.Birth!.Value));
        var sourceIdentity = eligible.Where(r => r.Birth.HasValue && r.Cns != "")
            .ToLookup(r => (IdentityName(r.Name), r.Birth!.Value), r => r.Cns);
        var outside = file.Rows.Count(r => r.Date < cutoff);
        issues.AddRange(file.Rows.Where(r => r.Date > today).Select(r => new VisitImportIssue(r.Line, "Data futura.")));

        var groups = new Dictionary<(Patient? Patient, string? ExternalKey, DateTime Date, VisitStatus Outcome), (int Quantity, string Address, string? ExternalName)>();
        foreach (var row in eligible)
        {
            ct.ThrowIfCancellationRequested();
            var name = IdentityName(row.Name);
            var identity = (name, row.Birth.GetValueOrDefault());
            var identityMatches = byIdentity[identity];
            var sourceNumbers = sourceIdentity[identity].Distinct().ToArray();
            var cns = row.Cns == "" && sourceNumbers.Length == 1 ? sourceNumbers[0] : row.Cns;
            var candidates = byCns[cns].Concat(identityMatches).DistinctBy(p => p.Id).ToArray();
            var conflict = candidates.Length > 1 || sourceNumbers.Length > 1 ||
                sourceCns[cns].Distinct().Skip(1).Any();
            var patient = candidates.Length == 1 ? candidates[0] : null;
            if (patient != null)
                conflict |= (cns != "" && patient.SusNumbers.Count > 0 && !patient.SusNumbers.Contains(cns)) ||
                    (row.Birth.HasValue && patient.BirthDate != default && patient.BirthDate.Date != row.Birth) ||
                    (name.Length > 0 && IdentityName(patient.Name) != name);
            if (resolutions.TryGetValue(row.Line, out var selected))
            {
                if (!byId.TryGetValue(selected, out patient))
                {
                    issues.Add(new(row.Line, "O cadastro selecionado para revisão deixou de estar disponível.", []));
                    continue;
                }
            }
            else if (conflict || (patient == null && cns.Length == 0 && (name.Length == 0 || !row.Birth.HasValue)))
            {
                issues.Add(new(row.Line, $"{row.Name} · {row.Date:dd/MM/yyyy} · Identidade divergente ou insuficiente. Selecione um cadastro para revisar.", candidates.Select(p => p.Id).ToArray()));
                continue;
            }

            string? externalKey = null;
            if (patient == null || patient.IsNonTerritorial)
            {
                var registeredCns = patient?.PrimarySusNumber;
                var identityCns = string.IsNullOrEmpty(registeredCns) ? cns : registeredCns;
                var evidence = identityCns.Length > 0
                    ? $"CNS:{identityCns}"
                    : FormattableString.Invariant($"Nascimento:{patient?.BirthDate.Date ?? identity.Item2:yyyy-MM-dd}|{IdentityName(patient?.Name ?? name)}");
                externalKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidence)));
            }
            if (patient == null)
                unmatched.Add(new(row.Line, $"{row.Name} · {row.Date:dd/MM/yyyy} · {VisitsService.GetStatusLabel(row.Outcome.ToString())} · Externa sem vínculo", []));
            var group = (patient, externalKey, row.Date, row.Outcome);
            var previous = groups.GetValueOrDefault(group);
            var externalName = externalKey != null && !string.IsNullOrWhiteSpace(row.Name) ? row.Name.Trim() : null;
            groups[group] = (previous.Quantity + row.Quantity,
                string.IsNullOrWhiteSpace(previous.Address) ? row.Address : previous.Address,
                previous.ExternalName ?? externalName);
        }

        var existing = c.Query<Visits>("SELECT PatientId,ExternalIdentityKey,VisitDate,Status FROM Visits WHERE UserId=? AND (PatientId>0 OR ExternalIdentityKey IS NOT NULL) AND VisitDate>=? AND VisitDate<?",
                owner, cutoff, today.AddDays(1))
            .GroupBy(v => (v.PatientId, v.ExternalIdentityKey, v.VisitDate.Date, v.Status))
            .ToDictionary(g => g.Key, g => g.Count());
        var additions = groups.Select(g =>
        {
            var (patient, externalKey, date, outcome) = g.Key;
            var status = outcome.ToString();
            var linkedCount = existing.GetValueOrDefault((patient?.Id ?? 0, null, date, status));
            var externalCount = externalKey == null ? 0 : existing.GetValueOrDefault((0, externalKey, date, status));
            var matched = Math.Min(g.Value.Quantity, linkedCount + externalCount);
            return (Patient: patient, ExternalKey: externalKey, Date: date, Outcome: outcome,
                Missing: g.Value.Quantity - matched, Matched: matched, g.Value.Address, g.Value.ExternalName);
        }).ToArray();
        var closedDates = c.Table<MonthlySnapshot>().Where(s => s.UserId == owner && s.Status == SnapshotStatus.Closed)
            .ToList().Select(s => (s.Year, s.Month)).ToHashSet();
        var impacted = additions.Where(g => g.Missing > 0 && g.ExternalKey == null).Select(g => (g.Date.Year, g.Date.Month)).Distinct()
            .Where(closedDates.Contains).Order().Select(d => $"{d.Month:D2}/{d.Year}").ToArray();
        var report = new VisitImportReport(file.RowCount, file.Represented, additions.Sum(g => g.Missing),
            additions.Sum(g => g.Matched), 0, outside, issues.Count, file.RepeatedLines.Length, impacted)
        {
            ExistingPatients = additions.Where(g => g.ExternalKey == null).Select(g => g.Patient!.Id).Distinct().Count(),
            AddedForExisting = additions.Where(g => g.ExternalKey == null).Sum(g => g.Missing),
            ExternalVisits = additions.Where(g => g.ExternalKey != null).Sum(g => g.Missing),
            VisitsOutsidePeriod = file.Rows.Where(r => r.Date < cutoff).Sum(r => r.Quantity),
            PendingReview = issues.Count(i => i.Candidates != null)
        };
        if (persist)
        {
            var history = new ImportHistory
            {
                UserId = owner, ImportType = "Visits", FileName = file.Name, StartedAt = file.StartedAt,
                FinishedAt = DateTimeOffset.Now.ToString("O"), Status = "Visitas · Concluída", ReportJson = JsonSerializer.Serialize(report)
            };
            c.Insert(history);
            foreach (var group in additions.Where(g => g.Matched > 0 && g.ExternalName != null))
            {
                CheckSession(file, ct);
                var updated = c.Execute("""
                    UPDATE Visits SET ExternalName=?
                    WHERE UserId=? AND PatientId=0 AND ExternalIdentityKey=? AND Status=?
                      AND VisitDate>=? AND VisitDate<? AND NULLIF(TRIM(ExternalName),'') IS NULL
                    """, group.ExternalName, owner, group.ExternalKey, group.Outcome.ToString(), group.Date, group.Date.AddDays(1));
                namesUpdated |= updated > 0;
            }
            var conditions = c.Table<PatientConditions>().Where(p => p.UserId == owner).ToList().ToLookup(p => p.PatientId);
            var pregnancies = c.Query<PatientPregnancy>($"SELECT {LegacyDateSql.Projection<PatientPregnancy>()} FROM PatientPregnancy WHERE UserId=?", owner).ToLookup(p => p.PatientId);
            var benefits = c.Table<PatientBolsaFamilia>().Where(p => p.UserId == owner).ToList().Select(p => p.PatientId).ToHashSet();
            foreach (var group in additions.Where(g => g.Missing > 0))
            {
                var patient = group.ExternalKey == null ? group.Patient : null;
                var lines = patient == null ? [] : VisitsService.ResolveCareLines(patient, group.Date, patient.BirthDate != default,
                    conditions[patient.Id], pregnancies[patient.Id], benefits.Contains(patient.Id));
                for (var index = 0; index < group.Missing; index++)
                {
                    CheckSession(file, ct);
                    VisitsService.InsertWithCareLines(c, new Visits
                    {
                        UserId = owner, PatientId = patient?.Id ?? 0, HouseId = patient?.HouseId ?? -1, FamilyId = patient?.FamilyId ?? -1,
                        Date = group.Date, VisitDate = group.Date, Status = group.Outcome.ToString(),
                        Description = VisitsService.GetStatusLabel(group.Outcome.ToString()), Address = patient == null ? null : group.Address,
                        CreatedAt = DateTime.Now, Source = "Imported", ImportHistoryId = history.Id,
                        TerritoryAtVisit = patient?.TerritoryStatus ?? PatientTerritoryStatus.OutOfArea,
                        ExternalName = group.ExternalName,
                        ExternalIdentityKey = group.ExternalKey
                    }, lines);
                }
            }
        }
        CheckSession(file, ct);
        return new(report, issues.OrderBy(i => i.Line).ToArray(), unmatched);
    }

    internal async Task<List<Patient>> GetPatientsAsync(int owner, int session)
    {
        List<Patient> patients = [];
        await database.InitializeAsync();
        await database.Connection.RunInTransactionAsync(c =>
        {
            RequireSession(owner, session);
            patients = LoadPatients(c, owner);
        });
        return patients;
    }

    internal async Task<int> CreateExternalPatientAsync(Patient draft, int owner, int session)
    {
        var cns = ParseCns(draft.SusNumber);
        var name = IdentityName(draft.Name);
        if (string.IsNullOrWhiteSpace(name) || draft.BirthDate.Year < 1900 || draft.BirthDate.Date > DateTime.Today ||
            (!string.IsNullOrWhiteSpace(draft.SusNumber) && cns == ""))
            throw new InvalidOperationException("Informe nome, nascimento válido e, se disponível, o CNS de 15 dígitos.");

        await database.InitializeAsync();
        await database.Connection.RunInTransactionAsync(c =>
        {
            RequireSession(owner, session);
            if (LoadPatients(c, owner).Any(p => (cns != "" && p.SusNumbers.Contains(cns)) ||
                (IdentityName(p.Name) == name && p.BirthDate.Date == draft.BirthDate.Date)))
                throw new InvalidOperationException("Já há cadastro com essa identidade. Pesquise e selecione a pessoa.");
            draft.UserId = owner;
            draft.Name = draft.Name.Trim();
            draft.SearchName = SearchTextNormalizer.Normalize(draft.Name);
            draft.SusNumber = cns;
            draft.BirthDate = draft.BirthDate.Date;
            draft.HouseId = draft.FamilyId = -1;
            draft.TerritoryStatus = PatientTerritoryStatus.OutOfArea;
            draft.HealthInformationUnknown = true;
            c.Insert(draft);
            RelationalStore.SyncPatient(c, draft);
            RequireSession(owner, session);
        });
        DataChangeTracker.MarkPatientsChanged();
        return draft.Id;
    }

    internal async Task RegisterExternalAsync(int patientId, DateTime date, VisitStatus status, string notes, int owner, int session)
    {
        if (date.Date < VisitHistoryPeriod.Start(DateTime.Today) || date.Date > DateTime.Today ||
            status is not (VisitStatus.Completed or VisitStatus.Absent or VisitStatus.Refused))
            throw new InvalidOperationException("Informe uma data dentro do último ano e um desfecho válido.");

        await database.InitializeAsync();
        await database.Connection.RunInTransactionAsync(c =>
        {
            RequireSession(owner, session);
            var patient = c.Table<Patient>().FirstOrDefault(p => p.UserId == owner && p.Id == patientId)
                ?? throw new InvalidOperationException("Pessoa indisponível neste perfil.");
            if (patient.BirthDate != default && date.Date < patient.BirthDate.Date)
                throw new InvalidOperationException("A visita precede o nascimento da pessoa.");
            var conditions = c.Table<PatientConditions>().Where(p => p.UserId == owner && p.PatientId == patientId).ToList();
            var pregnancies = c.Query<PatientPregnancy>($"SELECT {LegacyDateSql.Projection<PatientPregnancy>()} FROM PatientPregnancy WHERE UserId=? AND PatientId=?", owner, patientId);
            var benefit = c.Table<PatientBolsaFamilia>().Where(p => p.UserId == owner && p.PatientId == patientId).Count() > 0;
            var lines = VisitsService.ResolveCareLines(patient, date, patient.BirthDate != default, conditions, pregnancies, benefit);
            VisitsService.InsertWithCareLines(c, new Visits
            {
                UserId = owner, PatientId = patient.Id, HouseId = patient.HouseId, FamilyId = patient.FamilyId,
                Date = date.Date, VisitDate = date.Date, Status = status.ToString(),
                Description = VisitsService.GetStatusLabel(status.ToString()), Notes = notes.Trim(),
                Address = patient.SupplementalAddress, Source = "Manual", CreatedAt = DateTime.Now,
                TerritoryAtVisit = patient.TerritoryStatus
            }, lines);
            RequireSession(owner, session);
        });
        DataChangeTracker.MarkVisitsChanged();
    }

    private void RequireSession(int owner, int session)
    {
        if (user.CurrentUserId != owner || DataChangeTracker.SessionVersion != session)
            throw new InvalidOperationException("O perfil mudou. Abra a página novamente.");
    }

    internal static List<Patient> LoadPatients(SQLiteConnection c, int owner)
    {
        var birth = LegacyDateSql.AsTicks("\"BirthDate\"");
        var projection = LegacyDateSql.Projection<Patient>().Replace(birth, $"COALESCE({birth},0)");
        var numbers = c.Table<PatientSusNumber>().Where(n => n.UserId == owner).ToList().ToLookup(n => n.PatientId);
        var patients = c.Query<Patient>($"SELECT {projection} FROM Patient WHERE UserId=?", owner);
        foreach (var patient in patients)
            patient.SusNumbers = patient.SusNumbers.Concat(numbers[patient.Id].Select(n => n.Number)).ToArray();
        return patients;
    }
}
