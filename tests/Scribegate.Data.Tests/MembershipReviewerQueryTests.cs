using AwesomeAssertions;
using Scribegate.Core.Entities;
using Scribegate.Core.Enums;
using Scribegate.Data.Stores;
using Xunit;

namespace Scribegate.Data.Tests;

// RepositoryMembership.Role is persisted via HasConversion<string>(), so a
// relational `Role >= Reviewer` filter translates to a LEXICOGRAPHIC SQL compare
// where "Admin" < "Reviewer" — which silently dropped repo Admins from the
// reviewer-notification audience. These pin that ListReviewerIdsAsync returns
// exactly the AuthorizationHelper.CanReview set (Reviewer + Admin).
public class MembershipReviewerQueryTests
{
    [Fact]
    public async Task ListReviewerIds_Includes_Admins_And_Reviewers_Only()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var store = new SqliteMembershipStore(db);

        var repo = await SeedRepoAsync(db);
        var reader = await AddMemberAsync(db, repo, "reader", RepositoryRole.Reader);
        var contributor = await AddMemberAsync(db, repo, "contributor", RepositoryRole.Contributor);
        var reviewer = await AddMemberAsync(db, repo, "reviewer", RepositoryRole.Reviewer);
        var admin = await AddMemberAsync(db, repo, "admin", RepositoryRole.Admin);

        var ids = await store.ListReviewerIdsAsync(repo.Id, excludeUserId: null);

        ids.Should().BeEquivalentTo(new[] { reviewer, admin });
        ids.Should().NotContain(reader);
        ids.Should().NotContain(contributor);
    }

    [Fact]
    public async Task ListReviewerIds_Excludes_TheGivenUser()
    {
        await using var fixture = new TempSqliteFixture();
        await using var db = await fixture.CreateAndMigrateAsync();
        var store = new SqliteMembershipStore(db);

        var repo = await SeedRepoAsync(db);
        var reviewer = await AddMemberAsync(db, repo, "reviewer", RepositoryRole.Reviewer);
        var admin = await AddMemberAsync(db, repo, "admin", RepositoryRole.Admin);

        var ids = await store.ListReviewerIdsAsync(repo.Id, excludeUserId: admin);

        ids.Should().ContainSingle().Which.Should().Be(reviewer);
    }

    private static async Task<Repository> SeedRepoAsync(ScribegateDbContext db)
    {
        var owner = new User { Username = "owner", Email = "owner@example.com" };
        db.Users.Add(owner);
        var repo = new Repository { Name = "Docs", Slug = "docs", OwnerId = owner.Id };
        db.Repositories.Add(repo);
        await db.SaveChangesAsync();
        return repo;
    }

    private static async Task<Guid> AddMemberAsync(
        ScribegateDbContext db, Repository repo, string username, RepositoryRole role)
    {
        var user = new User { Username = username, Email = $"{username}@example.com" };
        db.Users.Add(user);
        db.RepositoryMemberships.Add(new RepositoryMembership
        {
            UserId = user.Id,
            RepositoryId = repo.Id,
            Role = role,
        });
        await db.SaveChangesAsync();
        return user.Id;
    }
}
