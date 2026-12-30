using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Remarks;
using ProjectManagement.Services.Projects;
using Xunit;

namespace ProjectManagement.Tests
{
    public class ProjectSearchFiltersTests
    {
        [Fact]
        public async Task Query_By_Name_Finds_Project()
        {
            await using var context = CreateContext();
            var project = new Project
            {
                Name = "Alpha Road Upgrade",
                Description = "",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow
            };
            var other = new Project
            {
                Name = "Beta Housing",
                Description = "",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow
            };

            context.Projects.AddRange(project, other);
            await context.SaveChangesAsync();

            var query = context.Projects.AsQueryable();
            var filters = new ProjectSearchFilters("alpha", null);

            var results = await query.ApplyProjectSearch(filters).ToListAsync();

            Assert.Contains(results, p => p.Name == project.Name);
            Assert.DoesNotContain(results, p => p.Name == other.Name);
        }

        [Fact]
        public async Task Query_By_ProjectBrief_Finds_Project()
        {
            await using var context = CreateContext();
            var project = new Project
            {
                Name = "Harbour Works",
                ProjectBrief = "Coastal bridge reinforcement",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow
            };
            var other = new Project
            {
                Name = "Airport Terminal",
                ProjectBrief = "Expansion of terminal facilities",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow
            };

            context.Projects.AddRange(project, other);
            await context.SaveChangesAsync();

            var query = context.Projects.AsQueryable();
            var filters = new ProjectSearchFilters("bridge", null);

            var results = await query.ApplyProjectSearch(filters).ToListAsync();

            Assert.Contains(results, p => p.Name == project.Name);
            Assert.DoesNotContain(results, p => p.Name == other.Name);
        }

        [Fact]
        public async Task Query_By_Assigned_User_Finds_Project()
        {
            await using var context = CreateContext();
            var hod = new ApplicationUser
            {
                Id = "hod-1",
                UserName = "hod.smith",
                FullName = "Harriet Smith"
            };
            var po = new ApplicationUser
            {
                Id = "po-1",
                UserName = "po.jones",
                FullName = "Pat Officer"
            };

            context.Users.AddRange(hod, po);

            var project = new Project
            {
                Name = "Schools Programme",
                Description = "",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow,
                HodUserId = hod.Id,
                LeadPoUserId = po.Id
            };
            var other = new Project
            {
                Name = "Parks Revamp",
                Description = "",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow
            };

            context.Projects.AddRange(project, other);
            await context.SaveChangesAsync();

            var query = context.Projects
                .Include(p => p.HodUser)
                .Include(p => p.LeadPoUser)
                .AsQueryable();

            var filters = new ProjectSearchFilters("pat officer", null);

            var results = await query.ApplyProjectSearch(filters).ToListAsync();

            Assert.Contains(results, p => p.Name == project.Name);
            Assert.DoesNotContain(results, p => p.Name == other.Name);
        }

        [Fact]
        public async Task Lifecycle_Filter_SelectsCompletedProjects()
        {
            await using var context = CreateContext();

            var active = new Project
            {
                Name = "Active",
                LifecycleStatus = ProjectLifecycleStatus.Active,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            var completed = new Project
            {
                Name = "Completed",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                CreatedByUserId = "creator"
            };

            context.Projects.AddRange(active, completed);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, Lifecycle: ProjectLifecycleFilter.Completed);

            var results = await context.Projects.ApplyProjectSearch(filters).ToListAsync();

            Assert.Single(results);
            Assert.Equal(ProjectLifecycleStatus.Completed, results[0].LifecycleStatus);
        }

        [Fact]
        public async Task Lifecycle_Filter_SelectsLegacyProjects()
        {
            await using var context = CreateContext();

            var modern = new Project
            {
                Name = "Modern",
                LifecycleStatus = ProjectLifecycleStatus.Active,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            var legacy = new Project
            {
                Name = "Legacy",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                IsLegacy = true,
                CreatedAt = DateTime.UtcNow.AddYears(-5),
                CreatedByUserId = "creator"
            };

            context.Projects.AddRange(modern, legacy);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, Lifecycle: ProjectLifecycleFilter.Legacy);

            var results = await context.Projects.ApplyProjectSearch(filters).ToListAsync();

            Assert.Single(results);
            Assert.True(results[0].IsLegacy);
        }

        [Fact]
        public async Task CompletedYear_Filter_ReturnsMatchingProjects()
        {
            await using var context = CreateContext();

            var project2023 = new Project
            {
                Name = "Project 2023",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2023,
                CreatedAt = DateTime.UtcNow.AddYears(-1),
                CreatedByUserId = "creator"
            };

            var project2024 = new Project
            {
                Name = "Project 2024",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2024,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            context.Projects.AddRange(project2023, project2024);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, Lifecycle: ProjectLifecycleFilter.All, CompletedYear: 2024);

            var results = await context.Projects.ApplyProjectSearch(filters).ToListAsync();

            Assert.Single(results);
            Assert.Equal(2024, results[0].CompletedYear);
        }

