using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ProjectManagement.Services.Calendar;
using ProjectManagement.Services.Notifications;
using ProjectManagement.ViewModels.Notifications;

namespace ProjectManagement.ViewComponents;

public sealed class NotificationBellViewComponent : ViewComponent
{
    private readonly UserNotificationService _notifications;
    private readonly LinkGenerator _linkGenerator;
    private readonly CalendarNoticePreference _eventNotices;

    public NotificationBellViewComponent(UserNotificationService notifications, LinkGenerator linkGenerator, CalendarNoticePreference eventNotices)
    {
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _linkGenerator = linkGenerator ?? throw new ArgumentNullException(nameof(linkGenerator));
        _eventNotices = eventNotices ?? throw new ArgumentNullException(nameof(eventNotices));
    }

    public async Task<IViewComponentResult> InvokeAsync(CancellationToken cancellationToken = default)
    {
        var model = HttpContext.User.Identity?.IsAuthenticated == true
            ? await BuildAuthenticatedModelAsync(HttpContext.User, cancellationToken)
            : BuildAnonymousModel();

        return View(model);
    }

    private NotificationBellViewModel BuildAnonymousModel()
    {
        return new NotificationBellViewModel
        {
            IsAuthenticated = false,
            Notifications = Array.Empty<NotificationDisplayModel>(),
            NotificationCenterUrl = _linkGenerator.GetPathByPage(HttpContext, page: "/Notifications/Index") ?? "/Notifications",
            ApiBaseUrl = Url.Content("~/api/notifications"),
            UnreadCountUrl = Url.Content("~/api/notifications/count"),
            HubUrl = Url.Content("~/hubs/notifications"),
            RecentLimit = 10,
        };
    }

    private async Task<NotificationBellViewModel> BuildAuthenticatedModelAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return BuildAnonymousModel();
        }

        // The bell shows RecentLimit entries, but loads a wider window so routine updates can be
        // collapsed into groups that reflect the real volume rather than just the last ten rows.
        const int limit = 10;
        var options = new NotificationListOptions
        {
            Limit = NotificationBellViewModel.GroupingWindow,
            IncludeMuted = false,
            IncludeFilterOptions = false,
            ActionRequiredFirst = true,
        };

        var page = await _notifications.ListPageAsync(principal, userId, options, cancellationToken);
        var displayItems = page.Items
            .Select(NotificationDisplayModel.FromContract)
            .ToList();

        // Switched off, a notice already in the bell must not pop up. Asked only when there is one.
        var eventNoticesOn = !displayItems.Any(item => item.Module == "Calendar" && item.SeenUtc is null)
            || await _eventNotices.IsOnAsync(userId, cancellationToken);

        return new NotificationBellViewModel
        {
            IsAuthenticated = true,
            EventNoticesOn = eventNoticesOn,
            Notifications = displayItems,
            UnreadCount = page.UnreadCount,
            UnseenCount = page.UnseenCount,
            LatestNotificationId = page.LatestNotificationId,
            ListVersion = page.ListVersion,
            NotificationCenterUrl = _linkGenerator.GetPathByPage(HttpContext, page: "/Notifications/Index") ?? "/Notifications",
            ApiBaseUrl = Url.Content("~/api/notifications"),
            UnreadCountUrl = Url.Content("~/api/notifications/count"),
            HubUrl = Url.Content("~/hubs/notifications"),
            RecentLimit = limit,
        };
    }
}
