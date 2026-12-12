using ChocolateyAppMaker.Data;
using ChocolateyAppMaker.Managers.Implementations;
using ChocolateyAppMaker.Managers.Interfaces;
using ChocolateyAppMaker.Repositories.Implementations;
using ChocolateyAppMaker.Repositories.Interfaces;
using ChocolateyAppMaker.Services.Background;
using ChocolateyAppMaker.Services.Implementations;
using ChocolateyAppMaker.Services.Interfaces;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.WebEncoders;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Unicode;

var builder = WebApplication.CreateBuilder(args);

// --- 0. FORWARDED HEADERS (Kubernetes Ingress HTTPS -> HTTP) ---
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
                             | ForwardedHeaders.XForwardedProto
                             | ForwardedHeaders.XForwardedHost;
#if NET10_0_OR_GREATER
    options.KnownIPNetworks.Clear();
#else
    options.KnownNetworks.Clear();
#endif
    options.KnownProxies.Clear();
});

// Не экранируем кириллицу в HTML-сущности
builder.Services.Configure<WebEncoderOptions>(options =>
{
    options.TextEncoderSettings = new TextEncoderSettings(
        UnicodeRanges.BasicLatin,
        UnicodeRanges.Cyrillic);
});

// --- 1. НАСТРОЙКА ПУТЕЙ (Самое важное для Docker) ---
var appDataPath = Environment.GetEnvironmentVariable("APP_DATA_PATH")
                  ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data");
var imagesPath = Path.Combine(appDataPath, "images", "packages");

Directory.CreateDirectory(appDataPath);
Directory.CreateDirectory(imagesPath);

builder.Configuration["AppConfig:AppDataPath"] = appDataPath;
builder.Configuration["AppConfig:ImagesPhysicalPath"] = imagesPath;

// --- 2. БД ---
var dbPath = Path.Combine(appDataPath, "packages.db");
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

// Каталог (/Store/Index) открывается по корневому URL "/" для всех ролей
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AddPageRoute("/Store/Index", "");
});

builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = false;
    options.Password.RequireLowercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequiredLength = 4;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromDays(30);
});

// --- OIDC (Authentik) ---
var authentikSection = builder.Configuration.GetSection("Authentik");
var authentikAuthority = authentikSection["Authority"];
var authentikClientId = authentikSection["ClientId"];

if (!string.IsNullOrWhiteSpace(authentikAuthority) && !string.IsNullOrWhiteSpace(authentikClientId))
{
    builder.Services.AddAuthentication()
        .AddOpenIdConnect("Authentik", "Authentik", options =>
        {
            options.SignInScheme = IdentityConstants.ExternalScheme;
            options.Authority = authentikAuthority;
            options.ClientId = authentikClientId;
            options.ClientSecret = authentikSection["ClientSecret"];

            var callbackPath = authentikSection["CallbackPath"];
            options.CallbackPath = string.IsNullOrWhiteSpace(callbackPath)
                ? "/signin-authentik"
                : callbackPath;

            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.UsePkce = true;
            options.GetClaimsFromUserInfoEndpoint = true;
            options.SaveTokens = false;

            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("email");

            // Маппинг по умолчанию переносит sub -> ClaimTypes.NameIdentifier (нужно для GetExternalLoginInfoAsync)
            options.MapInboundClaims = true;
            options.TokenValidationParameters.NameClaimType = "preferred_username";

            options.Events = new OpenIdConnectEvents
            {
                OnTokenValidated = context =>
                {
                    if (context.Principal?.Identity is ClaimsIdentity identity)
                    {
                        // Гарантируем, что sub попадёт в ClaimTypes.NameIdentifier -> ProviderKey
                        var sub = identity.FindFirst("sub")?.Value
                                  ?? identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;

                        if (!string.IsNullOrWhiteSpace(sub))
                        {
                            var existingId = identity.FindFirst(ClaimTypes.NameIdentifier);
                            if (existingId == null)
                            {
                                identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, sub));
                            }
                        }
                    }
                    return Task.CompletedTask;
                },
                OnRemoteFailure = context =>
                {
                    var message = context.Failure?.Message ?? "Ошибка внешней аутентификации";
                    context.Response.Redirect($"/Account/Login?remoteError={Uri.EscapeDataString(message)}");
                    context.HandleResponse();
                    return Task.CompletedTask;
                }
            };
        });
}

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// Репозитории
builder.Services.AddScoped<IProfileRepository, ProfileRepository>();
builder.Services.AddScoped<IInstallerRepository, InstallerRepository>();
builder.Services.AddScoped<ITagsRepository, TagsRepository>();

// Сервисы
builder.Services.AddHttpClient<IChocoMetadataService, MetadataAggregatorService>();
builder.Services.AddSingleton<IScanManager, ScanManager>();
builder.Services.AddHostedService<ScanBackgroundService>();
builder.Services.AddScoped<IScannerService, ScannerService>();
builder.Services.AddScoped<IChocolateyBuilderService, ChocolateyBuilderService>();
builder.Services.AddHttpClient<IImageDownloaderService, ImageDownloaderService>();
builder.Services.AddHttpClient<ITranslationService, TranslationService>();

var app = builder.Build();

// Важно вызывать самым первым middleware в пайплайне
app.UseForwardedHeaders();

// Инициализация БД
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var context = services.GetRequiredService<AppDbContext>();
    context.Database.EnsureCreated();
    await IdentitySeedData.Initialize(services);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

// --- 3. РАЗДАЧА СТАТИКИ ---
app.UseStaticFiles();
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(imagesPath),
    RequestPath = "/images/packages"
});

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();

app.Run();