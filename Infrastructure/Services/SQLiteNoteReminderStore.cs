using ACS_View.Application.Interfaces;
using ACS_View.Application.Reminders;
using ACS_View.Domain.Entities;
using ACS_View.Domain.Enums;
using ACS_View.Domain.ValueObjects;

namespace ACS_View.Infrastructure.Services;

internal sealed class SQLiteNoteReminderStore(IDatabaseService database) : INoteReminderStore
{
    public async Task<IReadOnlyList<StoredNoteReminder>> GetAllAsync() =>
        (await database.Connection.Table<Note>().ToListAsync())
        .Select(n => new StoredNoteReminder(n.Id, n.UserId, n.Content ?? "", n.NotifyOn, n.ReminderMessage)).ToList();

    public async Task PublishDueAsync(DateTime now)
    {
        var due = database.Connection.Table<Note>().Where(note => note.NotifyOn != null && note.NotifyOn <= now);
        if (await due.CountAsync() == 0) return;

        var published = false;
        await database.Connection.RunInTransactionAsync(connection =>
        {
            var notes = connection.Table<Note>()
                .Where(note => note.NotifyOn != null && note.NotifyOn <= now)
                .ToList();
            foreach (var note in notes)
            {
                connection.Insert(new CareNotification
                {
                    UserId = note.UserId,
                    Category = CareNotificationCategory.Note,
                    Type = CareNotificationType.NoteReminder,
                    Priority = CareNotificationPriority.Medium,
                    Title = "Lembrete de nota",
                    Message = note.ReminderMessage ?? note.Content ?? string.Empty,
                    DueDate = note.NotifyOn,
                    UniqueKey = $"note-reminder:{Guid.NewGuid():N}",
                    SourceRule = "note-reminder"
                });
                note.NotifyOn = null;
                note.ReminderMessage = null;
                connection.Update(note);
                published = true;
            }
        });
        if (published) DataChangeTracker.MarkNotesChanged();
    }

    public async Task SetAsync(StoredNoteReminder note, DateTime? notifyOn, string? message)
    {
        var changed = await database.Connection.ExecuteAsync(
            "UPDATE Note SET NotifyOn = ?, ReminderMessage = ? WHERE Id = ? AND UserId = ?",
            notifyOn, message, note.Id, note.UserId);
        if (changed != 1) throw new InvalidOperationException("A nota foi removida durante a operação do lembrete.");
        DataChangeTracker.MarkNotesChanged();
    }
}
