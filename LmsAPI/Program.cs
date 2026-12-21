using FluentValidation;
using LMSAPI.DTO;
using LMSAPI.Helpers;
using LMSAPI.Models;
using LMSAPI.Repository;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// AddControllersAsServices registers the controllers themselves in DI, which is what
// lets MeController take a DashboardController and reuse its CheckOrderStatus flow
// instead of duplicating the payment logic.
builder.Services.AddControllers().AddControllersAsServices();
builder.Services.AddHttpClient();

#region Add ratelimit 
builder.Services.AddRateLimiter(options =>
{
    // Customize the 429 response
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/json";

        var response = new
        {
            success = false,
            message = "Rate limit exceeded. Please try again later."
        };

        await context.HttpContext.Response.WriteAsync(JsonSerializer.Serialize(response), token);
    };

    // Fixed Window Policy — 5 requests per 10 seconds
    options.AddFixedWindowLimiter("fixed", limiterOptions =>
    {
        limiterOptions.PermitLimit = 5;
        limiterOptions.Window = TimeSpan.FromSeconds(10);
        limiterOptions.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        limiterOptions.QueueLimit = 0;
    });

    // Authentication policy — protects the OTP endpoints from brute force.
    // Partitioned per caller IP. Tunable via RateLimiting:Auth so a load or QA
    // environment can raise it without a code change.
    var authPermit = builder.Configuration.GetValue<int?>("RateLimiting:Auth:PermitLimit") ?? 10;
    var authWindow = builder.Configuration.GetValue<int?>("RateLimiting:Auth:WindowSeconds") ?? 60;

    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermit,
                Window = TimeSpan.FromSeconds(authWindow),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            }));
});
#endregion

#region smtp
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("SmtpSettings"));
#endregion

#region CORS
builder.Services.AddCors(options =>
{
    // Browser origins allowed to call the API. Native mobile clients send no Origin
    // header, so CORS does not affect them. Edit Cors:AllowedOrigins in appsettings
    // to add a front end rather than reopening this to every origin.
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
                         ?? Array.Empty<string>();

    options.AddPolicy("AllowAll",
        policy =>
        {
            if (allowedOrigins.Length > 0)
                policy.WithOrigins(allowedOrigins);
            else
                policy.AllowAnyOrigin();

            policy.AllowAnyMethod()
                  //.AllowCredentials()
                  .AllowAnyHeader();

        });
});
builder.Logging.AddLog4Net();

#endregion

#region Add session services
builder.Services.AddDistributedMemoryCache(); // Required for session storage
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30); // Session timeout
    options.Cookie.HttpOnly = true;                 // Security best practice
    options.Cookie.IsEssential = true;              // Required for GDPR compliance
});
#endregion

#region db conn
builder.Services.AddDbContext<LmsdbNewContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));
#endregion

#region DI
builder.Services.AddScoped<ILoggerManager, LoggerManager>();
builder.Services.AddScoped<IStudentsRepository, StudentsRepository>();
builder.Services.AddScoped<IDashboardRepository, DashboardRepository>();
builder.Services.AddScoped<IMeUserRepository, MeUserRepository>();
builder.Services.AddScoped<LessonConverter>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddControllers(options =>
{
    options.Filters.Add<ExceptionFilter>();
    options.Filters.Add<RequestResponseLoggingFilter>();
    options.Filters.Add<TrialResponseFilter>();
});

#endregion

#region FluentValidation
builder.Services.AddScoped<IValidator<string>, EmailQueryValidator>();
builder.Services.AddScoped<IValidator<StudentRegisterDto>, StudentRegisterValidator>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<JwtTokenService>();

#endregion

#region api Versioning

builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true; // adds API version headers in response
});

// (Optional) Add versioned API explorer (needed for Swagger)
builder.Services.AddVersionedApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});

#endregion

#region JWTToken

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "My API", Version = "v1" });
    c.SwaggerDoc("v2", new OpenApiInfo { Title = "Lms API v2", Version = "v2" });

    // JWT Auth support
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT token: **Bearer your_token_here**"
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
            new string[] { }
        }
    });
});
#endregion

var app = builder.Build(); 
app.Use(async (context, next) =>
{
    context.Response.Headers.Remove("Server");
    context.Response.Headers.Remove("X-Powered-By");
    context.Response.Headers.Remove("X-AspNet-Version");

    var endpoint = context.GetEndpoint();
    var authHeader = context.Request.Headers["Authorization"].FirstOrDefault();

    async Task WriteApiResponseAsync(int statusCode, string message, string errorCode = "401")
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var response = new ApiResponse
        {
            Success = false,
            Message = message,
            Data = null,
            ErrorCode = errorCode
        };

        await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(response));
    }

 
    if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer "))
    {
        try
        {
            var token = authHeader.Substring("Bearer ".Length).Trim();
            var tokenRepo = context.RequestServices.GetRequiredService<IStudentsRepository>();

            if (!await tokenRepo.GetStudentTokenAsync(token))
            {
                await WriteApiResponseAsync(401, "Token expired or not found");
                return;
            }

          
            string tokendecoded = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            var jwtSettings = context.RequestServices.GetRequiredService<IConfiguration>().GetSection("JwtSettings");

            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwtSettings["Issuer"],
                ValidAudience = jwtSettings["Audience"],
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings["Key"]))
            };

            var handler = new JwtSecurityTokenHandler();
            context.User = handler.ValidateToken(tokendecoded, parameters, out _);
        }
        catch (Exception ex)
        {
            await WriteApiResponseAsync(401, "Invalid token: " + ex.Message);
            return;
        }
    }
    else if (endpoint?.Metadata.GetMetadata<IAuthorizeData>() != null)
    {
        await WriteApiResponseAsync(401, "Authorization token missing or invalid");
        return;
    }

    //check db connection
    //var dbContext = context.RequestServices.GetRequiredService<LmsdbNewContext>();
    //if (!await dbContext.Database.CanConnectAsync())
    //{
    //    var dbcon=new ApiResponse
    //    {
    //        Success = false,
    //        Message = "Database connection error",
    //        Data = null,
    //        ErrorCode = "503"
    //    };
       
    //   await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(dbcon));
    //    return;
    //}

    await next();
});

app.UseMiddleware<EncryptionMiddleware>();
app.UseMiddleware<TrialPeriodMiddleware>();
app.UseMiddleware<DatabaseConnectionMiddleware>();

// ✅ Enable Rate Limiting globally
app.UseRateLimiter();

app.UseCors("AllowAll");
app.UseSession();//Use session middleware
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.MapGet("/", async context =>
{
    context.Response.ContentType = "text/html";
    await context.Response.WriteAsync("<title>LMS API</title><h2 style='font-family: century gothic;font-size: 36px;'>Welcome to LMS API</h2>");
}).RequireRateLimiting("fixed");

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.Run();
