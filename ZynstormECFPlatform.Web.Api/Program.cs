using Microsoft.AspNetCore.Authentication;
using Asp.Versioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using ZynstormECFPlatform.Abstractions.Data;
using ZynstormECFPlatform.Core;
using ZynstormECFPlatform.Data.Extensions;
using ZynstormECFPlatform.Data.Services.Extensions;
using ZynstormECFPlatform.Web.Api.Handlers;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using ZynstormECFPlatform.Services.Extensions;
using ZynstormECFPlatform.Web.Api.Converters;
using ZynstormECFPlatform.Abstractions.DataServices;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.PostgreSql;
using ZynstormECFPlatform.Data;
using ZynstormECFPlatform.Data.Seeds;
using ZynstormECFPlatform.Common.Hubs;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

// Program.cs
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new DrDateTimeConverter());
        options.JsonSerializerOptions.Converters.Add(new DrNullableDateTimeConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSignalR();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };
    options.AddPolicy("serial-validation", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
}).AddMvc().AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});

builder.Services.AddAutoMapper(c => { }, typeof(ZynstormECFPlatform.Mappings.MappingProfiles));

builder.Services.AddDbContextData(builder.Configuration.GetConnectionString("DefaultConnection")!);

builder.Services.AddDataServices();
builder.Services.AddServices();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ZynstormECFPlatform.Abstractions.Services.ICurrentUserService, ZynstormECFPlatform.Web.Api.Services.CurrentUserService>();

// Hangfire configuration
builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(options =>
    {
        options.UseNpgsqlConnection(builder.Configuration.GetConnectionString("HangfireConnection"));
    }));

// Servidor por defecto: mantenimiento, reportes, recordatorios y seguimiento de estado.
builder.Services.AddHangfireServer(options => options.Queues = ["default"]);

// Servidor propio para transmitir e-CF a la DGII: el envío en segundo plano no compite con los
// demás jobs ni espera detrás de ellos.
builder.Services.AddHangfireServer(options =>
{
    options.ServerName = $"{Environment.MachineName}-ecf-transmit";
    options.Queues = ["ecf-transmit"];
    options.WorkerCount = Math.Clamp(builder.Configuration.GetValue<int?>("EcfTransmit:WorkerCount") ?? 10, 1, 50);
});

// Baja el padron de la DGII al arrancar si no esta indexado, para no tener que lanzarlo
// a mano despues de cada publicacion. Ver DgiiRncBootstrapService.
builder.Services.AddHostedService<ZynstormECFPlatform.Web.Api.Services.DgiiRncBootstrapService>();

builder.Services.Configure<AppSettings>(options => builder.Configuration.GetSection("AppSettings").Bind(options));
builder.Services.Configure<JwtOptions>(options => builder.Configuration.GetSection("Jwt").Bind(options));

var appSettingsSection = builder.Configuration.GetSection("AppSettings");
var appSettings = appSettingsSection.Get<AppSettings>() ?? throw new InvalidOperationException("Missing AppSettings configuration.");

var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
var effectiveJwtSecret = !string.IsNullOrEmpty(jwtOptions.Secret) ? jwtOptions.Secret : appSettings.Secret;

var tokenValidationParams = new TokenValidationParameters
{
    ValidateIssuerSigningKey = true,
    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(effectiveJwtSecret)),
    ValidateIssuer = !string.IsNullOrEmpty(jwtOptions.Issuer),
    ValidIssuer = !string.IsNullOrEmpty(jwtOptions.Issuer) ? jwtOptions.Issuer : null,
    ValidateAudience = !string.IsNullOrEmpty(jwtOptions.Audience),
    ValidAudience = !string.IsNullOrEmpty(jwtOptions.Audience) ? jwtOptions.Audience : null,
    ValidateLifetime = true,
    ClockSkew = TimeSpan.Zero,
};

Task OnTokenValidatedHandler(TokenValidatedContext context)
{
    var accountService = context.HttpContext.RequestServices.GetRequiredService<IAccountService>();
    var userId = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
    if (string.IsNullOrEmpty(userId))
    {
        context.Fail("User ID claim is missing.");
        return Task.CompletedTask;
    }
    return Task.Run(async () =>
    {
        var user = await accountService.GetUserByIdAsync(userId).ConfigureAwait(false);
        if (user == null || !user.IsActive || user.IsDeleted)
        {
            context.Fail("User does not exist, is inactive or has been deleted.");
        }
    });
}

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new OpenApiInfo { Title = "Zynstorm ECF Platform API", Version = "v1" });
        c.ResolveConflictingActions(r => r.First());
        c.AddSecurityDefinition("Swagger", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "Basic",
            In = ParameterLocation.Header,
            Description = "Basic Authorization header."
        });
        c.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "Swagger"
                    }
                },
                Array.Empty<string>()
            }
        });
    });

    builder.Services.AddAuthentication("BasicAuthentication")
        .AddScheme<AuthenticationSchemeOptions, BasicAuthenticationHandler>("BasicAuthentication", null)
        .AddJwtBearer(x =>
        {
            x.RequireHttpsMetadata = false;
            x.SaveToken = true;
            x.TokenValidationParameters = tokenValidationParams;
            x.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    if (string.IsNullOrEmpty(context.Token))
                    {
                        context.Token = ZynstormECFPlatform.Web.Api.Helpers.AuthCookie.ReadToken(context.Request);
                    }
                    return Task.CompletedTask;
                },
                OnTokenValidated = OnTokenValidatedHandler
            };
        }).AddIdentityCookies();
}
else
{
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new OpenApiInfo { Title = "Zynstorm ECF Platform API", Version = "v1" });
        c.ResolveConflictingActions(r => r.First());
    });

    builder.Services.AddAuthentication(x =>
    {
        x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
     .AddJwtBearer(x =>
     {
         x.RequireHttpsMetadata = false;
         x.SaveToken = true;
         x.TokenValidationParameters = tokenValidationParams;
         x.Events = new JwtBearerEvents
         {
             OnMessageReceived = context =>
             {
                 if (string.IsNullOrEmpty(context.Token))
                 {
                     context.Token = ZynstormECFPlatform.Web.Api.Helpers.AuthCookie.ReadToken(context.Request);
                 }
                 return Task.CompletedTask;
             },
             OnTokenValidated = OnTokenValidatedHandler
         };
     }).AddIdentityCookies();
}

builder.Services.AddCors(c =>
{
    c.AddPolicy("corsGlobalPolicy", builder =>
        builder.SetIsOriginAllowed(origin => true) // Permite peticiones desde CUALQUIER URL
               .AllowAnyHeader()
               .AllowAnyMethod()
               .AllowCredentials());

    c.AddPolicy("corsPolicy", builder =>
        builder.SetIsOriginAllowed(origin => true) // Permite peticiones desde CUALQUIER URL
               .AllowAnyHeader()
               .AllowAnyMethod()
               .AllowCredentials());
});

var app = builder.Build();

await SeedData(app);

// Security headers (defensa en profundidad). Se agregan a todas las respuestas.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next().ConfigureAwait(false);
});

