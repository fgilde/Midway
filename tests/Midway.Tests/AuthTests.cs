using System.Net;
using System.Net.Http.Json;
using Midway.Server.Auth;

namespace Midway.Tests;

public class AuthTests
{
    [Fact]
    public async Task OpenWithoutConfiguration()
    {
        await using var app = new MidwayApp();
        var me = await app.Http.GetFromJsonAsync<Me>("/api/auth/me");
        Assert.True(me!.Authenticated);
        Assert.Equal("admin", me.Role);
        Assert.False(me.AuthRequired);
        Assert.Equal(HttpStatusCode.OK, (await app.Http.GetAsync("/api/settings")).StatusCode);
    }

    [Fact]
    public async Task AccountsRolesAndApiKey()
    {
        await using var app = new MidwayApp(new()
        {
            ["MIDWAY_USERS"] = $"ada:admin:{PasswordHash.Create("secret1", 1000)};vic:viewer:pw2",
            ["MIDWAY_API_KEY"] = "k3y",
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Http.GetAsync("/api/exchanges")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Http.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Http.GetAsync("/api/ca.crt")).StatusCode);

        var viewer = app.CreateHttp();
        Assert.Equal(HttpStatusCode.Unauthorized, (await viewer.PostAsJsonAsync("/api/auth/login", new { user = "vic", password = "wrong" })).StatusCode);
        var login = await viewer.PostAsJsonAsync("/api/auth/login", new { user = "vic", password = "pw2" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/exchanges")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync("/api/settings", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync("/api/exchanges")).StatusCode);

        var admin = app.CreateHttp();
        await admin.PostAsJsonAsync("/api/auth/login", new { user = "ADA", password = "secret1" });
        var me = await admin.GetFromJsonAsync<Me>("/api/auth/me");
        Assert.Equal("admin", me!.Role);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/exchanges")).StatusCode);
        await admin.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/exchanges")).StatusCode);

        var keyed = app.CreateHttp();
        keyed.DefaultRequestHeaders.Add("X-Midway-Key", "k3y");
        Assert.Equal(HttpStatusCode.OK, (await keyed.GetAsync("/api/settings")).StatusCode);
    }

    [Fact]
    public void PasswordHashes()
    {
        var hash = PasswordHash.Create("pw", 1000);
        Assert.StartsWith("pbkdf2$1000$", hash);
        Assert.True(PasswordHash.Verify("pw", hash));
        Assert.False(PasswordHash.Verify("pW", hash));
        Assert.True(PasswordHash.Verify("clear", "clear"));
    }

    [Fact]
    public void OidcRolesFromGroupsRolesOrEmail()
    {
        var options = new AuthOptions { OidcAdmins = ["midway-admins"], OidcEditors = ["dev@example.com"], OidcDefaultRole = "none" };
        System.Security.Claims.ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
            new(new System.Security.Claims.ClaimsIdentity(claims.Select(c => new System.Security.Claims.Claim(c.Type, c.Value)), "oidc"));

        Assert.Equal("admin", options.RoleFor(User(("groups", "midway-admins"), ("email", "dev@example.com"))));
        Assert.Equal("editor", options.RoleFor(User(("email", "DEV@example.com"))));
        Assert.Null(options.RoleFor(User(("email", "other@example.com"))));
    }

    private sealed record Me(bool Authenticated, string? User, string? Role, bool AuthRequired);
}
