using AiOpenCloseApi.Services;
using Microsoft.OpenApi.Models;

using System.Text;
using AiOpenCloseApi.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;


var builder = WebApplication.CreateBuilder(args);
foreach (var provider in ((IConfigurationRoot)builder.Configuration).Providers)
{
    Console.WriteLine(provider.ToString());

    if (provider.TryGet("ConnectionStrings:VC", out var value))
    {
        Console.WriteLine("FOUND VC IN: " + provider);
        Console.WriteLine(value);
    }
}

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

    //var apiKey = builder.Configuration["AiOpenClose:ApiKey"];

    //if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 32)
    //{
    //    throw new InvalidOperationException("AiOpenClose:ApiKey must be at least 32 characters in production.");
    //}

    #region jwt
    var jwtSigningKey = builder.Configuration["Jwt:SigningKey"];

    if (string.IsNullOrWhiteSpace(jwtSigningKey) || jwtSigningKey.Length < 32)
    {
        throw new InvalidOperationException("Jwt:SigningKey must be at least 32 characters.");
    }

    var clientId = builder.Configuration["ApiClient:ClientId"];
    var clientSecret = builder.Configuration["ApiClient:ClientSecret"];

    if (string.IsNullOrWhiteSpace(clientId))
    {
        throw new InvalidOperationException("ApiClient:ClientId is missing.");
    }

    if (string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length < 32)
    {
        throw new InvalidOperationException("ApiClient:ClientSecret must be at least 32 characters.");
    }
    #endregion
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

// jwt
var jwtIssuer = builder.Configuration["Jwt:Issuer"];
var jwtAudience = builder.Configuration["Jwt:Audience"];
var jwtSigningKey = builder.Configuration["Jwt:SigningKey"];

if (string.IsNullOrWhiteSpace(jwtSigningKey))
{
    throw new InvalidOperationException("Missing Jwt:SigningKey.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.SaveToken = false;
        options.IncludeErrorDetails = builder.Environment.IsDevelopment();

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,

            ValidateAudience = true,
            ValidAudience = jwtAudience,

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtSigningKey)),

            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),

            RequireSignedTokens = true,
            RequireExpirationTime = true
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (context.Request.Query.ContainsKey("access_token"))
                {
                    context.NoResult();
                }

                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AiOpenClose.Write", policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireClaim("scope", "aiopenclose.write");
    });

    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
//

//builder.Services.AddSwaggerGen();
#region swagger security with ApiKey
//builder.Services.AddSwaggerGen(c =>
//{
//    c.SwaggerDoc("v1", new OpenApiInfo
//    {
//        Title = "AiOpenCloseApi",
//        Version = "v1"
//    });

//    c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
//    {
//        Description = "Nhập API key",
//        Type = SecuritySchemeType.ApiKey,
//        Name = "X-Api-Key",
//        In = ParameterLocation.Header
//    });

//    c.AddSecurityRequirement(new OpenApiSecurityRequirement
//    {
//        {
//            new OpenApiSecurityScheme
//            {
//                Reference = new OpenApiReference
//                {
//                    Type = ReferenceType.SecurityScheme,
//                    Id = "ApiKey"
//                }
//            },
//            Array.Empty<string>()
//        }
//    });
//}); 
#endregion

#region swagger sevurity with jwt
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AiOpenCloseApi",
        Version = "v1"
    });

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "Nhập JWT token. Ví dụ: Bearer eyJhbGciOiJIUzI1NiIs...",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});
#endregion
builder.Services.AddScoped<AiOpenCloseService>();

var app = builder.Build();

var enableSwagger = builder.Configuration.GetValue<bool>("Security:EnableSwagger");

if (app.Environment.IsDevelopment() || enableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();