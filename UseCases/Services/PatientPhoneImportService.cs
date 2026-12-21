using System.Text.Json;
using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.ValueObjects;
using SQLite;

namespace ACS_View.UseCases.Services;

internal sealed class PatientPhoneImportService(IDatabaseService database, ICurrentUserContext context) : IPatientPhoneImportService
{
    internal const string ImportType = "PatientPhones";
    private static readonly string[] PhoneTypes = ["Celular", "Recado", "Residencial", "Comercial"];

    public async Task<PatientImportResultDto> ImportAsync(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        var userId = context.RequireCurrentUserId();
        var startedAt = DateTimeOffset.UtcNow;
        var (rows, uses1904DateSystem) = SpreadsheetReader.ReadBoundedXlsxRows(stream, cancellationToken, allowImplicitCellReferences: true);
        var headerIndex = rows.FindIndex(ImportFileClassifier.IsPhoneHeader);
        if (headerIndex < 0)
            throw new InvalidDataException("Selecione a planilha Cadastros Detalhados com as colunas CIDADÃO NOME, CIDADÃO DN e pelo menos uma coluna TEL.");

        var headers = rows[headerIndex].Select(SearchTextNormalizer.Normalize).ToList();
        var nameColumn = headers.IndexOf("cidadao nome");
        var birthColumn = headers.IndexOf("cidadao dn");
        var cnsColumn = headers.IndexOf("cns");
        var phoneColumns = ImportFileClassifier.PhoneHeaders.Select(header => headers.IndexOf(header)).ToArray();
        var report = new PatientImportResultDto();
        await database.InitializeAsync();
        await database.Connection.RunInTransactionAsync(connection =>
        {
            EnsureUser(userId, cancellationToken);
            var patients = connection.Table<Patient>().Where(p => p.UserId == userId).ToList();
            var byNameAndBirth = patients.ToLookup(p => (SearchTextNormalizer.Normalize(p.Name), p.BirthDate.Date));
            var additionalCns = connection.Table<PatientSusNumber>().Where(n => n.UserId == userId).ToList()
                .ToLookup(n => n.PatientId, n => n.Number);
            var byCns = patients.SelectMany(p => p.SusNumbers
                    .Concat(additionalCns[p.Id].SelectMany(SusNumberSet.Parse))
                    .Where(number => number.Length == 15).Distinct().Select(number => (number, Patient: p)))
                .ToLookup(entry => entry.number, entry => entry.Patient);
            var matched = new Dictionary<int, MatchedPatient>();

            for (var index = headerIndex + 1; index < rows.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = rows[index];
                var firstCell = SearchTextNormalizer.Normalize(row.FirstOrDefault());
                if (firstCell.StartsWith("filtros aplicados:", StringComparison.Ordinal)) continue;
                string Cell(int column) => column >= 0 && column < row.Count ? row[column].Trim() : string.Empty;
                var name = SearchTextNormalizer.Normalize(Cell(nameColumn));
                var birth = SpreadsheetReader.ParseDate(Cell(birthColumn), uses1904DateSystem);
                var cns = SusNumberSet.Parse(Cell(cnsColumn)).Where(number => number.Length == 15).ToArray();
                if (name.Length == 0 && birth is null && cns.Length == 0) continue;

                var nameMatches = birth is { } date && name.Length > 0 ? byNameAndBirth[(name, date)].ToArray() : [];
                var cnsMatches = cns.SelectMany(number => byCns[number]).DistinctBy(p => p.Id).ToArray();
                var candidates = nameMatches.Length > 0 && cnsMatches.Length > 0
                    ? nameMatches.IntersectBy(cnsMatches.Select(p => p.Id), p => p.Id).ToArray()
                    : nameMatches.Length > 0 ? nameMatches : cnsMatches;
                if (candidates.Length != 1)
                {
                    report.IgnoredCount++;
                    report.Entries.Add(Entry(index + 1, null, "Ignorado", candidates.Length > 1
                        ? "Mais de um cadastro corresponde aos dados da planilha."
                        : nameMatches.Length > 0 && cnsMatches.Length > 0
                            ? "CNS e nome com nascimento apontam para cadastros diferentes."
                            : "Sem correspondência no perfil ativo."));
                    continue;
                }

                var patient = candidates[0];
                if (!matched.TryGetValue(patient.Id, out var match))
                    matched.Add(patient.Id, match = new(patient, index + 1));
                for (var priority = 0; priority < phoneColumns.Length; priority++)
                {
                    var value = Cell(phoneColumns[priority]);
                    var digits = Phone.Digits(value);
                    if (digits.Length is >= 8 and <= 15 && digits.Any(digit => digit != '0') &&
                        value.All(character => char.IsWhiteSpace(character) || char.IsAsciiDigit(character) || "+()-.".Contains(character)))
                        match.Phones.Add(new(digits, priority));
                }
            }

            var existingPhones = connection.Table<PatientPhone>().Where(p => p.UserId == userId).ToList().ToLookup(p => p.PatientId);
            foreach (var match in matched.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var phones = match.Phones.OrderBy(phone => phone.Priority).DistinctBy(phone => phone.Number).ToArray();
                if (phones.Length == 0)
                {
                    report.Entries.Add(Entry(match.FirstRow, match.Patient, "Pendência", "Sem telefone válido informado na planilha."));
                    continue;
                }

                var changed = MergePhones(connection, match.Patient, existingPhones[match.Patient.Id], phones);
                if (changed) report.UpdatedCount++;
                report.Entries.Add(Entry(match.FirstRow, match.Patient, changed ? "Mesclado" : "Sem alteração",
                    changed ? "Telefones importados e principal definido pela prioridade da planilha." : "Os telefones e o principal já constavam no cadastro."));
            }

            EnsureUser(userId, cancellationToken);
            connection.Insert(new ImportHistory
            {
                UserId = userId,
                ImportType = ImportType,
                FileName = fileName,
                StartedAt = startedAt.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                Status = report.Entries.Any(entry => entry.Status == "Pendência") ? "Concluída com pendências" : "Concluída",
                ReportJson = JsonSerializer.Serialize(report)
            });
        });
        return report;
    }

