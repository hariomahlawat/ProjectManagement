using System;
using System.Globalization;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Areas.ProjectOfficeReports.Proliferation.ViewModels;

namespace ProjectManagement.Services.Navigation;

// SECTION: URL builder implementation
public sealed class UrlBuilder : IUrlBuilder
{
    public string DocumentRepositoryView(Guid documentId)
        => $"/DocumentRepository/Documents/View?id={documentId}";

    public string DocumentRepositoryDownload(Guid documentId)
        => $"/DocumentRepository/Documents/Download?id={documentId}";

    public string FfcRecordDetails(long recordId)
        => $"/ProjectOfficeReports/FFC/Records/Details/{recordId.ToString(CultureInfo.InvariantCulture)}";

    public string FfcRecordManage(long recordId)
        => $"/ProjectOfficeReports/FFC/Records/Manage?editId={recordId.ToString(CultureInfo.InvariantCulture)}";

    public string FfcAttachmentView(long attachmentId)
        => $"/ProjectOfficeReports/FFC/Attachments/View?id={attachmentId.ToString(CultureInfo.InvariantCulture)}";

    public string IprRecordView(int recordId)
        => $"/ProjectOfficeReports/Ipr?tab=records&selectedRecordId={recordId.ToString(CultureInfo.InvariantCulture)}";

    public string IprRecordManage(int recordId)
        => $"/ProjectOfficeReports/Ipr?tab=records&selectedRecordId={recordId.ToString(CultureInfo.InvariantCulture)}&mode=edit&id={recordId.ToString(CultureInfo.InvariantCulture)}";

    public string IprAttachmentDownload(int recordId, int attachmentId)
        => $"/ProjectOfficeReports/Ipr/Download?iprRecordId={recordId.ToString(CultureInfo.InvariantCulture)}&attachmentId={attachmentId.ToString(CultureInfo.InvariantCulture)}";

    public string ActivityDetails(int activityId)
        => $"/Activities/Details?id={activityId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectDocumentPreview(int documentId)
        => $"/Projects/Documents/Preview?documentId={documentId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectOverview(int projectId)
        => $"/Projects/Overview/{projectId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectRemarks(int projectId)
        => $"/Projects/Remarks/{projectId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectIdeaDetails(int ideaId)
        => $"/ProjectIdeas/Details/{ideaId.ToString(CultureInfo.InvariantCulture)}";

    public string IndustryPartnerDetails(int partnerId)
        => $"/IndustryPartners/{partnerId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectOfficeVisitDetails(Guid id)
        => $"/ProjectOfficeReports/Visits/Details/{id}";

    public string ProjectOfficeSocialMediaDetails(Guid id)
        => $"/ProjectOfficeReports/SocialMedia/Details/{id}";

    public string ProjectOfficeTrainingView(Guid trainingId)
        => $"/ProjectOfficeReports/Training/View?id={trainingId}";

    public string ProjectOfficeTrainingManage(Guid trainingId)
        => $"/ProjectOfficeReports/Training/Manage?id={trainingId}";

    public string ProjectOfficeTotTracker(int projectId)
        => $"/ProjectOfficeReports/Tot/Index?selectedProjectId={projectId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectOfficeArppDetails(long issueId)
        => $"/ProjectOfficeReports/ARPP/Details?id={issueId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectOfficeProliferationProject(int projectId)
        => $"/ProjectOfficeReports/Proliferation/Project/{projectId.ToString(CultureInfo.InvariantCulture)}";

    public string ProjectOfficeProliferationManage(int projectId, ProliferationRecordKind kind, ProliferationSource source, int? year)
    {
        var yearPart = year.HasValue
            ? $"&year={year.Value.ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;

        return $"/ProjectOfficeReports/Proliferation/Manage?projectId={projectId.ToString(CultureInfo.InvariantCulture)}&kind={kind}&source={source}{yearPart}";
    }
}
