using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using ProjectManagement.Models.Execution;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Arpp;
using ProjectManagement.Utilities;
using ProjectManagement.ViewModels;

namespace ProjectManagement.Pages.Projects.Procurement
{
    [Authorize(Roles = "Admin,HoD,Project Officer")]
    [ValidateAntiForgeryToken]
    public class EditModel : PageModel
    {
        private readonly ProjectFactsService _facts;
        private readonly UserManager<ApplicationUser> _users;
        private readonly ApplicationDbContext _db;
        private readonly ILogger<EditModel> _logger;
        private readonly ProcurementFactAvailabilityService _factAvailability;

        public EditModel(
            ProjectFactsService facts,
            UserManager<ApplicationUser> users,
            ApplicationDbContext db,
            ILogger<EditModel> logger,
            ProcurementFactAvailabilityService? factAvailability = null)
        {
            _factAvailability = factAvailability ?? ProcurementFactAvailabilityService.Create(db);
            _facts = facts ?? throw new ArgumentNullException(nameof(facts));
            _users = users ?? throw new ArgumentNullException(nameof(users));
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        [BindProperty]
        public ProcurementEditInput Input { get; set; } = new();

        // The figures as they were when the form was opened. Not sent by a page that was opened
        // before the form carried them.
        [BindProperty]
        public ProcurementEditInput? Original { get; set; }

        // Without posted values the binder still creates an empty object; the form always names its project.
        private bool HasOriginal => Original?.ProjectId == Input.ProjectId;

        // Set when the editor was opened from the Project Officer briefing desk.
        [BindProperty(SupportsGet = true)]
        public string? ReturnUrl { get; set; }

        public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
        {
            var projectExists = await _db.Projects.AnyAsync(p => p.Id == id, ct);
            if (!projectExists)
            {
                return NotFound();
            }

            return RedirectToPage("/Projects/Overview", new { id, oc = "procurement" });
        }

        public async Task<IActionResult> OnPostAsync(int id, CancellationToken ct)
        {
            if (id != Input.ProjectId)
            {
                return BadRequest();
            }

            var userId = _users.GetUserId(User);
            if (userId is null)
            {
                return Forbid();
            }

            var project = await _db.Projects
                .AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => new { p.LeadPoUserId })
                .SingleOrDefaultAsync(ct);

            if (project is null)
            {
                return NotFound();
            }

            // A Project Officer may edit only the project they lead; the role alone is not enough.
            var isAssignedProjectOfficer = string.Equals(project.LeadPoUserId, userId, StringComparison.OrdinalIgnoreCase);
            if (!User.IsInRole("Admin") && !User.IsInRole("HoD") && !isAssignedProjectOfficer)
            {
                _logger.LogWarning(
                    "User {UserId} attempted to edit procurement details for project {ProjectId} without permission.",
                    userId,
                    id);
                return Forbid();
            }

            var fields = BuildFields(userId, ct);

            var unreadable = fields.Where(field => IsUnreadable(field.Key)).Select(field => field.Label).ToList();
            if (unreadable.Count > 0)
            {
                KeepTypedValues(id, fields);
                return Back(id, error: $"Nothing was saved. Check {string.Join(", ", unreadable)}. An amount takes digits only, without commas or units.");
            }

            if (!ModelState.IsValid)
            {
                KeepTypedValues(id, fields);
                return Back(id, error: "Unable to save procurement details. Please review your input.");
            }

            // Only what this person changed is saved. The form sends each figure as it was when
            // the page opened, so an untouched figure never overwrites a colleague's newer one.
            // A page opened before this rule sends no such figures; it keeps the earlier
            // behaviour, where every figure sent is saved and a blank is ignored.
            var changes = fields.Where(field => !HasOriginal
                    ? field.Typed is not null
                    : !Equals(field.Typed, field.Opened))
                .ToList();

            if (changes.Count == 0)
            {
                return Back(id, success: "No procurement details were changed.");
            }

            // Same rule as the form's locks: a stage's figure opens once the stage has started
            // (or can be completed directly), so it can be recorded before completion is requested.
            var canRecordFact = await _factAvailability.GetRecordableStagesAsync(id, ct);
            var errors = new List<string>();

            foreach (var field in changes)
            {
                if (field.StageCode == ProcurementStageRules.StageForIpaCost && await _db.ArppPublishedEntries
                        .AsNoTracking()
                        .AnyAsync(entry => entry.ProjectId == id, ct))
                {
                    errors.Add("IPA Cost is managed through ARPP for this project and cannot be edited here.");
                }
                else if (!canRecordFact(field.StageCode))
                {
                    errors.Add($"{field.Label} cannot be recorded until {ProcurementStageRules.StageName(field.StageCode)} has started.");
                }
            }

            if (errors.Count > 0)
            {
                KeepTypedValues(id, fields);
                return Back(id, error: string.Join(" ", errors));
            }

            if (Input.SupplyOrderDate is { } date && date > DateOnly.FromDateTime(IstClock.ToIst(DateTime.UtcNow))
                && changes.Any(field => field.Key == nameof(ProcurementEditInput.SupplyOrderDate)))
            {
                KeepTypedValues(id, fields);
                return Back(id, error: "Supply Order Date cannot be in the future.");
            }

            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            try
            {
                // Two people saving at the same moment take turns, so the comparison below holds.
                if (_db.Database.IsNpgsql())
                {
                    await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Projects\" WHERE \"Id\" = {id} FOR UPDATE", ct);
                }

                if (HasOriginal)
                {
                    foreach (var field in changes)
                    {
                        var stored = await _facts.GetProcurementFactAsync(id, field.StageCode, ct);
                        if (!Equals(stored, field.Opened) && !Equals(stored, field.Typed))
                        {
                            errors.Add($"{field.Label} was changed by someone else to {Describe(stored)} after you opened this page.");
                        }
                    }

                    if (errors.Count > 0)
                    {
                        await RollbackSafelyAsync(tx, id, CancellationToken.None);
                        KeepTypedValues(id, fields);
                        return Back(id, error: $"Nothing was saved. {string.Join(" ", errors)} Your entries are still in the form; save again to replace the newer figure.");
                    }
                }

                foreach (var field in changes)
                {
                    if (field.Typed is null)
                    {
                        await _facts.ClearProcurementFactAsync(id, field.StageCode, userId, ct);
                    }
                    else
                    {
                        await field.Save(id);
                    }
                }

                await tx.CommitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                await RollbackSafelyAsync(tx, id, CancellationToken.None);
                throw;
            }
            catch (ArppManagedIpaException)
            {
                await RollbackSafelyAsync(tx, id, CancellationToken.None);
                KeepTypedValues(id, fields);
                return Back(id, error: "IPA Cost is managed through ARPP for this project and cannot be edited here.");
            }
            catch (DbUpdateException ex)
            {
                await RollbackSafelyAsync(tx, id, CancellationToken.None);

                var postgres = FindPostgresException(ex);
                _logger.LogError(
                    ex,
                    "Database rejected procurement details for project {ProjectId}. SqlState={SqlState}; Constraint={Constraint}; Table={Table}.",
                    id,
                    postgres?.SqlState,
                    postgres?.ConstraintName,
                    postgres?.TableName);

                KeepTypedValues(id, fields);
                return Back(id, error: string.Equals(
                    postgres?.ConstraintName,
                    "CK_ProjectStages_CompletedHasDate",
                    StringComparison.Ordinal)
                    ? "Procurement details could not be saved because the project-stage database rule is not aligned. The application update must complete its pending migration before retrying."
                    : "Procurement details could not be saved because the database rejected the update. No changes were committed.");
            }
            catch (Exception ex)
            {
                await RollbackSafelyAsync(tx, id, CancellationToken.None);
                _logger.LogError(ex, "Failed to save procurement details for project {ProjectId}.", id);

                KeepTypedValues(id, fields);
                return Back(id, error: "Procurement details could not be saved. No changes were committed. Please try again or contact the administrator if the problem persists.");
            }

