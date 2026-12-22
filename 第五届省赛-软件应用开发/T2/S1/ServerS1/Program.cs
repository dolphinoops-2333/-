using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using ServerS1;

var builder = WebApplication.CreateBuilder(args);

// Database connection string (uses T2_S1 to avoid colliding with T1 S1) and required listening URL
Db.ConnectionString = builder.Configuration.GetConnectionString("S1")
    ?? "Server=localhost;Database=T2_S1;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;";
builder.WebHost.UseUrls("http://localhost:8080");

// Allow multipart bodies up to 20 MB so FilesController can inspect files >5 MB and return 413 JSON error
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 20 * 1024 * 1024);

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    });

// Unified 400 error body for invalid JSON / model binding errors
builder.Services.Configure<ApiBehaviorOptions>(o =>
    o.InvalidModelStateResponseFactory = _ => new ErrResult(400, "Invalid request parameters or JSON body."));

var app = builder.Build();

// Static file serving for uploaded photos under /uploads/{date}/{file}
var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
Directory.CreateDirectory(Path.Combine(webRoot, "uploads"));
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(webRoot),
    RequestPath = ""
});

// Middleware order: Exception -> 404 fallback -> Auth -> Controllers
app.UseMiddleware<ExceptionMiddleware>();

app.Use(async (ctx, next) =>
{
    await next();
    if (ctx.Response.StatusCode == 404 && !ctx.Response.HasStarted)
        await Err.WriteAsync(ctx, 404, "Resource not found.");
    else if (ctx.Response.StatusCode == 405 && !ctx.Response.HasStarted)
        await Err.WriteAsync(ctx, 405, "Method not allowed.");
});

app.UseMiddleware<AuthMiddleware>();

app.MapGet("/ping", () => new { ok = true, at = Validate.FormatDateTime(DateTime.Now) });
app.MapControllers();

app.Run();
