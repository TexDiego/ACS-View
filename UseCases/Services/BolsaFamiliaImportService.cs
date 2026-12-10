using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.ValueObjects;
using SQLite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ACS_View.UseCases.Services;

internal sealed class BolsaFamiliaImportService(IDatabaseService database, ICurrentUserContext user,
    ISpreadsheetReader reader) : IBolsaFamiliaImportService
{
    public async Task<BolsaFamiliaImportPreviewDto> PrepareAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var userId = user.RequireCurrentUserId();
        var rows = Parse(reader.ReadWorksheetRows(stream), cancellationToken);
        await database.InitializeAsync();
        BolsaFamiliaImportPreviewDto result = null!;
        await database.Connection.RunInTransactionAsync(c =>
        {
            EnsureUser(userId);
            var patients = c.Table<Patient>().Where(p => p.UserId == userId).ToList();
            var numbers = c.Table<PatientSusNumber>().Where(p => p.UserId == userId).ToList();
            var existing = c.Table<PatientBolsaFamilia>().Where(p => p.UserId == userId).ToList();
            result = new() { UserId = userId, Snapshot = Snapshot(patients, numbers, existing) };
            var byIdentity = patients.GroupBy(p => (SearchTextNormalizer.Normalize(p.Name), p.BirthDate.Date))
                .ToDictionary(g => g.Key, g => g.ToList());
            var sus = numbers.GroupBy(n => n.PatientId).ToDictionary(g => g.Key, g => g.SelectMany(n => SusNumberSet.Parse(n.Number)).ToHashSet());
            // Query CNS independently across every patient in the active profile,
            // including additional and legacy numbers, before resolving identities.
            var byCns = patients.SelectMany(p => p.SusNumbers
                    .Concat(sus.GetValueOrDefault(p.Id) ?? [])
                    .Where(n => n.Length == 15).Distinct().Select(number => (number, Patient: p)))
                .GroupBy(n => n.number).ToDictionary(g => g.Key, g => g.Select(n => n.Patient).ToList());
            var matches = new Dictionary<int, (Patient Patient, string Family, string Nis)>();
            var cnsOnlyIds = new HashSet<int>();
            var protectedIds = new HashSet<int>();
            var duplicateConflictIds = new HashSet<int>();
            var identifiedRows = new Dictionary<int, List<Row>>();
            var issues = new List<string>();
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidates = byIdentity.GetValueOrDefault((SearchTextNormalizer.Normalize(row.Name), row.BirthDate)) ?? [];
                var cnsCandidates = byCns.GetValueOrDefault(row.Cns) ?? [];
                if (candidates.Count == 0 && cnsCandidates.Count == 0)
                {
                    result.UnmatchedCount++;
                    issues.Add($"Linha {row.Line}: nenhum cadastro encontrado por nome/nascimento ou CNS no perfil ativo; ignorado.");
                    continue;
                }
                // When both strategies find candidates, they must agree on one patient.
                // Either strategy can independently identify a unique patient otherwise.
                var selected = candidates.Count > 0 && cnsCandidates.Count > 0
                    ? candidates.Where(p => cnsCandidates.Any(n => n.Id == p.Id)).ToList()
                    : candidates.Count > 0 ? candidates : cnsCandidates;
                if (selected.Count != 1)
                {
                    result.AmbiguousCount++;
                    protectedIds.UnionWith(candidates.Concat(cnsCandidates).Select(p => p.Id));
                    issues.Add(selected.Count == 0
                        ? $"Linha {row.Line}: conflito entre nome/nascimento e CNS, que apontam para cadastros diferentes. Vínculos existentes preservados."
                        : $"Linha {row.Line}: nome/nascimento e CNS não identificam um único cadastro. Vínculos existentes preservados.");
                    continue;
                }
                var patient = selected[0];
                if (!identifiedRows.TryGetValue(patient.Id, out var patientRows))
                    identifiedRows[patient.Id] = patientRows = [];
                patientRows.Add(row);
                if (candidates.Count == 0) cnsOnlyIds.Add(patient.Id);
                if (duplicateConflictIds.Contains(patient.Id)) continue;
                var nis = NisNumberRules.Normalize(row.Nis);
                if (nis.Length > 0 && !NisNumberRules.IsValid(nis))
                {
                    issues.Add($"Linha {row.Line}: NIS inválido; mantido o NIS anterior do paciente.");
                    nis = "";
                }
                if (matches.TryGetValue(patient.Id, out var previous))
                {
                    if (previous.Family != row.Family || (nis.Length > 0 && previous.Nis.Length > 0 && nis != previous.Nis))
                    {
                        // Official exports cannot necessarily be corrected at the source.
                        // Quarantine every occurrence of this patient, including later rows,
                        // while allowing unrelated beneficiaries to be imported normally.
                        duplicateConflictIds.Add(patient.Id);
                        protectedIds.Add(patient.Id);
                        continue;
                    }
                    if (nis.Length == 0) nis = previous.Nis;
                }
                matches[patient.Id] = (patient, row.Family, nis);
            }
            // An ambiguous row takes precedence over another row that selected the same candidate.
            foreach (var id in protectedIds) matches.Remove(id);
            var duplicateWarnings = duplicateConflictIds.OrderBy(id => identifiedRows[id][0].Line).Select(id =>
            {
                var duplicates = identifiedRows[id];
                var patient = patients.First(p => p.Id == id);
                var lines = string.Join(", ", duplicates.Select(r => r.Line));
                var nisValues = string.Join(", ", duplicates.Select(r => NisNumberRules.Normalize(r.Nis))
                    .Where(n => n.Length > 0).Distinct());
                var families = string.Join(", ", duplicates.Select(r => r.Family).Distinct());
                return $"Linhas {lines}: duplicata conflitante de {patient.Name} (cadastro #{id}). NIS: {nisValues}. Famílias no mapa: {families}. Todas as ocorrências ignoradas; benefício, NIS e responsável anteriores preservados, sem impedir os demais beneficiários.";
            }).ToList();
            result.DuplicateConflictCount = duplicateConflictIds.Count;
            result.IgnoredDuplicateRowCount = duplicateConflictIds.Sum(id => identifiedRows[id].Count);
            result.DuplicateWarnings = duplicateWarnings.AsReadOnly();
            result.MatchedCount = matches.Count;
            result.CnsOnlyMatchedCount = matches.Keys.Count(cnsOnlyIds.Contains);
            result.Benefits.AddRange(existing.Where(b => protectedIds.Contains(b.PatientId)));
            foreach (var family in matches.Values.GroupBy(m => m.Family))
            {
                var responsible = family.OrderBy(m => m.Patient.BirthDate).ThenBy(m => m.Patient.Id).First().Patient.Id;
                foreach (var item in family)
                {
                    var old = existing.FirstOrDefault(b => b.PatientId == item.Patient.Id);
                    var nis = item.Nis.Length > 0 ? item.Nis : old?.NisNumber ?? "";
                    result.Benefits.Add(new() { UserId = userId, PatientId = item.Patient.Id,
                        ResponsiblePatientId = responsible, NisNumber = nis });
                    if (old is null) result.AddedCount++;
                    else if (old.ResponsiblePatientId != responsible || old.NisNumber != nis) result.UpdatedCount++;
                }
            }
            result.RemovedCount = existing.Count(b => result.Benefits.All(n => n.PatientId != b.PatientId));
            result.Issues = duplicateWarnings.Concat(issues).ToList().AsReadOnly();
        });
        return result;
    }

    public async Task ApplyAsync(BolsaFamiliaImportPreviewDto preview, string fileName, CancellationToken cancellationToken = default)
    {
        await database.Connection.RunInTransactionAsync(c =>
        {
            EnsureUser(preview.UserId);
            cancellationToken.ThrowIfCancellationRequested();
            var patients = c.Table<Patient>().Where(p => p.UserId == preview.UserId).ToList();
            var numbers = c.Table<PatientSusNumber>().Where(p => p.UserId == preview.UserId).ToList();
            var existing = c.Table<PatientBolsaFamilia>().Where(p => p.UserId == preview.UserId).ToList();
            if (preview.Snapshot != Snapshot(patients, numbers, existing))
                throw new InvalidOperationException("Os cadastros mudaram após a análise. Selecione a planilha novamente.");
            var entries = preview.Issues.Select(issue => new ImportAuditEntryDto { EntityType = "Bolsa Família", Status = "Ignorado", Reason = issue }).ToList();
            var desiredIds = preview.Benefits.Select(b => b.PatientId).ToHashSet();
            foreach (var removed in existing.Where(b => !desiredIds.Contains(b.PatientId)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                c.Delete(removed);
                entries.Add(new() { EntityType = "Bolsa Família", Status = "Vínculo ajustado", RecordId = removed.PatientId,
                    Description = patients.FirstOrDefault(p => p.Id == removed.PatientId)?.Name ?? "",
                    Reason = "Removido do benefício: ausente na planilha. Cadastro preservado." });
            }
            foreach (var benefit in preview.Benefits)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var old = existing.FirstOrDefault(b => b.PatientId == benefit.PatientId);
                if (old is not null && old.ResponsiblePatientId == benefit.ResponsiblePatientId && old.NisNumber == benefit.NisNumber) continue;
                if (old is null)
                    c.Insert(new PatientBolsaFamilia { UserId = preview.UserId, PatientId = benefit.PatientId,
                        ResponsiblePatientId = benefit.ResponsiblePatientId, NisNumber = benefit.NisNumber });
                else
                {
                    old.ResponsiblePatientId = benefit.ResponsiblePatientId;
                    old.NisNumber = benefit.NisNumber;
                    c.Update(old);
                }
                entries.Add(new() { EntityType = "Bolsa Família", Status = "Vínculo ajustado", RecordId = benefit.PatientId,
                    Description = patients.First(p => p.Id == benefit.PatientId).Name,
                    Reason = old is null ? "Incluído no benefício." : "Responsável e/ou NIS do benefício atualizados.",
                    Changes = "Responsável: " + patients.First(p => p.Id == benefit.ResponsiblePatientId).Name +
                        (benefit.NisNumber.Length > 0 ? " · NIS: " + NisNumberRules.Format(benefit.NisNumber) : "") });
            }
            entries.Insert(0, new() { EntityType = "Bolsa Família", Status = "Concluído", Reason = preview.Summary });
            c.Insert(new ImportHistory { UserId = preview.UserId, FileName = fileName,
                StartedAt = DateTime.Now.ToString("O"), FinishedAt = DateTime.Now.ToString("O"),
                Status = preview.DuplicateConflictCount > 0 ? "Concluído com pendências" : "Concluído",
                ReportJson = JsonSerializer.Serialize(new PatientImportResultDto {
                    ImportedCount = preview.AddedCount, UpdatedCount = preview.UpdatedCount,
                    IgnoredCount = preview.UnmatchedCount + preview.AmbiguousCount + preview.IgnoredDuplicateRowCount, Entries = entries }) });
            EnsureUser(preview.UserId);
            cancellationToken.ThrowIfCancellationRequested();
        });
        DataChangeTracker.MarkPatientsChanged();
    }

    private void EnsureUser(int id)
    {
        if (user.RequireCurrentUserId() != id) throw new InvalidOperationException("O perfil ativo mudou. Reinicie a importação.");
    }

    private static string Snapshot(List<Patient> patients, List<PatientSusNumber> numbers, List<PatientBolsaFamilia> benefits) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            Patients = patients.OrderBy(p => p.Id), Numbers = numbers.OrderBy(p => p.Id), Benefits = benefits.OrderBy(p => p.Id) }))));

    private sealed record Row(int Line, string Family, string Name, DateTime BirthDate, string Cns, string Nis);

    private static List<Row> Parse(List<List<string>> rows, CancellationToken token)
    {
        var result = new List<Row>();
        string? family = null;
        var headerSeen = false;
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string Cell(int col) => col < rows[i].Count ? rows[i][col].Trim() : "";
            if (SearchTextNormalizer.Normalize(Cell(2)) == "nome" && SearchTextNormalizer.Normalize(Cell(3)).StartsWith("data de nascimento"))
            { headerSeen = true; continue; }
            if (Regex.IsMatch(Cell(0), @"^15\s*-"))
            {
                if (!headerSeen) throw new InvalidDataException("Cabeçalho do mapa Bolsa Família não encontrado.");
                var split = Cell(0).Split(':', 2);
                family = split.Length == 2 ? split[1].Trim() : "";
                if (family.Length == 0) throw new InvalidDataException($"Linha {i + 1}: código familiar ausente.");
                continue;
            }
            if (!Regex.IsMatch(Cell(2), @"^2\s*-"))
            {
                if (headerSeen && (Regex.IsMatch(Cell(0), @"^1\s*-") || Regex.IsMatch(Cell(3), @"^3\s*-")))
                    throw new InvalidDataException($"Linha {i + 1}: linha de beneficiário incompleta. Nenhum vínculo foi alterado.");
                continue;
            }
            if (!headerSeen || family is null) throw new InvalidDataException($"Linha {i + 1}: paciente sem família ou cabeçalho.");
            // The map adds (O) and (G) annotations to names, sometimes together.
            // They are report markers, not part of the registered patient's name.
            var name = Regex.Replace(Strip(Cell(2), "2"), @"(?:\s*\([OG]\))+\s*$", "", RegexOptions.IgnoreCase).Trim();
            var dateText = Strip(Cell(3), "3");
            DateTime date;
            if (!DateTime.TryParseExact(dateText, ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                if (!double.TryParse(dateText, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) || serial < 1 || serial > 2958465)
                    throw new InvalidDataException($"Linha {i + 1}: data de nascimento inválida.");
                date = DateTime.FromOADate(serial);
            }
            if (name.Length == 0 || date.Year < 1850 || date.Date > DateTime.Today)
                throw new InvalidDataException($"Linha {i + 1}: nome ou nascimento inválido. Nenhum vínculo foi alterado.");
            result.Add(new(i + 1, family, name, date.Date, Regex.Replace(Strip(Cell(1), "1.1"), @"\D", ""), Strip(Cell(0), "1")));
        }
        if (!headerSeen || result.Count == 0) throw new InvalidDataException("Mapa sem beneficiários válidos. Nenhum vínculo foi alterado.");
        return result;
    }

    private static string Strip(string value, string prefix) => Regex.Replace(value, @"^" + Regex.Escape(prefix) + @"\s*-\s*", "").Trim();
}
