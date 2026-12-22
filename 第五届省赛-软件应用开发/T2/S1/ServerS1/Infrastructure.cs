using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1;

// 1. Row — lightweight ADO.NET row wrapper
public sealed class Row
{
    private readonly Dictionary<string, object?> _values;

    public Row(Dictionary<string, object?> values) => _values = values;

    public object? Raw(string key) =>
        _values.TryGetValue(key, out var v) && v is not DBNull ? v : null;

    public int Int(string key) => Raw(key) is { } v ? Convert.ToInt32(v) : 0;
    public int? IntOrNull(string key) => Raw(key) is { } v ? Convert.ToInt32(v) : null;
    public string Str(string key) => Raw(key) is { } v ? Convert.ToString(v) ?? "" : "";
    public string? StrOrNull(string key) => Raw(key) is { } v ? Convert.ToString(v) : null;
    public decimal Dec(string key) => Raw(key) is { } v ? Convert.ToDecimal(v) : 0m;
    public bool Bool(string key) => Raw(key) is { } v && Convert.ToBoolean(v);
    public DateTime? Date(string key) => Raw(key) is { } v ? Convert.ToDateTime(v) : null;

    public string? DateText(string key) => Date(key)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string? DateTimeText(string key) => Date(key)?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}

// 2. ApiException — business error mapped to unified JSON envelope
public sealed class ApiException : Exception
{
    public int Status { get; }
    public object? Details { get; }

    public ApiException(int status, string message, object? details = null) : base(message)
    {
        Status = status;
        Details = details;
    }
}

// 3. Db — raw ADO.NET helper with transaction, app lock, and sequence generation
public static class Db
{
    public static string ConnectionString = "";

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

    public static Row? First(SqlConnection conn, SqlTransaction? tx, string sql, params object?[] args)
        => Rows(conn, tx, sql, args).FirstOrDefault();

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

    /// <summary>Acquire a transaction-scoped exclusive SQL Server application lock to prevent races and deadlocks.</summary>
    public static void AppLock(SqlConnection conn, SqlTransaction tx, string resource)
    {
        NonQuery(conn, tx,
            "EXEC sp_getapplock @Resource = @1, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;",
            resource);
    }

    /// <summary>Generate PREFIX-yyyyMMdd-#### sequential number safely inside a transaction.</summary>
    public static string NextDailyNo(
        SqlConnection conn,
        SqlTransaction tx,
        string table,
        string col,
        string prefix,
        DateTime businessDate,
        int digits = 4,
        string? middleSegment = null)
    {
        var day = businessDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var head = string.IsNullOrEmpty(middleSegment)
            ? $"{prefix}-{day}-"
            : $"{prefix}-{day}-{middleSegment}-";

        AppLock(conn, tx, $"SEQ:{table}:{head}");

        var rows = Rows(conn, tx, $"SELECT {col} AS no FROM {table} WITH (UPDLOCK, HOLDLOCK) WHERE {col} LIKE @1", head + "%");
        var maxSeq = 0;
        foreach (var r in rows)
        {
            var no = r.Str("no");
            if (no.Length > head.Length && int.TryParse(no[head.Length..], out var seq) && seq > maxSeq)
                maxSeq = seq;
        }
        return head + (maxSeq + 1).ToString("D" + digits, CultureInfo.InvariantCulture);
    }

    /// <summary>Generate TRX-###### sequential number for inv_transaction.</summary>
    public static string NextTransactionNo(SqlConnection conn, SqlTransaction tx)
    {
        AppLock(conn, tx, "SEQ:inv_transaction:TRX");
        var rows = Rows(conn, tx, "SELECT transaction_no AS no FROM inv_transaction WITH (UPDLOCK, HOLDLOCK) WHERE transaction_no LIKE 'TRX-%'");
        var maxSeq = 0;
        foreach (var r in rows)
        {
            var no = r.Str("no");
            if (no.Length > 4 && int.TryParse(no[4..], out var seq) && seq > maxSeq)
                maxSeq = seq;
        }
        return $"TRX-{(maxSeq + 1):D6}";
    }

