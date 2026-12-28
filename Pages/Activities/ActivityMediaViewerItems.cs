using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models.Activities;
using ProjectManagement.ViewModels;

namespace ProjectManagement.Pages.Activities;

// An activity's photos for the shared full-screen viewer (Pages/Shared/_MediaViewer.cshtml), so
// the activity page opens the same viewer as Visits, Photos and the project pages.
public static class ActivityMediaViewerItems
{
    public const string Group = "activity-photos";

    public static string KeyFor(int attachmentId) => "photo-" + attachmentId.ToString(CultureInfo.InvariantCulture);

    public static IReadOnlyList<MediaViewerItemViewModel> ForPhotos(
        Activity activity,
        IReadOnlyList<DetailsModel.ActivityPhotoViewModel> photosInGalleryOrder)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(photosInGalleryOrder);

        var context = activity.ScheduledStartUtc is { } start
            ? $"{activity.Title} · {IstClock.ToIst(start).ToString("d MMM yyyy", CultureInfo.InvariantCulture)}"
            : activity.Title;

        return photosInGalleryOrder
            .Select((photo, index) => new MediaViewerItemViewModel(
                KeyFor(photo.Id),
                ProjectMediaViewerItems.PhotoKind,
                photo.PreviewUrl,
                $"Photo {index + 1}",
                $"Photo of {activity.Title}",
                context,
                photo.UploadedAtUtc == default
                    ? null
                    : "Added " + IstClock.ToIst(photo.UploadedAtUtc).ToString("d MMM yyyy", CultureInfo.InvariantCulture),
                photo.OriginalUrl,
                photo.DownloadUrl,
                null))
            .ToList();
    }
}
