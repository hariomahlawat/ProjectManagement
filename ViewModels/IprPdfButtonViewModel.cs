using System.Collections.Generic;

namespace ProjectManagement.ViewModels;

/// <summary>The PDFs of one IPR record: one button, or a small menu when there are several.</summary>
public sealed record IprPdfButtonViewModel(int RecordId, string RecordTitle, IReadOnlyList<IprPdfButtonFile> Files);

public sealed record IprPdfButtonFile(int Id, string FileName, string Added);