    /// <summary>Append a row to sys_audit_log.</summary>
    public static void WriteAudit(
        SqlConnection conn,
        SqlTransaction tx,
        int employeeId,
        string actionCode,
        string entityName,
        int entityId,
        object? beforeObj,
        object? afterObj,
        string? reason,
        DateTime now)
    {
        var beforeJson = beforeObj == null ? null : JsonSerializer.Serialize(beforeObj, Err.JsonOptions);
        var afterJson = afterObj == null ? null : JsonSerializer.Serialize(afterObj, Err.JsonOptions);
        NonQuery(conn, tx, @"
INSERT INTO sys_audit_log (employee_id, action_code, entity_name, entity_id, before_json, after_json, reason, created_at)
VALUES (@1, @2, @3, @4, @5, @6, @7, @8)",
            employeeId, actionCode, entityName, entityId, beforeJson, afterJson, reason, now);
    }
}

// 4. Err + ErrResult — unified error body {"error":{"code":-1,"message":...,"details":{...},"traceId":...}}
public static class Err
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static object Body(string message, object? details) => new
    {
        error = new
        {
            code = -1,
            message,
            details = details ?? new Dictionary<string, object>(),
            traceId = Guid.NewGuid().ToString("N")[..12]
        }
    };

    public static async Task WriteAsync(HttpContext context, int status, string message, object? details = null)
    {
        if (context.Response.HasStarted) return;
        context.Response.Clear();
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(JsonSerializer.Serialize(Body(message, details), JsonOptions));
    }
}

public sealed class ErrResult : IActionResult
{
    private readonly int _status;
    private readonly string _message;
    private readonly object? _details;

    public ErrResult(int status, string message, object? details = null)
    {
        _status = status;
        _message = message;
        _details = details;
    }

    public Task ExecuteResultAsync(ActionContext context) =>
        Err.WriteAsync(context.HttpContext, _status, _message, _details);
}

// 5. Token — HMAC-SHA256 signed bearer token (only userId + 8h expiry, no plaintext sensitive data)
public static class Token
{
    private static readonly byte[] Key =
        SHA256.HashData(Encoding.UTF8.GetBytes("GoldenCrust-S1-2026-offline-signing-key"));

    public static string Issue(int userId)
    {
        var expiry = DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds();
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userId}:{expiry}"));
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(payload)));
        return payload + "." + signature;
    }

    public static int? Read(string? authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader)) return null;
        if (!authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;

        var token = authorizationHeader[7..].Trim();
        var dot = token.LastIndexOf('.');
        if (dot <= 0 || dot == token.Length - 1) return null;

        var payload = token[..dot];
        var signature = token[(dot + 1)..];
        var expected = HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(payload));

        byte[] provided;
        try { provided = Convert.FromBase64String(signature); }
        catch { return null; }

        if (!CryptographicOperations.FixedTimeEquals(provided, expected)) return null;

        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Split(':');
            if (parts.Length != 2) return null;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > long.Parse(parts[1], CultureInfo.InvariantCulture)) return null;
            return int.Parse(parts[0], CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }
    }
}

// 6. CurrentUser — signed-in user, role, store and data scope
public sealed class CurrentUser
{
    public int UserId { get; init; }
    public int EmployeeId { get; init; }
    public int StoreId { get; init; }
    public string EmployeeNo { get; init; } = "";
    public string FullName { get; init; } = "";
    public string RoleCode { get; init; } = "";
    public string ScopeType { get; init; } = "";
    public string StoreCode { get; init; } = "";
    public string StoreTypeCode { get; init; } = "";
    public string StatusCode { get; init; } = "";
    public bool IsLocked { get; init; }
    public bool EmployeeActive { get; init; }

    public bool IsGlobal => ScopeType == "GLOBAL" || RoleCode is "ADMIN" or "OPERATIONS_DIRECTOR";
    public bool IsCentralKitchenManager => RoleCode == "STORE_MANAGER" && StoreTypeCode == "TYPE_STORE_CENTRAL";
    public bool IsActiveAccount => StatusCode == "ST_ACTIVE" && !IsLocked && EmployeeActive;

    public bool CanAccessStore(int storeId) => IsGlobal || StoreId == storeId;

    public bool HasRole(params string[] roles) =>
        roles.Contains(RoleCode, StringComparer.Ordinal);

    public bool IsGlobalOrRole(params string[] roles) =>
        IsGlobal || HasRole(roles);

    public string StoreScopeSql(string alias) => IsGlobal ? "1=1" : $"{alias}.store_id = {StoreId}";