        [Fact]
        public async Task TechnicalCategory_Filter_ReturnsMatchingProjects()
        {
            await using var context = CreateContext();

            var techA = new TechnicalCategory { Name = "Digital" };
            var techB = new TechnicalCategory { Name = "Mechanical" };

            context.TechnicalCategories.AddRange(techA, techB);
            await context.SaveChangesAsync();

            var matching = new Project
            {
                Name = "Digital Project",
                TechnicalCategoryId = techA.Id,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            var other = new Project
            {
                Name = "Mechanical Project",
                TechnicalCategoryId = techB.Id,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            context.Projects.AddRange(matching, other);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, TechnicalCategoryId: techA.Id);

            var results = await context.Projects.ApplyProjectSearch(filters).ToListAsync();

            Assert.Single(results);
            Assert.Equal(matching.Id, results[0].Id);
        }

        [Fact]
        public async Task Category_And_TechnicalCategory_FiltersIntersect()
        {
            await using var context = CreateContext();

            var category = new ProjectCategory { Name = "Category" };
            var otherCategory = new ProjectCategory { Name = "Other" };
            var tech = new TechnicalCategory { Name = "Tech" };
            var otherTech = new TechnicalCategory { Name = "Other Tech" };

            context.ProjectCategories.AddRange(category, otherCategory);
            context.TechnicalCategories.AddRange(tech, otherTech);
            await context.SaveChangesAsync();

            var matching = new Project
            {
                Name = "Matching",
                CategoryId = category.Id,
                TechnicalCategoryId = tech.Id,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            var wrongCategory = new Project
            {
                Name = "Wrong Category",
                CategoryId = otherCategory.Id,
                TechnicalCategoryId = tech.Id,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            var wrongTech = new Project
            {
                Name = "Wrong Tech",
                CategoryId = category.Id,
                TechnicalCategoryId = otherTech.Id,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };

            context.Projects.AddRange(matching, wrongCategory, wrongTech);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, category.Id, TechnicalCategoryId: tech.Id);

            var results = await context.Projects.ApplyProjectSearch(filters).ToListAsync();

            Assert.Single(results);
            Assert.Equal(matching.Id, results[0].Id);
        }

        [Fact]
        public async Task TotStatus_Filter_ReturnsMatchingProjects()
        {
            await using var context = CreateContext();

            var withTot = new Project
            {
                Name = "Project With Tot",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };
            withTot.Tot = new ProjectTot
            {
                Project = withTot,
                Status = ProjectTotStatus.Completed
            };

            var withoutTot = new Project
            {
                Name = "Project Without Tot",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator"
            };
            withoutTot.Tot = new ProjectTot
            {
                Project = withoutTot,
                Status = ProjectTotStatus.NotStarted
            };

            context.Projects.AddRange(withTot, withoutTot);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, Lifecycle: ProjectLifecycleFilter.All, TotStatus: ProjectTotStatus.Completed);

            var results = await context.Projects.Include(p => p.Tot).ApplyProjectSearch(filters).ToListAsync();

            Assert.Single(results);
            Assert.Equal(ProjectTotStatus.Completed, results[0].Tot!.Status);
        }

        [Fact]
        public async Task TotStatus_NotStarted_IncludesProjectsWithNoTotRecord()
        {
            await using var context = CreateContext();
            Project Completed(string name, ProjectTotStatus? status) => new()
            {
                Name = name,
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow,
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                Tot = status is { } value ? new ProjectTot { Status = value } : null
            };
            context.Projects.AddRange(Completed("No record", null), Completed("Not started", ProjectTotStatus.NotStarted), Completed("Done", ProjectTotStatus.Completed));
            await context.SaveChangesAsync();

            async Task<string[]> NamesAsync(ProjectTotStatus status) => await context.Projects
                .ApplyProjectSearch(new ProjectSearchFilters(null, null, Lifecycle: ProjectLifecycleFilter.All, TotStatus: status))
                .OrderBy(project => project.Name).Select(project => project.Name).ToArrayAsync();

            Assert.Equal(new[] { "No record", "Not started" }, await NamesAsync(ProjectTotStatus.NotStarted));
            Assert.Equal(new[] { "Done" }, await NamesAsync(ProjectTotStatus.Completed));
        }

        [Fact]
        public async Task TotStatus_Filter_ExcludesRepeatBuildHistoricalTot()
        {
            await using var context = CreateContext();

            var original = new Project
            {
                Name = "Original",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator",
                IsBuild = false
            };
            original.Tot = new ProjectTot
            {
                Project = original,
                Status = ProjectTotStatus.Completed
            };

            var repeatBuild = new Project
            {
                Name = "Repeat build",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = "creator",
                IsBuild = true
            };
            repeatBuild.Tot = new ProjectTot
            {
                Project = repeatBuild,
                Status = ProjectTotStatus.Completed
            };

            context.Projects.AddRange(original, repeatBuild);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(
                null,
                null,
                Lifecycle: ProjectLifecycleFilter.All,
                TotStatus: ProjectTotStatus.Completed);

            var results = await context.Projects
                .Include(project => project.Tot)
                .ApplyProjectSearch(filters)
                .ToListAsync();

            var result = Assert.Single(results);
            Assert.Equal(original.Id, result.Id);
        }

        [Fact]
        public async Task Archived_Projects_Are_Excluded_By_Default()
        {
            await using var context = CreateContext();

            var active = new Project
            {
                Name = "Active",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow,
                IsArchived = false
            };

            var archived = new Project
            {
                Name = "Archived",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                IsArchived = true
            };

            context.Projects.AddRange(active, archived);
            await context.SaveChangesAsync();

            var defaultFilters = new ProjectSearchFilters(null, null);
            var defaultResults = await context.Projects.ApplyProjectSearch(defaultFilters).ToListAsync();

            Assert.Single(defaultResults);
            Assert.Equal(active.Name, defaultResults[0].Name);

            var includeFilters = new ProjectSearchFilters(null, null, IncludeArchived: true);
            var includedResults = await context.Projects.ApplyProjectSearch(includeFilters).ToListAsync();

            Assert.Equal(2, includedResults.Count);
        }

        [Fact]
        public async Task Trashed_Projects_Are_Always_Excluded()
        {
            await using var context = CreateContext();

            var active = new Project
            {
                Name = "Active",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow,
                IsArchived = false,
                IsDeleted = false
            };

            var trashed = new Project
            {
                Name = "Trashed",
                CreatedByUserId = "creator",
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                IsArchived = true,
                IsDeleted = true
            };

            context.Projects.AddRange(active, trashed);
            await context.SaveChangesAsync();

            var defaultFilters = new ProjectSearchFilters(null, null);
            var defaultResults = await context.Projects.ApplyProjectSearch(defaultFilters).ToListAsync();

            Assert.Single(defaultResults);
            Assert.Equal(active.Name, defaultResults[0].Name);

            var includeFilters = new ProjectSearchFilters(null, null, IncludeArchived: true);
            var includedResults = await context.Projects.ApplyProjectSearch(includeFilters).ToListAsync();

            Assert.Single(includedResults);
            Assert.All(includedResults, p => Assert.False(p.IsDeleted));
        }

        [Fact]
        public async Task CategoryDescendants_Are_Included_WhenProvided()
        {
            await using var context = CreateContext();

            var parent = new ProjectCategory { Name = "Parent" };
            var child = new ProjectCategory { Name = "Child", Parent = parent };
            var other = new ProjectCategory { Name = "Other" };

            context.ProjectCategories.AddRange(parent, child, other);
            await context.SaveChangesAsync();

            context.Projects.AddRange(
                new Project
                {
                    Name = "Parent Project",
                    CategoryId = parent.Id,
                    CreatedByUserId = "creator",
                    CreatedAt = DateTime.UtcNow
                },
                new Project
                {
                    Name = "Child Project",
                    CategoryId = child.Id,
                    CreatedByUserId = "creator",
                    CreatedAt = DateTime.UtcNow
                },
                new Project
                {
                    Name = "Other Project",
                    CategoryId = other.Id,
                    CreatedByUserId = "creator",
                    CreatedAt = DateTime.UtcNow
                });

            await context.SaveChangesAsync();

            var hierarchy = new ProjectCategoryHierarchyService(context);
            var categoryIds = await hierarchy.GetCategoryAndDescendantIdsAsync(parent.Id);

            var filters = new ProjectSearchFilters(Query: null, CategoryId: parent.Id) with
            {
                IncludeCategoryDescendants = true,
                CategoryIds = categoryIds
            };

            var results = await context.Projects.ApplyProjectSearch(filters).ToListAsync();

            Assert.Equal(2, results.Count);
            Assert.Contains(results, p => p.Name == "Parent Project");
            Assert.Contains(results, p => p.Name == "Child Project");
            Assert.DoesNotContain(results, p => p.Name == "Other Project");
        }

        [Fact]
        public async Task Operational_Order_GroupsLifecycleAndKeepsLegacyAfterModernCompletedProjects()
        {
            await using var context = CreateContext();
            var now = DateTime.UtcNow;

            var activeWithRecentUpdate = new Project
            {
                Name = "Active Recent",
                LifecycleStatus = ProjectLifecycleStatus.Active,
                CreatedAt = now.AddMonths(-6),
                CreatedByUserId = "creator"
            };
            activeWithRecentUpdate.Remarks.Add(new Remark
            {
                AuthorUserId = "creator",
                AuthorRole = RemarkActorRole.ProjectOfficer,
                Type = RemarkType.Internal,
                Body = "Recent update",
                EventDate = DateOnly.FromDateTime(now.AddDays(-1)),
                CreatedAtUtc = now.AddDays(-1)
            });

            var activeWithoutUpdate = new Project
            {
                Name = "Active Older",
                LifecycleStatus = ProjectLifecycleStatus.Active,
                CreatedAt = now.AddMonths(-2),
                CreatedByUserId = "creator"
            };

            var modernCompleted = new Project
            {
                Name = "Modern Completed",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2025,
                CompletedMonth = 6,
                CompletedOn = new DateOnly(2025, 6, 15),
                CreatedAt = now.AddYears(-1),
                CreatedByUserId = "creator"
            };

            var newerLegacy = new Project
            {
                Name = "Legacy Completed",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                IsLegacy = true,
                CompletedYear = 2026,
                CompletedMonth = 1,
                CompletedOn = new DateOnly(2026, 1, 15),
                CreatedAt = now,
                CreatedByUserId = "creator"
            };

            var cancelled = new Project
            {
                Name = "Cancelled",
                LifecycleStatus = ProjectLifecycleStatus.Cancelled,
                CancelledOn = new DateOnly(2026, 7, 1),
                CreatedAt = now,
                CreatedByUserId = "creator"
            };

            context.Projects.AddRange(activeWithoutUpdate, modernCompleted, newerLegacy, cancelled, activeWithRecentUpdate);
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, IncludeArchived: true);
            var ordered = await context.Projects
                .ApplyProjectOrdering(filters)
                .Select(project => project.Name)
                .ToListAsync();

            Assert.Equal(
                new[] { "Active Recent", "Active Older", "Modern Completed", "Legacy Completed", "Cancelled" },
                ordered);
        }

