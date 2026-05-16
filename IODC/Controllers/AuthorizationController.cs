using IODC.Entity;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IODC.Controllers;



[ApiController]
public class AuthorizationController : ControllerBase
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;

    public AuthorizationController(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager)
    {
        _signInManager = signInManager;
        _userManager = userManager;
    }

    [AllowAnonymous]
    [HttpPost("connect/token")]
    public async Task<IActionResult> Exchange()
    {
        var request = HttpContext.GetOpenIddictServerRequest();

        if (request == null)
        {
            return Problem(
                title: "Bad request",
                detail: "The OpenIddict server request cannot be retrieved.",
                statusCode: 400);
        }

        if (request.IsPasswordGrantType())
        {
            // Username/password login
            var user = await _userManager.FindByNameAsync(request.Username) ??
                       await _userManager.FindByEmailAsync(request.Username);

            if (user == null)
            {
                return Problem(
                    title: "Invalid credentials",
                    detail: "The username or password is incorrect.",
                    statusCode: 400);
            }

            var result = await _signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                return Problem(
                    title: "Invalid credentials",
                    detail: "The username or password is incorrect.",
                    statusCode: 400);
            }

            var principal = await CreatePrincipalAsync(user);
            return SignIn(principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        else if (request.IsRefreshTokenGrantType())
        {
            // Refresh token flow - OpenIddict handles this automatically
            var info = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            var user = await _userManager.GetUserAsync(info.Principal);
            if (user == null)
            {
                return Problem(
                    title: "Invalid token",
                    detail: "The refresh token is no longer valid.",
                    statusCode: 400);
            }

            var principal = await CreatePrincipalAsync(user);
            return SignIn(principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        return Problem(
            title: "Unsupported grant type",
            detail: "The specified grant type is not supported.",
            statusCode: 400);
    }

    private async Task<ClaimsPrincipal> CreatePrincipalAsync(ApplicationUser user)
    {
        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: Claims.Name,
            roleType: Claims.Role);

        // Add standard claims
        identity.AddClaim(Claims.Subject, await _userManager.GetUserIdAsync(user))
                .AddClaim(Claims.Email, await _userManager.GetEmailAsync(user))
                .AddClaim(Claims.Name, user.UserName);

        // Add custom claims
        if (!string.IsNullOrEmpty(user.FirstName))
            identity.AddClaim("first_name", user.FirstName);
        if (!string.IsNullOrEmpty(user.LastName))
            identity.AddClaim("last_name", user.LastName);

        // Add roles as claims
        var roles = await _userManager.GetRolesAsync(user);
        foreach (var role in roles)
            identity.AddClaim(Claims.Role, role);

        // Set destination for each claim (where it should appear)
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(new[] { Scopes.OpenId, Scopes.Email, Scopes.Profile, Scopes.Roles, Scopes.OfflineAccess });

        foreach (var claim in principal.Claims)
        {
            claim.SetDestinations(GetDestinations(claim, principal));
        }

        return principal;
    }

    [Authorize(AuthenticationSchemes = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)]
    [HttpGet("connect/userinfo")]
    [HttpPost("connect/userinfo")]
    public async Task<IActionResult> UserInfo()
    {
        // Get the authenticated user from the access token
        var userId = User.FindFirst(Claims.Subject)?.Value;
        if (string.IsNullOrEmpty(userId))
        {
            return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
        {
            return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        // Build claims response based on scopes
        var claims = new Dictionary<string, object>
        {
            [Claims.Subject] = userId
        };

        // Add email if scope is present
        if (User.HasScope(Scopes.Email))
        {
            var email = await _userManager.GetEmailAsync(user);
            if (!string.IsNullOrEmpty(email))
            {
                claims[Claims.Email] = email;
            }
        }

        // Add profile claims if scope is present
        if (User.HasScope(Scopes.Profile))
        {
            if (!string.IsNullOrEmpty(user.UserName))
            {
                claims[Claims.Name] = user.UserName;
            }
            if (!string.IsNullOrEmpty(user.FirstName))
            {
                claims[Claims.GivenName] = user.FirstName;
            }
            if (!string.IsNullOrEmpty(user.LastName))
            {
                claims[Claims.FamilyName] = user.LastName;
            }
        }

        // Add roles if scope is present
        if (User.HasScope(Scopes.Roles))
        {
            var roles = await _userManager.GetRolesAsync(user);
            if (roles.Any())
            {
                claims[Claims.Role] = roles.ToArray();
            }
        }

        return Ok(claims);
    }

    private IEnumerable<string> GetDestinations(Claim claim, ClaimsPrincipal principal)
    {
        return claim.Type switch
        {
            Claims.Email => principal.HasScope(Scopes.Email)
                ? new[] { Destinations.AccessToken, Destinations.IdentityToken }
                : Array.Empty<string>(),
            Claims.Name => principal.HasScope(Scopes.Profile)
                ? new[] { Destinations.AccessToken, Destinations.IdentityToken }
                : new[] { Destinations.AccessToken },
            "first_name" or "last_name" => principal.HasScope(Scopes.Profile)
                ? new[] { Destinations.AccessToken, Destinations.IdentityToken }
                : Array.Empty<string>(),
            Claims.Role => principal.HasScope(Scopes.Roles)
                ? new[] { Destinations.AccessToken }
                : Array.Empty<string>(),
            _ => new[] { Destinations.AccessToken }
        };
    }
}