    public static CurrentUser? Load(int userId)
    {
        var row = Db.QueryFirst(@"
SELECT u.id AS user_id, u.employee_id, u.is_locked,
       st.code AS status_code,
       e.employee_no, e.full_name, e.role_code, e.store_id, e.is_active AS emp_active,
       r.scope_type,
       s.store_code,
       stype.code AS store_type_code
FROM sys_user u
JOIN dim_status_detail st ON st.id = u.status_detail_id
JOIN org_employee e       ON e.id = u.employee_id
JOIN sys_role r           ON r.role_code = e.role_code
JOIN org_store_main s     ON s.id = e.store_id
JOIN dim_type_detail stype ON stype.id = s.store_type_detail_id
WHERE u.id = @1", userId);

        if (row == null) return null;

        return new CurrentUser
        {
            UserId = row.Int("user_id"),
            EmployeeId = row.Int("employee_id"),
            StoreId = row.Int("store_id"),
            EmployeeNo = row.Str("employee_no"),
            FullName = row.Str("full_name"),
            RoleCode = row.Str("role_code"),
            ScopeType = row.Str("scope_type"),
            StoreCode = row.Str("store_code"),
            StoreTypeCode = row.Str("store_type_code"),
            StatusCode = row.Str("status_code"),
            IsLocked = row.Bool("is_locked"),
            EmployeeActive = row.Bool("emp_active")
        };
    }
}

// 7. Middleware — ExceptionMiddleware + AuthMiddleware
public sealed class ExceptionMiddleware
{
    private readonly RequestDelegate _next;

    public ExceptionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ApiException ex)
        {
            await Err.WriteAsync(context, ex.Status, ex.Message, ex.Details);
        }
        catch (JsonException ex)
        {
            await Err.WriteAsync(context, 400, $"Invalid JSON request body: {ex.Message}");
        }
        catch (BadHttpRequestException ex)
        {
            await Err.WriteAsync(context, ex.StatusCode == 413 ? 413 : 400, ex.Message);
        }
        catch (Exception ex)
        {
            await Err.WriteAsync(context, 500, ex.Message);
        }
    }
}

public sealed class AuthMiddleware
{
    private readonly RequestDelegate _next;

    public AuthMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";

        if (path.Equals("/ping", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/uploads", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var userId = Token.Read(context.Request.Headers.Authorization.ToString());
        if (userId == null)
        {
            await Err.WriteAsync(context, 401, "Unauthorized: token is missing, invalid or expired.");
            return;
        }

        var user = CurrentUser.Load(userId.Value);
        if (user == null)
        {
            await Err.WriteAsync(context, 401, "Unauthorized: token is missing, invalid or expired.");
            return;
        }
        if (!user.IsActiveAccount)
        {
            await Err.WriteAsync(context, 403, "This account is disabled or locked.");
            return;
        }

        context.Items["currentUser"] = user;
        await _next(context);
    }
}

// 8. Idempotency — thread-safe, user-isolated idempotency cache (replay -> 200, different body -> 409)
public static class Idempotency
{
    private sealed record Entry(string RequestHash, string ResponseJson);
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.Ordinal);

    public static string RequireKey(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Idempotency-Key", out var vals) || vals.Count != 1)
            throw new ApiException(400, "Idempotency-Key header is missing or malformed.");

        var key = vals[0]?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(key) || key.Length > 64 || key.Any(char.IsWhiteSpace))
            throw new ApiException(400, "Idempotency-Key header is missing or malformed.");
        return key;
    }

    public static string CanonicalizeJson(JsonElement element)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            WriteCanonical(writer, element);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in el.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonical(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in el.EnumerateArray())
                    WriteCanonical(writer, item);
                writer.WriteEndArray();
                break;
            default:
                el.WriteTo(writer);
                break;
        }
    }

    public static IActionResult Run(
        string scope,
        int userId,
        string key,
        string canonicalRequest,
        int createStatus,
        Func<object> execute)
    {
        var compositeKey = $"{scope}:{userId}:{key}";
        var reqHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}|{canonicalRequest}")));

        var sem = Locks.GetOrAdd(compositeKey, _ => new SemaphoreSlim(1, 1));
        sem.Wait();
        try
        {
            if (Cache.TryGetValue(compositeKey, out var entry))
            {
                if (!string.Equals(entry.RequestHash, reqHash, StringComparison.Ordinal))
                    throw new ApiException(409, "Idempotency-Key has already been used with a different request body.");

                return new ContentResult
                {
                    StatusCode = 200,
                    Content = entry.ResponseJson,
                    ContentType = "application/json; charset=utf-8"
                };
            }

            var result = execute();
            var json = JsonSerializer.Serialize(result, Err.JsonOptions);
            Cache[compositeKey] = new Entry(reqHash, json);

            return new ContentResult
            {
                StatusCode = createStatus,
                Content = json,
                ContentType = "application/json; charset=utf-8"
            };
        }
        finally
        {
            sem.Release();
        }
    }
}

