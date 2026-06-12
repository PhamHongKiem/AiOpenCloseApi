using AiOpenCloseApi.Services;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

#region Chặn api chạy nếu thiếu config production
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

    var allowUntrustedSqlCertificateForTesting =
        builder.Configuration.GetValue<bool>("Security:AllowUntrustedSqlCertificateForTesting");

    if (connectionString.Contains("TrustServerCertificate=True", StringComparison.OrdinalIgnoreCase)
        && !allowUntrustedSqlCertificateForTesting)
    {
        throw new InvalidOperationException(
            "Production must not use TrustServerCertificate=True unless Security:AllowUntrustedSqlCertificateForTesting=true.");
    }

    if (!connectionString.Contains("Encrypt=True", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Production database connection must use Encrypt=True.");
    }

    if (connectionString.Contains("Connection Timeout=3000", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Production database connection timeout is too high.");
    }

    var apiKey = builder.Configuration["AiOpenClose:ApiKey"];

    if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 32)
    {
        throw new InvalidOperationException("AiOpenClose:ApiKey must be at least 32 characters in production.");
    }

    var allowedHosts = builder.Configuration["AllowedHosts"];

    if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Trim() == "*")
    {
        throw new InvalidOperationException("AllowedHosts must not be '*' in production.");
    }
}

ValidateProductionConfiguration(builder);
#endregion

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
//builder.Services.AddSwaggerGen();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AiOpenCloseApi",
        Version = "v1"
    });

    c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Description = "Nhập API key",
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

builder.Services.AddScoped<AiOpenCloseService>();

var app = builder.Build();

var enableSwagger = builder.Configuration.GetValue<bool>("Security:EnableSwagger");

if (app.Environment.IsDevelopment() || enableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();