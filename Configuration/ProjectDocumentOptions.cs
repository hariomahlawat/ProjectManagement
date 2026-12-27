using System;
using System.Collections.Generic;

namespace ProjectManagement.Configuration
{
    public class ProjectDocumentOptions
    {
        private string _storageSubPath = "docs";

        public string ProjectsSubpath { get; set; } = "projects";

        public string PhotosSubpath { get; set; } = string.Empty;

        public string DocumentsSubpath
        {
            get => _storageSubPath;
            set => _storageSubPath = value ?? string.Empty;
        }

        public string StorageSubPath
        {
            get => _storageSubPath;
            set => _storageSubPath = value ?? string.Empty;
        }

        public string CommentsSubpath { get; set; } = "comments";

        public string VideosSubpath { get; set; } = "videos";

        public string TempSubPath { get; set; } = "temp";

        // SECTION: Upload constraints
        public int MaxSizeMb { get; set; } = 100;

        /// <summary>All files of one upload together; they travel in a single request.</summary>
        public int MaxBatchSizeMb { get; set; } = 200;

        public HashSet<string> AllowedMimeTypes { get; set; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "application/pdf",
                "application/msword",
                "application/vnd.ms-powerpoint",
                "application/vnd.ms-excel",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
            };

        public bool EnableVirusScan { get; set; }
    }
}
