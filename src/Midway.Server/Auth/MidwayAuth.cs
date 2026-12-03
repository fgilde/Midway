using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Midway.Server.Infrastructure;

namespace Midway.Server.Auth;

public static class Roles
{
    public const string Admin = "admin";
    public const string Editor = "editor";
    public const string Viewer = "viewer";
    public const string ClaimType = "midway_role";

    public static int Rank(string? role) => role switch { Admin => 3, Editor => 2, Viewer => 1, _ => 0 };

    public static string? Parse(string? role) => role?.Trim().ToLowerInvariant() is Admin or Editor or Viewer ? role.Trim().ToLowerInvariant() : null;
}

/// <summary>
/// Optional sign-in, all from the environment. Nothing configured: Midway is open and everybody is
/// admin. Accounts (<c>MIDWAY_USER</c>/<c>MIDWAY_PASSWORD</c>, <c>MIDWAY_USERS</c>), an OpenID
/// Connect provider (<c>MIDWAY_OIDC_*</c>) or an API key (<c>MIDWAY_API_KEY</c>): every /api call
/// needs a session or the key.
/// </summary>
public sealed class AuthOptions
{
    public const string Cookie = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string Oidc = OpenIdConnectDefaults.AuthenticationScheme;

    public Dictionary<string, (string Role, string Secret)> Users { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ApiKey { get; init; }
    public string? OidcAuthority { get; init; }
    public string? OidcClientId { get; init; }
    public string? OidcClientSecret { get; init; }
    public string OidcScopes { get; init; } = "openid profile email";
    public string OidcLabel { get; init; } = "Sign in with SSO";
    public string OidcCallbackPath { get; init; } = "/signin-oidc";
    public bool OidcRequireHttps { get; init; } = true;
    public string[] OidcAdmins { get; init; } = [];
    public string[] OidcEditors { get; init; } = [];
    public string[] OidcViewers { get; init; } = [];
    public string OidcDefaultRole { get; init; } = Roles.Viewer;
    public bool RequireAuth { get; init; }

    public bool Password => Users.Count > 0;
    public bool OidcEnabled => !string.IsNullOrWhiteSpace(OidcAuthority) && !string.IsNullOrWhiteSpace(OidcClientId);
    public bool Enabled => Password || OidcEnabled || !string.IsNullOrEmpty(ApiKey);

    public static AuthOptions From(IConfiguration c)
    {
        static string[] List(string? value) => (value ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var options = new AuthOptions
        {
            ApiKey = Blank(c["MIDWAY_API_KEY"]),
            OidcAuthority = Blank(c["MIDWAY_OIDC_AUTHORITY"]),
            OidcClientId = Blank(c["MIDWAY_OIDC_CLIENT_ID"]),
            OidcClientSecret = Blank(c["MIDWAY_OIDC_CLIENT_SECRET"]),
            OidcScopes = Blank(c["MIDWAY_OIDC_SCOPES"]) ?? "openid profile email",
            OidcLabel = Blank(c["MIDWAY_OIDC_LABEL"]) ?? "Sign in with SSO",
            OidcCallbackPath = Blank(c["MIDWAY_OIDC_CALLBACK_PATH"]) ?? "/signin-oidc",
            OidcRequireHttps = !bool.TryParse(c["MIDWAY_OIDC_REQUIRE_HTTPS"], out var https) || https,
            OidcAdmins = List(c["MIDWAY_OIDC_ADMINS"]),
            OidcEditors = List(c["MIDWAY_OIDC_EDITORS"]),
            OidcViewers = List(c["MIDWAY_OIDC_VIEWERS"]),
            OidcDefaultRole = c["MIDWAY_OIDC_DEFAULT_ROLE"]?.Trim().ToLowerInvariant() is "none" ? "none" : Roles.Parse(c["MIDWAY_OIDC_DEFAULT_ROLE"]) ?? Roles.Viewer,
            RequireAuth = bool.TryParse(c["MIDWAY_REQUIRE_AUTH"], out var require) && require,
        };

        if (Blank(c["MIDWAY_USER"]) is { } user && Blank(c["MIDWAY_PASSWORD"]) is { } password)
            options.Users[user] = (Roles.Admin, password);

        foreach (var entry in (c["MIDWAY_USERS"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // name:role:secret — the secret may itself contain ':' (it is everything after the second one).
            var parts = entry.Split(':', 3);
            if (parts.Length != 3 || Roles.Parse(parts[1]) is not { } role || parts[2].Length == 0)
                throw new InvalidOperationException($"MIDWAY_USERS: '{parts[0]}' is not name:role:secret with role admin, editor or viewer");
            options.Users[parts[0]] = (role, parts[2]);
        }

        return options;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The role of an OIDC user: the highest list one of their groups, roles or e-mail is on, else the default.</summary>
    public string? RoleFor(ClaimsPrincipal user)
    {
        var values = user.Claims.Where(c => c.Type is "groups" or "roles" or "role" or "email" or ClaimTypes.Role or ClaimTypes.Email)
            .Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (OidcAdmins.Any(values.Contains)) return Roles.Admin;
        if (OidcEditors.Any(values.Contains)) return Roles.Editor;
        if (OidcViewers.Any(values.Contains)) return Roles.Viewer;
        return OidcDefaultRole == "none" ? null : OidcDefaultRole;
    }

    public string? CheckPassword(string user, string password)
    {
        if (!Users.TryGetValue(user, out var account)) return null;
        return PasswordHash.Verify(password, account.Secret) ? account.Role : null;
    }
}

/// <summary><c>pbkdf2$&lt;iterations&gt;$&lt;salt b64&gt;$&lt;hash b64&gt;</c> (SHA-256, 32 bytes), or a clear-text secret.</summary>
public static class PasswordHash
{
    public static string Create(string password, int iterations = 210_000)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string secret)
    {
        var parts = secret.Split('$');
        if (parts is ["pbkdf2", var iterations, var salt, var hash] && int.TryParse(iterations, out var n))
        {
            var expected = Convert.FromBase64String(hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), n, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(secret));
    }
}

public static class AuthSetup
{
    public static void AddMidwayAuth(this IServiceCollection services, AuthOptions options, MidwayPaths paths)
    {
        services.AddSingleton(options);
        services.AddDataProtection().SetApplicationName("Midway").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(paths.DataDir, "keys")));
        var auth = services.AddAuthentication(AuthOptions.Cookie).AddCookie(AuthOptions.Cookie, cookie =>
        {
            cookie.Cookie.Name = "midway.auth";
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.ExpireTimeSpan = TimeSpan.FromDays(7);
            cookie.SlidingExpiration = true;
            cookie.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            cookie.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });

        if (!options.OidcEnabled) return;
        auth.AddOpenIdConnect(AuthOptions.Oidc, oidc =>
        {
            oidc.Authority = options.OidcAuthority;
            oidc.ClientId = options.OidcClientId;
            oidc.ClientSecret = options.OidcClientSecret;
            oidc.ResponseType = OpenIdConnectResponseType.Code;
            oidc.UsePkce = true;
            oidc.CallbackPath = options.OidcCallbackPath;
            oidc.RequireHttpsMetadata = options.OidcRequireHttps;
            oidc.SignInScheme = AuthOptions.Cookie;
            oidc.GetClaimsFromUserInfoEndpoint = true;
            oidc.MapInboundClaims = false;
            oidc.TokenValidationParameters.NameClaimType = "name";
            oidc.Scope.Clear();
            foreach (var scope in options.OidcScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) oidc.Scope.Add(scope);
            oidc.Events.OnTicketReceived = ctx =>
            {
                if (ctx.Principal?.Identity is not ClaimsIdentity identity) return Task.CompletedTask;
                if (options.RoleFor(ctx.Principal) is not { } role)
                {
                    ctx.Response.Redirect("/?error=" + Uri.EscapeDataString("Your account has no access to Midway."));
                    ctx.HandleResponse();
                    return Task.CompletedTask;
                }

                identity.AddClaim(new Claim(Roles.ClaimType, role));
                return Task.CompletedTask;
            };
            oidc.Events.OnRemoteFailure = ctx =>
            {
                ctx.Response.Redirect("/?error=" + Uri.EscapeDataString(ctx.Failure?.Message ?? "sign-in failed"));
                ctx.HandleResponse();
                return Task.CompletedTask;
            };
        });
    }

    /// <summary>The caller's role: admin when sign-in is off or the API key matches, else from the session.</summary>
    public static string? RoleOf(HttpContext ctx)
    {
        var options = ctx.RequestServices.GetRequiredService<AuthOptions>();
        if (!options.Enabled) return Roles.Admin;
        if (options.ApiKey is { } key)
        {
            var given = ctx.Request.Headers["X-Midway-Key"].FirstOrDefault() ?? ctx.Request.Query["key"].FirstOrDefault();
            if (given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(key)))
                return Roles.Admin;
        }

        return ctx.User.Identity?.IsAuthenticated == true ? Roles.Parse(ctx.User.FindFirst(Roles.ClaimType)?.Value) : null;
    }

    /// <summary>Endpoint filter: 401 without a session, 403 below <paramref name="role"/>.</summary>
    public static TBuilder RequireRole<TBuilder>(this TBuilder builder, string role) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var actual = RoleOf(ctx.HttpContext);
            if (actual is null) return Results.Json(new { error = "sign in required" }, statusCode: 401);
            if (Roles.Rank(actual) < Roles.Rank(role)) return Results.Json(new { error = $"needs the {role} role (you are {actual})" }, statusCode: 403);
            return await next(ctx);
        });

    public static object Me(HttpContext ctx)
    {
        var options = ctx.RequestServices.GetRequiredService<AuthOptions>();
        var role = RoleOf(ctx);
        return new
        {
            authenticated = role is not null,
            user = options.Enabled && ctx.User.Identity?.IsAuthenticated == true ? ctx.User.Identity.Name : null,
            role,
            authRequired = options.Enabled,
            methods = new { password = options.Password, oidc = options.OidcEnabled, oidcLabel = options.OidcLabel, apiKey = !string.IsNullOrEmpty(options.ApiKey) },
        };
    }

    public static void MapAuth(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");
        group.MapGet("/me", (HttpContext ctx) => Results.Json(Me(ctx)));
        group.MapPost("/login", async (HttpContext ctx, LoginRequest login, AuthOptions options) =>
        {
            if (options.CheckPassword(login.User ?? "", login.Password ?? "") is not { } role)
            {
                await Task.Delay(Random.Shared.Next(200, 400)); // no timing hint on which part was wrong
                return Results.Json(new { error = "wrong user name or password" }, statusCode: 401);
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, login.User!), new Claim(Roles.ClaimType, role)], AuthOptions.Cookie);
            var principal = new ClaimsPrincipal(identity);
            await ctx.SignInAsync(AuthOptions.Cookie, principal, new AuthenticationProperties { IsPersistent = true });
            ctx.User = principal;
            return Results.Json(Me(ctx));
        });
        group.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(AuthOptions.Cookie);
            return Results.NoContent();
        });
        group.MapGet("/oidc", (HttpContext ctx, AuthOptions options, string? returnUrl) =>
        {
            if (!options.OidcEnabled) return Results.NotFound(new { error = "no OpenID Connect provider configured" });
            var target = returnUrl is { Length: > 0 } && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") ? returnUrl : "/";
            return Results.Challenge(new AuthenticationProperties { RedirectUri = target }, [AuthOptions.Oidc]);
        });
    }

    public sealed record LoginRequest(string? User, string? Password);
}