// 9. ApiControllerBase + Validate
public abstract class ApiControllerBase : ControllerBase
{
    protected new CurrentUser User => (CurrentUser)HttpContext.Items["currentUser"]!;

    protected static IActionResult Error(int status, string message, object? details = null) =>
        new ErrResult(status, message, details);
}

public static class Validate
{
    public static string FormatDate(DateTime dt) => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string FormatDateTime(DateTime dt) => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static void Required(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ApiException(400, $"{field} is required.");
    }

    public static int ParsePage(string? raw, int defaultVal = 1)
    {
        if (string.IsNullOrEmpty(raw)) return defaultVal;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v < 1)
            throw new ApiException(400, "page is malformed.");
        return v;
    }

    public static int ParsePageSize(string? raw, int defaultVal = 20, int maxVal = 100)
    {
        if (string.IsNullOrEmpty(raw)) return defaultVal;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v < 1 || v > maxVal)
            throw new ApiException(400, "pageSize is malformed.");
        return v;
    }

    public static bool ParseBool(string? raw, string field, bool defaultVal = false)
    {
        if (string.IsNullOrEmpty(raw)) return defaultVal;
        if (raw.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (raw.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        throw new ApiException(400, $"{field} must be a boolean.");
    }

    public static DateTime? ParseDate(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new ApiException(400, $"{field} must be in yyyy-MM-dd format.");
        return d;
    }

    public static bool HasAtMostThreeDecimals(decimal value) =>
        decimal.Round(value, 3, MidpointRounding.AwayFromZero) == value;

    public static decimal Round4HalfUp(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    public static decimal Round2HalfUp(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static async Task<JsonElement> ReadJsonObjectAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ApiException(400, "Request body must be a valid JSON object.");

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new ApiException(400, "Request body must be a valid JSON object.");
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ApiException(400, "Request body is not valid JSON.");
        }
    }

    public static string? GetOptionalString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.String)
            throw new ApiException(400, $"{prop} must be a string.");
        return el.GetString();
    }

    public static string GetRequiredString(JsonElement obj, string prop)
    {
        var s = GetOptionalString(obj, prop);
        if (string.IsNullOrWhiteSpace(s))
            throw new ApiException(400, $"{prop} is required.");
        return s.Trim();
    }
}

// 10. FefoHelper — Golden Crust lot eligibility & strict FEFO ordering (1.4.3 / 1.5.5 / 1.6)
public static class FefoHelper
{
    public sealed record EvaluatedLot(
        int LotId,
        int IngredientId,
        int WarehouseId,
        string LotNo,
        string? ProductionDate,
        string? ExpiryDate,
        DateTime? ExpiryDateVal,
        decimal OnHandQty,
        decimal ReservedQty,
        decimal AvailableQty,
        string QualityStatus,
        string LotStatus,
        bool OnHold,
        bool Usable,
        string? UnusableReason,
        int UnusableRank,
        int? DaysToExpiry,
        bool Recommended);