            return Back(id, success: "Procurement details updated.");
        }

        // SECTION: The figures of the form
        private sealed record ProcurementField(
            string Key, string Label, string StageCode, object? Typed, object? Opened, Func<int, Task> Save);

        private IReadOnlyList<ProcurementField> BuildFields(string userId, CancellationToken ct) => new[]
        {
            new ProcurementField(nameof(Input.IpaCost), "IPA cost", ProcurementStageRules.StageForIpaCost, Input.IpaCost, Original?.IpaCost,
                id => _facts.UpsertIpaCostAsync(id, Input.IpaCost!.Value, userId, ct)),
            new ProcurementField(nameof(Input.AonCost), "AoN cost", ProcurementStageRules.StageForAonCost, Input.AonCost, Original?.AonCost,
                id => _facts.UpsertAonCostAsync(id, Input.AonCost!.Value, userId, ct)),
            new ProcurementField(nameof(Input.BenchmarkCost), "Benchmark cost", ProcurementStageRules.StageForBenchmarkCost, Input.BenchmarkCost, Original?.BenchmarkCost,
                id => _facts.UpsertBenchmarkCostAsync(id, Input.BenchmarkCost!.Value, userId, ct)),
            new ProcurementField(nameof(Input.L1Cost), "L1 cost", ProcurementStageRules.StageForL1Cost, Input.L1Cost, Original?.L1Cost,
                id => _facts.UpsertL1CostAsync(id, Input.L1Cost!.Value, userId, ct)),
            new ProcurementField(nameof(Input.PncCost), "PNC cost", ProcurementStageRules.StageForPncCost, Input.PncCost, Original?.PncCost,
                id => _facts.UpsertPncCostAsync(id, Input.PncCost!.Value, userId, ct)),
            new ProcurementField(nameof(Input.SupplyOrderDate), "Supply order date", ProcurementStageRules.StageForSupplyOrder, Input.SupplyOrderDate, Original?.SupplyOrderDate,
                id => _facts.UpsertSupplyOrderDateAsync(id, Input.SupplyOrderDate!.Value, userId, ct))
        };

