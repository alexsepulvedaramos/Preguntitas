using System.Globalization;
using System.Text;
using FluentValidation;
using FluentValidation.AspNetCore;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using VayaPreguntita.API.Helpers;
using VayaPreguntita.API.BackgroundServices;
using VayaPreguntita.API.Data;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Localization;
using VayaPreguntita.API.Options;
using VayaPreguntita.API.Services;
using VayaPreguntita.API.Validators;

var builder = WebApplication.CreateBuilder(args);

// ====================================================================
// 1. Service Registration
// ====================================================================

builder.Services.AddControllers();
builder.Services.AddCors(options =>
{
    options.AddPolicy(
        "DynamicCorsPolicy",
        policy =>
        {
            // Exact origins (production) plus wildcard patterns for our own Vercel previews
            var origins = new CorsOriginMatcher(
                builder.Configuration.GetSection("AllowedOrigins").Get<string[]>(),
                builder.Configuration.GetSection("AllowedOriginPatterns").Get<string[]>()
            );

            if (origins.HasAny)
            {
                policy.SetIsOriginAllowed(origins.IsAllowed).AllowAnyHeader().AllowAnyMethod();
            }
        }
    );
});
builder.Services.AddRateLimiter(options =>
{
    // Define a policy named "AuthLimiter"
    options.AddFixedWindowLimiter(
        "AuthLimiter",
        opt =>
        {
            opt.Window = TimeSpan.FromMinutes(5);
            opt.PermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 10);
            opt.QueueLimit = 0;
        }
    );

    // Return 429 Too Many Requests when limit is exceeded
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});
builder.Services.AddHealthChecks();
builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddValidatorsFromAssemblyContaining<CreateQuestionDtoValidator>();

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
builder.Services.Configure<SupabaseStorageOptions>(builder.Configuration.GetSection("SupabaseStorage"));
builder.Services.Configure<VapidOptions>(builder.Configuration.GetSection("Vapid"));
builder.Services.AddHttpClient<SupabaseStorageService>();
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<ISeenMarksService, SeenMarksService>();
builder.Services.AddScoped<IGroupsService, GroupsService>();
builder.Services.AddScoped<IDailyService, DailyService>();
builder.Services.AddScoped<IQuestionsService, QuestionsService>();
builder.Services.AddScoped<IPacksService, PacksService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IStreakService, StreakService>();
builder.Services.AddScoped<ICoinService, CoinService>();
builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<ICosmeticsService, CosmeticsService>();
builder.Services.AddScoped<IAuthorGuessService, AuthorGuessService>();
builder.Services.AddScoped<IFlashService, FlashService>();
builder.Services.AddScoped<ISeasonalAnnouncementService, SeasonalAnnouncementService>();
builder.Services.AddScoped<IVoteChangeService, VoteChangeService>();
builder.Services.AddScoped<INudgeService, NudgeService>();
builder.Services.AddScoped<IReactionService, ReactionService>();
builder.Services.AddScoped<IMonthlySummaryService, MonthlySummaryService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<DailyCycleRunner>();
builder.Services.AddHostedService<DailyPreselectionService>();
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();

// Web Push (VAPID)
builder.Services.AddSingleton(sp =>
{
    var vapid = sp.GetRequiredService<IOptions<VapidOptions>>().Value;
    var client = new PushServiceClient();
    client.DefaultAuthentication = new VapidAuthentication(vapid.PublicKey, vapid.PrivateKey)
    {
        Subject = vapid.Subject
    };
    return client;
});

var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();

if (string.IsNullOrEmpty(jwtOptions?.Key))
{
    throw new InvalidOperationException("The configuration 'Jwt:Key' is not defined.");
}

builder
    .Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        };
    });

builder.Services.AddAuthorization();

// Configure the database with PostgreSQL
var connectionString =
    builder.Configuration.GetConnectionString("Supabase")
    ?? builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

// Swagger/OpenAPI setup
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Register AutoMapper using the new configuration action syntax
builder.Services.AddAutoMapper(cfg => cfg.AddMaps(AppDomain.CurrentDomain.GetAssemblies()));

var app = builder.Build();

// ====================================================================
// 1.b Seed the global question packs (idempotent per template)
// ====================================================================
using (var scope = app.Services.CreateScope())
{
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
        await PackSeeder.SeedAsync(db);
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Pack seeding skipped (is the migration applied?).");
    }

    // One-off data fix (developer, 2026-12-10): see OneOffFixes. Remove once it has run.
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        await OneOffFixes.ForbidSelfVotesOnTurkishGirlQuestionAsync(db, DateTime.UtcNow, logger);
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Self-vote fix skipped.");
    }

    // Streak backfill from vote history (rama 19) — only touches never-computed members.
    try
    {
        await scope.ServiceProvider.GetRequiredService<IStreakService>().BackfillAsync();
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Streak backfill skipped.");
    }
}

// ====================================================================
// 2. HTTP Request Pipeline (Middleware)
// ====================================================================

if (app.Environment.IsDevelopment())
{
    // Enable the middleware to serve generated Swagger as a JSON endpoint
    app.UseSwagger();

    // Enable the middleware to serve Swagger UI (the visual interface)
    app.UseSwaggerUI();
}

// Comment this out temporarily if you have issues with local certificates
// app.UseHttpsRedirection();

app.MapHealthChecks("/healthz").AllowAnonymous();

app.UseCors("DynamicCorsPolicy");

// Player-facing messages answer in the UI language the client sends as Accept-Language
// (rama 23). Only the UI culture follows the request: number/date formatting stays
// invariant, and anything unsupported falls back to Spanish.
app.UseRequestLocalization(options =>
{
    options.DefaultRequestCulture = new RequestCulture(
        CultureInfo.InvariantCulture,
        new CultureInfo(AppLanguages.Default));
    options.SupportedCultures = [CultureInfo.InvariantCulture];
    options.SupportedUICultures = AppLanguages.Supported.Select(lang => new CultureInfo(lang)).ToList();
    options.FallBackToParentUICultures = true;
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Map controller routes
app.MapControllers();

app.Run();

// Exposed so WebApplicationFactory<Program> can reach the entry point from the test project.
public partial class Program;
