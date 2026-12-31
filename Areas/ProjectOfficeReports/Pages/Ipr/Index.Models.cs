using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProjectManagement.Application.Ipr;
using ProjectManagement.Infrastructure.Data;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Ipr;

public sealed partial class IndexModel
{
    public sealed record ActiveFilterChip(string Key, string Label, string? Value = null);

    public sealed class YearlyRow
    {
        public int Year { get; set; }
        public int Filed { get; set; }
        public int Granted { get; set; }
    }

    public List<YearlyRow> YearlyStats { get; set; } = new();

    public sealed record TypeBreakdownRow(
        IprType Type,
        string TypeLabel,
        int Filed,
        int Protected,
        int Pending)
    {
        public string ProtectedVerb
            => Type == IprType.Copyright ? "registered" : "granted";

        public string PendingLabel
            => Type == IprType.Copyright ? "registration pending" : "patent pending";
    }

    public sealed record ProjectPickerOption(
        int Id,
        string Name,
        string? Code,
        string Lifecycle)
    {
        public string SecondaryText
            => string.Join(" · ", new[] { Code, Lifecycle }.Where(value => !string.IsNullOrWhiteSpace(value)));

        public string SearchText
            => string.Join(" ", new[] { Name, Code, Lifecycle }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    public sealed record AwaitingGrantRow(
        int Id,
        int? ProjectId,
        string ProjectName,
        string Title,
        string Type,
        DateTime? FiledOn,
        int WaitingDays);

    public sealed record AttentionItem(
        int Id,
        string Title,
        string ProjectName,
        string Type,
        string Category,
        string Severity,
        DateTime? FiledOn,
        int? WaitingDays,
        int AttachmentCount,
        IReadOnlyList<string> Reasons,
        IReadOnlyList<string> IssueKeys);

    public sealed record AttentionGroup(
        string Key,
        string Title,
        string Description,
        string Tone,
        IReadOnlyList<AttentionItem> Items);

    public sealed record AgeBandRow(string Label, int Count, int Percentage, string Tone, IprPendingAge Band = IprPendingAge.Any);

    // Filings made in a year and how many of them are granted so far (Insights "Outcome by filing year").
    public sealed record FilingCohortRow(int Year, int Filed, int Granted)
    {
        public int Pending => Filed - Granted;

        public int GrantRatePercent => Filed == 0 ? 0 : (int)Math.Round(Granted * 100d / Filed, MidpointRounding.AwayFromZero);
    }

    public sealed record AnalyticsSummaryModel(
        int GrantRatePercent,
        int? MedianGrantDays,
        int? MedianAwaitingDays,
        int AwaitingOverThreeYears,
        int Unassigned,
        int MissingAttachments,
        int Total = 0,
        IReadOnlyList<TypeBreakdownRow>? TypeBreakdown = null)
    {
        public IReadOnlyList<TypeBreakdownRow> TypeRows => TypeBreakdown ?? Array.Empty<TypeBreakdownRow>();
    }

    public sealed class RecordInput
    {
        [HiddenInput]
        public int? Id { get; set; }

        [Display(Name = "Filing number")]
        [Required]
        [StringLength(128)]
        public string? FilingNumber { get; set; }

        [Display(Name = "Title")]
        [Required]
        [StringLength(256)]
        public string? Title { get; set; }

        [Display(Name = "Notes")]
        [StringLength(2000)]
        public string? Notes { get; set; }

        [Display(Name = "IPR category")]
        [Required]
        public IprType? Type { get; set; }

        [Display(Name = "IPR position")]
        [Required]
        public IprStatus? Status { get; set; }

        [Display(Name = "Filed by")]
        [StringLength(128)]
        public string? FiledBy { get; set; }

        [Display(Name = "Filed on")]
        [Required]
        [DataType(DataType.Date)]
        public DateOnly? FiledOn { get; set; }

        [Display(Name = "Granted / registered on")]
        [DataType(DataType.Date)]
        public DateOnly? GrantedOn { get; set; }

        [Display(Name = "Project")]
        public int? ProjectId { get; set; }

        public string? RowVersion { get; set; }

        // Optional PDF saved with the record in the same submit (create or edit).
        [Display(Name = "Evidence PDF")]
        public IFormFile? Evidence { get; set; }
    }

    // The Record grant dialog: the date, and the certificate when it is at hand.
    public sealed class GrantInput
    {
        [HiddenInput]
        public int Id { get; set; }

        [Required(ErrorMessage = "Enter the date of the grant.")]
        [DataType(DataType.Date)]
        public DateOnly? GrantedOn { get; set; }

        public IFormFile? Certificate { get; set; }
    }

    public sealed class DeleteInput
    {
        [HiddenInput]
        public int Id { get; set; }

        [HiddenInput]
        public string RowVersion { get; set; } = string.Empty;
    }

    public sealed class UploadAttachmentInput
    {
        [HiddenInput]
        public int? RecordId { get; set; }

        [Display(Name = "Attachment")]
        public IFormFile? File { get; set; }
    }

    public sealed class RemoveAttachmentInput
    {
        [HiddenInput]
        public int AttachmentId { get; set; }

        [HiddenInput]
        public int? RecordId { get; set; }

        [HiddenInput]
        public string RowVersion { get; set; } = string.Empty;
    }

    public sealed record AttachmentViewModel(
        int Id,
        string FileName,
        long FileSize,
        string UploadedBy,
        DateTimeOffset UploadedAtUtc,
        string RowVersion);
}
