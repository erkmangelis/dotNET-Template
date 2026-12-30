using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace MyProject.Api.Features.Auth;

internal static class AuthSetup
{
    /// <summary>Identity's table layout. Version 3 adds passkeys. The design-time context reads it from here too.</summary>
    public static readonly Version SchemaVersion = IdentitySchemaVersions.Version3;

    /// <summary>
    /// ASP.NET Core Identity with its API endpoints and bearer tokens. Defaults are set here; the
    /// <c>Identity</c> configuration section can override any <see cref="IdentityOptions"/> value.
    /// </summary>
    public static WebApplicationBuilder AddIdentityAuth(this WebApplicationBuilder builder)
    {
        var services = builder.Services;

#if (UseSmtp)
        services.AddSingleton<IEmailSender<AppUser>, IdentityEmailSender>();
#else
        if (builder.Environment.IsDevelopment())
        {
            services.AddSingleton<IEmailSender<AppUser>, DevelopmentEmailSender>();
        }
        else
        {
            services.AddSingleton<IEmailSender<AppUser>, UnconfiguredEmailSender>();
        }
#endif

        services.AddAuthorization();
        services.AddHttpContextAccessor();
        services.AddSingleton<SecurityLog>();
        services.AddScoped<UserSessions>();
        services.AddTransient<PermissionClaims>();
        services.AddTransient<IClaimsTransformation, ActiveSessionClaims>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, EndedSessionResultHandler>();
        services.AddOptions<BreachedPasswordOptions>().BindConfiguration(BreachedPasswordOptions.SectionName);
        services.AddOutboundClient<IBreachedPasswords, PwnedPasswords>(PwnedPasswords.ClientName, PwnedPasswords.Host);
        services.AddIdentityApiEndpoints<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = true;
                options.Password.RequiredLength = 12;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Stores.SchemaVersion = SchemaVersion;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddUserManager<AppUserManager>()
            .AddSignInManager<AppSignInManager>()
            .AddPasswordValidator<BreachedPasswordValidator>();
        services.AddOptions<IdentityOptions>().BindConfiguration("Identity");
        services.AddSignUp();

        services.AddBrowserSessions();
        services.AddPasskeys();
        services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, options =>
        {
            options.BearerTokenExpiration = TimeSpan.FromMinutes(60);
            options.RefreshTokenExpiration = TimeSpan.FromDays(14);
        });

        builder.AddDataProtectionKeys();
#if (UseExternal)

        services.AddOptions<ExternalAuthOptions>()
            .BindConfiguration(ExternalAuthOptions.SectionName)
            .Validate(ExternalAuthOptions.AreValid, "Every ExternalAuth provider needs an https Authority and an EmailVerifiedClaim.")
            .ValidateOnStart();
        services.AddHttpClient(nameof(ExternalProviderMetadata));
        services.AddSingleton<IExternalProviderMetadata, ExternalProviderMetadata>();
        services.AddSingleton<ExternalTokenValidator>();
#endif

        return builder;
    }

    /// <summary>Register, login, refresh, confirm email, reset password and manage the account, under <c>/v1/auth</c>.</summary>
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
#if (UseImpersonation)
        // A support session never touches the account's credentials: passwords, MFA, passkeys, linked logins.
        var auth = routes.MapGroup("/auth").WithTags("Auth").NotWhileImpersonating();
#else
        var auth = routes.MapGroup("/auth").WithTags("Auth");
#endif
        auth.MapIdentityApi<AppUser>().RequireRecentSignInForSensitiveChanges().RequireSignUpAllowed();
        auth.MapBrowserSessionEndpoints();
        auth.MapUserSessionEndpoints();
        auth.MapPasskeyEndpoints();
#if (UseExternal)
        auth.MapExternalAuthEndpoints();
#endif
        return routes;
    }
}
