using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Xunit;

namespace Scribegate.Web.Tests;

// Pins the anonymous share-scoped media-by-name route — the M8 fix that lets
// public share viewers resolve `![diagram](diagram.png)` references without
// authenticating. Asset lookup is scoped to the share's repository, so a token
// from repo A cannot fetch media uploaded to repo B.
public class ShareLinkMediaTests
{
    [Fact]
    public async Task Anonymous_CanFetchShareScopedMedia_ByName()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (_, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        var repo = await CreateRepoAsync(owner, "shared");
        // The shared document must reference the asset for a viewer to fetch it.
        await CreateDocumentAsync(owner, repo, "guide.md", "# Guide\n\n![diagram](diagram.png)");
        var assetBytes = await UploadMediaAsync(owner, repo, "diagram.png");
        var created = await CreateShareAsync(owner, repo, "guide.md");

        var anonymous = factory.CreateClient();
        var resp = await anonymous.GetAsync(
            $"/api/v1/shares/{created.Token}/media/by-name/diagram.png");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Content.Headers.ContentType?.MediaType.Should().Be("image/png");
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        bytes.Should().Equal(assetBytes);
    }

    [Fact]
    public async Task Anonymous_CannotFetch_AssetFromADifferentRepo()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (_, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        // Repo A — the share lives here. No asset is uploaded.
        var repoA = await CreateRepoAsync(owner, "share-a");
        await CreateDocumentAsync(owner, repoA, "guide.md");
        var share = await CreateShareAsync(owner, repoA, "guide.md");

        // Repo B — the asset lives here. Its filename happens to collide with
        // what the share viewer would try to resolve.
        var repoB = await CreateRepoAsync(owner, "share-b");
        await UploadMediaAsync(owner, repoB, "diagram.png");

        var anonymous = factory.CreateClient();
        var resp = await anonymous.GetAsync(
            $"/api/v1/shares/{share.Token}/media/by-name/diagram.png");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Anonymous_CannotFetch_UnreferencedAsset_FromSameRepo()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (_, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        var repo = await CreateRepoAsync(owner, "same-repo-leak");
        // The shared doc references diagram.png only — NOT secret.png.
        await CreateDocumentAsync(owner, repo, "guide.md", "# Guide\n\n![diagram](diagram.png)");
        await UploadMediaAsync(owner, repo, "diagram.png");
        await UploadMediaAsync(owner, repo, "secret.png");
        var share = await CreateShareAsync(owner, repo, "guide.md");

        var anonymous = factory.CreateClient();

        // The referenced asset is served...
        (await anonymous.GetAsync($"/api/v1/shares/{share.Token}/media/by-name/diagram.png"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // ...but an UNREFERENCED asset in the same (private) repo must not leak.
        (await anonymous.GetAsync($"/api/v1/shares/{share.Token}/media/by-name/secret.png"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ArchivedDocument_ShareLink_StopsServing_DocumentAndMedia()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (_, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        var repo = await CreateRepoAsync(owner, "archive-cutoff");
        await CreateDocumentAsync(owner, repo, "guide.md", "# Guide\n\n![diagram](diagram.png)");
        await UploadMediaAsync(owner, repo, "diagram.png");
        var share = await CreateShareAsync(owner, repo, "guide.md");

        // Soft-delete (archive) the shared document.
        var archive = await owner.PostAsync(
            $"/api/v1/repositories/{repo.Owner}/{repo.Slug}/documents/archive/guide.md", null);
        archive.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var anonymous = factory.CreateClient();

        // Archiving must cut off the live share link entirely — document and media.
        (await anonymous.GetAsync($"/api/v1/shares/{share.Token}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anonymous.GetAsync($"/api/v1/shares/{share.Token}/media/by-name/diagram.png"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // The media path now shares the document path's lifecycle contract: a revoked
    // token yields 410 Gone (was 404 before the share-link-lifecycle unification).
    [Fact]
    public async Task Revoked_ShareLink_Cannot_Fetch_Media()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (_, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        var repo = await CreateRepoAsync(owner, "revoke-media");
        await CreateDocumentAsync(owner, repo, "guide.md");
        await UploadMediaAsync(owner, repo, "diagram.png");
        var share = await CreateShareAsync(owner, repo, "guide.md");

        var revoke = await owner.DeleteAsync(
            $"/api/v1/repositories/{repo.Owner}/{repo.Slug}/shares/{share.Id}");
        revoke.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var anonymous = factory.CreateClient();
        var resp = await anonymous.GetAsync(
            $"/api/v1/shares/{share.Token}/media/by-name/diagram.png");

        resp.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    // Pins the historical drift closed: GET /shares/{token} and
    // GET /shares/{token}/media/by-name/{file} must report the SAME lifecycle
    // status for a revoked link (both 410 Gone), so a public viewer never gets a
    // helpful "expired/revoked" page whose images 404.
    [Fact]
    public async Task Revoked_ShareLink_DocumentAndMedia_ReturnSameStatus()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (_, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        var repo = await CreateRepoAsync(owner, "revoke-parity");
        await CreateDocumentAsync(owner, repo, "guide.md");
        await UploadMediaAsync(owner, repo, "diagram.png");
        var share = await CreateShareAsync(owner, repo, "guide.md");

        var revoke = await owner.DeleteAsync(
            $"/api/v1/repositories/{repo.Owner}/{repo.Slug}/shares/{share.Id}");
        revoke.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var anonymous = factory.CreateClient();
        var docResp = await anonymous.GetAsync($"/api/v1/shares/{share.Token}");
        var mediaResp = await anonymous.GetAsync(
            $"/api/v1/shares/{share.Token}/media/by-name/diagram.png");

        docResp.StatusCode.Should().Be(HttpStatusCode.Gone);
        mediaResp.StatusCode.Should().Be(docResp.StatusCode);
    }

    [Fact]
    public async Task PublicShareResponse_Includes_RepositoryOwner()
    {
        await using var factory = new ScribegateWebAppFactory();
        var owner = factory.CreateClient();
        var (ownerUsername, ownerToken) = await RegisterAsync(owner, "owner");
        Authenticate(owner, ownerToken);

        var repo = await CreateRepoAsync(owner, "with-owner");
        await CreateDocumentAsync(owner, repo, "guide.md");
        var share = await CreateShareAsync(owner, repo, "guide.md");

        var anonymous = factory.CreateClient();
        var body = await anonymous.GetFromJsonAsync<PublicShareBody>(
            $"/api/v1/shares/{share.Token}");
        body.Should().NotBeNull();
        body!.RepositoryOwner.Should().Be(ownerUsername);
        body.RepositorySlug.Should().Be(repo.Slug);
    }

    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static void Authenticate(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static async Task<(string Username, string Token)> RegisterAsync(HttpClient client, string prefix)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var username = $"{prefix}-{suffix}";
        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            username,
            email = $"{username}@example.com",
            password = "correct-horse-battery-staple",
            acceptTos = true,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<RegisterBody>();
        return (username, body!.Token!);
    }

    private static async Task<RepoBody> CreateRepoAsync(HttpClient client, string slugPrefix)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var response = await client.PostAsJsonAsync("/api/v1/repositories", new
        {
            name = $"{slugPrefix} {suffix}",
            slug = $"{slugPrefix}-{suffix}",
            visibility = "Private",
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RepoBody>())!;
    }

    private static async Task CreateDocumentAsync(
        HttpClient client, RepoBody repo, string path, string content = "# Seed")
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/repositories/{repo.Owner}/{repo.Slug}/documents",
            new { path, content, message = "seed" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static async Task<byte[]> UploadMediaAsync(HttpClient client, RepoBody repo, string fileName)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(PngBytes);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(fileContent, "file", fileName);
        var resp = await client.PostAsync(
            $"/api/v1/repositories/{repo.Owner}/{repo.Slug}/media", form);
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        return PngBytes;
    }

    private static async Task<ShareCreatedBody> CreateShareAsync(HttpClient client, RepoBody repo, string path)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/repositories/{repo.Owner}/{repo.Slug}/shares",
            new { path, expiresInDays = 7 });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<ShareCreatedBody>())!;
    }

    private sealed class RegisterBody { public string? Token { get; set; } }
    private sealed class RepoBody
    {
        public string Owner { get; set; } = "";
        public string Slug { get; set; } = "";
    }
    private sealed class ShareCreatedBody
    {
        public Guid Id { get; set; }
        public string Token { get; set; } = "";
    }
    private sealed class PublicShareBody
    {
        public string RepositoryOwner { get; set; } = "";
        public string RepositorySlug { get; set; } = "";
    }
}
