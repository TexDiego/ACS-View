using ACS_View.Infrastructure.Data.Migrations;
using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Entities.Health;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using SQLite;

namespace ACS_View.UseCases.Services;

internal class VisitsService(IDatabaseService db, ICurrentUserContext currentUserContext) : IVisitsService
{
    private readonly SQLiteAsyncConnection _connection = db.Connection;

    public async Task<List<Visits>> GetAllVisitsAsync()
    {
        var userId = currentUserContext.RequireCurrentUserId();
        return await _connection
            .Table<Visits>()
            .Where(v => v.UserId == userId)
            .OrderByDescending(v => v.VisitDate)
            .ToListAsync();
    }

    public async Task<VisitMonthlyOverviewDto> GetMonthlyOverviewAsync(DateTime month)
    {
        var userId = currentUserContext.RequireCurrentUserId();
        await PurgeExpiredVisitsAsync(userId, DateTime.Today);
        VisitMonthlyOverviewDto result = new();
        await _connection.RunInTransactionAsync(c => result = VisitMonthlyAggregation.Read(c,userId,month));
        return result;
    }

    public async Task<List<VisitRecordFamilyGroupDto>> GetVisitRecordGroupsAsync(DateTime month, VisitStatus? status)
    {
        var userId = currentUserContext.RequireCurrentUserId();
        await PurgeExpiredVisitsAsync(userId, DateTime.Today);
        var start = new DateTime(month.Year, month.Month, 1);
        var end = start.AddMonths(1);
        var parameters = new List<object> { userId, start, end };
        var statusClause = string.Empty;

        if (status.HasValue)
        {
            statusClause = "AND v.Status = ?";
            parameters.Add(status.Value.ToString());
        }

        var rows = await _connection.QueryAsync<VisitRecordRow>(
            $"""
            SELECT
                v.Id,
                v.PatientId,
                CASE WHEN v.ExternalIdentityKey IS NOT NULL THEN COALESCE(NULLIF(TRIM(v.ExternalName), ''), 'Visita externa')
                     ELSE COALESCE(NULLIF(TRIM(p.Name), ''), 'Paciente legado') END AS PatientName,
                v.HouseId,
                v.FamilyId,
                v.VisitDate,
                v.Status,
                v.Notes,
                v.Source,
                COALESCE(v.TerritoryAtVisit,p.TerritoryStatus,0) AS TerritoryStatus,
                CASE WHEN v.ExternalIdentityKey IS NOT NULL THEN 'Fora de área'
                     WHEN v.FamilyId <= 0 THEN 'Sem família vinculada'
                     ELSE COALESCE(NULLIF(TRIM(responsible.Name), ''), 'Família ' || v.FamilyId)
                END AS FamilyName
            FROM Visits v
            LEFT JOIN Patient p ON p.UserId = v.UserId AND p.Id = v.PatientId
            LEFT JOIN LegacyFamilyMap fm ON fm.UserId=v.UserId AND fm.LegacyHouseId=v.HouseId
                AND fm.LocalNumber=v.FamilyId AND fm.SourcePatientId=0
            LEFT JOIN FamilyRecord family ON family.Id=fm.FamilyId AND family.UserId=v.UserId
            LEFT JOIN Patient responsible
                ON responsible.UserId = v.UserId
               AND responsible.Id = family.ResponsiblePatientId
            WHERE v.UserId = ?
              AND v.VisitDate >= ?
              AND v.VisitDate < ?
              {statusClause}
            ORDER BY FamilyName COLLATE NOCASE, v.FamilyId, v.VisitDate DESC, PatientName COLLATE NOCASE
            """,
            [.. parameters]);

        var importedExternal = await _connection.Table<ExternalVisit>()
            .Where(v => v.UserId == userId && v.ExternalIdentityKey != null && v.VisitDate >= start && v.VisitDate < end)
            .ToListAsync();
        rows.AddRange(importedExternal.Where(v => !status.HasValue || v.Outcome == status.Value)
            .Select(v => new VisitRecordRow
            {
                Id = -v.Id, PatientName = string.IsNullOrWhiteSpace(v.Name) ? "Visita externa" : v.Name,
                HouseId = -1, FamilyId = -1, FamilyName = "Fora de área", VisitDate = v.VisitDate,
                Status = v.Outcome.ToString(), Source = "Imported", TerritoryStatus = PatientTerritoryStatus.OutOfArea
            }));

        var careLineRows = await _connection.QueryAsync<VisitCareLineRow>(
            """
            SELECT vc.VisitId, vc.CareLineType
            FROM VisitCareLine vc
            INNER JOIN Visits v ON v.UserId = vc.UserId AND v.Id = vc.VisitId
            WHERE vc.UserId = ?
              AND v.VisitDate >= ?
              AND v.VisitDate < ?
            """,
            userId,
            start,
            end);

        var careLinesByVisit = careLineRows
            .GroupBy(row => row.VisitId)
            .ToDictionary(
                group => group.Key,
                group => string.Join(", ", group.Select(row => GetCareLineLabel(row.CareLineType)).Where(label => !string.IsNullOrWhiteSpace(label)).Distinct()));

        return rows
            .GroupBy(row => new { row.HouseId, row.FamilyId, row.FamilyName })
            .Select(group => new VisitRecordFamilyGroupDto
            {
                HouseId = group.Key.HouseId,
                FamilyId = group.Key.FamilyId,
                FamilyName = group.Key.FamilyName,
                Visits = group.Select(row => new VisitRecordDto
                {
                    Id = row.Id,
                    PatientId = row.PatientId,
                    PatientName = row.PatientName,
                    VisitDate = row.VisitDate,
                    Status = row.Status,
                    StatusText = GetStatusLabel(row.Status),
                    OriginLabel = string.Join(" · ", new[]
                    {
                        row.Source == "Imported" ? "Importada" : "",
                        row.TerritoryStatus switch
                        {
                            PatientTerritoryStatus.OutOfArea => "Fora de área",
                            PatientTerritoryStatus.Unconfirmed => "Vínculo não confirmado",
                            _ => ""
                        }
                    }.Where(label => label.Length > 0)),
                    CareLinesText = careLinesByVisit.TryGetValue(row.Id, out var careLines) ? careLines : string.Empty,
                    Notes = row.Notes ?? string.Empty
                }).ToList()
            })
            .ToList();
    }

