using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Services;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Training;

/// <summary>Records to check: the page lists them, a person decides (docs/ux/training.md).</summary>
[Authorize(Policy = ProjectOfficeReportsPolicies.ManageTrainingTracker)]
public sealed class ChecksModel(TrainingRecordCheckService checks, TrainingWriteService writer, IUserContext userContext) : PageModel
{
    public TrainingRecordChecks Checks { get; private set; } = null!;

    [BindProperty]
    public int[] People { get; set; } = Array.Empty<int>();

    public async Task OnGetAsync(CancellationToken cancellationToken) => Checks = await checks.GetAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userContext.UserId))
        {
            return Challenge();
        }

        if (People.Length == 0)
        {
            TempData["ToastError"] = "Tick the people to correct first.";
            return RedirectToPage();
        }

        try
        {
            var changed = await writer.SetCategoriesFromRankAsync(People, userContext.UserId, cancellationToken);
            TempData["ToastMessage"] = changed switch
            {
                0 => "Nothing to change: these records were already corrected.",
                1 => "1 person corrected. The totals now follow.",
                _ => $"{changed} people corrected. The totals now follow."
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
