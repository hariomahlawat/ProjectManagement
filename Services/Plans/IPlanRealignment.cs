using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ProjectManagement.Services.Plans
{
    // SECTION: Interface definition
    public interface IPlanRealignment
    {
        Task CreateRealignmentDraftAsync(
            int projectId,
            string sourceStageCode,
            int delayDays,
            string triggeredByUserId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Rechecks the planned dates after recorded finish dates were corrected: a waiting automatic
        /// plan is recalculated or closed, and a new one is made when a later stage now has to move.
        /// Call it after saving the stages, inside the same transaction.
        /// </summary>
        Task RecheckFinishesAsync(
            int projectId,
            IReadOnlyCollection<string> correctedStageCodes,
            string triggeredByUserId,
            CancellationToken cancellationToken = default);
    }
}
