using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Data;

namespace ProjectManagement.Areas.ProjectOfficeReports.Application;

public sealed record TrainingRankCheck(
    int TraineeId, Guid TrainingId, string Rank, string Name, string UnitName,
    string TrainingType, string Projects, string Period, TrainingCategory Recorded, TrainingCategory ByRank);

public sealed record TrainingLengthCheck(Guid TrainingId, string TrainingType, string Projects, string Period, int Days);

public sealed record TrainingRecordChecks(IReadOnlyList<TrainingRankCheck> Ranks, IReadOnlyList<TrainingLengthCheck> Lengths)
{
    public int Count => Ranks.Count + Lengths.Count;
}

/// <summary>
/// Records that look wrong and wait for a person to decide: people whose category disagrees with their
/// rank (<see cref="TrainingRanks"/>), and trainings longer than <see cref="LongDays"/>. Nothing is
/// changed here; see <see cref="TrainingWriteService.SetCategoriesFromRankAsync"/>.
/// </summary>
public sealed class TrainingRecordCheckService(ApplicationDbContext db)
{
    /// <summary>The same limit at which the editor asks whether the year is right (manage.js).</summary>
    public const int LongDays = 183;

    public async Task<int> CountAsync(CancellationToken cancellationToken)
    {
        var groups = await db.TrainingTrainees.AsNoTracking()
            .GroupBy(x => new { x.Rank, x.Category })
            .Select(x => new { x.Key.Rank, x.Key.Category, Count = x.Count() })
            .ToListAsync(cancellationToken);
        return groups.Where(x => Disagrees(x.Rank, x.Category)).Sum(x => x.Count)
            + await LongTrainings().CountAsync(cancellationToken);
    }

    public async Task<TrainingRecordChecks> GetAsync(CancellationToken cancellationToken)
    {
        var people = (await db.TrainingTrainees.AsNoTracking()
                .Select(x => new { x.Id, x.TrainingId, x.Rank, x.Name, x.UnitName, x.Category })
                .ToListAsync(cancellationToken))
            .Where(x => Disagrees(x.Rank, x.Category))
            .ToList();
        var longOnes = await LongTrainings().Select(x => x.Id).ToListAsync(cancellationToken);
        var ids = people.Select(x => x.TrainingId).Concat(longOnes).Distinct().ToArray();

        var trainings = (await db.Trainings.AsNoTracking()
                .Where(x => ids.Contains(x.Id))
                .Select(x => new
                {
                    x.Id,
                    Type = x.TrainingType!.Name,
                    x.StartDate,
                    x.EndDate,
                    x.TrainingMonth,
                    x.TrainingYear,
                    Projects = x.ProjectLinks.Select(link => link.Project!.Name).ToList()
                })
                .AsSplitQuery()
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.Id, x => new
            {
                x.Type,
                Start = x.StartDate ?? x.EndDate ?? (x.TrainingYear is >= 1 and <= 9999 ? new DateOnly(x.TrainingYear.Value, 1, 1) : DateOnly.MinValue),
                Projects = string.Join(", ", x.Projects.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)),
                Period = TrainingWriteService.PeriodText(x.StartDate, x.EndDate, x.TrainingMonth, x.TrainingYear),
                Days = TrainingDuration.InclusiveDays(x.StartDate, x.EndDate) ?? 0
            });

        return new TrainingRecordChecks(
            people.Where(x => trainings.ContainsKey(x.TrainingId))
                .OrderByDescending(x => trainings[x.TrainingId].Start).ThenBy(x => x.TrainingId).ThenBy(x => x.Name)
                .Select(x => new TrainingRankCheck(
                    x.Id, x.TrainingId,
                    TrainingRosterText.Rank(x.Rank), TrainingRosterText.Name(x.Name), TrainingRosterText.Unit(x.UnitName),
                    trainings[x.TrainingId].Type, trainings[x.TrainingId].Projects, trainings[x.TrainingId].Period,
                    (TrainingCategory)x.Category, TrainingRanks.CategoryOf(x.Rank)!.Value))
                .ToList(),
            longOnes.Where(trainings.ContainsKey)
                .OrderByDescending(id => trainings[id].Days)
                .Select(id => new TrainingLengthCheck(id, trainings[id].Type, trainings[id].Projects, trainings[id].Period, trainings[id].Days))
                .ToList());
    }

    private IQueryable<Domain.Training> LongTrainings() => db.Trainings.AsNoTracking()
        .Where(x => x.StartDate != null && x.EndDate != null && x.EndDate >= x.StartDate.Value.AddDays(LongDays));

    internal static bool Disagrees(string rank, byte category)
        => TrainingRanks.CategoryOf(rank) is { } byRank && (byte)byRank != category;
}