    public async Task<List<VisitFamilyMemberOptionDto>> GetFamilyVisitOptionsAsync(int houseId, int familyId, DateTime visitDate)
    {
        var userId = currentUserContext.RequireCurrentUserId();
        var patients = await _connection.Table<Patient>()
            .Where(patient => patient.UserId == userId &&
                              patient.IsActive &&
                              patient.HouseId == houseId &&
                              patient.FamilyId == familyId)
            .ToListAsync();

        var options = new List<VisitFamilyMemberOptionDto>();
        foreach (var patient in patients.OrderBy(patient => patient.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase))
        {
            var careLines = await GetCareLinesAsync(patient, visitDate);
            options.Add(new VisitFamilyMemberOptionDto
            {
                PatientId = patient.Id,
                PatientName = patient.Name,
                CareLinesText = string.Join(", ", careLines.Select(type => GetCareLineLabel(type.ToString())).Where(label => !string.IsNullOrWhiteSpace(label))),
                Status = VisitStatus.NoVisit
            });
        }

        return options;
    }

    public async Task<PatientVisitSummaryDto> GetPatientVisitSummaryAsync(int patientId, DateTime referenceDate)
    {
        var user = currentUserContext.RequireCurrentUserId();
        var patients = await _connection.QueryAsync<Patient>(
            $"SELECT {FollowUpPatientProjection} FROM Patient WHERE UserId=? AND Id=?", user, patientId);
        var patient = patients.SingleOrDefault();
        if (patient is null) return new PatientVisitSummaryDto { PatientId = patientId };

        var data = await LoadFollowUpDataAsync(user, patients);
        return await Task.Run(() => BuildSummary(patient, data, referenceDate));
    }

    public Task<List<VisitSuggestionDto>> GetVisitSuggestionsAsync(DateTime referenceDate) =>
        CalculateSuggestionsAsync(referenceDate, limit: null, includeSummary: true);

    public Task<List<VisitSuggestionDto>> GetVisitSuggestionsPreviewAsync(DateTime referenceDate) =>
        CalculateSuggestionsAsync(referenceDate, limit: 5, includeSummary: false);

    public Task<List<VisitSuggestionDto>> GetVisitSuggestionCardsAsync(DateTime referenceDate, CancellationToken cancellationToken) =>
        CalculateSuggestionsAsync(referenceDate, limit: null, includeSummary: false, cancellationToken);

    private async Task<List<VisitSuggestionDto>> CalculateSuggestionsAsync(DateTime referenceDate, int? limit,
        bool includeSummary, CancellationToken cancellationToken = default)
    {
        var user = currentUserContext.RequireCurrentUserId();
        var session = DataChangeTracker.SessionVersion;
        List<RankedSuggestion> candidates = [];
        EnsureSession();
        // The former query traversed the profile/house/family index. Explicitly
        // keep its order for candidates tied on every business criterion.
        var eligibleIds = await _connection.QueryScalarsAsync<int>(
            """
            SELECT Id FROM Patient
            WHERE UserId=? AND COALESCE(IsActive,1)=1 AND TerritoryStatus=0
            ORDER BY HouseId, FamilyId, Id
            """, user);

        foreach (var ids in eligibleIds.Chunk(128))
        {
            EnsureSession();
            var placeholders = string.Join(",", ids.Select(_ => "?"));
            var args = new object[] { user }.Concat(ids.Cast<object>()).ToArray();
            var patients = await _connection.QueryAsync<Patient>(
                $"SELECT {FollowUpPatientProjection} FROM Patient WHERE UserId=? AND Id IN ({placeholders})",
                args);
            if (patients.Count == 0) continue;

            var data = await LoadFollowUpDataAsync(user, patients);
            await Task.Run(() =>
            {
                var byId = patients.ToDictionary(patient => patient.Id);
                foreach (var id in ids)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (byId.TryGetValue(id, out var patient) &&
                        BuildSuggestion(patient, data, referenceDate, includeSummary) is { } suggestion)
                        candidates.Add(suggestion);
                }

                // The previous winners precede the next batch on a complete tie.
                if (limit is int take)
                    candidates = OrderSuggestions(candidates).Take(take).ToList();
            }, cancellationToken);
        }

