using System.Net;
using DalcoBackend.Data;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Services;

/// <summary>
/// Writes emails and adds them to the DbContext. The caller saves (in the transaction of the change the email
/// is about) and calls EmailOutboxRunner.Wake after committing.
/// </summary>
public class EmailOutbox(AppDbContext db, EmailLinks links)
{
    public void AddVerification(User user) => Add(
        user.Email,
        "Confirm your email address",
        $"Hi {user.Username},",
        [
            "Please confirm that this is your email address to finish setting up your Dalco account.",
            $"The link is valid for {EmailLinks.VerifyEmailDays} days. If you didn't create an account, ignore this email."
        ],
        ("Confirm email", links.VerifyEmailUrl(user.Id)));

    /// <summary>Invites the workers of new assignments, which must be saved already (the links need their ids).</summary>
    public async Task AddInvitationsAsync(ProjectTask task, IReadOnlyCollection<TaskUser> assignments)
    {
        if (assignments.Count == 0)
            return;

        var project = await (
            from p in db.Projects
            join owner in db.Users on p.UserId equals owner.Id
            where p.Id == task.ProjectId
            select new { p.Name, Owner = owner.Username }).SingleAsync();

        var workerIds = assignments.Select(a => a.UserId).ToArray();
        var workers = await db.Users.AsNoTracking()
            .Where(u => workerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        foreach (var assignment in assignments)
        {
            var worker = workers[assignment.UserId];
            Add(worker.Email,
                $"You're invited to work on \"{task.Name}\"",
                $"Hi {worker.Username},",
                [
                    $"{project.Owner} invited you to work on the task \"{task.Name}\" in the project \"{project.Name}\".",
                    $"Goal: {task.Goal}",
                    $"An update is expected every {Days(task.UpdateFrequency)}."
                ],
                ("View invitation", links.AcceptTaskUrl(assignment.Id)));
        }
    }

    public void AddReminder(ProjectTask task, DateTime dueAt, string username, string email) => Add(
        email,
        $"Update due: \"{task.Name}\"",
        $"Hi {username},",
        [
            $"The task \"{task.Name}\" reached its deadline on {dueAt:yyyy-MM-dd HH:mm} UTC and is {task.Progress}% complete.",
            $"Goal: {task.Goal}",
            "Please file a report on your progress."
        ]);

    /// <summary>To the supervisor, and later the owner: an update period ended without any report.</summary>
    public void AddMissedUpdate(ProjectTask task, int missedUpdates, string username, string email) => Add(
        email,
        $"No update: \"{task.Name}\"",
        $"Hi {username},",
        [
            missedUpdates == 1
                ? $"Nobody has reported on the task \"{task.Name}\" in the last {Days(task.UpdateFrequency)}."
                : $"Nobody has reported on the task \"{task.Name}\" for {missedUpdates} update periods in a row.",
            $"It is {task.Progress}% complete. Goal: {task.Goal}",
            "Please check with the workers whether something is blocking them."
        ]);

    private static string Days(int days) => days == 1 ? "day" : $"{days} days";

    private void Add(
        string to, string subject, string greeting, string[] paragraphs, (string Text, string Url)? button = null)
    {
        // Names come from users: encode them in HTML, and keep line breaks out of the subject header.
        var html = string.Concat(paragraphs.Prepend(greeting).Select(p => $"<p>{WebUtility.HtmlEncode(p)}</p>"));
        var text = string.Join("\n\n", paragraphs.Prepend(greeting));
        if (button is var (label, url))
        {
            html += $"""
                <p><a href="{WebUtility.HtmlEncode(url)}" style="display:inline-block;padding:10px 18px;background:#1f5fbf;color:#fff;text-decoration:none;border-radius:4px">{WebUtility.HtmlEncode(label)}</a></p>
                """;
            text += $"\n\n{label}: {url}";
        }

        db.OutboxEmails.Add(new OutboxEmail
        {
            To = to,
            Subject = string.Concat(subject.Select(c => char.IsControl(c) ? ' ' : c)),
            HtmlBody = $"""<div style="font-family:sans-serif;max-width:560px;line-height:1.5">{html}</div>""",
            TextBody = text
        });
    }
}