    private static bool MergePhones(SQLiteConnection connection, Patient patient, IEnumerable<PatientPhone> existing, ImportedPhone[] phones)
    {
        var byNumber = existing.OrderByDescending(phone => phone.IsPrimary).ThenBy(phone => phone.Id)
            .ToLookup(phone => phone.NormalizedNumber ?? Phone.Digits(phone.Number));
        var primary = byNumber[phones[0].Number].FirstOrDefault();
        var changed = primary?.IsPrimary != true;
        if (changed)
            connection.Execute("UPDATE PatientPhone SET IsPrimary=0 WHERE UserId=? AND PatientId=? AND IsPrimary=1", patient.UserId, patient.Id);
        if (primary is { IsPrimary: false })
        {
            primary.IsPrimary = true;
            connection.Update(primary);
        }
        foreach (var phone in phones)
        {
            if (byNumber.Contains(phone.Number)) continue;
            connection.Insert(new PatientPhone
            {
                UserId = patient.UserId,
                PatientId = patient.Id,
                Number = Phone.Format(phone.Number),
                NormalizedNumber = phone.Number,
                Type = PhoneTypes[phone.Priority],
                IsPrimary = phone.Number == phones[0].Number
            });
            changed = true;
        }
        return changed;
    }

    private void EnsureUser(int userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.RequireCurrentUserId() != userId)
            throw new InvalidOperationException("O perfil ativo mudou durante a importação.");
    }

    private static ImportAuditEntryDto Entry(int row, Patient? patient, string status, string reason) => new()
    {
        EntityType = "Telefone",
        RowNumber = row,
        RecordId = patient?.Id,
        Description = patient?.Name ?? string.Empty,
        Status = status,
        Reason = reason
    };

    private sealed record ImportedPhone(string Number, int Priority);
    private sealed record MatchedPatient(Patient Patient, int FirstRow)
    {
        public List<ImportedPhone> Phones { get; } = [];
    }
}
