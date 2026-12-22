using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class AuthController : ApiControllerBase
{
    /// <summary>1.3.1 登录：POST /api/v1/auth/login</summary>
    [HttpPost("api/v1/auth/login")]
    public IActionResult Login([FromBody] LoginRequest? request)
    {
        if (request == null
            || string.IsNullOrWhiteSpace(request.Username)
            || string.IsNullOrWhiteSpace(request.Password))
            return Error(400, "username and password are required.");

        var row = Db.QueryFirst(@"
SELECT u.id, u.password_hash, st.code AS status_code, e.is_active AS emp_active
FROM sys_user u
JOIN dim_user_status st ON st.id = u.status_id
JOIN org_employee e     ON e.id = u.employee_id
WHERE LOWER(u.username) = LOWER(@1)", request.Username.Trim());

        if (row == null) return Error(401, "Invalid username or password.");
        if (!VerifyPassword(request.Password!, row.Str("password_hash")))
            return Error(401, "Invalid username or password.");
        if (row.Str("status_code") != "ACTIVE" || !row.Bool("emp_active"))
            return Error(403, "This account is not active.");

        Db.Execute("UPDATE sys_user SET last_login_at = SYSDATETIME() WHERE id = @1", row.Int("id"));

        return Ok(new
        {
            token = Token.Issue(row.Int("id")),
            tokenType = "Bearer",
            expiresIn = 28800
        });
    }

    /// <summary>校验 PBKDF2-SHA256$&lt;iterations&gt;$&lt;salt&gt;$&lt;base64&gt;，salt = username</summary>
    private static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "PBKDF2-SHA256") return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;

        try
        {
            var salt = Encoding.UTF8.GetBytes(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            if (expected.Length != 32) return false;
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }
}