        private bool IsUnreadable(string key)
            => ModelState.TryGetValue($"{nameof(Input)}.{key}", out var entry) && entry.Errors.Count > 0;

        private static string Describe(object? value) => value switch
        {
            decimal amount => IndianCurrencyFormatter.FormatCompact(amount),
            DateOnly day => day.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
            _ => "blank"
        };

        // A refused save goes back to the form with what was typed (ProcurementEditRecovery).
        private void KeepTypedValues(int id, IReadOnlyList<ProcurementField> fields)
        {
            // Without the opened figures there is no telling what was typed from what was old.
            if (!HasOriginal || !Request.HasFormContentType)
            {
                return;
            }

            var typed = new Dictionary<string, string>();
            foreach (var key in fields.Select(field => field.Key))
            {
                if (Request.Form.TryGetValue($"{nameof(Input)}.{key}", out var value) &&
                    value.ToString().Trim() != Request.Form[$"{nameof(Original)}.{key}"].ToString().Trim())
                {
                    typed[key] = value.ToString();
                }
            }

            TempData[ProcurementEditRecovery.TempDataKey] = ProcurementEditRecovery.Write(id, typed);
        }

        // SECTION: Return destination
        // The briefing desk sends a /Workspace return address; anything else (or nothing)
        // goes to Project Overview.
        private IActionResult Back(int id, string? error = null, string? success = null)
        {
            // A refused save opens the form on Project Overview with the entries in it: the desk
            // offers the form only while a figure is missing, so it may no longer be there.
            var deskUrl = TempData.ContainsKey(ProcurementEditRecovery.TempDataKey) && error is not null
                ? null
                : DeskReturnUrl(ReturnUrl);
            if (deskUrl is null)
            {
                if (error is not null)
                {
                    TempData["Error"] = error;
                }
                else if (success is not null)
                {
                    TempData["Flash"] = success;
                }

                // Saved: back to the page. Refused: the form opens again with the entries in it.
                return error is null
                    ? RedirectToPage("/Projects/Overview", new { id })
                    : RedirectToPage("/Projects/Overview", new { id, oc = "procurement" });
            }

            if (error is not null)
            {
                TempData["ToastError"] = error;
            }
            else if (success is not null)
            {
                TempData["ToastSuccess"] = success;
            }

            return LocalRedirect(deskUrl);
        }

        internal static string? DeskReturnUrl(string? returnUrl)
            => ProjectManagement.Services.Workspace.WorkspaceRouteHelper.SafeDeskReturnUrl(returnUrl);

        private async Task RollbackSafelyAsync(
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
            int projectId,
            CancellationToken ct)
        {
            try
            {
                await transaction.RollbackAsync(ct);
            }
            catch (Exception rollbackException)
            {
                _logger.LogError(
                    rollbackException,
                    "Rollback failed after procurement update error for project {ProjectId}.",
                    projectId);
            }
        }

        private static PostgresException? FindPostgresException(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is PostgresException postgres)
                {
                    return postgres;
                }
            }

            return null;
        }
    }
}
