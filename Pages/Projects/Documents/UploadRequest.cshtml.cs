using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Documents;
using ProjectManagement.Services.Projects;

namespace ProjectManagement.Pages.Projects.Documents;

[Authorize(Roles = "Admin,HoD,Project Officer")]
[AutoValidateAntiforgeryToken]
public class UploadRequestModel : PageModel
{
    // SECTION: Constants
    private const int MaxNomenclatureLength = 200;
    private const string FilesFieldKey = "Input.Files";
    private const string StageFieldKey = "Input.StageId";

    // SECTION: Dependencies
    private readonly ApplicationDbContext _db;
    private readonly IUserContext _userContext;
    private readonly IDocumentService _documentService;
    private readonly IDocumentRequestService _requestService;
    private readonly ProjectDocumentOptions _options;
    private readonly ILogger<UploadRequestModel> _logger;

    public UploadRequestModel(
        ApplicationDbContext db,
        IUserContext userContext,
        IDocumentService documentService,
        IDocumentRequestService requestService,
        IOptions<ProjectDocumentOptions> options,
        ILogger<UploadRequestModel> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _userContext = userContext ?? throw new ArgumentNullException(nameof(userContext));
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _requestService = requestService ?? throw new ArgumentNullException(nameof(requestService));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [BindProperty]
    public UploadInputModel Input { get; set; } = new();

    public Project? Project { get; private set; }

    public IEnumerable<SelectListItem> StageOptions { get; private set; } = Array.Empty<SelectListItem>();

    public bool HasStageOptions { get; private set; }

    // SECTION: Upload constraints
    public long MaxFileSizeBytes => (long)_options.MaxSizeMb * 1024L * 1024L;

    // One file of the permitted size always fits, whatever the two settings say.
    public long MaxBatchSizeMb => Math.Max(_options.MaxSizeMb, _options.MaxBatchSizeMb);

    public long MaxBatchSizeBytes => MaxBatchSizeMb * 1024L * 1024L;

    public IReadOnlyCollection<string> AllowedContentTypes => _options.AllowedMimeTypes.ToList();

    public IReadOnlyCollection<string> AllowedExtensions => DocumentTypeValidation.GetAllowedExtensions(_options.AllowedMimeTypes);

    public bool AllowTotLinking =>
        Project is { IsBuild: false }
        && Project.Tot is { Status: not ProjectTotStatus.NotRequired };

    public string TotStatusDisplay => Project?.IsBuild == true
        ? "Not applicable"
        : Project?.Tot?.Status switch
        {
            ProjectTotStatus.NotRequired => "Not required",
            ProjectTotStatus.NotStarted => "Not started",
            ProjectTotStatus.InProgress => "In progress",
            ProjectTotStatus.Completed => "Completed",
            ProjectTotStatus.NotKnown => "Not known",
            _ => "Unknown"
        };

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken cancellationToken)
    {
        var result = await EnsureProjectAccessAsync(id, cancellationToken);
        if (result is not null)
        {
            return result;
        }

        StageOptions = await BuildStageOptionsAsync(id, cancellationToken);
        if (!HasStageOptions)
        {
            Input.StageId = null;
        }
        Input.ProjectId = id;
        Input.LinkToTot = false;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken cancellationToken)
    {
        if (id != Input.ProjectId)
        {
            return BadRequest();
        }

        var result = await EnsureProjectAccessAsync(id, cancellationToken);
        if (result is not null)
        {
            return result;
        }

        StageOptions = await BuildStageOptionsAsync(id, cancellationToken);

        // SECTION: Stage validation (optional)
        if (!HasStageOptions)
        {
            Input.StageId = null;
        }
        else if (Input.StageId.HasValue)
        {
            var stageExists = await _db.ProjectStages
                .AnyAsync(s => s.ProjectId == id && s.Id == Input.StageId.Value, cancellationToken);
            if (!stageExists)
            {
                ModelState.AddModelError(StageFieldKey, "Select a valid stage.");
            }
        }

        // SECTION: Files validation
        var files = GetSelectedFiles(Input.Files);
        if (files.Count == 0)
        {
            ModelState.AddModelError(FilesFieldKey, "Select at least one file to upload.");
        }
        else if (files.Sum(file => file.Length) > MaxBatchSizeBytes)
        {
            ModelState.AddModelError(
                FilesFieldKey,
                FormattableString.Invariant($"Together these files exceed {MaxBatchSizeMb} MB. Submit fewer now and upload the rest afterwards."));
        }

        // SECTION: Nomenclature preparation (optional base value)
        var baseNomenclature = NormalizeBaseNomenclature(Input.Nomenclature);

        // SECTION: Transfer of Technology validation
        var tot = Project?.Tot;
        var canLinkTot = Project is { IsBuild: false }
            && tot is not null
            && tot.Status != ProjectTotStatus.NotRequired;
        if (Input.LinkToTot && Project?.IsBuild == true)
        {
            ModelState.AddModelError("Input.LinkToTot", "Transfer of Technology is not applicable to Repeat Build projects.");
        }
        else if (Input.LinkToTot && !canLinkTot)
        {
            ModelState.AddModelError("Input.LinkToTot", "Transfer of Technology is not required for this project.");
        }
        else if (Input.LinkToTot && tot is null)
        {
            ModelState.AddModelError("Input.LinkToTot", "Transfer of Technology details have not been set up for this project yet.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var userId = _userContext.UserId;
        if (string.IsNullOrEmpty(userId))
        {
            return Challenge();
        }

        // Stage every selected file first. The database requests are then created as one batch,
        // so the user never ends up with a partially submitted upload.
        var tempFiles = new List<DocumentFileDescriptor>(files.Count);
        var batchCommitted = false;

        try
        {
            var requestItems = new List<DocumentUploadRequestItem>(files.Count);
            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                var token = _documentService.CreateTempRequestToken();

                await using var stream = file.OpenReadStream();
                var tempFile = await _documentService.SaveTempAsync(
                    token,
                    stream,
                    file.FileName,
                    file.ContentType,
                    cancellationToken);

                tempFiles.Add(tempFile);
                var enteredTitle = Input.FileTitles.ElementAtOrDefault(index);
                var title = BuildPerFileTitle(enteredTitle, baseNomenclature, files.Count, tempFile.OriginalFileName);
                requestItems.Add(new DocumentUploadRequestItem(title, tempFile));
            }

            await _requestService.CreateUploadRequestsAsync(
                Input.ProjectId,
                Input.StageId,
                Input.LinkToTot ? Project!.Tot!.Id : (int?)null,
                requestItems,
                userId,
                cancellationToken);

            batchCommitted = true;
            TempData["Flash"] = files.Count == 1
                ? "Document submitted for approval."
                : FormattableString.Invariant($"{files.Count} documents submitted for approval.");

            return RedirectToPage("./Index", new { id = Input.ProjectId });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Validation failed while staging document uploads for project {ProjectId}", Input.ProjectId);
            ModelState.AddModelError(FilesFieldKey, FriendlyDocumentError(ex.Message));
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "File read failed while staging document uploads for project {ProjectId}", Input.ProjectId);
            ModelState.AddModelError(FilesFieldKey, "One of the selected files could not be read. Select the files again and retry.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while staging document uploads for project {ProjectId}", Input.ProjectId);
            ModelState.AddModelError(string.Empty, "The documents could not be submitted. Please try again.");
        }
        finally
        {
            if (!batchCommitted)
            {
                foreach (var tempFile in tempFiles)
                {
                    await _documentService.DeleteTempAsync(tempFile.StorageKey, cancellationToken);
                }
            }
        }

        return Page();
    }

