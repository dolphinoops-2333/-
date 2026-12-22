using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace DesktopS3.Core;

/// <summary>
/// Lightweight ADO.NET row wrapper matching the S1 infrastructure style.
/// </summary>
public sealed class Row
{
    private readonly Dictionary<string, object?> _values;

    public Row(Dictionary<string, object?> values) => _values = values;

    public object? Raw(string key) =>
        _values.TryGetValue(key, out var v) && v is not DBNull ? v : null;

    public int Int(string key) => Raw(key) is { } v ? Convert.ToInt32(v) : 0;
    public int? IntOrNull(string key) => Raw(key) is { } v ? Convert.ToInt32(v) : null;
    public long Long(string key) => Raw(key) is { } v ? Convert.ToInt64(v) : 0L;
    public string Str(string key) => Raw(key) is { } v ? Convert.ToString(v) ?? "" : "";
    public string? StrOrNull(string key) => Raw(key) is { } v ? Convert.ToString(v) : null;
    public decimal Dec(string key) => Raw(key) is { } v ? Convert.ToDecimal(v) : 0m;
    public double Dbl(string key) => Raw(key) is { } v ? Convert.ToDouble(v) : 0d;
    public bool Bool(string key) => Raw(key) is { } v && Convert.ToBoolean(v);
    public DateTime? Date(string key) => Raw(key) is { } v ? Convert.ToDateTime(v) : null;
    public TimeSpan Time(string key, TimeSpan fallback = default) =>
        Raw(key) is TimeSpan ts ? ts : fallback;

    public string DateText(string key) =>
        Date(key)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";
}

/// <summary>
/// Domain/validation exception with user-facing English error message.
/// </summary>
public sealed class BusinessException : Exception
{
    public BusinessException(string message) : base(message) { }
}

/// <summary>
/// Loads database configuration from appsettings.json.
/// </summary>
public static class AppConfig
{
    private const string DefaultConnection =
        "Server=localhost;Database=S3;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;";

    public static void Initialize()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (File.Exists(path))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("ConnectionStrings", out var cs)
                    && cs.TryGetProperty("Default", out var def)
                    && !string.IsNullOrWhiteSpace(def.GetString()))
                {
                    Db.ConnectionString = def.GetString()!;
                    return;
                }
            }
            catch
            {
                // Fall back to default local SQL Server connection string.
            }
        }
        Db.ConnectionString = DefaultConnection;
    }
}

/// <summary>
/// Native ADO.NET database helper without ORM overhead.
/// </summary>
public static class Db
{
    public static string ConnectionString =
        "Server=localhost;Database=S3;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;";

