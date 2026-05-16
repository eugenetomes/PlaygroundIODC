Building a Self-Hosted OIDC Server with OpenIddict and ASP.NET Core Identity
This guide walks you through creating a complete, production-ready OIDC token server using OpenIddict on top of ASP.NET Core Identity. Your Web API will then validate tokens issued by this server.

📋 Architecture Overview
The server acts as a central authority for authentication. Clients send credentials to your OpenIddict server, which validates them against ASP.NET Core Identity and returns secure tokens. Your API then validates those tokens .

🚀 Step 1: Create the Project
bash
# Create a new ASP.NET Core Web API project
dotnet new webapi -n OpenIddictServer
cd OpenIddictServer

# Add required packages
dotnet add package OpenIddict
dotnet add package OpenIddict.AspNetCore
dotnet add package OpenIddict.EntityFrameworkCore
dotnet add package Microsoft.AspNetCore.Identity.EntityFrameworkCore
dotnet add package Microsoft.EntityFrameworkCore.Sqlite  # or PostgreSQL/SQL Server
🏗️ Step 2: Define User and DbContext
Create ApplicationUser.cs extending IdentityUser:

csharp
using Microsoft.AspNetCore.Identity;

public class ApplicationUser : IdentityUser
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
}
Create ApplicationDbContext.cs:

csharp
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options) { }
}
⚙️ Step 3: Configure Services in Program.cs
Here's the complete OpenIddict server configuration:

csharp
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

var builder = WebApplication.CreateBuilder(args);

// 1. Configure Database with OpenIddict support
builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseSqlite("Data Source=openiddict.db");
    options.UseOpenIddict();  // REQUIRED: Connect OpenIddict to EF Core
});

// 2. Configure ASP.NET Core Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// 3. Configure Identity cookie options (API mode - no UI)
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = 401;
        return Task.CompletedTask;
    };
});

// 4. Configure OpenIddict
builder.Services.AddOpenIddict()
    // Core OpenIddict services (stores, managers, etc.)
    .AddCore(options =>
    {
        options.UseEntityFrameworkCore()
               .UseDbContext<ApplicationDbContext>();
    })
    // Server configuration (token issuance)
    .AddServer(options =>
    {
        // Set endpoint URIs
        options.SetTokenEndpointUris("connect/token")
               .SetUserinfoEndpointUris("connect/userinfo")
               .SetIntrospectionEndpointUris("connect/introspect")
               .SetRevocationEndpointUris("connect/revoke");
        
        // Enable grant types
        options.AllowPasswordFlow()           // username/password login
               .AllowRefreshTokenFlow()       // refresh expired tokens
               .AllowClientCredentialsFlow(); // machine-to-machine
        
        // Enable endpoints
        options.AllowUserinfoEndpoint()
               .AllowIntrospectionEndpoint()
               .AllowRevocationEndpoint();
        
        // Register scopes
        options.RegisterScopes(Scopes.OpenId, Scopes.Email, Scopes.Profile, Scopes.Roles, "api");
        
        // Development certificates (REPLACE for production!)
        options.AddDevelopmentEncryptionCertificate()
               .AddDevelopmentSigningCertificate();
        
        // ASP.NET Core integration - disable redirects for API mode
        options.UseAspNetCore()
               .EnableTokenEndpointPassthrough()
               .EnableUserinfoEndpointPassthrough()
               .EnableStatusCodePagesIntegration();
    })
    // Validation configuration (for the same app, if needed)
    .AddValidation(options =>
    {
        options.UseLocalServer();
        options.UseAspNetCore();
    });

// 5. Add authorization (API default: require authentication)
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build());

// 6. Add controllers
builder.Services.AddControllers();

var app = builder.Build();

// 7. Middleware pipeline
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// 8. Seed database with default client and user
await SeedDatabaseAsync(app);

app.Run();

async Task SeedDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    var openIddictCore = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
    
    await dbContext.Database.EnsureCreatedAsync();
    
    // Create default admin role
    if (!await roleManager.RoleExistsAsync("Admin"))
        await roleManager.CreateAsync(new IdentityRole("Admin"));
    
    // Create default admin user
    var adminEmail = "admin@test.com";
    if (await userManager.FindByEmailAsync(adminEmail) == null)
    {
        var admin = new ApplicationUser
        {
            UserName = adminEmail,
            Email = adminEmail,
            FirstName = "Admin",
            LastName = "User"
        };
        await userManager.CreateAsync(admin, "AdminPassword123!");
        await userManager.AddToRoleAsync(admin, "Admin");
    }
    
    // Create default OAuth client for testing
    if (await openIddictCore.FindByClientIdAsync("postman") == null)
    {
        await openIddictCore.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = "postman",
            ClientSecret = "postman-secret",
            DisplayName = "Postman Client",
            Permissions =
            {
                Permissions.Endpoints.Token,
                Permissions.Endpoints.Introspection,
                Permissions.GrantTypes.Password,
                Permissions.GrantTypes.RefreshToken,
                Permissions.GrantTypes.ClientCredentials,
                Permissions.Scopes.OpenId,
                Permissions.Scopes.Email,
                Permissions.Scopes.Profile,
                Permissions.Scopes.Roles
            }
        });
    }
}
This configuration is based on the OpenIddict v7.x+ patterns . The key aspects:

UseOpenIddict() on your DbContext connects OpenIddict to Entity Framework Core

Grant types determine which OAuth flows are supported

Development certificates are used locally—you MUST replace these with proper certificates in production 

🔐 Step 4: Create Authorization Controller
Add Controllers/AuthorizationController.cs to handle token requests:

csharp
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;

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
    
    [HttpPost("connect/token")]
    public async Task<IActionResult> Exchange()
    {
        var request = HttpContext.GetOpenIddictServerRequest();
        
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
        principal.SetScopes(new[] { Scopes.OpenId, Scopes.Email, Scopes.Profile, Scopes.Roles });
        
        foreach (var claim in principal.Claims)
        {
            claim.SetDestinations(GetDestinations(claim, principal));
        }
        
        return principal;
    }
    
    private IEnumerable<string> GetDestinations(Claim claim, ClaimsPrincipal principal)
    {
        return claim.Type switch
        {
            Claims.Name or Claims.Email => new[] { Destinations.AccessToken, Destinations.IdentityToken },
            Claims.Role => principal.HasScope(Scopes.Roles) 
                ? new[] { Destinations.AccessToken } 
                : Array.Empty<string>(),
            _ => new[] { Destinations.AccessToken }
        };
    }
}
Important: Each claim must have a Destination property telling OpenIddict where to serialize it (access token, identity token, or both) .

🌐 Step 5: Create User Registration Endpoint
Add Controllers/AccountController.cs:

csharp
[ApiController]
[Route("api/[controller]")]
public class AccountController : ControllerBase
{
    private readonly UserManager<ApplicationUser> _userManager;
    
    public AccountController(UserManager<ApplicationUser> userManager)
    {
        _userManager = userManager;
    }
    
    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request)
    {
        var user = new ApplicationUser
        {
            UserName = request.Email,
            Email = request.Email,
            FirstName = request.FirstName,
            LastName = request.LastName
        };
        
        var result = await _userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
            return BadRequest(result.Errors);
        
        return Ok(new { Message = "User registered successfully" });
    }
}

public class RegisterRequest
{
    public string Email { get; set; }
    public string Password { get; set; }
    public string FirstName { get; set; }
    public string LastName { get; set; }
}
🔧 Step 6: Configure Your Web API to Validate Tokens
Your API should be a separate project that validates tokens from your OpenIddict server:

csharp
// In your Web API's Program.cs
using Microsoft.AspNetCore.Authentication.JwtBearer;

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = "https://localhost:7236";  // Your OpenIddict server URL
        options.Audience = "api";
        options.RequireHttpsMetadata = false;  // Set to true in production
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidIssuer = "https://localhost:7236",
            ValidAudience = "api"
        };
    });

builder.Services.AddAuthorization();
app.UseAuthentication();
app.UseAuthorization();
Production note: Set RequireHttpsMetadata = true and use proper HTTPS certificates . The issuer must exactly match what's in your tokens.

🧪 Step 7: Testing Your Server
Run the server:
bash
dotnet run
Test with cURL (Password Flow):
bash
curl -X POST https://localhost:7236/connect/token \
  -H "Content-Type: application/x-www-form-urlencoded" \
  -d "grant_type=password" \
  -d "client_id=postman" \
  -d "client_secret=postman-secret" \
  -d "username=admin@test.com" \
  -d "password=AdminPassword123!" \
  -d "scope=openid profile email roles api"
Successful response:
json
{
  "access_token": "eyJhbGciOiJSUzI1NiIs...",
  "token_type": "Bearer",
  "expires_in": 3600,
  "refresh_token": "v4_eyJ2ZXIiOjEsImtpZC..."
}
Use token to call a protected API:
bash
curl -X GET https://localhost:7236/connect/userinfo \
  -H "Authorization: Bearer YOUR_ACCESS_TOKEN"
🔐 Production Considerations
1. Replace development certificates
csharp
// Replace AddDevelopmentEncryptionCertificate() with:
options.AddEncryptionCertificate(LoadCertificate())
       .AddSigningCertificate(LoadCertificate());
2. Use introspection for API validation (optional but recommended)
For added security, configure your API to use the introspection endpoint instead of local JWT validation :

csharp
// In API project
.AddOpenIddictValidation(options =>
{
    options.SetIssuer("https://your-auth-server.com");
    options.UseIntrospection()
           .SetClientId("resource_server_1")
           .SetClientSecret("your-secret");
    options.UseAspNetCore();
});
This makes your API validate tokens by calling your auth server's introspection endpoint, rather than validating JWT signatures locally .

3. Store connection strings and secrets securely
Use User Secrets for development, Azure Key Vault for production .

4. Set proper issuer URL
csharp
options.SetIssuer(new Uri(configuration["AuthServer:Authority"]!));
📚 Summary: What You've Built
Component	Purpose
OpenIddict Server	Issues access tokens, validates credentials
ASP.NET Core Identity	Manages users, passwords, roles in database
/connect/token	OAuth 2.0 token endpoint (supports Password, Refresh, Client Credentials flows)
/connect/userinfo	Returns user claims for valid access tokens
/register	Custom endpoint to create new users
Your Web API now validates tokens from this server. Users register via /register, obtain tokens via /connect/token, and use those tokens to call protected API endpoints.

Need help with a specific flow (like Authorization Code for web apps) or implementing scope-based authorization in your API? Let me know.