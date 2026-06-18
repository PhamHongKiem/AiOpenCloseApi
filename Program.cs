using AiOpenCloseApi.Data;
using AiOpenCloseApi.Middleware;
using AiOpenCloseApi.Options;
using AiOpenCloseApi.Services;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

ValidateProductionConfiguration(builder);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();

builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection("ApiKey"));
builder.Services.Configure<AiOpenCloseOptions>(builder.Configuration.GetSection("AiOpenClose"));

builder.Services.AddSingleton<SqlConnectionFactory>();
builder.Services.AddScoped<IAiOpenCloseService, AiOpenCloseService>();

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AiOpenCloseApi",
        Version = "v1"
    });

    c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Description = "Nhap API key vao header X-Api-Key.",
        Type = SecuritySchemeType.ApiKey,
        Name = "X-Api-Key",
        In = ParameterLocation.Header
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "ApiKey"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (builder.Configuration.GetValue<bool>("Security:RequireHttps"))
{
    app.UseHttpsRedirection();
}

app.UseMiddleware<ApiKeyMiddleware>();

app.MapControllers();

app.Run();

static void ValidateProductionConfiguration(WebApplicationBuilder builder)
{
    if (builder.Environment.IsDevelopment())
    {
        return;
    }

    var connectionString = builder.Configuration.GetConnectionString("VC");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("Missing ConnectionStrings:VC.");
    }

    if (!connectionString.Contains("Encrypt=True", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Production database connection must use Encrypt=True.");
    }

    if (!connectionString.Contains("TrustServerCertificate=True", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("ConnectionStrings:VC must contain TrustServerCertificate=True for this deployment.");
    }

    if (connectionString.Contains("Connection Timeout=3000", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Production database connection timeout is too high.");
    }

    var apiKey = builder.Configuration["ApiKey:Key"];

    if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 32)
    {
        throw new InvalidOperationException("ApiKey:Key must be at least 32 characters in production.");
    }

    var allowedHosts = builder.Configuration["AllowedHosts"];

    if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Trim() == "*")
    {
        throw new InvalidOperationException("AllowedHosts must not be '*' in production.");
    }
}
