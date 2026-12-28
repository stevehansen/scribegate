using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Scribegate.Core.Entities;
using Scribegate.Core.Enums;
using Scribegate.Data.Stores;
using Xunit;

namespace Scribegate.Data.Tests;

// Soft-archive (M6) hides documents from listings, path lookups, search,
// and quota counts unless callers opt back in. These tests pin those
// invariants at the data-layer boundary so a future store rewrite can't
// silently leak archived rows back into the default query path.
public class SoftArchiveTests
{
    [Fact]
    public async Task ListByRepository_HidesArchived_ByDefault_AndIncludesWhenAsked()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var documents = new SqliteDocumentStore(db);

        var (user, repo, live) = await SeedAsync(db);
        var archived = new Document
        {
            Path = "archived.md",
            RepositoryId = repo.Id,
            CreatedById = user.Id,
            IsArchived = true,
            ArchivedAt = DateTime.UtcNow,
            ArchivedById = user.Id,
        };
        db.Documents.Add(archived);
        await db.SaveChangesAsync();

        var defaultList = await documents.ListByRepositoryAsync(repo.Id);
        defaultList.Should().ContainSingle().Which.Id.Should().Be(live.Id);

        var fullList = await documents.ListByRepositoryAsync(repo.Id, includeArchived: true);
        fullList.Select(d => d.Id).Should().BeEquivalentTo(new[] { live.Id, archived.Id });
    }

    [Fact]
    public async Task GetByPath_HidesArchived_ByDefault_AndIncludesWhenAsked()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var documents = new SqliteDocumentStore(db);

        var (user, repo, _) = await SeedAsync(db);
        var archived = new Document
        {
            Path = "archived.md",
            RepositoryId = repo.Id,
            CreatedById = user.Id,
            IsArchived = true,
            ArchivedAt = DateTime.UtcNow,
            ArchivedById = user.Id,
        };
        db.Documents.Add(archived);
        await db.SaveChangesAsync();

        (await documents.GetByPathAsync(repo.Id, "archived.md")).Should().BeNull();
        var visible = await documents.GetByPathAsync(repo.Id, "archived.md", includeArchived: true);
        visible.Should().NotBeNull();
        visible!.IsArchived.Should().BeTrue();
    }

    [Fact]
    public async Task CountByRepositories_IgnoresArchived()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var documents = new SqliteDocumentStore(db);

        var (user, repo, _) = await SeedAsync(db);
        db.Documents.Add(new Document { Path = "live2.md", RepositoryId = repo.Id, CreatedById = user.Id });
        db.Documents.Add(new Document
        {
            Path = "gone.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow, ArchivedById = user.Id,
        });
        await db.SaveChangesAsync();

        var counts = await documents.CountByRepositoriesAsync(new[] { repo.Id });
        counts[repo.Id].Should().Be(2, "two live documents — the archived one shouldn't count");
    }

    [Fact]
    public async Task Unarchive_ClearsFlags_AndRestoresVisibility()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var documents = new SqliteDocumentStore(db);

        var (user, repo, _) = await SeedAsync(db);
        var doc = new Document
        {
            Path = "comeback.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow, ArchivedById = user.Id,
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        (await documents.GetByPathAsync(repo.Id, "comeback.md")).Should().BeNull();

        doc.IsArchived = false;
        doc.ArchivedAt = null;
        doc.ArchivedById = null;
        await documents.UpdateAsync(doc);

        var restored = await documents.GetByPathAsync(repo.Id, "comeback.md");
        restored.Should().NotBeNull();
        restored!.IsArchived.Should().BeFalse();
        restored.ArchivedAt.Should().BeNull();
        restored.ArchivedById.Should().BeNull();
    }

    [Fact]
    public async Task Search_ExcludesArchivedDocuments()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var documents = new SqliteDocumentStore(db);
        var revisions = new SqliteRevisionStore(db);
        var search = new SqliteDocumentSearchStore(db);

        var (user, repo, live) = await SeedAsync(db);
        var liveRev = await revisions.CreateAsync(new Revision
        {
            DocumentId = live.Id, Content = "salamander notes", Message = "init", CreatedById = user.Id,
        });
        live.CurrentRevisionId = liveRev.Id;
        await db.SaveChangesAsync();

        var archived = new Document
        {
            Path = "old.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow, ArchivedById = user.Id,
        };
        db.Documents.Add(archived);
        await db.SaveChangesAsync();
        var archivedRev = await revisions.CreateAsync(new Revision
        {
            DocumentId = archived.Id, Content = "salamander forgotten", Message = "init", CreatedById = user.Id,
        });
        archived.CurrentRevisionId = archivedRev.Id;
        await db.SaveChangesAsync();

        var hits = await search.SearchAsync("salamander", repositoryId: null, skip: 0, take: 50);
        hits.Should().ContainSingle().Which.DocumentId.Should().Be(live.Id);
    }

    [Fact]
    public async Task UniqueIndex_AllowsLiveDocument_AtPreviouslyArchivedPath()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();

        var (user, repo, _) = await SeedAsync(db);

        var archived = new Document
        {
            Path = "notes.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow, ArchivedById = user.Id,
        };
        db.Documents.Add(archived);
        await db.SaveChangesAsync();

        // A new LIVE document at the same path must be allowed. The old unfiltered
        // unique index threw "UNIQUE constraint failed: Documents.RepositoryId,
        // Documents.Path" here (HTTP 500); the filtered index (IsArchived = 0)
        // only enforces uniqueness over live rows.
        db.Documents.Add(new Document { Path = "notes.md", RepositoryId = repo.Id, CreatedById = user.Id });
        var act = async () => await db.SaveChangesAsync();
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task UniqueIndex_AllowsMultipleArchivedDocuments_AtSamePath()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();

        var (user, repo, _) = await SeedAsync(db);

        db.Documents.Add(new Document
        {
            Path = "dup.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow.AddMinutes(-5), ArchivedById = user.Id,
        });
        await db.SaveChangesAsync();

        db.Documents.Add(new Document
        {
            Path = "dup.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow, ArchivedById = user.Id,
        });
        var act = async () => await db.SaveChangesAsync();
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task GetByPath_IncludingArchived_PrefersLiveRow_OverArchivedNamesake()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var documents = new SqliteDocumentStore(db);

        var (user, repo, _) = await SeedAsync(db);

        var archived = new Document
        {
            Path = "both.md", RepositoryId = repo.Id, CreatedById = user.Id,
            IsArchived = true, ArchivedAt = DateTime.UtcNow, ArchivedById = user.Id,
        };
        var live = new Document { Path = "both.md", RepositoryId = repo.Id, CreatedById = user.Id };
        db.Documents.Add(archived);
        db.Documents.Add(live);
        await db.SaveChangesAsync();

        // Deterministic: with both a live and an archived row at the path, the
        // include-archived lookup must return the LIVE one (so ArchiveAsync
        // targets the live doc rather than no-op'ing on an archived namesake).
        var found = await documents.GetByPathAsync(repo.Id, "both.md", includeArchived: true);
        found.Should().NotBeNull();
        found!.Id.Should().Be(live.Id);
        found.IsArchived.Should().BeFalse();
    }

    private static async Task<(User user, Repository repo, Document doc)> SeedAsync(ScribegateDbContext db)
    {
        var user = new User { Username = "alice", Email = "alice@example.com" };
        db.Users.Add(user);

        var repo = new Repository
        {
            Name = "Docs",
            Slug = "docs",
            OwnerId = user.Id,
            Visibility = Visibility.Public,
        };
        db.Repositories.Add(repo);

        var doc = new Document
        {
            Path = "live.md",
            RepositoryId = repo.Id,
            CreatedById = user.Id,
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();
        return (user, repo, doc);
    }
}
