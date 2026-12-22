using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using ServerS1;

var builder = WebApplication.CreateBuilder(args);

// ---- 连接串与监听端口（赛题硬要求 http://localhost:8080）----
Db.ConnectionString = builder.Configuration.GetConnectionString("S1")
    ?? "Server=localhost;Database=S1;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;";
builder.WebHost.UseUrls("http://localhost:8080");

// 允许控制器先读到 >5MB 文件以返回规范的 413 统一错误体
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 20 * 1024 * 1024);

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

// 请求体解析失败 / 参数格式非法 → 统一 400 + 统一错误体
builder.Services.Configure<ApiBehaviorOptions>(o =>
    o.InvalidModelStateResponseFactory = _ => new ErrResult(400, "Invalid request parameters or JSON body."));

var app = builder.Build();

// 上传文件静态目录（与 FilesController 保持一致：AppContext.BaseDirectory\wwwroot）
var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
Directory.CreateDirectory(Path.Combine(webRoot, "uploads"));
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(webRoot),
    RequestPath = ""
});

// 中间件顺序：Exception → 404 兜底 → Auth → MapControllers
app.UseMiddleware<ExceptionMiddleware>();

app.Use(async (ctx, next) =>
{
    await next();
    if (ctx.Response.StatusCode == 404 && !ctx.Response.HasStarted)
        await Err.WriteAsync(ctx, 404, "Resource not found.");
});

app.UseMiddleware<AuthMiddleware>();

app.MapGet("/ping", () => new { ok = true, at = DateTime.Now });
app.MapControllers();

app.Run();
