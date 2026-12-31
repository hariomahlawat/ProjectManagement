using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Data;
using ProjectManagement.Models;

namespace ProjectManagement.Services.Plans;

/// <summary>
/// Automatic plans made by v1.0.5 and earlier added the whole delay to every later stage. One that
/// still waits for a decision is worked out again by the present rule, so that its dates match what
/// the review panel says about them. Those versions named a submitter, which is how they are told
/// apart; a recalculated plan has none, so the pass can run at every start.
/// </summary>
public sealed class OlderAutomaticPlans
{
    private readonly ApplicationDbContext _db;
    private readonly IPlanRealignment _realignment;
    private readonly ILogger<OlderAutomaticPlans> _logger;

    public OlderAutomaticPlans(
        ApplicationDbContext db, IPlanRealignment realignment, ILogger<OlderAutomaticPlans> logger)
    {
        _db = db;
        _realignment = realignment;
        _logger = logger;
    }

    /// <summary>Returns the number of proposals worked out again. One that fails is left as it is.</summary>
    public async Task<int> RecalculateAsync(CancellationToken cancellationToken = default)
    {
        var older = await PlanRevisionConsistency.ActionablePending(_db)
            .AsNoTracking()
            .Where(plan => plan.OwnerUserId == null && plan.SubmittedByUserId != null &&
                           _db.PlanRealignmentAudits.Any(audit =>
                               audit.ProjectId == plan.ProjectId && audit.PlanVersionNo == plan.VersionNo) &&
                           _db.Projects.Any(project => project.Id == plan.ProjectId && !project.IsDeleted &&
                                                       project.LifecycleStatus == ProjectLifecycleStatus.Active))
            .Select(plan => new { plan.ProjectId, UserId = plan.SubmittedByUserId! })
            .ToListAsync(cancellationToken);

        var count = 0;
        foreach (var plan in older)
        {
            try
            {
                await _realignment.RecalculateWaitingAsync(plan.ProjectId, plan.UserId, cancellationToken);
                count++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The waiting automatic plan of project {ProjectId} could not be worked out again.", plan.ProjectId);
            }

            _db.ChangeTracker.Clear();
        }

        return count;
    }
}
