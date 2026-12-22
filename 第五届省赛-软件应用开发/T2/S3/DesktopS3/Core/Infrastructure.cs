using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace DesktopS3.Core;

public sealed class BusinessException : Exception
{
    public BusinessException(string message) : base(message) { }
}

/// <summary>
/// Dictionary IDs matching Golden Crust T2 S3 dim_*_detail tables.
/// </summary>
public static class DictIds
{
    // DOC_STATUS
    public const int StDraft = 1;
    public const int StSubmitted = 2;
    public const int StApproved = 3;
    public const int StRejected = 4;
    public const int StCompleted = 5;
    public const int StCancelled = 6;
    public const int StClosed = 7;
    public const int StAcknowledged = 8;
    public const int StAssigned = 9;
    public const int StInProgress = 10;

    // BATCH_STATUS
    public const int BatchPlanned = 11;
    public const int BatchMixing = 12;
    public const int BatchFermenting = 13;
    public const int BatchBaking = 14;
    public const int BatchCooling = 15;
    public const int BatchOnShelf = 16;
    public const int BatchSoldOut = 17;
    public const int BatchDiscarded = 18;

    // PAYMENT_STATUS
    public const int PayPaid = 27;

    // EMPLOYEE_STATUS
    public const int EmpActive = 36;
    public const int EmpInactive = 37;

    // REASON & WASTE
    public const int ReasonExpired = 1;
    public const int WasteTypeExpired = 1;

    // PRIORITY
    public const int PriorityHigh = 3;
    public const int PriorityUrgent = 4;
}

public static class AppConfig
{
    public static string ConnectionString { get; private set; } =
        "Server=localhost;Database=T2_S3;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;";

    public static void Initialize()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("ConnectionStrings", out var cs)
                && cs.TryGetProperty("Default", out var def)
                && !string.IsNullOrWhiteSpace(def.GetString()))
            {
                ConnectionString = def.GetString()!;
            }
        }
        catch
        {
            // Keep default connection string if config is malformed.
        }
    }
}

public static class Db
{
    public static SqlConnection Open()
    {
        var conn = new SqlConnection(AppConfig.ConnectionString);
        conn.Open();
        return conn;
    }

    public static SqlParameter Param(string name, object? value) =>
        new(name, value ?? DBNull.Value);

    public static List<T> Query<T>(
        SqlConnection conn,
        string sql,
        Func<SqlDataReader, T> map,
        SqlTransaction? tx = null,
        params SqlParameter[] parameters)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        if (parameters.Length > 0) cmd.Parameters.AddRange(parameters);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    public static T? QueryFirstOrDefault<T>(
        SqlConnection conn,
        string sql,
        Func<SqlDataReader, T> map,
        SqlTransaction? tx = null,
        params SqlParameter[] parameters)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        if (parameters.Length > 0) cmd.Parameters.AddRange(parameters);
        using var r = cmd.ExecuteReader();
        return r.Read() ? map(r) : default;
    }

    public static T? Scalar<T>(
        SqlConnection conn,
        string sql,
        SqlTransaction? tx = null,
        params SqlParameter[] parameters)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        if (parameters.Length > 0) cmd.Parameters.AddRange(parameters);
        var val = cmd.ExecuteScalar();
        if (val == null || val == DBNull.Value) return default;
        var targetType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(val, targetType);
    }

    public static int Exec(
        SqlConnection conn,
        string sql,
        SqlTransaction? tx = null,
        params SqlParameter[] parameters)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        if (parameters.Length > 0) cmd.Parameters.AddRange(parameters);
        return cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// Business date and reference time strictly follow the current computer clock (spec 1.1).
/// </summary>
public static class BizClock
{
    public static DateTime ReferenceTime() => DateTime.Now;
    public static DateTime BusinessDate() => DateTime.Now.Date;
}

public sealed record StoreItem(int Id, string StoreCode, string StoreName, bool IsCentralKitchen)
{
    public override string ToString() => $"{StoreCode} - {StoreName}";
}

public sealed class CurrentUser
{
    public int UserId { get; init; }
    public int EmployeeId { get; init; }
    public string EmployeeNo { get; init; } = "";
    public string Username { get; init; } = "";
    public string FullName { get; init; } = "";
    public string RoleCode { get; init; } = "";
    public string RoleName { get; init; } = "";
    public bool IsGlobalScope { get; init; }

    public int HomeStoreId { get; init; }
    public string HomeStoreCode { get; init; } = "";
    public string HomeStoreName { get; init; } = "";

    public int ActiveStoreId { get; set; }
    public string ActiveStoreCode { get; set; } = "";
    public string ActiveStoreName { get; set; } = "";

    public string ScopeDisplay => IsGlobalScope ? "All stores" : HomeStoreCode;

    public bool CanApplyMarkdownOrWithdraw(int storeId)
    {
        if (IsGlobalScope) return true;
        if (HomeStoreId != storeId) return false;
        return RoleCode.Equals("STORE_MANAGER", StringComparison.OrdinalIgnoreCase)
            || RoleCode.Equals("QC_INSPECTOR", StringComparison.OrdinalIgnoreCase);
    }