        EnsureSession();
        var result = await Task.Run(() => (limit.HasValue ? candidates.AsEnumerable() : OrderSuggestions(candidates))
            .Select(candidate => candidate.Card).ToList(), cancellationToken);
        EnsureSession();
        return result;

        void EnsureSession()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DataChangeTracker.SessionVersion != session || currentUserContext.CurrentUserId != user)
                throw new OperationCanceledException("O perfil foi alterado durante o cálculo das sugestões.");
        }
    }

    private static RankedSuggestion? BuildSuggestion(Patient patient, FollowUpData data, DateTime referenceDate, bool includeSummary)
    {
        var summary = BuildSummary(patient, data, referenceDate);
        var primary = summary.Primary;
        if (primary is null || summary.Evaluations.All(e => e.Urgency == 0)) return null;
        var priority = VisitPriorityCalculator.Calculate(summary.Evaluations.Select(e => e.CareLine));
        var labels = string.Join(", ", summary.Evaluations.Select(e => GetCareLineLabel(e.CareLine.ToString())));
        var card = new VisitSuggestionDto
        {
            PatientId = patient.Id, HouseId = patient.HouseId, FamilyId = patient.FamilyId,
            PatientName = patient.Name, FamilyName = BuildSuggestionFamilyName(patient),
            CareLineType = labels,
            PriorityFactor = priority.Factor, PriorityLabel = priority.Label,
            RequiredVisits = primary.Required, CompletedVisits = primary.Completed, MissingVisits = primary.Missing,
            HasNoCompletedVisitsInRecommendedPeriod = primary.Completed == 0,
            Points = summary.Evaluations.Sum(e => VisitScoringRuleCatalog.GetRule(e.CareLine)!.Points),
            Reason = labels,
            DueDate = primary.Deadline, IsOverdue = primary.Status == VisitFollowUpStatus.Overdue,
            LastVisitDate = summary.LastCompletedVisit, Summary = includeSummary ? summary : null,
            FollowUpText = $"{primary.StatusText}. {primary.Progress}" +
                (primary.RecommendedDate.HasValue ? $" Planejamento: {primary.RecommendedDate:dd/MM/yyyy}." : "") +
                (primary.Deadline.HasValue ? $" Prazo da regra: {primary.Deadline:dd/MM/yyyy}." : "")
        };

        var actionable = summary.Evaluations.Where(e => e.Urgency > 0 && !e.IsExpiredTemporaryRecommendation);
        return new RankedSuggestion(card,
            actionable.Any(e => e.CareLine != VisitCareLineType.NoVulnerability),
            actionable.Any(e => e.RecommendedDate is null || e.RecommendedDate.Value.Date <= referenceDate.Date),
            primary.Urgency);
    }

    private sealed record RankedSuggestion(VisitSuggestionDto Card, bool HasPriority, bool IsEligible, int Urgency);

    private static IOrderedEnumerable<RankedSuggestion> OrderSuggestions(IEnumerable<RankedSuggestion> suggestions) =>
        suggestions.OrderByDescending(s => s.HasPriority)
            .ThenByDescending(s => s.IsEligible)
            .ThenByDescending(s => s.Urgency)
            .ThenBy(s => s.Card.DueDate ?? DateTime.MaxValue)
            .ThenByDescending(s => s.Card.PriorityFactor)
            .ThenByDescending(s => s.Card.Points)
            .ThenBy(s => s.Card.PatientName);

    private static readonly string FollowUpPatientProjection =
        $"Id, Name, HouseId, FamilyId, COALESCE({LegacyDateSql.AsTicks("BirthDate")},0) AS BirthDate";
    private static readonly string FollowUpPregnancyProjection = LegacyDateSql.Projection<PatientPregnancy>();
    private static readonly string FollowUpVisitDate = LegacyDateSql.AsTicks("VisitDate");

    private async Task<FollowUpData> LoadFollowUpDataAsync(int user, List<Patient> patients)
    {
        var args = new object[] { user }.Concat(patients.Select(patient => (object)patient.Id)).ToArray();
        var placeholders = string.Join(",", patients.Select(_ => "?"));
        var predicate = $"UserId=? AND PatientId IN ({placeholders})";
        var conditions = await _connection.QueryAsync<PatientConditions>(
            $"SELECT PatientId, Description FROM PatientConditions WHERE {predicate}", args);
        var benefits = await _connection.QueryAsync<PatientBolsaFamilia>(
            $"SELECT PatientId FROM PatientBolsaFamilia WHERE {predicate}", args);
        var pregnancies = await _connection.QueryAsync<PatientPregnancy>(
            $"SELECT {FollowUpPregnancyProjection} FROM PatientPregnancy WHERE {predicate}", args);
        var visits = await _connection.QueryAsync<Visits>(
            $"SELECT Id, PatientId, Status, {FollowUpVisitDate} AS VisitDate FROM Visits INDEXED BY IX_Visits_User_PatientDate WHERE {predicate} ORDER BY Visits.VisitDate, Id", args);
        var lines = await _connection.QueryAsync<VisitCareLine>(
            $"""
            SELECT vc.VisitId, vc.CareLineType FROM Visits v INDEXED BY IX_Visits_User_PatientDate
            CROSS JOIN VisitCareLine vc ON v.Id=vc.VisitId AND v.UserId=vc.UserId
            WHERE v.UserId=? AND v.PatientId IN ({placeholders})
            """, args);
        return new(conditions.ToLookup(c => c.PatientId ?? 0), benefits.Select(b => b.PatientId).ToHashSet(),
            pregnancies.ToLookup(p => p.PatientId), visits.ToLookup(v => v.PatientId), lines.ToLookup(l => l.VisitId));
    }

    private static PatientVisitSummaryDto BuildSummary(Patient patient, FollowUpData data, DateTime referenceDate)
    {
        var today = referenceDate.Date;
        var lines = new HashSet<VisitCareLineType>();
        DateTime? birth = patient.BirthDate > DateTime.MinValue && patient.BirthDate <= today ? patient.BirthDate : null;
        if (birth > today.AddYears(-2)) lines.Add(VisitCareLineType.Child);
        if (birth <= today.AddYears(-60)) lines.Add(VisitCareLineType.Elderly);
        var episodes = data.Pregnancies[patient.Id].Where(p => p.CreatedAt.Date <= today).ToList();
        var ambiguousEpisode = episodes.Count(p => p.Status == PregnancyStatus.Active) > 1;
        var episode = episodes
            .OrderByDescending(p => PregnancyCalculator.IsPuerperal(p,today)).ThenByDescending(p=>p.Status==PregnancyStatus.Active)
            .ThenByDescending(p=>p.CreatedAt).ThenByDescending(p=>p.Id).FirstOrDefault();
        if (ambiguousEpisode) episode = null;
        if (episode != null && PregnancyCalculator.IsPuerperal(episode,today)) lines.Add(VisitCareLineType.Postpartum);
        else if (episode?.Status == PregnancyStatus.Active || ambiguousEpisode) lines.Add(VisitCareLineType.Pregnancy);
        foreach (var condition in data.Conditions[patient.Id])
        {
            var key = HealthConditionCatalog.GetKey(condition.Description ?? "");
            var normalized = SearchTextNormalizer.Normalize(key);
            if (key == HealthConditionCatalog.Diabetes) lines.Add(VisitCareLineType.Diabetes);
            else if (normalized.Contains("hipertens")) lines.Add(VisitCareLineType.Hypertension);
            else if (key == HealthConditionCatalog.Gestante && episode == null) lines.Add(VisitCareLineType.Pregnancy);
            else if (normalized.Contains("puerper") && episode == null) lines.Add(VisitCareLineType.Postpartum);
        }
        if (data.Benefits.Contains(patient.Id)) lines.Add(VisitCareLineType.BolsaFamilia);
        if (lines.Count == 0) lines.Add(VisitCareLineType.NoVulnerability);
        var history = data.Visits[patient.Id].Where(v=>v.VisitDate.Date<=today).ToList();
        var completed = history.Where(v=>v.Status==nameof(VisitStatus.Completed)).ToList();
        var evaluations = lines.Select(line => VisitFollowUpCalculator.Evaluate(line,birth,episode,
            completed.Where(v=>line == VisitCareLineType.NoVulnerability || data.Lines[v.Id].Any(l=>l.CareLineType==line.ToString())).Select(v=>v.VisitDate),
            completed.Any(v=>!data.Lines[v.Id].Any()),today)).ToList();
        var last = history.OrderByDescending(v=>v.VisitDate).FirstOrDefault();
        return new PatientVisitSummaryDto { PatientId=patient.Id, ReferenceMonth=today,
            MonthlyCompletedVisits=completed.Count(v=>v.VisitDate.Year==today.Year && v.VisitDate.Month==today.Month),
            LastCompletedVisit=completed.Select(v=>(DateTime?)v.VisitDate).Max(), LastAttempt=last?.VisitDate,
            LastAttemptStatus=last?.Status ?? "", Evaluations=evaluations,
            DataQualityNote = ambiguousEpisode ? "Há mais de um episódio gestacional ativo; revisar o cadastro." :
                birth is null ? "Nascimento ausente ou inconsistente: elegibilidade por idade não avaliada." : "" };
    }

    private sealed record FollowUpData(ILookup<int,PatientConditions> Conditions,
        HashSet<int> Benefits, ILookup<int,PatientPregnancy> Pregnancies, ILookup<int,Visits> Visits,
        ILookup<int,VisitCareLine> Lines);

    public async Task PurgeExpiredVisitsAsync(DateTime referenceDate)
    {
        var userId = currentUserContext.RequireCurrentUserId();
        await PurgeExpiredVisitsAsync(userId, referenceDate);
    }

    private readonly SemaphoreSlim quickVisitGate = new(1, 1);

    public async Task<bool> RegisterQuickVisitAsync(int patientId, Func<string, string, string, Task<bool>> confirm)
    {
        if (!await quickVisitGate.WaitAsync(0)) return false;
        try
        {
            var userId = currentUserContext.RequireCurrentUserId();
            var session = DataChangeTracker.SessionVersion;
            var patient = await _connection.Table<Patient>().FirstOrDefaultAsync(p => p.Id == patientId && p.UserId == userId)
                ?? throw new InvalidOperationException("Pessoa indisponível neste perfil.");
            if (!await confirm("Registrar visita rápida",
                $"Deseja registrar uma visita realizada agora para esta pessoa?\n\n{patient.Name}\n{DateTime.Now:dd/MM/yyyy HH:mm}", "Confirmar visita")) return false;
            var now = DateTime.Now;
            var existingCount = await _connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Visits WHERE UserId=? AND PatientId=? AND Status=? AND VisitDate>=? AND VisitDate<?",
                userId, patientId, nameof(VisitStatus.Completed), now.Date, now.Date.AddDays(1));
            if (existingCount > 0 && !await confirm("Visita já registrada",
                "Esta pessoa já possui uma visita registrada hoje. Deseja registrar outra visita mesmo assim?", "Registrar outra visita")) return false;
            if (currentUserContext.RequireCurrentUserId() != userId || session != DataChangeTracker.SessionVersion)
                throw new InvalidOperationException("O perfil foi alterado. Abra novamente o cadastro.");
            var visit = new Visits { PatientId = patientId, HouseId = patient.HouseId, FamilyId = patient.FamilyId,
                VisitDate = now, Date = now, Status = nameof(VisitStatus.Completed), Address = await GetAddressAsync(userId, patient.HouseId) };
            await RegisterVisitCoreAsync(visit, true, userId, session, existingCount);
            return true;
        }
        finally { quickVisitGate.Release(); }
    }

    public Task RegisterVisitAsync(Visits visit) => RegisterVisitCoreAsync(visit);

    private async Task RegisterVisitCoreAsync(Visits visit, bool quick = false, int? expectedUser = null, int? expectedSession = null, int expectedCount = 0)
    {
        ArgumentNullException.ThrowIfNull(visit);

        var userId = currentUserContext.RequireCurrentUserId();
        visit.UserId = userId;
        visit.Source = "Manual";
        visit.VisitDate = visit.VisitDate == default ? visit.Date : visit.VisitDate;
        visit.Date = visit.Date == default ? visit.VisitDate : visit.Date;
        visit.Status = NormalizeStatus(visit.Status, visit.Description);
        visit.Description = GetStatusLabel(visit.Status);
        visit.CreatedAt = visit.CreatedAt == default ? DateTime.Now : visit.CreatedAt;

        if (!quick && visit.PatientId > 0)
        {
            await EnsureNoDuplicateVisitAsync(userId, visit.PatientId, visit.VisitDate);
        }

        var careLines=new List<VisitCareLineType>();
        if (visit.PatientId > 0)
        {
            var patient = await _connection.Table<Patient>()
                .FirstOrDefaultAsync(item => item.UserId == userId && item.Id == visit.PatientId);
            if (patient is not null)
            {
                visit.TerritoryAtVisit = patient.TerritoryStatus;
                careLines=await GetCareLinesAsync(patient,visit.VisitDate);
            }
        }
        await _connection.RunInTransactionAsync(c=>
        {
            if (quick)
            {
                if (c.ExecuteScalar<int>("SELECT COUNT(*) FROM Visits WHERE UserId=? AND PatientId=? AND Status=? AND VisitDate>=? AND VisitDate<?",
                    userId, visit.PatientId, nameof(VisitStatus.Completed), visit.VisitDate.Date, visit.VisitDate.Date.AddDays(1)) != expectedCount)
                    throw new InvalidOperationException("O histórico foi alterado. Tente novamente para confirmar a nova visita.");
                if (currentUserContext.RequireCurrentUserId() != expectedUser || DataChangeTracker.SessionVersion != expectedSession ||
                    c.Table<Patient>().FirstOrDefault(p => p.Id == visit.PatientId && p.UserId == userId) is null)
                    throw new InvalidOperationException("Pessoa ou perfil alterado; tente novamente.");
            }
            else EnsureNoDuplicateVisit(c,userId,visit.PatientId,visit.VisitDate);
            InsertWithCareLines(c, visit, careLines);
        });

        DataChangeTracker.MarkVisitsChanged();
    }

    public async Task<int> RegisterFamilyVisitBatchAsync(VisitBatchRequestDto request)
    {
        if (request.HouseId <= 0 || request.FamilyId <= 0)
        {
            throw new ArgumentException("Familia invalida para registro de visita.");
        }

        var selectedPeople = request.People
            .Where(item => item.Status is VisitStatus.Completed or VisitStatus.Absent or VisitStatus.Refused)
            .GroupBy(item => item.PatientId)
            .Select(group => group.First())
            .ToList();

        if (selectedPeople.Count == 0)
        {
            return 0;
        }

        var userId = currentUserContext.RequireCurrentUserId();
        var visitDate = request.VisitDate == default ? DateTime.Now : request.VisitDate;
        var patientIds = selectedPeople.Select(item => item.PatientId).ToHashSet();
        var patients = (await _connection.Table<Patient>()
                .Where(patient => patient.UserId == userId && patient.HouseId == request.HouseId && patient.FamilyId == request.FamilyId)
                .ToListAsync())
            .Where(patient => patientIds.Contains(patient.Id))
            .ToDictionary(patient => patient.Id);

        if (patients.Count != selectedPeople.Count)
        {
            throw new InvalidOperationException("Uma ou mais pessoas selecionadas nao pertencem a familia.");
        }

        foreach (var person in selectedPeople)
        {
            await EnsureNoDuplicateVisitAsync(userId, person.PatientId, visitDate);
        }

        var batch = new VisitBatch
        {
            UserId = userId,
            HouseId = request.HouseId,
            FamilyId = request.FamilyId,
            VisitDate = visitDate,
            CreatedAt = DateTime.Now,
            Notes = request.Notes?.Trim() ?? string.Empty
        };

        var address = await GetAddressAsync(userId, request.HouseId);
        var snapshots=new Dictionary<int,List<VisitCareLineType>>();
        foreach(var patient in patients.Values)
            snapshots[patient.Id]=await GetCareLinesAsync(patient,visitDate);
        await _connection.RunInTransactionAsync(c=>
        {
          foreach(var patient in patients.Values)
          {
            var current=c.Table<Patient>().FirstOrDefault(p=>p.Id==patient.Id && p.UserId==userId && p.HouseId==request.HouseId && p.FamilyId==request.FamilyId);
            if(current==null)throw new InvalidOperationException("Vínculo familiar alterado; recarregue os membros.");
            EnsureNoDuplicateVisit(c,userId,patient.Id,visitDate);
          }
          c.Insert(batch);
          foreach (var item in selectedPeople)
          {
            var patient = patients[item.PatientId];
            var status = item.Status.ToString();
            var visit = new Visits
            {
                UserId = userId,
                PatientId = patient.Id,
                HouseId = request.HouseId,
                FamilyId = request.FamilyId,
                BatchId = batch.Id,
                Source = "Manual",
                TerritoryAtVisit = patient.TerritoryStatus,
                Date = visitDate,
                VisitDate = visitDate,
                Status = status,
                Description = GetStatusLabel(status),
                Address = address,
                Notes = request.Notes?.Trim() ?? string.Empty,
                CreatedAt = DateTime.Now
            };

            InsertWithCareLines(c, visit, snapshots[patient.Id]);
          }
        });

        DataChangeTracker.MarkVisitsChanged();
        return selectedPeople.Count;
    }

    public async Task DeleteVisitAsync(int id)
    {
        if (id is 0 or int.MinValue)
        {
            throw new ArgumentException("O ID da visita é inválido.");
        }

        var userId = currentUserContext.RequireCurrentUserId();
        await _connection.RunInTransactionAsync(c=>
        {
            if (id < 0)
            {
                c.Execute("DELETE FROM ExternalVisit WHERE Id=? AND UserId=?", -id, userId);
                return;
            }
            c.Execute("DELETE FROM VisitCareLine WHERE VisitId = ? AND UserId = ?",id,userId);
            c.Execute("DELETE FROM Visits WHERE Id = ? AND UserId = ?",id,userId);
        });
        DataChangeTracker.MarkVisitsChanged();
    }

    private Task PurgeExpiredVisitsAsync(int userId, DateTime referenceDate) =>
        _connection.RunInTransactionAsync(c => ExternalVisitRetention.Purge(c, userId, referenceDate));

    private Task<int> CountVisitsAsync(int userId, DateTime start, DateTime end, VisitStatus? status)
    {
        if (status is null)
        {
            return _connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Visits WHERE UserId = ? AND PatientId > 0 AND VisitDate >= ? AND VisitDate < ?",
                userId,
                start,
                end);
        }

        return _connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Visits WHERE UserId = ? AND PatientId > 0 AND VisitDate >= ? AND VisitDate < ? AND Status = ?",
            userId,
            start,
            end,
            status.Value.ToString());
    }

    private Task<int> CountCareLineVisitsAsync(int userId, DateTime start, DateTime end, VisitCareLineType careLine)
    {
        return _connection.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(DISTINCT v.Id)
            FROM Visits v INDEXED BY IX_Visits_User_PatientDate
            INNER JOIN VisitCareLine vc ON vc.UserId = v.UserId AND vc.VisitId = v.Id
            WHERE v.UserId = ?
              AND v.PatientId > 0
              AND v.VisitDate >= ?
              AND v.VisitDate < ?
              AND vc.CareLineType = ?
            """,
            userId,
            start,
            end,
            careLine.ToString());
    }

    private async Task EnsureNoDuplicateVisitAsync(int userId, int patientId, DateTime visitDate)
    {
        var start = visitDate.Date;
        var end = start.AddDays(1);
        var exists = await _connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Visits WHERE UserId = ? AND PatientId = ? AND VisitDate >= ? AND VisitDate < ?",
            userId,
            patientId,
            start,
            end);

        if (exists > 0)
        {
            throw new InvalidOperationException("Ja existe visita registrada para esta pessoa nesta data.");
        }
    }

    private static void EnsureNoDuplicateVisit(SQLiteConnection c,int userId,int patientId,DateTime visitDate)
    {
        if(patientId>0 && c.ExecuteScalar<int>("SELECT COUNT(*) FROM Visits WHERE UserId=? AND PatientId=? AND VisitDate>=? AND VisitDate<?",userId,patientId,visitDate.Date,visitDate.Date.AddDays(1))>0)
            throw new InvalidOperationException("Já existe visita para esta pessoa nesta data.");
    }

    private async Task<List<VisitCareLineType>> GetCareLinesAsync(Patient patient, DateTime referenceDate)
    {
        var hasBirthDate=await _connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Patient WHERE Id=? AND UserId=? AND BirthDate IS NOT NULL AND BirthDate<>0",patient.Id,patient.UserId)>0;
        var conditions = await _connection.Table<PatientConditions>()
            .Where(condition => condition.UserId == patient.UserId && condition.PatientId == patient.Id).ToListAsync();
        var pregnancies = await _connection.QueryAsync<PatientPregnancy>($"SELECT {ACS_View.Infrastructure.Data.Migrations.LegacyDateSql.Projection<PatientPregnancy>()} FROM PatientPregnancy WHERE UserId=? AND PatientId=?", patient.UserId, patient.Id);
        var hasBolsaFamilia = await _connection.Table<PatientBolsaFamilia>()
            .Where(item => item.UserId == patient.UserId && item.PatientId == patient.Id).CountAsync() > 0;
        return ResolveCareLines(patient, referenceDate, hasBirthDate, conditions, pregnancies, hasBolsaFamilia);
    }

    internal static List<VisitCareLineType> ResolveCareLines(Patient patient, DateTime referenceDate, bool hasBirthDate,
        IEnumerable<PatientConditions> conditions, IEnumerable<PatientPregnancy> pregnancies, bool hasBolsaFamilia)
    {
        var careLines = new List<VisitCareLineType>();
        if (hasBirthDate && patient.BirthDate <= referenceDate.Date && patient.BirthDate > referenceDate.Date.AddYears(-2))
        {
            careLines.Add(VisitCareLineType.Child);
        }

        if (hasBirthDate && patient.BirthDate <= referenceDate.Date.AddYears(-60))
        {
            careLines.Add(VisitCareLineType.Elderly);
        }

        var episodes = pregnancies.ToArray();
        var pregnancyCareLine = GetPregnancyCareLine(episodes, referenceDate);
        var hasPregnancyTimeline = episodes.Any(episode => episode.LastMenstrualPeriod.HasValue || episode.EndedAt.HasValue);
        if (pregnancyCareLine is not null)
        {
            careLines.Add(pregnancyCareLine.Value);
        }

        foreach (var condition in conditions)
        {
            var key = HealthConditionCatalog.GetKey(condition.Description ?? string.Empty);
            var normalized = SearchTextNormalizer.Normalize(key);

            if (string.Equals(key, HealthConditionCatalog.Gestante, StringComparison.OrdinalIgnoreCase))
            {
                if (pregnancyCareLine is null && !hasPregnancyTimeline)
                {
                    careLines.Add(VisitCareLineType.Pregnancy);
                }
            }
            else if (!hasPregnancyTimeline && normalized.Contains("puerper", StringComparison.OrdinalIgnoreCase))
            {
                careLines.Add(VisitCareLineType.Postpartum);
            }
            else if (string.Equals(key, HealthConditionCatalog.Diabetes, StringComparison.OrdinalIgnoreCase))
            {
                careLines.Add(VisitCareLineType.Diabetes);
            }
            else if (normalized.Contains("hipertens", StringComparison.OrdinalIgnoreCase))
            {
                careLines.Add(VisitCareLineType.Hypertension);
            }
        }

        if (hasBolsaFamilia)
        {
            careLines.Add(VisitCareLineType.BolsaFamilia);
        }

        if (careLines.Count == 0 && !patient.HealthInformationUnknown)
        {
            careLines.Add(VisitCareLineType.NoVulnerability);
        }

        return careLines.Distinct().ToList();
    }

    private static VisitCareLineType? GetPregnancyCareLine(IReadOnlyList<PatientPregnancy> pregnancies, DateTime referenceDate)
    {
        var date = referenceDate.Date;
        if (pregnancies.Any(episode => PregnancyCalculator.IsPuerperal(episode, date)))
            return VisitCareLineType.Postpartum;

        if (pregnancies.Any(episode =>
            (episode.Status == PregnancyStatus.Active &&
                (!episode.LastMenstrualPeriod.HasValue || episode.LastMenstrualPeriod.Value.Date <= date)) ||
            (episode.LastMenstrualPeriod.HasValue && episode.LastMenstrualPeriod.Value.Date <= date &&
                episode.EndedAt.HasValue && date < episode.EndedAt.Value.Date)))
            return VisitCareLineType.Pregnancy;

        return null;
    }

    private async Task<string> GetAddressAsync(int userId, int houseId)
    {
        var house = await _connection.Table<House>().FirstOrDefaultAsync(item => item.UserId == userId && item.CasaId == houseId);
        if (house is null)
        {
            return string.Empty;
        }

        var number = string.IsNullOrWhiteSpace(house.NumeroCasa) ? "S/N" : house.NumeroCasa.Trim();
        return house.PossuiComplemento && !string.IsNullOrWhiteSpace(house.Complemento)
            ? $"{house.Rua}, {number} - {house.Complemento.Trim()}"
            : $"{house.Rua}, {number}";
    }

    private static string NormalizeStatus(string? status, string? description)
    {
        if (Enum.TryParse<VisitStatus>(status, ignoreCase: true, out var parsed) && parsed != VisitStatus.NoVisit)
        {
            return parsed.ToString();
        }

        return description?.Trim() switch
        {
            "Realizada" => VisitStatus.Completed.ToString(),
            "Ausente" => VisitStatus.Absent.ToString(),
            "Recusada" => VisitStatus.Refused.ToString(),
            _ => VisitStatus.Completed.ToString()
        };
    }

    internal static void InsertWithCareLines(SQLiteConnection c, Visits visit, IEnumerable<VisitCareLineType> careLines)
    {
        c.Insert(visit);
        foreach (var line in careLines)
            c.Insert(new VisitCareLine { UserId = visit.UserId, VisitId = visit.Id, CareLineType = line.ToString() });
    }

    internal static string GetStatusLabel(string? status)
    {
        return status switch
        {
            nameof(VisitStatus.Completed) => "Realizada",
            nameof(VisitStatus.Absent) => "Ausente",
            nameof(VisitStatus.Refused) => "Recusada",
            _ => status ?? string.Empty
        };
    }

    private static string GetCareLineLabel(string? careLine)
    {
        return careLine switch
        {
            nameof(VisitCareLineType.Child) => "Criança",
            nameof(VisitCareLineType.Pregnancy) => "Gestante",
            nameof(VisitCareLineType.Postpartum) => "Puérpera",
            nameof(VisitCareLineType.Hypertension) => "Hipertenso",
            nameof(VisitCareLineType.Diabetes) => "Diabético",
            nameof(VisitCareLineType.Elderly) => "Idoso",
            nameof(VisitCareLineType.BolsaFamilia) => "Bolsa Família",
            nameof(VisitCareLineType.Bpc) => "BPC",
            nameof(VisitCareLineType.NoVulnerability) => "Sem critérios de vulnerabilidade",
            _ => string.Empty
        };
    }

    private static string BuildSuggestionFamilyName(Patient patient)
    {
        if (patient.HouseId <= 0 && patient.FamilyId <= 0)
        {
            return "Sem residência/família vinculada";
        }

        if (patient.HouseId <= 0)
        {
            return $"Familia {patient.FamilyId} sem residência vinculada";
        }

        if (patient.FamilyId <= 0)
        {
            return "Sem família vinculada";
        }

        return $"Família {patient.FamilyId}";
    }

    private sealed class VisitRecordRow
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public string PatientName { get; set; } = string.Empty;
        public int HouseId { get; set; }
        public int FamilyId { get; set; }
        public DateTime VisitDate { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public string? Source { get; set; }
        public PatientTerritoryStatus TerritoryStatus { get; set; }
        public string FamilyName { get; set; } = string.Empty;
    }

    private sealed class VisitCareLineRow
    {
        public int VisitId { get; set; }
        public string CareLineType { get; set; } = string.Empty;
    }

}
