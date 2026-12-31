using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Services;
using ProjectManagement.Infrastructure.Ui;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Training;

[Authorize(Policy = ProjectOfficeReportsPolicies.ManageTrainingTracker)]
[ValidateAntiForgeryToken]
public class ManageModel : PageModel
{
    private readonly IOptionsSnapshot<TrainingTrackerOptions> _options;
    private readonly ApplicationDbContext _db;
    private readonly TrainingTrackerReadService _readService;
    private readonly TrainingWriteService _writeService;
    private readonly IUserContext _userContext;

    private static readonly JsonSerializerOptions RosterSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private const string RosterProcessingErrorMessage = "The roster could not be processed.";

    public ManageModel(
        IOptionsSnapshot<TrainingTrackerOptions> options,
        ApplicationDbContext db,
        TrainingTrackerReadService readService,
        TrainingWriteService writeService,
        IUserContext userContext)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _readService = readService ?? throw new ArgumentNullException(nameof(readService));
        _writeService = writeService ?? throw new ArgumentNullException(nameof(writeService));
        _userContext = userContext ?? throw new ArgumentNullException(nameof(userContext));
    }

    public bool IsFeatureEnabled { get; private set; }

    public Guid? TrainingId { get; private set; }

    [BindProperty]
    public InputModel Input { get; set; } = InputModel.CreateDefault();

    public IReadOnlyList<SelectListItem> TrainingTypes { get; private set; } = Array.Empty<SelectListItem>();

    public IReadOnlyList<SelectListItem> ProjectOptions { get; private set; } = Array.Empty<SelectListItem>();

    public TrainingDeleteRequestSummary? PendingDeleteRequest { get; private set; }

    /// <summary>Someone else saved this training after the page was opened.</summary>
    public bool ChangedElsewhere { get; private set; }

    /// <summary>The roster boxes to mark, as JSON for manage.js: [{ index, field, message }].</summary>
    public string RosterErrorsJson { get; private set; } = "[]";

    /// <summary>Rank to category, for manage.js: the one rule in <see cref="TrainingRanks"/>.</summary>
    public static string RankCategoriesJson { get; } = JsonSerializer.Serialize(TrainingRanks.Categories.ToDictionary(pair => pair.Key, pair => (int)pair.Value));

    public async Task<IActionResult> OnGetAsync(Guid? id, CancellationToken cancellationToken)
    {
        IsFeatureEnabled = _options.Value.Enabled;
        TrainingId = id;

        if (!IsFeatureEnabled)
        {
            PendingDeleteRequest = null;
            await LoadOptionsAsync(cancellationToken);
            return Page();
        }

        if (!id.HasValue)
        {
            Input = InputModel.CreateDefault();
            PendingDeleteRequest = null;
            await LoadOptionsAsync(cancellationToken);
            return Page();
        }

        var existing = await _readService.GetEditorAsync(id.Value, cancellationToken);
        if (existing is null)
        {
            TempData.ToastError("The requested training could not be found.");
            return RedirectToPage("./Index");
        }

        Input = InputModel.FromEditor(existing);
        ApplyPendingDeleteRequest(existing.PendingDeleteRequest);
        await LoadOptionsAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken cancellationToken)
    {
        IsFeatureEnabled = _options.Value.Enabled;
        TrainingId = Input?.Id;

        if (!IsFeatureEnabled)
        {
            ModelState.AddModelError(string.Empty, "The training tracker is currently disabled.");
        }

        if (Input is null)
        {
            Input = InputModel.CreateDefault();
        }

        var trainingTypeRequirements = (await _readService.GetTrainingTypesAsync(cancellationToken, Input.TrainingTypeId))
            .ToDictionary(option => option.Id, option => option.RequiresProjectSelection);

        DropHiddenFields(Input);
        ValidateInput(Input, trainingTypeRequirements);
        await ValidateBuildProjectSelectionAsync(cancellationToken);

        // The roster is read even for a totals-only save, so a refused save can show it again.
        if (!TryDeserializeRosterPayload(Input.RosterPayload, out var rosterRows, out var rosterError) && !Input.IsLegacyRecord)
        {
            ModelState.AddModelError(string.Empty, rosterError ?? RosterProcessingErrorMessage);
        }

        ShowPostedRoster(Input, rosterRows);

        if (!ModelState.IsValid)
        {
            return await RefusedAsync(cancellationToken);
        }

        byte[]? expectedRowVersion = null;
        if (Input.Id.HasValue)
        {
            expectedRowVersion = DecodeRowVersion(Input.RowVersion);
            if (expectedRowVersion is null)
            {
                ModelState.AddModelError(string.Empty, "The record could not be updated because its version is missing. Open it again and retry.");
                return await RefusedAsync(cancellationToken);
            }
        }

        // The training and its roster are stored together or not at all.
        var result = await _writeService.SaveAsync(
            Input.Id,
            Input.ToCommand(),
            Input.IsLegacyRecord ? null : rosterRows,
            expectedRowVersion,
            _userContext.UserId ?? string.Empty,
            cancellationToken);

        if (!result.IsSuccess)
        {
            await AddFailureAsync(result, cancellationToken);
            return await RefusedAsync(cancellationToken);
        }

        TrainingId = result.TrainingId;
        TempData.ToastSuccess(Input.Id.HasValue ? "Training updated." : "Training created.");
        return Input.Id.HasValue
            ? RedirectToPage("./View", new { id = result.TrainingId })
            : RedirectToPage("./Index");
    }

    // A refused save shows the page again with everything as it was typed.
    private async Task<IActionResult> RefusedAsync(CancellationToken cancellationToken)
    {
        if (Input.Id is { } id)
        {
            var stored = await _readService.GetEditorAsync(id, cancellationToken);
            ApplyPendingDeleteRequest(stored?.PendingDeleteRequest);
        }

        await LoadOptionsAsync(cancellationToken);
        return Page();
    }

    // Fields the chosen options hide must not stop a save, or bring back an old value later.
    private void DropHiddenFields(InputModel input)
    {
        if (input.ScheduleMode == TrainingScheduleMode.DateRange)
        {
            input.TrainingMonth = null;
            input.TrainingYear = null;
            Forget(nameof(InputModel.TrainingMonth), nameof(InputModel.TrainingYear));
        }
        else if (input.ScheduleMode == TrainingScheduleMode.MonthAndYear)
        {
            input.StartDate = null;
            input.EndDate = null;
            Forget(nameof(InputModel.StartDate), nameof(InputModel.EndDate));
        }

        if (!input.IsLegacyRecord)
        {
            input.LegacyOfficerCount = 0;
            input.LegacyJcoCount = 0;
            input.LegacyOrCount = 0;
            Forget(nameof(InputModel.LegacyOfficerCount), nameof(InputModel.LegacyJcoCount), nameof(InputModel.LegacyOrCount));
        }

        void Forget(params string[] fields)
        {
            foreach (var field in fields)
            {
                ModelState.Remove($"{nameof(Input)}.{field}");
            }
        }
    }

    private static void ShowPostedRoster(InputModel input, List<TrainingRosterRow> rows)
    {
        var (officers, jcos, ors, total) = CalculateRosterCounters(rows);
        input.HasRoster = rows.Count > 0;
        input.Roster = CloneRoster(rows);
        input.RosterPayload = SerializeRosterPayload(input.Roster);
        input.CounterOfficers = officers;
        input.CounterJcos = jcos;
        input.CounterOrs = ors;
        input.CounterTotal = total;
        input.CounterSource = rows.Count > 0 ? TrainingCounterSource.Roster : TrainingCounterSource.Legacy;
    }

    // Keyed the way the fields are ("Input.StartDate"), so each message shows beside its field.
    private void AddFieldError(string field, string message)
        => ModelState.AddModelError($"{nameof(Input)}.{field}", message);

    public async Task<IActionResult> OnPostRequestDeleteAsync(DeleteRequestForm form, CancellationToken cancellationToken)
    {
        if (form is null || form.TrainingId == Guid.Empty)
        {
            TempData.ToastError("The training could not be identified.");
            return RedirectToPage("./Manage", new { id = form?.TrainingId ?? Guid.Empty });
        }

        if (string.IsNullOrWhiteSpace(form.Reason))
        {
            TempData.ToastError("Provide a reason for the delete request.");
            return RedirectToPage("./Manage", new { id = form.TrainingId });
        }

        var expectedRowVersion = DecodeRowVersion(form.RowVersion);
        if (expectedRowVersion is null)
        {
            TempData.ToastError("We could not verify the training details. Reload and try again.");
            return RedirectToPage("./Manage", new { id = form.TrainingId });
        }

        var userId = _userContext.UserId;
        if (string.IsNullOrWhiteSpace(userId))
        {
            TempData.ToastError("You are not signed in or your session has expired.");
            return RedirectToPage("./Manage", new { id = form.TrainingId });
        }

        var result = await _writeService.RequestDeleteAsync(
            form.TrainingId,
            form.Reason,
            expectedRowVersion,
            userId,
            cancellationToken);

        if (!result.IsSuccess)
        {
            var message = result.FailureCode switch
            {
                TrainingDeleteFailureCode.TrainingNotFound => "The training could not be found.",
                TrainingDeleteFailureCode.ConcurrencyConflict => "The training was updated by another user. Reload and try again.",
                TrainingDeleteFailureCode.PendingRequestExists => "A delete request is already pending for this training.",
                TrainingDeleteFailureCode.InvalidReason => "Provide a reason for the delete request.",
                TrainingDeleteFailureCode.MissingUserId => "You are not signed in or your session has expired.",
                _ => result.ErrorMessage ?? "The delete request could not be submitted."
            };

            TempData.ToastError(message);
        }
        else
        {
            TempData.ToastInfo("Delete request submitted for approval.");
        }

        return RedirectToPage("./Manage", new { id = form.TrainingId });
    }

    private async Task AddFailureAsync(TrainingSaveResult result, CancellationToken cancellationToken)
    {
        switch (result.FailureCode)
        {
            case TrainingMutationFailureCode.TrainingTypeNotFound:
                AddFieldError(nameof(InputModel.TrainingTypeId), "Select a training type.");
                break;
            case TrainingMutationFailureCode.TrainingTypeInactive:
                AddFieldError(nameof(InputModel.TrainingTypeId), "The selected training type is inactive.");
                break;
            case TrainingMutationFailureCode.InvalidProjects:
                AddFieldError(nameof(InputModel.ProjectIds), result.ErrorMessage ?? "One or more selected projects are invalid.");
                break;
            case TrainingMutationFailureCode.TrainingNotFound:
                ModelState.AddModelError(string.Empty, "The training could not be found.");
                break;
            case TrainingMutationFailureCode.ConcurrencyConflict:
                await AcceptNewerVersionAsync(cancellationToken);
                break;
            case TrainingMutationFailureCode.InvalidRoster:
                foreach (var error in result.RosterErrors)
                {
                    ModelState.AddModelError(string.Empty, error.Message);
                }

                RosterErrorsJson = JsonSerializer.Serialize(result.RosterErrors, RosterSerializerOptions);
                break;
            case TrainingMutationFailureCode.MissingUserId:
                ModelState.AddModelError(string.Empty, "The current user is not recognized.");
                break;
            case TrainingMutationFailureCode.InvalidSchedule:
                var scheduleMessage = result.ErrorMessage ?? "Provide a start and end date with the end date on or after the start date, or specify a training month and year.";
                if (Input?.ScheduleMode == TrainingScheduleMode.MonthAndYear)
                {
                    AddFieldError(nameof(InputModel.TrainingMonth), scheduleMessage);
                    AddFieldError(nameof(InputModel.TrainingYear), scheduleMessage);
                }
                else
                {
                    AddFieldError(nameof(InputModel.StartDate), scheduleMessage);
                    AddFieldError(nameof(InputModel.EndDate), scheduleMessage);
                }
                break;
            case TrainingMutationFailureCode.InvalidLegacyCounts:
                var legacyMessage = result.ErrorMessage ?? "Legacy counts cannot be negative.";
                AddFieldError(nameof(InputModel.LegacyOfficerCount), legacyMessage);
                AddFieldError(nameof(InputModel.LegacyJcoCount), legacyMessage);
                AddFieldError(nameof(InputModel.LegacyOrCount), legacyMessage);
                break;
            default:
                if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    ModelState.AddModelError(string.Empty, result.ErrorMessage);
                }
                break;
        }
    }

    // Keep what was typed and take the newer version, so a second Save is a deliberate choice.
    private async Task AcceptNewerVersionAsync(CancellationToken cancellationToken)
    {
        var stored = Input.Id is { } id ? await _readService.GetEditorAsync(id, cancellationToken) : null;
        if (stored is null)
        {
            ModelState.AddModelError(string.Empty, "This training has been deleted since you opened it.");
            return;
        }

        Input.RowVersion = Convert.ToBase64String(stored.RowVersion);
        ModelState.Remove($"{nameof(Input)}.{nameof(InputModel.RowVersion)}");
        ChangedElsewhere = true;
        ModelState.AddModelError(string.Empty,
            "Someone else changed this training after you opened it. Your entries are still here. Save again to replace their changes with yours.");
    }

    private async Task LoadOptionsAsync(CancellationToken cancellationToken)
    {
        TrainingTypes = (await _readService.GetTrainingTypesAsync(cancellationToken, Input?.TrainingTypeId))
            .Select(option => new SelectListItem(option.Name, option.Id.ToString()))
            .ToList();

        ProjectOptions = (await _readService.GetProjectOptionsAsync(Input?.ProjectIds, cancellationToken))
            .Select(option => new SelectListItem(option.Name, option.Id.ToString()))
            .ToList();
    }

    private async Task ValidateBuildProjectSelectionAsync(CancellationToken cancellationToken)
    {
        // ------------------------------------------------------------
        // SECTION: Enforce linked project policy (new projects only)
        // ------------------------------------------------------------
        var submittedProjectIds = (Input?.ProjectIds ?? new List<int>())
            .Distinct()
            .ToList();

        if (submittedProjectIds.Count == 0)
        {
            return;
        }

        var submittedBuildProjectIds = await _db.Projects
            .AsNoTracking()
            .Where(project => submittedProjectIds.Contains(project.Id)
                && !project.IsDeleted
                && !project.IsArchived
                && project.IsBuild)
            .Select(project => project.Id)
            .ToListAsync(cancellationToken);

        if (submittedBuildProjectIds.Count == 0)
        {
            return;
        }

        if (!Input!.Id.HasValue)
        {
            AddFieldError(nameof(InputModel.ProjectIds),
                "Build (repeat or remanufacture) projects cannot be linked. Only new projects are allowed.");
            return;
        }

        var existingLinkedProjectIds = await _db.Trainings
            .AsNoTracking()
            .Where(training => training.Id == Input.Id.Value)
            .SelectMany(training => training.ProjectLinks.Select(link => link.ProjectId))
            .ToListAsync(cancellationToken);

        var newlyAddedBuildProjectIds = submittedBuildProjectIds
            .Except(existingLinkedProjectIds)
            .ToList();

        if (newlyAddedBuildProjectIds.Count > 0)
        {
            AddFieldError(nameof(InputModel.ProjectIds),
                "Build (repeat or remanufacture) projects cannot be newly added. Existing linked build projects may remain.");
        }
    }

    private static byte[]? DecodeRowVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static void ApplyRosterMetadata(InputModel model, TrainingEditorData editor)
    {
        model.Roster = CloneRoster(editor.Roster);
        model.HasRoster = editor.HasRoster;
        model.CounterOfficers = editor.CounterOfficers;
        model.CounterJcos = editor.CounterJcos;
        model.CounterOrs = editor.CounterOrs;
        model.CounterTotal = editor.CounterTotal;
        model.CounterSource = editor.CounterSource;
        model.RosterPayload = SerializeRosterPayload(model.Roster);
    }

    private void ApplyPendingDeleteRequest(TrainingDeleteRequestSummary? summary)
    {
        PendingDeleteRequest = summary is { Status: TrainingDeleteRequestStatus.Pending }
            ? summary
            : null;
    }

    private static List<TrainingRosterRow> CloneRoster(IReadOnlyList<TrainingRosterRow> roster)
    {
        if (roster is null || roster.Count == 0)
        {
            return new List<TrainingRosterRow>();
        }

        return roster
            .Select(row => new TrainingRosterRow
            {
                Id = row.Id,
                ArmyNumber = row.ArmyNumber,
                Rank = row.Rank,
                Name = row.Name,
                UnitName = row.UnitName,
                Category = row.Category
            })
            .ToList();
    }

    private static string SerializeRosterPayload(IEnumerable<TrainingRosterRow> roster)
    {
        var payload = roster?
            .Select(row => new RosterPayloadRow
            {
                Id = row.Id,
                ArmyNumber = row.ArmyNumber,
                Rank = row.Rank,
                Name = row.Name,
                UnitName = row.UnitName,
                Category = row.Category
            })
            .ToList() ?? new List<RosterPayloadRow>();

        var json = JsonSerializer.Serialize(payload, RosterSerializerOptions);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    private static bool TryDeserializeRosterPayload(string? payload, out List<TrainingRosterRow> rows, out string? errorMessage)
    {
        rows = new List<TrainingRosterRow>();
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(payload))
        {
            return true;
        }

        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            errorMessage = RosterProcessingErrorMessage;
            return false;
        }

        try
        {
            var json = Encoding.UTF8.GetString(raw);
            var parsed = JsonSerializer.Deserialize<List<RosterPayloadRow>>(json, RosterSerializerOptions) ?? new List<RosterPayloadRow>();
            rows = parsed
                .Select(row => new TrainingRosterRow
                {
                    Id = row.Id,
                    ArmyNumber = string.IsNullOrWhiteSpace(row.ArmyNumber) ? null : row.ArmyNumber,
                    Rank = row.Rank ?? string.Empty,
                    Name = row.Name ?? string.Empty,
                    UnitName = row.UnitName ?? string.Empty,
                    Category = NormalizeCategory(row.Category)
                })
                .ToList();

            return true;
        }
        catch (JsonException)
        {
            errorMessage = RosterProcessingErrorMessage;
            return false;
        }
    }

    private static (int Officers, int Jcos, int Ors, int Total) CalculateRosterCounters(IEnumerable<TrainingRosterRow> rows)
    {
        var officers = 0;
        var jcos = 0;
        var ors = 0;

        foreach (var row in rows)
        {
            switch (row.Category)
            {
                case 0:
                    officers += 1;
                    break;
                case 1:
                    jcos += 1;
                    break;
                default:
                    ors += 1;
                    break;
            }
        }

        var total = officers + jcos + ors;
        return (officers, jcos, ors, total);
    }

    private static byte NormalizeCategory(int? category)
    {
        return category switch
        {
            0 => (byte)0,
            1 => (byte)1,
            _ => (byte)2
        };
    }

    private sealed class RosterPayloadRow
    {
        public int? Id { get; set; }

        public string? ArmyNumber { get; set; }

        public string? Rank { get; set; }

        public string? Name { get; set; }

        public string? UnitName { get; set; }

        public int? Category { get; set; }
    }

    private void ValidateInput(InputModel input, IReadOnlyDictionary<Guid, bool> trainingTypeRequirements)
    {
        if (input.TrainingTypeId == Guid.Empty)
        {
            // Replaces the framework's "The value '' is invalid."
            ModelState.Remove($"{nameof(Input)}.{nameof(InputModel.TrainingTypeId)}");
            AddFieldError(nameof(InputModel.TrainingTypeId), "Select a training type.");
        }

        if (input.ScheduleMode == TrainingScheduleMode.DateRange)
        {
            if (!input.StartDate.HasValue)
            {
                AddFieldError(nameof(InputModel.StartDate), "Enter a start date.");
            }

            if (!input.EndDate.HasValue)
            {
                AddFieldError(nameof(InputModel.EndDate), "Enter an end date.");
            }

            foreach (var (field, date) in new[] { (nameof(InputModel.StartDate), input.StartDate), (nameof(InputModel.EndDate), input.EndDate) })
            {
                if (date is { Year: < 2000 or > 2100 })
                {
                    AddFieldError(field, "Year must be between 2000 and 2100.");
                }
            }

            if (input.StartDate.HasValue && input.EndDate.HasValue && input.EndDate.Value < input.StartDate.Value)
            {
                AddFieldError(nameof(InputModel.EndDate), "End date cannot be earlier than the start date.");
            }

        }
        else if (input.ScheduleMode == TrainingScheduleMode.MonthAndYear)
        {
            if (!input.TrainingMonth.HasValue)
            {
                AddFieldError(nameof(InputModel.TrainingMonth), "Select a month.");
            }
            else if (input.TrainingMonth.Value is < 1 or > 12)
            {
                AddFieldError(nameof(InputModel.TrainingMonth), "Month must be between 1 and 12.");
            }

            if (!input.TrainingYear.HasValue)
            {
                AddFieldError(nameof(InputModel.TrainingYear), "Enter a year.");
            }
            else if (input.TrainingYear.Value is < 2000 or > 2100)
            {
                AddFieldError(nameof(InputModel.TrainingYear), "Year must be between 2000 and 2100.");
            }

        }
        else
        {
            AddFieldError(nameof(InputModel.ScheduleMode), "Select how the training period should be captured.");
        }

        if (input.IsLegacyRecord)
        {
            if (input.LegacyOfficerCount + input.LegacyJcoCount + input.LegacyOrCount <= 0)
            {
                ModelState.AddModelError(string.Empty, "Enter how many attended, or turn off Totals only and list the people.");
            }
        }

        if (input.ProjectIds is null)
        {
            input.ProjectIds = new List<int>();
        }

        if (trainingTypeRequirements.TryGetValue(input.TrainingTypeId, out var requiresProjectSelection) &&
            requiresProjectSelection &&
            input.ProjectIds.Count == 0)
        {
            AddFieldError(nameof(InputModel.ProjectIds), "Select at least one project for simulator trainings.");
        }
    }

    public sealed class DeleteRequestForm
    {
        public Guid TrainingId { get; set; }

        public string Reason { get; set; } = string.Empty;

        public string RowVersion { get; set; } = string.Empty;
    }

    public enum TrainingScheduleMode
    {
        DateRange = 0,
        MonthAndYear = 1
    }

    public sealed class InputModel
    {
        public Guid? Id { get; set; }

        [Display(Name = "Training type")]
        public Guid TrainingTypeId { get; set; }

        [DataType(DataType.Date)]
        [Display(Name = "Start date")]
        public DateOnly? StartDate { get; set; }

        [DataType(DataType.Date)]
        [Display(Name = "End date")]
        public DateOnly? EndDate { get; set; }

        [Range(1, 12)]
        [Display(Name = "Month")]
        public int? TrainingMonth { get; set; }

        [Range(2000, 2100)]
        [Display(Name = "Year")]
        public int? TrainingYear { get; set; }

        [Range(0, int.MaxValue)]
        [Display(Name = "Officers")]
        public int LegacyOfficerCount { get; set; }

        [Range(0, int.MaxValue)]
        [Display(Name = "JCOs")]
        public int LegacyJcoCount { get; set; }

        [Range(0, int.MaxValue)]
        [Display(Name = "ORs")]
        public int LegacyOrCount { get; set; }

        [MaxLength(2000)]
        [Display(Name = "Notes")]
        public string? Notes { get; set; }

        public List<int>? ProjectIds { get; set; } = new();

        public string? RowVersion { get; set; }

        public TrainingScheduleMode ScheduleMode { get; set; } = TrainingScheduleMode.DateRange;

        [Display(Name = "Legacy record")]
        public bool IsLegacyRecord { get; set; }

        public List<TrainingRosterRow> Roster { get; set; } = new();

        public string? RosterPayload { get; set; } = string.Empty;

        public bool HasRoster { get; set; }

        public int CounterOfficers { get; set; }

        public int CounterJcos { get; set; }

        public int CounterOrs { get; set; }

        public int CounterTotal { get; set; }

        public TrainingCounterSource CounterSource { get; set; } = TrainingCounterSource.Legacy;

        public TrainingMutationCommand ToCommand()
        {
            return new TrainingMutationCommand(
                TrainingTypeId,
                ScheduleMode == TrainingScheduleMode.DateRange ? StartDate : null,
                ScheduleMode == TrainingScheduleMode.DateRange ? EndDate : null,
                ScheduleMode == TrainingScheduleMode.MonthAndYear ? TrainingMonth : null,
                ScheduleMode == TrainingScheduleMode.MonthAndYear ? TrainingYear : null,
                LegacyOfficerCount,
                LegacyJcoCount,
                LegacyOrCount,
                Notes,
                ProjectIds ?? new List<int>());
        }

        public static InputModel CreateDefault()
        {
            return new InputModel
            {
                LegacyOfficerCount = 0,
                LegacyJcoCount = 0,
                LegacyOrCount = 0,
                ProjectIds = new List<int>(),
                ScheduleMode = TrainingScheduleMode.DateRange,
                IsLegacyRecord = false,
                Roster = new List<TrainingRosterRow>(),
                RosterPayload = SerializeRosterPayload(Array.Empty<TrainingRosterRow>()),
                HasRoster = false,
                CounterOfficers = 0,
                CounterJcos = 0,
                CounterOrs = 0,
                CounterTotal = 0,
                CounterSource = TrainingCounterSource.Legacy
            };
        }

        public static InputModel FromEditor(TrainingEditorData editor)
        {
            if (editor is null)
            {
                throw new ArgumentNullException(nameof(editor));
            }

            var model = new InputModel
            {
                Id = editor.Id,
                TrainingTypeId = editor.TrainingTypeId,
                StartDate = editor.StartDate,
                EndDate = editor.EndDate,
                TrainingMonth = editor.TrainingMonth,
                TrainingYear = editor.TrainingYear,
                LegacyOfficerCount = editor.LegacyOfficerCount,
                LegacyJcoCount = editor.LegacyJcoCount,
                LegacyOrCount = editor.LegacyOrCount,
                Notes = editor.Notes,
                ProjectIds = editor.ProjectIds.ToList(),
                RowVersion = Convert.ToBase64String(editor.RowVersion)
            };

            ApplyRosterMetadata(model, editor);

            // Totals without names open as totals; a training nobody is listed on yet opens as a roster.
            model.IsLegacyRecord = !model.HasRoster && model.CounterTotal > 0;
            if (model.IsLegacyRecord)
            {
                model.LegacyOfficerCount = model.CounterOfficers;
                model.LegacyJcoCount = model.CounterJcos;
                model.LegacyOrCount = model.CounterOrs;
            }

            if (editor.StartDate.HasValue || editor.EndDate.HasValue)
            {
                model.ScheduleMode = TrainingScheduleMode.DateRange;
            }
            else if (editor.TrainingMonth.HasValue && editor.TrainingYear.HasValue)
            {
                model.ScheduleMode = TrainingScheduleMode.MonthAndYear;
            }

            return model;
        }
    }
}
