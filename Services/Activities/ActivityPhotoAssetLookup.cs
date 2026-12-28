using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Features.MediaLibrary.Data;
using ProjectManagement.Features.MediaLibrary.Domain;

namespace ProjectManagement.Services.Activities;

/// <summary>The media-library copy of an activity photo, which has the small and preview sizes.</summary>
public sealed record ActivityMediaAssetReference(long Id, int CacheVersion);

/// <summary>
/// Finds the media-library copies of activity photos. The copies are an optimisation only:
/// when the catalogue is missing or fails, the result is empty and pages fall back to the
/// protected original.
/// </summary>
public static class ActivityPhotoAssetLookup
{
    private const string SourcePrefix = "activity-photo:";

    public static async Task<IReadOnlyDictionary<int, ActivityMediaAssetReference>> LoadAsync(
        MediaLibraryDbContext? mediaLibraryDb,
        IEnumerable<int> attachmentIds,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (mediaLibraryDb is null)
        {
            return new Dictionary<int, ActivityMediaAssetReference>();
        }

        var sourceEntityIds = attachmentIds
            .Distinct()
            .Select(id => $"{SourcePrefix}{id.ToString(CultureInfo.InvariantCulture)}")
            .ToList();

        if (sourceEntityIds.Count == 0)
        {
            return new Dictionary<int, ActivityMediaAssetReference>();
        }

        try
        {
            var rows = await mediaLibraryDb.Assets
                .AsNoTracking()
                .Where(asset => asset.Origin == MediaAssetOrigin.ActivityPhoto
                                && !asset.IsDeleted
                                && asset.IsAvailable
                                && sourceEntityIds.Contains(asset.SourceEntityId))
                .Select(asset => new { asset.Id, asset.SourceEntityId, asset.CacheVersion })
                .ToListAsync(cancellationToken);

            var result = new Dictionary<int, ActivityMediaAssetReference>();
            foreach (var row in rows)
            {
                if (row.SourceEntityId.StartsWith(SourcePrefix, StringComparison.Ordinal)
                    && int.TryParse(row.SourceEntityId[SourcePrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var attachmentId))
                {
                    result[attachmentId] = new ActivityMediaAssetReference(row.Id, row.CacheVersion);
                }
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Media catalogue unavailable while resolving Activity photo thumbnails.");
            return new Dictionary<int, ActivityMediaAssetReference>();
        }
    }
}
