using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Configuration;
using ProjectManagement.Services;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Training;

/// <summary>Records to check: the page lists them, a person decides (docs/ux/training.md).</summary>
[Authorize(Policy = ProjectOfficeReportsPolicies.ManageTrainingTracker)]
public sealed class ChecksModel(TrainingRecordCheckService checks, TrainingWriteService writer, IUserContext userContext, IOptionsSnapshot<TrainingTrackerOptions> options) : PageModel
{
    /// <summary>People shown at once: a longer backlog comes back after each round, and the form stays within the server's limits.</summary>
    public const int PageLimit = 500;

    public TrainingRecordChecks Checks { get; private set; } = null!;

    /// <summary>The ticked people, each with the category shown beside them: "12:1".</summary>
    [BindProperty]
    public string[] People { get; set; } = Array.Empty<string>();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return RedirectToPage("./Index");
        }

        Checks = await checks.GetAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userContext.UserId))
        {
            return Challenge();
        }

        if (!options.Value.Enabled)
        {
            return RedirectToPage("./Index");
        }

        var confirmed = new Dictionary<int, TrainingCategory>();
        foreach (var parts in People.Select(person => person?.Split(':') ?? Array.Empty<string>()))
        {
            if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                && byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var category) && category <= 2)
            {
                confirmed[id] = (TrainingCategory)category;
            }
        }

        if (confirmed.Count == 0)
        {
            TempData["ToastError"] = "Tick the people to correct first.";
            return RedirectToPage();
        }

        try
        {
            var changed = await writer.SetCategoriesFromRankAsync(confirmed, userContext.UserId, cancellationToken);
            var left = confirmed.Count - changed;
            var skipped = left > 0 ? $" {left} changed since you opened the page and {(left == 1 ? "was" : "were")} left as {(left == 1 ? "it is" : "they are")}." : string.Empty;
            TempData["ToastMessage"] = changed switch
            {
                0 => "Nothing corrected: these records changed since you opened the page.",
                1 => "1 person corrected. The totals now follow." + skipped,
                _ => $"{changed} people corrected. The totals now follow." + skipped
            };
        }
        catch (DbUpdateException)
        {
            TempData["ToastError"] = "Someone changed one of these trainings meanwhile, so nothing was corrected. Please try again.";
        }

        return RedirectToPage();
    }

    public static string Label(TrainingCategory category) => category switch
    {
        TrainingCategory.Officer => "Officer",
        TrainingCategory.JuniorCommissionedOfficer => "JCO",
        _ => "OR"
    };

    public static string Dot(TrainingCategory category) => category switch
    {
        TrainingCategory.Officer => "o",
        TrainingCategory.JuniorCommissionedOfficer => "j",
        _ => "r"
    };
}