if (app.Environment.IsDevelopment() || app.Environment.IsStaging() || app.Configuration.GetValue<bool>("Swagger:Enabled", false))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("./v1/swagger.json", "Zynstorm ECF Platform API v1");
        options.EnablePersistAuthorization();
    });
}

app.UseWebSockets();
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
app.UseStaticFiles();

app.UseCors("corsGlobalPolicy");

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new HangfireAdminAuthorizationFilter()]
});

// Register Automatic Reports Recurring Jobs
RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.AutomaticReportsJob>(
    "DailyReportJob",
    job => job.ExecuteDailyReportAsync(default),
    Cron.Daily(21, 0), // 9:00 PM everyday in DR
    new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
);

RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.AutomaticReportsJob>(
    "WeeklyReportJob",
    job => job.ExecuteWeeklyReportAsync(default),
    Cron.Weekly(DayOfWeek.Friday, 18, 0), // 6:00 PM every Friday in DR
    new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
);

// DESACTIVADO: la limpieza de comprobantes recibidos (ReceivedB2BMessages con más de 30 días) está apagada
// porque ahora la pantalla de Recibidas consulta por rango de fechas y debe conservar el historial.
// Para volver a limpiar la tabla cada cierto tiempo: descomente este bloque y ajuste la frecuencia
// (Cron.Daily/Weekly/Monthly) y la retención (cutoffDate = UtcNow.AddDays(-30)) en
// ZynstormECFPlatform.Services/Jobs/ReceivedB2BMessagesCleanupJob.cs.
// Hangfire guarda el job recurrente en su BD, por eso RemoveIfExists lo elimina en cada arranque;
// al reactivarlo, borre esa línea RemoveIfExists.
// RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.ReceivedB2BMessagesCleanupJob>(
//     "ReceivedB2BMessagesCleanup",
//     job => job.CleanupOldMessagesAsync(default),
//     Cron.Daily(3, 0), // 3:00 AM everyday
//     new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
// );
RecurringJob.RemoveIfExists("ReceivedB2BMessagesCleanup");

RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.CertificateExpirationJob>(
    "CertificateExpirationJob",
    job => job.CheckExpiringCertificatesAsync(default),
    Cron.Daily(2, 0), // 2:00 AM everyday in DR
    new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
);

RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.PaymentReminderJob>(
    "PaymentReminderJob",
    job => job.RunAsync(default),
    Cron.Daily(8, 0), // 8:00 AM everyday in DR: le llega al cliente en horario laboral
    new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
);

RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.PaymentSuspensionJob>(
    "PaymentSuspensionJob",
    job => job.RunAsync(default),
    Cron.Daily(0, 5), // 12:05 AM every day in DR
    new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
);

// Comprobantes rechazados por fallo de conexión con la DGII: se reenvían solos cada pocos minutos.
if (app.Configuration.GetValue("EcfTransmit:TransportRetryEnabled", true))
{
    RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.EcfTransportFailureRetryJob>(
        "EcfTransportFailureRetryJob",
        job => job.RunAsync(default),
        app.Configuration.GetValue("EcfTransmit:TransportRetryCron", "*/10 * * * *"),
        new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
    );
}

if (app.Configuration.GetValue("Dgii:DailyRefreshEnabled", true))
{
    RecurringJob.AddOrUpdate<ZynstormECFPlatform.Services.Jobs.DgiiRncRefreshJob>(
        "DgiiRncRefreshJob",
        job => job.RunAsync(default),
        Cron.Daily(0, 0), // 12:00 AM everyday in DR
        new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo") }
    );
}

app.MapControllers();
app.MapHub<CertificationHub>("/hubs/certification");

app.Run();

static async Task SeedData(WebApplication app)
{
    using var scope = app.Services.CreateScope();

    var db = scope.ServiceProvider.GetRequiredService<StorageContext>();
    db.Database.Migrate();

    var service = scope.ServiceProvider.GetService<UserAndRols>();

    if (service is not null)
        await service.SeedAsync();
}

public class HangfireAdminAuthorizationFilter : Hangfire.Dashboard.IDashboardAuthorizationFilter
{
    public bool Authorize(Hangfire.Dashboard.DashboardContext context)
    {
        var httpContext = context.GetHttpContext();
        return httpContext.User.Identity?.IsAuthenticated == true &&
               (httpContext.User.IsInRole("SA") || httpContext.User.IsInRole("Admin"));
    }
}