    public bool CanAcknowledgeException(int storeId, string categoryName)
    {
        if (IsGlobalScope) return true;
        if (HomeStoreId != storeId) return false;
        if (RoleCode.Equals("STORE_MANAGER", StringComparison.OrdinalIgnoreCase)) return true;
        if (RoleCode.Equals("QC_INSPECTOR", StringComparison.OrdinalIgnoreCase)
            && categoryName.Equals("Quality", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public bool CanManageException(int storeId)
    {
        if (IsGlobalScope) return true;
        if (HomeStoreId != storeId) return false;
        return RoleCode.Equals("STORE_MANAGER", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Built-in PBKDF2-HMAC-SHA512 verification (210000 iterations, 16-byte random salt, 64-byte derived key, constant time).
/// </summary>
public static class PasswordHasher
{
    public static bool Verify(string password, string storedHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(storedHash))
            return false;

        // Expected format: PBKDF2-SHA512$<iterations>$<Base64 salt>$<Base64 digest>
        var parts = storedHash.Trim().Split('$');
        if (parts.Length != 4) return false;
        if (!parts[0].Equals("PBKDF2-SHA512", StringComparison.OrdinalIgnoreCase)) return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;

        byte[] salt;
        byte[] expectedDigest;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expectedDigest = Convert.FromBase64String(parts[3]);
        }
        catch
        {
            return false;
        }

        if (salt.Length == 0 || expectedDigest.Length == 0) return false;

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var actualDigest = Rfc2898DeriveBytes.Pbkdf2(
            passwordBytes,
            salt,
            iterations,
            HashAlgorithmName.SHA512,
            expectedDigest.Length);

        return CryptographicOperations.FixedTimeEquals(actualDigest, expectedDigest);
    }
}

public static class AuthService
{
    private const string InvalidCredentialsMessage = "Invalid username or password.";
    private const string AccountUnavailableMessage = "Account is inactive or locked and cannot sign in.";

    public static List<StoreItem> GetActiveStores()
    {
        using var conn = Db.Open();
        const string sql = """
            SELECT id, store_code, store_name, store_type_detail_id
            FROM org_store_main
            WHERE is_active = 1
            ORDER BY store_code ASC
            """;
        return Db.Query(conn, sql, r => new StoreItem(
            r.GetInt32(0),
            r.GetString(1),
            r.GetString(2),
            r.GetInt32(3) == 2));
    }

    public static CurrentUser Authenticate(string username, string password)
    {
        var cleanUser = (username ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanUser) || string.IsNullOrEmpty(password))
            throw new BusinessException("Please enter both username and password.");

        using var conn = Db.Open();
        const string sql = """
            SELECT u.id, u.username, u.password_hash, u.status_detail_id, u.is_locked,
                   e.id AS emp_id, e.employee_no, e.full_name, e.role_code, e.is_active AS emp_active,
                   s.id AS store_id, s.store_code, s.store_name,
                   ISNULL(r.role_name, e.role_code) AS role_name,
                   ISNULL(r.scope_type, 'STORE') AS scope_type
            FROM sys_user u
            JOIN org_employee e ON e.id = u.employee_id
            JOIN org_store_main s ON s.id = e.store_id
            LEFT JOIN sys_role r ON r.role_code = e.role_code
            WHERE LOWER(u.username) = LOWER(@username)
            """;

        var row = Db.QueryFirstOrDefault(conn, sql, r => new
        {
            UserId = r.GetInt32(0),
            Username = r.GetString(1),
            PasswordHash = r.GetString(2),
            StatusDetailId = r.GetInt32(3),
            IsLocked = r.GetBoolean(4),
            EmpId = r.GetInt32(5),
            EmployeeNo = r.GetString(6),
            FullName = r.GetString(7),
            RoleCode = r.GetString(8),
            EmpActive = r.GetBoolean(9),
            StoreId = r.GetInt32(10),
            StoreCode = r.GetString(11),
            StoreName = r.GetString(12),
            RoleName = r.GetString(13),
            ScopeType = r.GetString(14)
        }, null, Db.Param("@username", cleanUser));

        if (row == null)
            throw new BusinessException(InvalidCredentialsMessage);

        if (!PasswordHasher.Verify(password, row.PasswordHash))
            throw new BusinessException(InvalidCredentialsMessage);

        if (row.StatusDetailId != DictIds.EmpActive || row.IsLocked || !row.EmpActive)
            throw new BusinessException(AccountUnavailableMessage);

        var isGlobal = row.ScopeType.Equals("GLOBAL", StringComparison.OrdinalIgnoreCase)
            || row.RoleCode.Equals("ADMIN", StringComparison.OrdinalIgnoreCase)
            || row.RoleCode.Equals("OPERATIONS_DIRECTOR", StringComparison.OrdinalIgnoreCase);

        var activeStoreId = row.StoreId;
        var activeStoreCode = row.StoreCode;
        var activeStoreName = row.StoreName;

        // Global roles start on the first active retail store (S01) so store-scoped views display data immediately.
        if (isGlobal)
        {
            var firstStore = Db.QueryFirstOrDefault(conn, """
                SELECT TOP 1 id, store_code, store_name
                FROM org_store_main
                WHERE is_active = 1
                ORDER BY store_code ASC
                """, r => new { Id = r.GetInt32(0), Code = r.GetString(1), Name = r.GetString(2) });
            if (firstStore != null)
            {
                activeStoreId = firstStore.Id;
                activeStoreCode = firstStore.Code;
                activeStoreName = firstStore.Name;
            }
        }

        return new CurrentUser
        {
            UserId = row.UserId,
            EmployeeId = row.EmpId,
            EmployeeNo = row.EmployeeNo,
            Username = row.Username,
            FullName = row.FullName,
            RoleCode = row.RoleCode,
            RoleName = row.RoleName,
            IsGlobalScope = isGlobal,
            HomeStoreId = row.StoreId,
            HomeStoreCode = row.StoreCode,
            HomeStoreName = row.StoreName,
            ActiveStoreId = activeStoreId,
            ActiveStoreCode = activeStoreCode,
            ActiveStoreName = activeStoreName
        };
    }
}
