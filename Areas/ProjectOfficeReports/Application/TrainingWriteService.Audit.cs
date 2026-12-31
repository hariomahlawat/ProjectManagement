using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;

namespace ProjectManagement.Areas.ProjectOfficeReports.Application;

// The audit log's record of trainings (Admin, Audit log). An approved deletion removes the training and
// its request, so this entry is all that is left of it: what it was, who asked, why, and who approved.
// Names of trainees are never written to the log.
public sealed partial class TrainingWriteService
{
    private sealed record AuditSnapshot(
        string Type, string Period, int Officers, int Jcos, int Ors, string Projects, string Units, string Notes, string People)
    {
        public int Total => Officers + Jcos + Ors;

        public string Strength => FormattableString.Invariant($"{Total} ({Officers} Officers, {Jcos} JCOs, {Ors} ORs)");
    }

    private async Task<AuditSnapshot?> SnapshotAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_audit is null)
        {
            return null;
        }

        var training = await _db.Trainings
            .AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new
            {
                Type = x.TrainingType!.Name,
                x.StartDate,
                x.EndDate,
                x.TrainingMonth,
                x.TrainingYear,
                x.Notes,
                Officers = x.Counters != null ? x.Counters.Officers : x.LegacyOfficerCount,
                Jcos = x.Counters != null ? x.Counters.JuniorCommissionedOfficers : x.LegacyJcoCount,
                Ors = x.Counters != null ? x.Counters.OtherRanks : x.LegacyOrCount,
                Projects = x.ProjectLinks.Select(link => link.Project!.Name).ToList(),
                People = x.Trainees.OrderBy(t => t.Id).Select(t => new { t.ArmyNumber, t.Rank, t.Name, t.UnitName, t.Category }).ToList()
            })
            .AsSplitQuery()
            .FirstOrDefaultAsync(cancellationToken);
        if (training is null)
        {
            return null;
        }

        return new AuditSnapshot(
            training.Type,
            PeriodText(training.StartDate, training.EndDate, training.TrainingMonth, training.TrainingYear),
            training.Officers,
            training.Jcos,
            training.Ors,
            Names(training.Projects),
            Names(training.People.Select(person => person.UnitName)),
            training.Notes ?? string.Empty,
            string.Join('\n', training.People.Select(person =>
                $"{TrainingRosterText.ArmyNumber(person.ArmyNumber)}|{TrainingRosterText.Rank(person.Rank)}|{TrainingRosterText.Name(person.Name)}|{TrainingRosterText.Unit(person.UnitName)}|{person.Category}")));

        static string Names(IEnumerable<string> names)
            => string.Join("; ", names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
    }

    internal static string PeriodText(DateOnly? start, DateOnly? end, int? month, int? year)
    {
        static string Day(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

        if ((start ?? end) is { } first)
        {
            var last = end ?? first;
            return first == last ? Day(first) : $"{Day(first)} to {Day(last)}";
        }

        return year is >= 1 and <= 9999 && month is >= 1 and <= 12
            ? new DateOnly(year.Value, month.Value, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)
            : "period not recorded";
    }

    private async Task WriteAuditAsync(
        string action,
        Guid trainingId,
        AuditSnapshot? training,
        string userId,
        params (string Key, string? Value)[] more)
    {
        if (_audit is null || training is null)
        {
            return;
        }

        var data = new Dictionary<string, string?>
        {
            ["TrainingId"] = trainingId.ToString(),
            ["Type"] = training.Type,
            ["Period"] = training.Period,
            ["Trainees"] = training.Strength,
            ["Projects"] = training.Projects,
            ["Units"] = training.Units
        };
        foreach (var (key, value) in more)
        {
            data[key] = value;
        }

        var userName = await _db.Users.AsNoTracking().Where(x => x.Id == userId).Select(x => x.UserName).FirstOrDefaultAsync();
        await _audit.LogAsync(action, userId: userId, userName: userName, data: data);
    }

    // For changes already stored: a failed audit entry is logged and does not undo them.
    private async Task TryWriteAuditAsync(
        string action,
        Guid trainingId,
        AuditSnapshot? training,
        string userId,
        params (string Key, string? Value)[] more)
    {
        try
        {
            await WriteAuditAsync(action, trainingId, training, userId, more);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The audit entry {Action} for training {TrainingId} could not be written.", action, trainingId);
        }
    }

    private async Task AuditSaveAsync(Guid trainingId, AuditSnapshot? before, string userId)
    {
        try
        {
            var after = await SnapshotAsync(trainingId, CancellationToken.None);
            if (after is null)
            {
                return;
            }

            if (before is null)
            {
                await WriteAuditAsync("Training.Created", trainingId, after, userId);
                return;
            }

            var changes = Changes(before, after);
            if (changes.Length > 0)
            {
                await WriteAuditAsync("Training.Updated", trainingId, after, userId, ("Changes", changes));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The audit entry for training {TrainingId} could not be written.", trainingId);
        }
    }

    private static string Changes(AuditSnapshot before, AuditSnapshot after)
    {
        var changes = new List<string>();
        Add("Type", before.Type, after.Type);
        Add("Dates", before.Period, after.Period);
        Add("Trainees", before.Strength, after.Strength);
        if (before.Projects != after.Projects) changes.Add("Linked projects changed");
        if (before.People != after.People) changes.Add("Roster changed");
        if (before.Notes != after.Notes) changes.Add("Notes changed");
        return string.Join("; ", changes);

        void Add(string label, string from, string to)
        {
            if (from != to)
            {
                changes.Add($"{label}: {from} \u2192 {to}");
            }
        }
    }

    private async Task<string> PersonNameAsync(string userId, CancellationToken cancellationToken)
    {
        var user = await _db.Users.AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => new { x.FullName, x.UserName })
            .FirstOrDefaultAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(user?.FullName) ? user?.UserName ?? userId : user.FullName;
    }
}
