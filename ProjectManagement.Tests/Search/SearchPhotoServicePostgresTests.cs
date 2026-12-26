using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProjectManagement.Features.MediaLibrary.Data;
using ProjectManagement.Features.MediaLibrary.Domain;
using ProjectManagement.Features.MediaLibrary.Options;
using ProjectManagement.Features.MediaLibrary.Services;
using ProjectManagement.Services.SearchV2;
using ProjectManagement.Services.SearchV2.Query;
using ProjectManagement.Tests.MediaLibrary;

namespace ProjectManagement.Tests.Search;

/// <summary>Photo search on PostgreSQL: its word rules, which photos may be shown, and the order.</summary>
public sealed class SearchPhotoServicePostgresTests
{
    private static readonly DateTimeOffset Day = new(2026, 3, 10, 6, 0, 0, TimeSpan.Zero);

    [PostgresMigrationFact]
    public async Task Photos_AreFoundByTheirRecordCaptionsAndAlbums_WithSearchsWordRules()
    {
        await WithDatabaseAsync(async target =>
        {
            await using var db = Create(target);
            await db.Database.MigrateAsync();
            var source = new MediaLibrarySource
            {
                Id = Guid.NewGuid(), Key = "prism-test", Name = "PRISM", SourceType = MediaLibrarySourceType.Prism,
                IsEnabled = true, IsVisibleInLibrary = true, CreatedAtUtc = Day, UpdatedAtUtc = Day
            };
            db.Sources.Add(source);

            var next = 0;
            MediaAsset Add(string record, string name, string? caption = null, Action<MediaAsset>? change = null)
            {
                next++;
                var asset = new MediaAsset
                {
                    SourceId = source.Id, Origin = MediaAssetOrigin.ProjectPhoto, Kind = MediaAssetKind.Photo,
                    SourceEntityId = $"project-photo:{next}", ContextKey = record, CollectionKey = record,
                    ContextTitle = name, ContextSubtitle = "Project media", SourceLabel = "Project",
                    Title = $"Picture{next}.png", OriginalFileName = $"Picture{next}.png", ContentType = "image/png",
                    Caption = caption, ProjectId = int.Parse(record.Split(':')[1]),
                    MediaDateUtc = Day.AddMinutes(-next), IndexedAtUtc = Day, LastSeenAtUtc = Day, LastSeenScanId = Guid.NewGuid()
                };
                change?.Invoke(asset);
                db.Assets.Add(asset);
                return asset;
            }

            var typed1 = Add("project:1", "Driving Simulator T-90");
            var typed2 = Add("project:1", "Driving Simulator T-90", "Cabin_front view");
            var typed3 = Add("project:1", "Driving Simulator T-90", change: asset => asset.IsCover = true);
            var shortForm = Add("project:2", "Gunnery Sml", change: asset => asset.MediaDateUtc = Day.AddDays(5));
            var visit = Add("visit:3", "Lt Gen Example", change: asset =>
            {
                (asset.Origin, asset.ContextSubtitle, asset.ProjectId) = (MediaAssetOrigin.VisitPhoto, "Course Visits", null);
                asset.EditorialCaption = "Trying the drone station";
            });
            var album = Add("project:4", "Untitled work");
            var hidden = new[]
            {
                Add("project:5", "Hidden Simulator", change: asset => asset.IsDeleted = true),
                Add("project:5", "Hidden Simulator", change: asset => asset.IsArchived = true),
                Add("project:5", "Hidden Simulator", change: asset => asset.IsAvailable = false),
                Add("project:5", "Hidden Simulator", change: asset => asset.Kind = MediaAssetKind.Video),
                // Folders outside PRISM are off in this configuration.
                Add("project:5", "Hidden Simulator", change: asset => asset.Origin = MediaAssetOrigin.ExternalFile)
            };
            await db.SaveChangesAsync();
            db.Albums.Add(new MediaAlbum
            {
                Id = Guid.NewGuid(), Name = "Quellingham_exhibition", CreatedByUserId = "u", CreatedAtUtc = Day, UpdatedAtUtc = Day,
                Items = { new MediaAlbumItem { MediaAssetId = album.Id, AddedByUserId = "u", AddedAtUtc = Day } }
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var log = new FaultLog();
            var service = CreateService(db, log);
            async Task<long[]> Find(string query)
            {
                // The service answers null for a database fault; the test must show why.
                var found = await Search(service, query);
                Assert.True(found is not null, log.Last?.ToString());
                return found!.Photos.Select(photo => photo.Item.Id).ToArray();
            }

            // One photo of each project first, the words as typed before their short form, the
            // cover before its project's other photos.
            Assert.Equal(new[] { typed3.Id, shortForm.Id, typed1.Id, typed2.Id }, await Find("simulator"));
            Assert.Equal(new[] { shortForm.Id, typed3.Id, typed1.Id, typed2.Id }, await Find("sml"));
            Assert.Equal(new[] { typed3.Id, shortForm.Id, typed1.Id, typed2.Id }, await Find("simulators"));
            Assert.Equal(3, (await Find("t90")).Length);
            Assert.Equal(3, (await Find("driv")).Length);
            Assert.Equal(new[] { typed2.Id }, await Find("simulator cabin"));
            Assert.Equal(new[] { shortForm.Id }, await Find("simulator -driving"));
            Assert.Equal(new[] { visit.Id }, await Find("drone"));
            Assert.Equal(new[] { visit.Id }, await Find("course visits"));
            Assert.Equal(new[] { album.Id }, await Find("quellingham"));
            Assert.Empty(await Find("quellingham -exhibition"));
            Assert.Empty(await Find("hidden"));
            Assert.Empty(await Find("project media"));
            Assert.Null(await service.ReadWordsAsync("s", CancellationToken.None));
            // OR, words in quotation marks, and a longer word after a known short form.
            Assert.Equal(new[] { visit.Id, album.Id }, await Find("drone OR quellingham"));
            Assert.Equal(3, (await Find("\"driving simulator\"")).Length);
            Assert.Empty(await Find("\"simulator driving\""));
            Assert.Equal(new[] { album.Id }, await Find("\"quellingham exhibition\""));
            Assert.Empty(await Find("\"cabin driving\" front OR \"driving simulator\" quellingham"));
            Assert.Equal(new[] { typed2.Id }, await Find("\"driving simulator\" cabin OR \"simulator driving\""));
            Assert.Equal(new[] { visit.Id }, await Find("example gen"));
            Assert.All(hidden, asset => Assert.True(asset.Id > 0));

            // People: only tags a reviewer confirmed, of people who are confirmed and not hidden.
            var face = 0;
            void Tag(MediaAsset asset, string name, Action<MediaPersonFace>? change = null)
            {
                var person = new MediaPerson
                {
                    Id = Guid.NewGuid(), DisplayName = name, NormalizedName = name.ToUpperInvariant(), Status = MediaPersonStatus.Confirmed,
                    CreatedByUserId = "u", CreatedAtUtc = Day, UpdatedAtUtc = Day
                };
                var tag = new MediaPersonFace
                {
                    MediaPerson = person, AssignmentType = FaceAssignmentType.HumanConfirmed, AssignedByUserId = "u", AssignedAtUtc = Day,
                    MediaFace = new MediaFace { Id = Guid.NewGuid(), MediaAssetId = asset.Id, SequenceNumber = ++face, CreatedAtUtc = Day, UpdatedAtUtc = Day }
                };
                change?.Invoke(tag);
                db.PersonFaces.Add(tag);
            }
            Tag(typed1, "Col Quennell Mayhew");
            Tag(visit, "Smt Quennell");
            Tag(hidden[0], "Maj Quennell Lost");
            Tag(typed2, "Maj Quennell Guess", tag => tag.AssignmentType = FaceAssignmentType.AutomaticCandidate);
            Tag(typed2, "Maj Quennell Removed", tag => tag.RemovedAtUtc = Day);
            Tag(typed2, "Maj Quennell Suppressed", tag => tag.MediaFace.IsSuppressed = true);
            Tag(typed2, "Maj Quennell Hidden", tag => tag.MediaPerson.IsHidden = true);
            Tag(typed2, "Maj Quennell Unreviewed", tag => tag.MediaPerson.Status = MediaPersonStatus.Unreviewed);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            Assert.Equal(new[] { typed1.Id, visit.Id }, await Find("quennell"));
            Assert.Equal(new[] { typed1.Id }, await Find("quennell -smt"));
            Assert.Equal(new[] { typed1.Id }, await Find("\"quennell mayhew\""));
            // The start of a name is not enough: "man" would find every Manish.
            Assert.Empty(await Find("quenn"));
            var named = await Search(service, "quennell");
            Assert.Equal(new[] { "Col Quennell Mayhew", "Smt Quennell" }, named!.People.Select(person => person.DisplayName));
            Assert.Equal("Col Quennell Mayhew", named.Photos[0].Tagged);
            Assert.Null((await Search(service, "cabin"))!.Photos[0].Tagged);
            Assert.Empty((await Search(CreateService(db, log, people: false), "quennell"))!.Photos);

            // Pages follow one another, and the count is of every match.
            var second = await Search(service, "simulator", page: 2, pageSize: 3);
            Assert.Equal((4, false), (second!.Total, second.HasMore));
            Assert.Equal((4, typed2.Id), (Assert.Single(second.Photos).Rank, second.Photos[0].Item.Id));
            Assert.Empty((await Search(service, "simulator", page: int.MaxValue))!.Photos);
            var firstThree = await Search(service, "simulator", pageSize: 3);
            var newer = Add("project:2", "Gunnery Sml", change: asset => (asset.IsCover, asset.MediaDateUtc) = (true, Day.AddDays(9)));
            await db.SaveChangesAsync();
            async Task<SearchPhotoResult?> Next() => await service.FindAsync(
                new SearchPhotoRequest((await service.ReadWordsAsync("simulator", CancellationToken.None))!, 2, 3, [], null, null,
                    AfterId: firstThree!.Photos[^1].Item.Id, UpToId: firstThree.UpToId),
                CancellationToken.None);
            // A photo added meanwhile neither repeats nor pushes out one of the next page.
            Assert.Equal(new[] { typed2.Id }, (await Next())!.Photos.Select(photo => photo.Item.Id));
            // One removed meanwhile does not make the next page start one too late.
            shortForm.IsDeleted = true;
            db.Update(shortForm);
            await db.SaveChangesAsync();
            Assert.Equal(new[] { typed2.Id }, (await Next())!.Photos.Select(photo => photo.Item.Id));
            shortForm.IsDeleted = false;
            newer.IsDeleted = true;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            // The project filter narrows the photos, not the projects offered.
            var filtered = await Search(service, "simulator", projects: [2]);
            Assert.Equal(new[] { shortForm.Id }, filtered!.Photos.Select(photo => photo.Item.Id));
            Assert.Equal(new[] { ("1", 3L), ("2", 1L) }, filtered.Projects.Select(facet => (facet.Value, facet.Count)));

            // Over the limit, a chosen project's older photos still come before newer ones elsewhere.
            var limited = await Search(CreateService(db, log, maximumMatches: 2), "simulator", projects: [1]);
            Assert.Equal(new[] { typed1.Id, typed2.Id }, limited!.Photos.Select(photo => photo.Item.Id));

            // Days in India: 10 March there ends at 18:30 UTC.
            var date = DateOnly.FromDateTime(Day.UtcDateTime);
            Assert.Equal(3, (await Search(service, "simulator", from: date, to: date))!.Total);
            Assert.Equal(1, (await Search(service, "simulator", from: date.AddDays(1)))!.Total);

            // A photo library that cannot answer gives no photos, and no error.
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"MediaAssets\" RENAME TO \"MediaAssetsAway\"");
            Assert.Null(await Search(service, "simulator"));
            Assert.NotNull(log.Last);
        });
    }

    private static async Task<SearchPhotoResult?> Search(
        ISearchPhotoService service, string query, int page = 1, int pageSize = 40, int[]? projects = null, DateOnly? from = null, DateOnly? to = null)
        => await service.FindAsync(
            new SearchPhotoRequest((await service.ReadWordsAsync(query, CancellationToken.None))!, page, pageSize, projects ?? [], from, to),
            CancellationToken.None);

    private static SearchPhotoService CreateService(MediaLibraryDbContext db, ILogger<SearchPhotoService> log, int maximumMatches = 10_000, bool people = true)
    {
        var media = Options.Create(new MediaLibraryOptions { Enabled = true, Catalogue = new MediaCatalogueOptions { Enabled = true }, People = new MediaPeopleOptions { Enabled = people } });
        return new SearchPhotoService(
            db, new MediaAssetVisibilityPolicy(media), new SearchQueryNormalizer(), new BuiltInShortForms(), media,
            Options.Create(new SearchV2Options()), log) { MaximumMatches = maximumMatches };
    }

    private sealed class FaultLog : ILogger<SearchPhotoService>
    {
        public Exception? Last { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Last = exception ?? Last;
    }

    private sealed class BuiltInShortForms : ISearchAliasProvider
    {
        public Task<IReadOnlyList<SearchAliasRule>> GetActiveAsync(CancellationToken cancellationToken)
            => Task.FromResult(SearchShortForms.Rules);
    }

    private static async Task WithDatabaseAsync(Func<string, Task> body)
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var databaseName = $"prism_test_photos_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = databaseName }.ConnectionString;
        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{databaseName}\"");
        try
        {
            await body(target);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    private static MediaLibraryDbContext Create(string connectionString)
        => new(new DbContextOptionsBuilder<MediaLibraryDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(MediaLibraryDbContext.MigrationsHistoryTable))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
