using Mgt.Lit.Core.Data;
using Mgt.Lit.Core.Interfaces;
using Mgt.Lit.Core.Services;
using Mgt.Lit.Core.Services.Dashboard;
using Mgt.Lit.WebApi.Filters;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
var publicApiUrl = builder.Configuration["AppUrls:PublicApi"];
// =======================
// Database
// =======================
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        sql =>
        {
            sql.EnableRetryOnFailure(
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(10),
                errorNumbersToAdd: null);
            sql.CommandTimeout(60);
        }));

// =======================
// Dependency Injection
// =======================
builder.Services.AddScoped<IUserRepository, UserService>();
//SAP//
builder.Services.AddHttpClient();
builder.Services.AddScoped<SapService>();
builder.Services.AddSingleton<ZohoAuthTokenProvider>();
builder.Services.AddHttpClient<ZohoDealSyncService>();
builder.Services.AddHttpClient<ZohoVisitSyncService>();
builder.Services.AddHostedService<Mgt.Lit.WebApi.BackgroundServices.ZohoAutoSyncService>();

// =======================
// JWT Authentication
// =======================
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,         // ✅ ตรวจสอบวันหมดอายุ
            ValidateIssuerSigningKey = true,

            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!)
            ),

            // 🔹 เพิ่มบรรทัดนี้: ปกติ JWT จะแถมเวลาให้ 5 นาที (Skew) 
            // ตั้งเป็น Zero เพื่อให้หมดอายุ 30 นาทีเป๊ะตามที่ตั้งค่าไว้
            ClockSkew = TimeSpan.Zero
        };

        // 🔹 เพิ่มส่วนนี้เพื่อเช็ก "Single Session" (ล็อคอินใหม่แล้วของเก่าใช้ไม่ได้)
        // ★ Diagnostic logging (2026-09) — 401 เกิดขึ้นซ้ำๆ ข้ามหลายรายงานพร้อมกันแม้ refresh/re-login แล้ว
        // เพิ่ม log ทั้ง 3 จุดเพื่อดูสาเหตุจริงจาก Output/Console ของ WebApi ครั้งถัดไปที่เกิด — แทนการเดา
        options.Events = new JwtBearerEvents
        {
            OnAuthenticationFailed = context =>
            {
                Console.WriteLine($"[JWT] Authentication FAILED: {context.Exception.GetType().Name} - {context.Exception.Message}");
                return Task.CompletedTask;
            },
            OnChallenge = context =>
            {
                if (!context.Handled)
                    Console.WriteLine($"[JWT] Challenge (no valid token reached pipeline): error={context.Error}, description={context.ErrorDescription}");
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                // ✅ ข้าม TokenVersion check สำหรับ API role (เช่น Zoho)
                var role = context.Principal?.FindFirst(ClaimTypes.Role)?.Value;
                if (role == "api")
                    return;

                var cache = context.HttpContext.RequestServices
                    .GetRequiredService<IMemoryCache>();

                var username = context.Principal?.FindFirst(ClaimTypes.Name)?.Value;
                var tokenVersion = context.Principal?.FindFirst("TokenVersion")?.Value;

                var cacheKey = $"tv_{username}";

                if (!cache.TryGetValue(cacheKey, out string? cachedVersion))
                {
                    var dbContext = context.HttpContext.RequestServices
                        .GetRequiredService<AppDbContext>();
                    cachedVersion = await dbContext.MsUsers
                        .AsNoTracking()
                        .Where(u => u.Username == username)
                        .Select(u => u.TokenVersion)
                        .FirstOrDefaultAsync();

                    cache.Set(cacheKey, cachedVersion, TimeSpan.FromMinutes(5));
                }

                if (cachedVersion != tokenVersion)
                {
                    Console.WriteLine($"[JWT] Session invalidated: user={username}, cachedVersion={cachedVersion ?? "(null)"}, tokenVersion={tokenVersion ?? "(null)"}");
                    context.Fail("Session invalidated.");
                }
            }
        };
    });
builder.Services.AddAuthorization(options =>
{
    // [Authorize(Roles = "admin")] is CASE-SENSITIVE — a user whose UserRole is "Admin" gets 403.
    // This policy matches the front end (PermissionHelper / SideMenu), which ignores case.
    options.AddPolicy("AdminOnly", p => p.RequireAssertion(ctx =>
        string.Equals(ctx.User.FindFirst(ClaimTypes.Role)?.Value, "admin", StringComparison.OrdinalIgnoreCase)));
});
builder.Services.AddScoped<IActivityLogService, ActivityLogService>();
builder.Services.AddScoped<ActivityLogFilter>();
builder.Services.AddScoped<ISalesEmployeeNameResolver, SalesEmployeeNameResolver>();
builder.Services.AddScoped<ISalesOverviewService, SalesOverviewService>();
builder.Services.AddScoped<IYearlyComparisonService, YearlyComparisonService>();
builder.Services.AddScoped<ISalePerformanceService, SalePerformanceService>();
builder.Services.AddScoped<IProductOverviewService, ProductOverviewService>();
builder.Services.AddScoped<IProductMovementService, ProductMovementService>();
builder.Services.AddScoped<ICustomerOverviewService, CustomerOverviewService>(); 
builder.Services.AddScoped<IBillingDailyService, BillingDailyService>();
builder.Services.AddScoped<IPricingMarginPerformanceService, PricingMarginPerformanceService>();
builder.Services.AddScoped<ICustomerChurnAnalysisService, CustomerChurnAnalysisService>();
builder.Services.AddScoped<IOpportunityWinRateService, OpportunityWinRateService>();
builder.Services.AddScoped<IAverageDaysToCloseService, AverageDaysToCloseService>();
builder.Services.AddScoped<ICrossSellUpsellGainsService, CrossSellUpsellGainsService>();
builder.Services.AddScoped<ISalesForecastAccuracyService, SalesForecastAccuracyService>();
builder.Services.AddScoped<IVisitDailyReportService, VisitDailyReportService>();
builder.Services.AddScoped<ISalesProductivityService, SalesProductivityService>();
builder.Services.AddScoped<IForecastMonthlyReportService, ForecastMonthlyReportService>();
builder.Services.AddHttpClient();
// =======================
// CORS
// =======================
builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendPolicy", policy =>
    {
        policy
            .WithOrigins(
                "https://localhost:7092",
                "https://onereport.megachem.co.th",
                // DEV (180.180.218.21)
                "https://dashboarddev.megachem.co.th",
                "http://dashboarddev.megachem.co.th"
            )
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});
// =======================
// Controllers & Swagger
// =======================
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
//builder.Services.AddSwaggerGen();
builder.Services.AddMemoryCache();
var app = builder.Build();

// =======================
// Middleware Pipeline
// =======================
//app.UseSwagger();
//app.UseSwaggerUI();

app.UseHttpsRedirection();

app.UseCors("FrontendPolicy");

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

// Health check — ใช้ยืนยันว่าแอปรันจริง (ไม่ต้องมี token)
// ถ้าเปิด / แล้วได้ "API OK" = แอปมีชีวิต / ถ้าได้หน้า 500 ของ IIS = แอปยังไม่ได้สตาร์ท
app.MapGet("/", () => Results.Text("API OK")).AllowAnonymous();
app.MapGet("/health", () => Results.Json(new
{
    status = "ok",
    env = app.Environment.EnvironmentName,
    utc = DateTime.UtcNow
})).AllowAnonymous();

app.Run();