    /// <summary>Evaluate all non-deleted lots for a store's warehouse(s) or a specific warehouse.</summary>
    public static List<EvaluatedLot> EvaluateWarehouseLots(
        SqlConnection conn,
        SqlTransaction? tx,
        int warehouseId,
        int? ingredientId,
        DateTime referenceDate,
        bool lockBalances = false)
    {
        var refDate = referenceDate.Date;
        var lockHint = lockBalances ? "WITH (UPDLOCK, HOLDLOCK)" : "";
        var ingFilter = ingredientId.HasValue ? "AND l.ingredient_id = @2" : "";

        var sql = $@"
SELECT l.id AS lot_id, l.ingredient_id, l.warehouse_id, l.lot_no,
       l.production_date, l.expiry_date,
       ls.code AS lot_status_code, ls.name AS lot_status_name,
       qs.code AS qc_status_code, qs.name AS qc_status_name,
       ISNULL(b.on_hand_qty, 0) AS on_hand_qty,
       ISNULL(b.reserved_qty, 0) AS reserved_qty,
       CASE WHEN EXISTS (
           SELECT 1 FROM inv_lot_hold h WHERE h.lot_id = l.id AND h.is_active = 1
       ) THEN 1 ELSE 0 END AS on_hold
FROM inv_lot l
JOIN dim_status_detail ls ON ls.id = l.lot_status_detail_id
JOIN dim_status_detail qs ON qs.id = l.quality_status_detail_id
LEFT JOIN inv_stock_balance b {lockHint} ON b.lot_id = l.id AND b.warehouse_id = l.warehouse_id
WHERE l.warehouse_id = @1 AND l.is_deleted = 0 {ingFilter}";

        var rows = ingredientId.HasValue
            ? Db.Rows(conn, tx, sql, warehouseId, ingredientId.Value)
            : Db.Rows(conn, tx, sql, warehouseId);

        var items = new List<EvaluatedLot>(rows.Count);
        foreach (var r in rows)
        {
            var exp = r.Date("expiry_date")?.Date;
            var onHand = r.Dec("on_hand_qty");
            var reserved = r.Dec("reserved_qty");
            var avail = Math.Max(0m, onHand - reserved);
            var lotStatusCode = r.Str("lot_status_code");
            var lotStatusName = r.Str("lot_status_name");
            var qcStatusCode = r.Str("qc_status_code");
            var qcStatusName = r.Str("qc_status_name");
            var onHold = r.Bool("on_hold");

            var isExpired = (exp.HasValue && exp.Value < refDate) || lotStatusCode == "ST_EXPIRED";
            var isQcFailed = qcStatusCode != "ST_PASSED";
            var isNoStock = avail <= 0m;
            var isStatusUnavailable = lotStatusCode != "ST_AVAILABLE";

            var usable = !isExpired && !onHold && !isQcFailed && !isNoStock && !isStatusUnavailable;
            string? reason = null;
            var rank = 0;
            if (!usable)
            {
                if (isExpired) { reason = "EXPIRED"; rank = 1; }
                else if (onHold) { reason = "HELD"; rank = 2; }
                else if (isQcFailed) { reason = "QC_FAILED"; rank = 3; }
                else if (isNoStock) { reason = "NO_STOCK"; rank = 4; }
                else { reason = "STATUS_UNAVAILABLE"; rank = 5; }
            }

            int? daysToExpiry = exp.HasValue ? (int)(exp.Value - refDate).TotalDays : null;

            items.Add(new EvaluatedLot(
                r.Int("lot_id"),
                r.Int("ingredient_id"),
                r.Int("warehouse_id"),
                r.Str("lot_no"),
                r.DateText("production_date"),
                r.DateText("expiry_date"),
                exp,
                onHand,
                reserved,
                avail,
                qcStatusName,
                lotStatusName,
                onHold,
                usable,
                reason,
                rank,
                daysToExpiry,
                false));
        }

        // Order: usable first (expiry ASC, nulls last, lotNo ASC), then unusable by priority rank + lotNo ASC
        return SortAndMarkRecommended(items);
    }

    public static List<EvaluatedLot> SortAndMarkRecommended(List<EvaluatedLot> items)
    {
        var sorted = items
            .OrderByDescending(x => x.Usable)
            .ThenBy(x => x.Usable ? (x.ExpiryDateVal.HasValue ? 0 : 1) : x.UnusableRank)
            .ThenBy(x => x.Usable ? (x.ExpiryDateVal ?? DateTime.MaxValue) : DateTime.MaxValue)
            .ThenBy(x => x.LotNo, StringComparer.Ordinal)
            .ToList();

        // Mark recommended per ingredient (first usable lot)
        var marked = new HashSet<int>();
        for (var i = 0; i < sorted.Count; i++)
        {
            if (sorted[i].Usable && marked.Add(sorted[i].IngredientId))
            {
                sorted[i] = sorted[i] with { Recommended = true };
            }
        }

        return sorted;
    }

    public static object ToLotDto(EvaluatedLot l) => new
    {
        lotNo = l.LotNo,
        productionDate = l.ProductionDate,
        expiryDate = l.ExpiryDate,
        onHandQty = l.OnHandQty,
        reservedQty = l.ReservedQty,
        availableQty = l.AvailableQty,
        qualityStatus = l.QualityStatus,
        lotStatus = l.LotStatus,
        onHold = l.OnHold,
        usable = l.Usable,
        unusableReason = l.UnusableReason,
        daysToExpiry = l.DaysToExpiry,
        recommended = l.Recommended
    };
}