    // SECTION: Validation helpers
    private static List<IFormFile> GetSelectedFiles(IEnumerable<IFormFile>? files)
        => files?
            .Where(file => file is not null && file.Length > 0)
            .ToList()
            ?? new List<IFormFile>();

    private static string? NormalizeBaseNomenclature(string? nomenclature)
    {
        var trimmed = nomenclature?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static string BuildPerFileTitle(string? enteredTitle,
                                                string? commonTitle,
                                                int totalFiles,
                                                string originalFileName)
    {
        var fileBaseName = Path.GetFileNameWithoutExtension(originalFileName);
        if (string.IsNullOrWhiteSpace(fileBaseName))
        {
            fileBaseName = "Document";
        }

        if (!string.IsNullOrWhiteSpace(enteredTitle))
        {
            return TrimToLength(enteredTitle.Trim(), MaxNomenclatureLength);
        }

        if (string.IsNullOrWhiteSpace(commonTitle))
        {
            return TrimToLength(fileBaseName, MaxNomenclatureLength);
        }

        if (totalFiles == 1)
        {
            return TrimToLength(commonTitle, MaxNomenclatureLength);
        }

        return TrimToLength($"{commonTitle} – {fileBaseName}", MaxNomenclatureLength);
    }

    private static string TrimToLength(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value.Substring(0, maxLength);
    }

    private static string FriendlyDocumentError(string? message)
    {
        var text = message ?? string.Empty;
        if (text.Contains("maximum", StringComparison.OrdinalIgnoreCase) || text.Contains("size", StringComparison.OrdinalIgnoreCase))
        {
            return "One of the selected files is too large. Remove it or choose a smaller file.";
        }
        if (text.Contains("type", StringComparison.OrdinalIgnoreCase) || text.Contains("extension", StringComparison.OrdinalIgnoreCase))
        {
            return "One of the selected files is not supported. Use Word, PDF, PowerPoint or Excel files.";
        }
        if (text.Contains("stage", StringComparison.OrdinalIgnoreCase) || text.Contains("Transfer of Technology", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }
        return "One of the selected files could not be processed. Review the files and try again.";
    }

    // SECTION: Access control
    private async Task<IActionResult?> EnsureProjectAccessAsync(int projectId, CancellationToken cancellationToken)
    {
        var userId = _userContext.UserId;
        if (string.IsNullOrEmpty(userId))
        {
            return Challenge();
        }

        var project = await _db.Projects
            .Include(p => p.Tot)
            .FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        if (project is null)
        {
            return NotFound();
        }

        if (!ProjectAccessGuard.CanManageProjectDocuments(project, _userContext.User, userId))
        {
            return Forbid();
        }

        Project = project;
        return null;
    }

    // SECTION: Stage options
    private async Task<IEnumerable<SelectListItem>> BuildStageOptionsAsync(int projectId, CancellationToken cancellationToken)
    {
        var stages = await _db.ProjectStages
            .Where(s => s.ProjectId == projectId)
            .OrderBy(s => s.SortOrder)
            .Select(s => new { s.Id, s.StageCode })
            .ToListAsync(cancellationToken);

        HasStageOptions = stages.Count > 0;

        return stages
            .Select(stage => new SelectListItem(
                string.Format(CultureInfo.InvariantCulture, "{0} ({1})", StageCodes.DisplayNameOf(stage.StageCode), stage.StageCode),
                stage.Id.ToString(CultureInfo.InvariantCulture)))
            .ToList();
    }

    public sealed class UploadInputModel
    {
        [Required]
        public int ProjectId { get; set; }

        public int? StageId { get; set; }

        [MaxLength(MaxNomenclatureLength)]
        public string? Nomenclature { get; set; }

        public List<IFormFile> Files { get; set; } = new();

        public List<string?> FileTitles { get; set; } = new();

        public bool LinkToTot { get; set; }
    }
}