    private static SqlCommand CreateCommand(SqlConnection conn, SqlTransaction? tx, string sql, object?[] args)
    {
        var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
        for (var i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue("@" + (i + 1), args[i] ?? DBNull.Value);
        return cmd;
    }

    public static List<Row> Rows(SqlConnection conn, SqlTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = CreateCommand(conn, tx, sql, args);
        using var reader = cmd.ExecuteReader();
        var names = new string[reader.FieldCount];
        for (var i = 0; i < names.Length; i++) names[i] = reader.GetName(i);

        var list = new List<Row>();
        while (reader.Read())
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < names.Length; i++) dict[names[i]] = reader.GetValue(i);
            list.Add(new Row(dict));
        }
        return list;
    }

    public static Row? First(SqlConnection conn, SqlTransaction? tx, string sql, params object?[] args) =>
        Rows(conn, tx, sql, args).FirstOrDefault();

    public static object? Scalar(SqlConnection conn, SqlTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = CreateCommand(conn, tx, sql, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public static int NonQuery(SqlConnection conn, SqlTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = CreateCommand(conn, tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    public static List<Row> Query(string sql, params object?[] args)
    {
        using var conn = new SqlConnection(ConnectionString);
        conn.Open();
        return Rows(conn, null, sql, args);
    }

    public static Row? QueryFirst(string sql, params object?[] args) => Query(sql, args).FirstOrDefault();

    public static int Execute(string sql, params object?[] args)
    {
        using var conn = new SqlConnection(ConnectionString);
        conn.Open();
        return NonQuery(conn, null, sql, args);
    }

    public static object? Value(string sql, params object?[] args)
    {
        using var conn = new SqlConnection(ConnectionString);
        conn.Open();
        return Scalar(conn, null, sql, args);
    }

    public static T Transaction<T>(Func<SqlConnection, SqlTransaction, T> body)
    {
        using var conn = new SqlConnection(ConnectionString);
        conn.Open();
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var result = body(conn, tx);
            tx.Commit();
            return result;
        }
        catch
        {
            try { tx.Rollback(); } catch { }
            throw;
        }
    }

    public static void Transaction(Action<SqlConnection, SqlTransaction> body)
    {
        Transaction((conn, tx) =>
        {
            body(conn, tx);
            return 0;
        });
    }
}

/// <summary>
/// Shift metadata and business date calculation from dim_shift.
/// </summary>
public sealed record ShiftInfo(
    int Id,
    string Code,
    string Name,
    TimeSpan StartTime,
    TimeSpan EndTime,
    bool CrossDayFlag,
    int BusinessDayOffset)
{
    public string HoursText => $"{StartTime:hh\\:mm}-{EndTime:hh\\:mm}";
}

public static class ShiftClock
{
    private static List<ShiftInfo>? _shifts;

    public static List<ShiftInfo> GetShifts()
    {
        if (_shifts != null) return _shifts;
        try
        {
            var rows = Db.Query(@"
SELECT id, code, name, start_time, end_time, cross_day_flag, business_day_offset
FROM dim_shift
WHERE is_active = 1
ORDER BY sort_no ASC, id ASC");
            if (rows.Count > 0)
            {
                _shifts = rows.Select(r => new ShiftInfo(
                    r.Int("id"),
                    r.Str("code"),
                    r.Str("name"),
                    r.Time("start_time", new TimeSpan(8, 0, 0)),
                    r.Time("end_time", new TimeSpan(20, 0, 0)),
                    r.Bool("cross_day_flag"),
                    r.Int("business_day_offset")
                )).ToList();
                return _shifts;
            }
        }
        catch
        {
            // Fallback to standard shifts if called before DB ready.
        }

        _shifts = new List<ShiftInfo>
        {
            new(1, "DAY", "Day Shift", new TimeSpan(8, 0, 0), new TimeSpan(20, 0, 0), false, 0),
            new(2, "NIGHT", "Night Shift", new TimeSpan(20, 0, 0), new TimeSpan(8, 0, 0), true, -1)
        };
        return _shifts;
    }

    /// <summary>
    /// Resolves the current shift and business date from the provided timestamp.
    /// DAY (08:00-20:00) uses date of now; NIGHT (20:00-08:00) subtracts 1 day after midnight
    /// (and uses date of now before midnight, consistent with cross-day seed reports).
    /// </summary>
    public static (ShiftInfo Shift, DateTime BusinessDate) Resolve(DateTime now)
    {
        var shifts = GetShifts();
        var day = shifts.FirstOrDefault(s => s.Code == "DAY") ?? shifts[0];
        var night = shifts.FirstOrDefault(s => s.Code == "NIGHT") ?? shifts[^1];
        var tod = now.TimeOfDay;

        if (tod >= day.StartTime && tod < day.EndTime)
            return (day, now.Date);

        var bizDate = tod < night.StartTime ? now.Date.AddDays(-1) : now.Date;
        return (night, bizDate);
    }

    public static DateTime CurrentBusinessDate() => Resolve(DateTime.Now).BusinessDate;
}

/// <summary>
/// Signed-in user context and role/scope enforcement.
/// </summary>
public sealed class CurrentUser
{
    public int UserId { get; init; }
    public string Username { get; init; } = "";
    public int EmployeeId { get; init; }
    public string EmployeeNo { get; init; } = "";
    public string Name { get; init; } = "";
    public int RoleId { get; init; }
    public string RoleCode { get; init; } = "";
    public string RoleName { get; init; } = "";
    public string DataScope { get; init; } = "";
    public int WorkshopId { get; init; }
    public string WorkshopCode { get; init; } = "";
    public string WorkshopName { get; init; } = "";
    public int? LineId { get; init; }
    public string? LineCode { get; init; }
    public string? LineName { get; init; }
    public int ShiftId { get; init; }
    public string ShiftCode { get; init; } = "";
    public string StatusCode { get; init; } = "";
    public bool EmployeeActive { get; init; }

    public bool IsAdmin => RoleCode.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);
    public bool IsPlantWide => DataScope.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                               || RoleCode.Equals("PLANNER", StringComparison.OrdinalIgnoreCase)
                               || IsAdmin;
    public bool IsOperator => RoleCode.Equals("OPERATOR", StringComparison.OrdinalIgnoreCase);
    public bool IsSupervisor => RoleCode.Equals("SUPERVISOR", StringComparison.OrdinalIgnoreCase);
    public bool IsQc => RoleCode.Equals("QC", StringComparison.OrdinalIgnoreCase);

    public bool IsActiveAccount =>
        StatusCode.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase) && EmployeeActive;

    /// <summary>
    /// Scope display text for the bottom-left user card per 1.4 specification.
    /// </summary>
    public string ScopeLabel =>
        IsPlantWide
            ? "Plant-wide"
            : IsOperator && !string.IsNullOrWhiteSpace(LineCode)
                ? $"{WorkshopCode} - {LineCode}"
                : WorkshopCode;

    public string WorkOrderScopeSql(string alias = "wo") =>
        IsPlantWide
            ? "1=1"
            : IsOperator
                ? $"{alias}.line_id = {(LineId ?? -1)}"
                : $"{alias}.workshop_id = {WorkshopId}";

    public string LineScopeSql(string alias = "l") =>
        IsPlantWide
            ? "1=1"
            : IsOperator
                ? $"{alias}.id = {(LineId ?? -1)}"
                : $"{alias}.workshop_id = {WorkshopId}";

    public string ExceptionScopeSql(string exAlias = "ex", string woAlias = "wo", string lineAlias = "l") =>
        IsPlantWide
            ? "1=1"
            : IsOperator
                ? $"COALESCE({exAlias}.line_id, {woAlias}.line_id) = {(LineId ?? -1)}"
                : $"COALESCE({woAlias}.workshop_id, {lineAlias}.workshop_id) = {WorkshopId}";

    public bool CanAccessWorkOrder(int workshopId, int lineId) =>
        IsPlantWide || (IsOperator ? LineId == lineId : WorkshopId == workshopId);

    public bool CanAccessWorkshop(int workshopId) =>
        IsPlantWide || WorkshopId == workshopId;

    public bool CanStartOrder(int workshopId, int lineId) =>
        IsAdmin || (IsOperator && LineId == lineId);

    public bool CanPauseOrResumeOrder(int workshopId) =>
        IsAdmin || (IsSupervisor && WorkshopId == workshopId);

    public bool CanCloseOrder(int workshopId, int lineId) =>
        (IsAdmin || IsSupervisor) && CanAccessWorkOrder(workshopId, lineId);

    public bool CanReleaseOrFreezeBatch(int workshopId, int lineId) =>
        (IsAdmin || IsSupervisor || IsQc) && CanAccessWorkOrder(workshopId, lineId);

    public bool CanAcknowledgeException(int workshopId, int? lineId, string topCategoryCode)
    {
        if (IsAdmin) return true;
        if (IsSupervisor && WorkshopId == workshopId) return true;
        if (IsQc && WorkshopId == workshopId && topCategoryCode.Equals("EX_QUALITY", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public bool CanManageException(int workshopId) =>
        IsAdmin || (IsSupervisor && WorkshopId == workshopId);
}

/// <summary>
/// Authenticates users with PBKDF2-SHA256 matching S1/S3 specification.
/// </summary>
public static class AuthService
{
    public static CurrentUser Authenticate(string username, string password)
    {
        var uname = (username ?? "").Trim();
        if (string.IsNullOrWhiteSpace(uname) || string.IsNullOrEmpty(password))
            throw new BusinessException("Username and password are required.");

        var row = Db.QueryFirst(@"
SELECT u.id AS user_id, u.username, u.password_hash, u.employee_id, u.role_id,
       us.code AS status_code,
       r.code AS role_code, r.name AS role_name, r.data_scope,
       e.employee_no, e.name, e.workshop_id, e.line_id, e.shift_id, e.is_active AS emp_active,
       w.code AS workshop_code, w.name AS workshop_name,
       l.code AS line_code, l.name AS line_name,
       s.code AS shift_code
FROM sys_user u
JOIN dim_user_status us ON us.id = u.status_id
JOIN dim_role r         ON r.id = u.role_id
JOIN org_employee e     ON e.id = u.employee_id
JOIN org_workshop w     ON w.id = e.workshop_id
LEFT JOIN org_line l    ON l.id = e.line_id
JOIN dim_shift s        ON s.id = e.shift_id
WHERE LOWER(u.username) = @1", uname.ToLowerInvariant());

        if (row == null)
            throw new BusinessException("Invalid username or password.");

        var storedHash = row.Str("password_hash");
        if (!VerifyPbkdf2(password, row.Str("username"), storedHash))
            throw new BusinessException("Invalid username or password.");

        var user = new CurrentUser
        {
            UserId = row.Int("user_id"),
            Username = row.Str("username"),
            EmployeeId = row.Int("employee_id"),
            EmployeeNo = row.Str("employee_no"),
            Name = row.Str("name"),
            RoleId = row.Int("role_id"),
            RoleCode = row.Str("role_code"),
            RoleName = row.Str("role_name"),
            DataScope = row.Str("data_scope"),
            WorkshopId = row.Int("workshop_id"),
            WorkshopCode = row.Str("workshop_code"),
            WorkshopName = row.Str("workshop_name"),
            LineId = row.IntOrNull("line_id"),
            LineCode = row.StrOrNull("line_code"),
            LineName = row.StrOrNull("line_name"),
            ShiftId = row.Int("shift_id"),
            ShiftCode = row.Str("shift_code"),
            StatusCode = row.Str("status_code"),
            EmployeeActive = row.Bool("emp_active")
        };

        if (!user.IsActiveAccount)
            throw new BusinessException("This account is disabled or inactive and cannot sign in.");

        Db.Execute("UPDATE sys_user SET last_login_at = GETDATE() WHERE id = @1", user.UserId);
        return user;
    }

    public static bool VerifyPbkdf2(string password, string dbUsername, string storedHash)
    {
        var parts = storedHash.Split('$');
        if (parts.Length != 4 || !parts[0].Equals("PBKDF2-SHA256", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations <= 0)
            return false;

        var saltText = string.IsNullOrEmpty(parts[2]) ? dbUsername.ToLowerInvariant() : parts[2];
        byte[] expected;
        try { expected = Convert.FromBase64String(parts[3]); }
        catch { return false; }

        var derived = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            Encoding.UTF8.GetBytes(saltText),
            iterations,
            HashAlgorithmName.SHA256,
            expected.Length);

        return CryptographicOperations.FixedTimeEquals(derived, expected);
    }
}
