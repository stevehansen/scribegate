using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Xunit;

namespace Scribegate.Web.Tests;

// API tokens (sg_ bearer) are unscoped and carry the owner's full authority,
// including site-admin if the owner is an admin. They must NOT be usable to mint
// further tokens (self-propagation) or to reach /api/v1/admin (secret
// exfiltration) — those require an interactive session. These pin the
// DenyApiTokenAuthFilter gate while confirming a token still works for ordinary
// authenticated reads.
public class ApiTokenPrivilegeTests
{
    [Fact]
    public async Task ApiToken_Cannot_Mint_Or_Reach_Admin_But_Can_Read_Me()
    {
        await using var factory = new ScribegateWebAppFactory();

        // First registered user is auto-admin, so this token carries admin rights
        // — exactly the leaked-CI-token threat the gate defends against.
        var jwtClient = factory.CreateClient();
        var token = await RegisterAndMintTokenAsync(jwtClient);

        var tokenClient = factory.CreateClient();
        tokenClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Minting another token with a token → 403.
        var mint = await tokenClient.PostAsJsonAsync("/api/v1/auth/tokens", new { name = "second" });
        mint.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Listing tokens with a token → 403.
        (await tokenClient.GetAsync("/api/v1/auth/tokens")).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        // Reaching the admin surface with a token → 403 (even though the owner is
        // a site admin). Covers all three admin-gated surfaces, each a distinct
        // route group: /admin/settings, the separate /admin/audit group, and the
        // admin verbs on /reports.
        (await tokenClient.GetAsync("/api/v1/admin/settings")).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await tokenClient.GetAsync("/api/v1/admin/audit")).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await tokenClient.GetAsync("/api/v1/reports")).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        // But the token is still a valid credential for ordinary reads.
        (await tokenClient.GetAsync("/api/v1/auth/me")).StatusCode
            .Should().Be(HttpStatusCode.OK);
    }

    private static async Task<string> RegisterAndMintTokenAsync(HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var username = $"tok-{suffix}";
        var reg = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            username,
            email = $"{username}@example.com",
            password = "correct-horse-battery-staple",
            acceptTos = true,
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);
        var jwt = (await reg.Content.ReadFromJsonAsync<RegisterBody>())!.Token!;

        // Mint the API token over the interactive JWT session (allowed).
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        var mint = await client.PostAsJsonAsync("/api/v1/auth/tokens", new { name = "ci" });
        mint.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await mint.Content.ReadFromJsonAsync<TokenBody>())!.Token!;
    }

    private sealed class RegisterBody { public string? Token { get; set; } }
    private sealed class TokenBody { public string? Token { get; set; } }
}
