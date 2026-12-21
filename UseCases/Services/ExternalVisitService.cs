using ACS_View.Application.Interfaces;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;
using ACS_View.Infrastructure.Data.Migrations;

namespace ACS_View.UseCases.Services;

public sealed class ExternalVisitService(IDatabaseService database, ICurrentUserContext user)
{
    internal async Task<IReadOnlyList<ExternalVisit>> ListAsync(int owner, int session)
    {
        await database.InitializeAsync();
        var today = DateTime.Today;
        var start = VisitHistoryPeriod.Start(today);
        var end = today.AddDays(1);
        List<ExternalVisit> records = [];
        await database.Connection.RunInTransactionAsync(c =>
        {
            VerifyProfile(owner, session);
            ExternalVisitRetention.Purge(c, owner, today);
            records = c.Table<ExternalVisit>()
                .Where(v => v.UserId == owner && v.VisitDate >= start && v.VisitDate < end).ToList();
            // Previously imported external visits already have date and outcome in the visit history.
            records.AddRange(c.Query<ExternalVisit>("""
                SELECT UserId, COALESCE(NULLIF(TRIM(ExternalName),''), 'Nome não informado') AS Name,
                    VisitDate, CASE Status WHEN 'Completed' THEN ? WHEN 'Absent' THEN ? ELSE ? END AS Outcome
                FROM Visits WHERE UserId=? AND PatientId=0 AND ExternalIdentityKey IS NOT NULL
                    AND VisitDate>=? AND VisitDate<? AND Status IN ('Completed','Absent','Refused')
                """, VisitStatus.Completed, VisitStatus.Absent, VisitStatus.Refused, owner, start, end));
            VerifyProfile(owner, session);
        });
        return records.OrderByDescending(v => v.VisitDate).ThenBy(v => v.Name).ToArray();
    }

    internal async Task RegisterAsync(ExternalVisit draft, int owner, int session)
    {
        var today = DateTime.Today;
        var name = draft.Name?.Trim() ?? "";
        var address = draft.Address?.Trim() ?? "";
        var notes = draft.Notes?.Trim() ?? "";
        var date = draft.VisitDate.Date;
        var birth = draft.BirthDate?.Date;
        if (name.Length is 0 or > 200 || address.Length is 0 or > 400 || notes.Length > 4000)
            throw new InvalidOperationException("Informe o nome e o endereço. Confira o tamanho das observações.");
        if (date < VisitHistoryPeriod.Start(today) || date > today ||
            draft.Outcome is not (VisitStatus.Completed or VisitStatus.Absent or VisitStatus.Refused))
            throw new InvalidOperationException("Informe um desfecho e uma data de visita dentro do último ano.");
        if (!birth.HasValue || birth.Value.Year < 1900 || birth.Value > date)
            throw new InvalidOperationException("Informe uma data de nascimento válida, até a data da visita.");

        await database.InitializeAsync();
        await database.Connection.RunInTransactionAsync(c =>
        {
            VerifyProfile(owner, session);
            ExternalVisitRetention.Purge(c, owner, today);
            c.Insert(new ExternalVisit
            {
                UserId = owner, Name = name, Address = address, VisitDate = date, BirthDate = birth, Outcome = draft.Outcome,
                Hypertension = draft.Hypertension, Diabetes = draft.Diabetes, Pregnancy = draft.Pregnancy,
                Postpartum = draft.Postpartum, BolsaFamilia = draft.BolsaFamilia, Bpc = draft.Bpc, Notes = notes
            });
            VerifyProfile(owner, session);
        });
    }

    private void VerifyProfile(int owner, int session)
    {
        if (user.CurrentUserId != owner || DataChangeTracker.SessionVersion != session)
            throw new InvalidOperationException("O perfil mudou. Abra a página novamente.");
    }
}
