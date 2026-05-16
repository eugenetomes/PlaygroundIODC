using IODC.Database;
using IODC.Entity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IODC;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // Add services to the container.

        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        builder.Services.AddOpenApi();


        //IODC
        var connectionString = builder.Configuration.GetConnectionString("iodc");
        // 1. Configure Database with OpenIddict support
        builder.Services.AddDbContext<ApplicationDbContext>(options =>
        {
            var option = options.UseNpgsql(connectionString, npgsqlOptions =>
            {
                npgsqlOptions.MigrationsHistoryTable("migration_history", "access");
            });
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
                       .SetUserInfoEndpointUris("connect/userinfo")  // Changed from SetUserinfoEndpointUris
                       .SetIntrospectionEndpointUris("connect/introspect")
                       .SetRevocationEndpointUris("connect/revoke");

                // Enable grant types
                options.AllowPasswordFlow()           // username/password login
                       .AllowRefreshTokenFlow()       // refresh expired tokens
                       .AllowClientCredentialsFlow(); // machine-to-machine

                // Register scopes
                options.RegisterScopes(Scopes.OpenId, Scopes.Email, Scopes.Profile, Scopes.Roles, Scopes.OfflineAccess, "api");

                // Development certificates (REPLACE for production!)
                options.AddDevelopmentEncryptionCertificate()
                       .AddDevelopmentSigningCertificate();



                // ASP.NET Core integration - disable redirects for API mode
                options.UseAspNetCore()
                       .EnableTokenEndpointPassthrough()
                       .EnableUserInfoEndpointPassthrough()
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

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.Authority = "https://localhost:7003";  // Your OpenIddict server URL
            options.Audience = "api";
            options.RequireHttpsMetadata = false;  // Set to true in production
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidIssuer = "https://localhost:7003",
                ValidAudience = "api"
            };
        });


        var app = builder.Build();

        // Configure the HTTP request pipeline.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        app.UseHttpsRedirection();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();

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
                Permissions.Scopes.Email,
                Permissions.Scopes.Profile,
                Permissions.Scopes.Roles,
                Permissions.Prefixes.Scope + "api",
            }
                });
            }
        }
    }
}
