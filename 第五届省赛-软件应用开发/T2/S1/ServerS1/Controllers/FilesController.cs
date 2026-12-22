using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

public static class FileStorage
{
    public const string PublicBaseUrl = "http://localhost:8080";
    private static readonly string[] AllowedExts = { ".jpg", ".jpeg", ".png", ".webp" };

    public static string UploadsRoot => Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads");

    /// <summary>Validate that a photo URL originates from this server's upload endpoint and exists on disk.</summary>
    public static bool TryResolveUploadedPhoto(
        string? rawUrl,
        out string normalizedUrl,
        out string fileName,
        out string fileType,
        out int fileSize)
    {
        normalizedUrl = "";
        fileName = "";
        fileType = "";
        fileSize = 0;

        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        var url = rawUrl.Trim();

        const string localhostPrefix = "http://localhost:8080/uploads/";
        const string loopbackPrefix = "http://127.0.0.1:8080/uploads/";

        string rel;
        if (url.StartsWith(localhostPrefix, StringComparison.OrdinalIgnoreCase))
            rel = url[localhostPrefix.Length..];
        else if (url.StartsWith(loopbackPrefix, StringComparison.OrdinalIgnoreCase))
            rel = url[loopbackPrefix.Length..];
        else
            return false;

        if (rel.Contains("..") || rel.Contains('\\')) return false;

        var segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 2) return false;

        var dayFolder = segments[0];
        var name = segments[1];
        if (!DateTime.TryParseExact(dayFolder, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return false;

        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (Array.IndexOf(AllowedExts, ext) < 0) return false;

        var fullPath = Path.Combine(UploadsRoot, dayFolder, name);
        var fullUploadsRoot = Path.GetFullPath(UploadsRoot);
        var resolvedPath = Path.GetFullPath(fullPath);
        if (!resolvedPath.StartsWith(fullUploadsRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!System.IO.File.Exists(resolvedPath))
            return false;

        var info = new FileInfo(resolvedPath);
        normalizedUrl = $"{PublicBaseUrl}/uploads/{dayFolder}/{name}";
        fileName = name;
        fileType = ext switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        };
        fileSize = (int)Math.Min(int.MaxValue, info.Length);
        return true;
    }
}

[ApiController]
public sealed class FilesController : ApiControllerBase
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private static readonly string[] AllowedTypes = { "image/jpeg", "image/png", "image/webp" };
    private static readonly string[] AllowedExts = { ".jpg", ".jpeg", ".png", ".webp" };

    /// <summary>1.10.1 File upload: POST /api/v1/files</summary>
    [HttpPost("api/v1/files")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<IActionResult> Upload()
    {
        if (!Request.HasFormContentType)
            return Error(400, "The request must be multipart/form-data.");

        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync();
        }
        catch
        {
            return Error(400, "The request is not a valid multipart/form-data body.");
        }

        var file = form.Files.GetFile("file");
        if (file == null || file.Length == 0)
            return Error(400, "The file field is required.");

        if (file.Length > MaxBytes)
            return Error(413, "The file must not exceed 5 MB.");

        // Reject path separators or disallowed extensions
        var rawFileName = file.FileName ?? "";
        if (rawFileName.Contains('/') || rawFileName.Contains('\\') || rawFileName.Contains(".."))
            return Error(422, "Path separators are not allowed in file name.");

        var clientExt = Path.GetExtension(rawFileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(clientExt) || Array.IndexOf(AllowedExts, clientExt) < 0)
            return Error(422, "Only jpg, jpeg, png and webp images are allowed.");

        var contentType = (file.ContentType ?? "").ToLowerInvariant();
        if (contentType == "image/jpg") contentType = "image/jpeg";
        if (!string.IsNullOrEmpty(contentType) && contentType != "application/octet-stream"
            && Array.IndexOf(AllowedTypes, contentType) < 0)
            return Error(422, "Only jpg, jpeg, png and webp images are allowed.");

        // Magic byte verification (JPEG, PNG, WEBP)
        var header = new byte[12];
        await using (var stream = file.OpenReadStream())
        {
            var read = await stream.ReadAsync(header.AsMemory(0, header.Length));
            if (read < 12)
                return Error(422, "The file content is not a valid jpg, jpeg, png or webp image.");
        }

        var head = Encoding.ASCII.GetString(header);
        var isJpeg = header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        var isPng = header[0] == 0x89 && head.AsSpan(1).StartsWith("PNG");
        var isWebp = head.StartsWith("RIFF") && head.AsSpan(8).StartsWith("WEBP");

        if (!isJpeg && !isPng && !isWebp)
            return Error(422, "The file content is not a valid jpg, jpeg, png or webp image.");

        var extension = isPng ? ".png" : isWebp ? ".webp" : ".jpg";
        var normalizedMime = isPng ? "image/png" : isWebp ? "image/webp" : "image/jpeg";

        var day = Validate.FormatDate(DateTime.Now);
        var folder = Path.Combine(FileStorage.UploadsRoot, day);
        Directory.CreateDirectory(folder);

        // Always use server-generated random file name
        var fileName = Guid.NewGuid().ToString("N") + extension;
        var fullPath = Path.Combine(folder, fileName);

        await using (var target = System.IO.File.Create(fullPath))
        {
            await file.CopyToAsync(target);
        }

        return new ObjectResult(new
        {
            fileUrl = $"{FileStorage.PublicBaseUrl}/uploads/{day}/{fileName}",
            fileName,
            fileType = normalizedMime,
            fileSize = file.Length
        })
        { StatusCode = 201 };
    }
}
