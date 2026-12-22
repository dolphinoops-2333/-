using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class FilesController : ApiControllerBase
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private static readonly string[] AllowedTypes = { "image/jpeg", "image/png", "image/webp" };
    private static readonly string[] AllowedExts = { ".jpg", ".jpeg", ".png", ".webp" };

    /// <summary>1.10.1 文件上传：POST /api/v1/files</summary>
    [HttpPost("api/v1/files")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<IActionResult> Upload()
    {
        if (!Request.HasFormContentType)
            return Error(400, "The request must be multipart/form-data.");

        var form = await Request.ReadFormAsync();
        var file = form.Files.GetFile("file");

        if (file == null || file.Length == 0)
            return Error(400, "The file field is required.");

        if (file.Length > MaxBytes)
            return Error(413, "The file must not exceed 5 MB.");

        // 禁止客户端文件名带路径分隔符或非法扩展名
        var rawFileName = file.FileName ?? "";
        if (rawFileName.Contains('/') || rawFileName.Contains('\\') || rawFileName.Contains(".."))
            return Error(422, "Path separators are not allowed in file name.");

        var clientExt = Path.GetExtension(rawFileName).ToLowerInvariant();
        if (!string.IsNullOrEmpty(clientExt) && Array.IndexOf(AllowedExts, clientExt) < 0)
            return Error(422, "Only jpg, jpeg, png and webp images are allowed.");

        var contentType = (file.ContentType ?? "").ToLowerInvariant();
        if (contentType == "image/jpg") contentType = "image/jpeg";
        if (Array.IndexOf(AllowedTypes, contentType) < 0)
            return Error(422, "Only jpg, jpeg, png and webp images are allowed.");

        // 魔数校验：防止改后缀绕过（JPEG: FF D8 FF, PNG: 89 50 4E 47, WEBP: RIFF....WEBP）
        var header = new byte[12];
        await using (var stream = file.OpenReadStream())
        {
            var read = await stream.ReadAsync(header.AsMemory(0, header.Length));
            if (read < 12) return Error(422, "The image file is too small to be valid.");
        }

        var head = Encoding.ASCII.GetString(header);
        var isJpeg = header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        var isPng = header[0] == 0x89 && head.AsSpan(1).StartsWith("PNG");
        var isWebp = head.StartsWith("RIFF") && head.AsSpan(8).StartsWith("WEBP");

        if (!isJpeg && !isPng && !isWebp)
            return Error(422, "The file content is not a valid jpg, jpeg, png or webp image.");

        var extension = isPng ? ".png" : isWebp ? ".webp" : ".jpg";
        var normalizedMime = isPng ? "image/png" : isWebp ? "image/webp" : "image/jpeg";

        var day = DateTime.Now.ToString("yyyy-MM-dd");
        var folder = Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads", day);
        Directory.CreateDirectory(folder);

        // 服务端随机文件名，不使用客户端文件名
        var fileName = Guid.NewGuid().ToString("N") + extension;
        var fullPath = Path.Combine(folder, fileName);

        await using (var target = System.IO.File.Create(fullPath))
        {
            await file.CopyToAsync(target);
        }

        const string baseUrl = "http://127.0.0.1:8080";
        return new ObjectResult(new
        {
            fileUrl = $"{baseUrl}/uploads/{day}/{fileName}",
            fileType = "IMAGE",
            contentType = normalizedMime,
            size = file.Length
        }) { StatusCode = 201 };
    }
}