        [Fact]
        public async Task Operational_Order_UsesCompletionPrecisionBeforeAlphabeticalTieBreaker()
        {
            await using var context = CreateContext();

            context.Projects.AddRange(
                new Project
                {
                    Name = "Zulu 2024",
                    LifecycleStatus = ProjectLifecycleStatus.Completed,
                    CompletedYear = 2024,
                    CompletedMonth = 12,
                    CompletedOn = new DateOnly(2024, 12, 1),
                    CreatedAt = new DateTime(2025, 1, 1),
                    CreatedByUserId = "creator"
                },
                new Project
                {
                    Name = "Bravo 2025",
                    LifecycleStatus = ProjectLifecycleStatus.Completed,
                    CompletedYear = 2025,
                    CompletedMonth = 2,
                    CompletedOn = new DateOnly(2025, 2, 1),
                    CreatedAt = new DateTime(2025, 2, 1),
                    CreatedByUserId = "creator"
                },
                new Project
                {
                    Name = "Alpha 2025",
                    LifecycleStatus = ProjectLifecycleStatus.Completed,
                    CompletedYear = 2025,
                    CompletedMonth = 2,
                    CompletedOn = new DateOnly(2025, 2, 1),
                    CreatedAt = new DateTime(2025, 2, 1),
                    CreatedByUserId = "creator"
                });

            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, Lifecycle: ProjectLifecycleFilter.Completed, IncludeArchived: true);
            var ordered = await context.Projects
                .ApplyProjectSearch(filters)
                .ApplyProjectOrdering(filters)
                .Select(project => project.Name)
                .ToListAsync();

            Assert.Equal(new[] { "Alpha 2025", "Bravo 2025", "Zulu 2024" }, ordered);
        }

        [Fact]
        public async Task Explicit_Project_Sort_IsAppliedBeforePaginationSequence()
        {
            await using var context = CreateContext();

            context.Projects.AddRange(
                new Project { Name = "Bravo", CreatedAt = DateTime.UtcNow, CreatedByUserId = "creator" },
                new Project { Name = "Charlie", CreatedAt = DateTime.UtcNow, CreatedByUserId = "creator" },
                new Project { Name = "Alpha", CreatedAt = DateTime.UtcNow, CreatedByUserId = "creator" });
            await context.SaveChangesAsync();

            var filters = new ProjectSearchFilters(null, null, IncludeArchived: true);
            var firstPage = await context.Projects
                .ApplyProjectOrdering(filters, ProjectRepositorySort.Project, ProjectSortDirection.Desc)
                .Take(2)
                .Select(project => project.Name)
                .ToListAsync();

            Assert.Equal(new[] { "Charlie", "Bravo" }, firstPage);
        }

        private static ApplicationDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;

            return new ApplicationDbContext(options);
        }
    }
}
