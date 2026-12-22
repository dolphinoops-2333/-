using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class AuthController : ApiControllerBase
{
    /// <summary>1.3.1 Login: POST /api/v1/auth/login</summary>
    [HttpPost("api/v1/auth/login")]
    public IActionResult Login([FromBody] LoginRequest? request)
    {
        if (request == null
            || string.IsNullOrWhiteSpace(request.Username)
            || string.IsNullOrWhiteSpace(request.Password))
            return Error(400, "username and password are required.");

        var row = Db.QueryFirst(@"
SELECT u.id, u.password_hash, u.is_locked,
       st.code AS status_code,
       e.is_active AS emp_active
FROM sys_user u
JOIN dim_status_detail st ON st.id = u.status_detail_id
JOIN org_employee e       ON e.id = u.employee_id
WHERE LOWER(u.username) = LOWER(@1)", request.Username.Trim());

        if (row == null)
            return Error(401, "Invalid username or password.");

        if (!VerifyPassword(request.Password!, row.Str("password_hash")))
            return Error(401, "Invalid username or password.");

        if (row.Str("status_code") != "ST_ACTIVE" || row.Bool("is_locked") || !row.Bool("emp_active"))
            return Error(403, "This account is disabled or locked.");

        var now = DateTime.Now;
        Db.Execute("UPDATE sys_user SET last_login_at = @1 WHERE id = @2", now, row.Int("id"));

        return Ok(new
        {
            token = Token.Issue(row.Int("id")),
            tokenType = "Bearer",
            expiresIn = 28800,
            businessDate = Validate.FormatDate(now),
            referenceTime = Validate.FormatDateTime(now)
        });
    }

    /// <summary>Verify PBKDF2-SHA512$&lt;iterations&gt;$&lt;base64-salt&gt;$&lt;base64-hash&gt; in constant time.</summary>
    private static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "PBKDF2-SHA512") return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            if (salt.Length == 0 || expected.Length != 64) return false;

            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA512, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }
}
