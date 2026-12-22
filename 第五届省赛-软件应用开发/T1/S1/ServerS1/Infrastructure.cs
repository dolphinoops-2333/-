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

// 1. Row —— 原生 ADO.NET 行封装，字段映射只写 r.Str("order_no") / r.Int("id")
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

    /// <summary>date 类型字段统一输出 yyyy-MM-dd（datetime 字段仍保留完整时间）。</summary>
    public string? DateText(string key) => Date(key)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

// 2. ApiException —— 业务异常，交由 ExceptionMiddleware 输出统一错误体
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

// 3. Db —— 原生 ADO.NET 底座（无 ORM），四动作 × 两套名字 + Transaction + 单号生成
public static class Db
{
    public static string ConnectionString = "";

    private static SqlCommand CreateCommand(SqlConnection conn, SqlTransaction? tx, string sql, object?[] args)
    {
        var cmd = new SqlCommand(sql, conn, tx);
        cmd.CommandTimeout = 30;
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

    // ---- 无事务的快捷入口（只读或单句写）----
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

    // ---- 事务：把 (conn, tx) 交给 body，正常 Commit / 异常 Rollback ----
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

    /// <summary>在事务锁下生成 PREFIX-yyyyMMdd-### 顺序单号。</summary>
    public static string NextDailyNo(SqlConnection conn, SqlTransaction tx, string table, string col, string prefix, DateTime businessDate)
    {
        var day = businessDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var pattern = $"{prefix}-{day}-%";
        var rows = Rows(conn, tx, $"SELECT {col} AS no FROM {table} WITH (UPDLOCK, HOLDLOCK) WHERE {col} LIKE @1", pattern);
        var headLen = prefix.Length + 1 + day.Length + 1;
        var maxSeq = 0;
        foreach (var r in rows)
        {
            var no = r.Str("no");
            if (no.Length > headLen && int.TryParse(no[headLen..], out var seq) && seq > maxSeq)
                maxSeq = seq;
        }
        return $"{prefix}-{day}-{(maxSeq + 1):D3}";
    }
}

// 4. Err + ErrResult —— 统一错误体 {"error":{"code":-1,"message":...,"details":...,"traceId":...}}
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
            details,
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

// 5. Token —— HMAC-SHA256 自签令牌（仅含 userId + 8 小时过期时间戳，不携带明文敏感信息）
public static class Token
{
    private static readonly byte[] Key =
        SHA256.HashData(Encoding.UTF8.GetBytes("SuimeiMES-S1-2026-offline-signing-key"));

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
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > long.Parse(parts[1])) return null;
            return int.Parse(parts[0]);
        }
        catch
        {
            return null;
        }
    }
}

// 6. CurrentUser —— 当前登录用户 + 数据范围 + 班次业务日期
public sealed class CurrentUser
{
    public int UserId { get; init; }
    public int EmployeeId { get; init; }
    public int RoleId { get; init; }
    public int WorkshopId { get; init; }
    public int? LineId { get; init; }
    public int ShiftId { get; init; }
    public string EmployeeNo { get; init; } = "";
    public string Name { get; init; } = "";
    public string RoleCode { get; init; } = "";
    public string RoleName { get; init; } = "";
    public string DataScope { get; init; } = "";
    public string WorkshopCode { get; init; } = "";
    public string ShiftCode { get; init; } = "";
    public TimeSpan ShiftStart { get; init; }
    public bool ShiftCrossDay { get; init; }
    public string StatusCode { get; init; } = "";
    public bool EmployeeActive { get; init; }

    public bool IsAdmin => RoleCode == "ADMIN";
    public bool IsActiveAccount => StatusCode == "ACTIVE" && EmployeeActive;

    public bool InRole(params string[] roles) =>
        IsAdmin || roles.Contains(RoleCode, StringComparer.Ordinal);

    /// <summary>工单表的数据范围片段（alias 为 wo_work_order 的别名）。</summary>
    public string WorkOrderScope(string alias = "wo") => DataScope switch
    {
        "ALL" => "1=1",
        "SELF" => $"{alias}.line_id={(LineId ?? 0)}",
        _ => $"{alias}.workshop_id={WorkshopId}"
    };

    public bool CanAccessWorkOrder(int workshopId, int lineId) => DataScope switch
    {
        "ALL" => true,
        "SELF" => LineId.HasValue && LineId.Value == lineId,
        _ => WorkshopId == workshopId
    };

    public bool CanAccessWorkshop(int workshopId) =>
        DataScope == "ALL" || WorkshopId == workshopId;

    /// <summary>
    /// 业务日期：白班取当天；夜班(20:00-08:00)跨零点（时间早于20:00）减一天，20:00-23:59取当天。
    /// 兼容种子数据 R-20261221-003(23:30->12-21) 与 R-20261221-004(01:30->12-21)。
    /// </summary>
    public DateTime BusinessDate(DateTime moment)
    {
        if (ShiftCrossDay || ShiftCode == "NIGHT")
            return moment.TimeOfDay < ShiftStart ? moment.Date.AddDays(-1) : moment.Date;
        return moment.Date;
    }

    public static CurrentUser? Load(int userId)
    {
        var row = Db.QueryFirst(@"
SELECT u.id AS user_id, u.employee_id, u.role_id,
       us.code AS status_code,
       r.code AS role_code, r.name AS role_name, r.data_scope,
       e.employee_no, e.name, e.workshop_id, e.line_id, e.shift_id, e.is_active AS emp_active,
       s.code AS shift_code, s.start_time AS shift_start, s.cross_day_flag AS shift_cross_day,
       w.code AS workshop_code
FROM sys_user u
JOIN dim_user_status us ON us.id = u.status_id
JOIN dim_role r         ON r.id = u.role_id
JOIN org_employee e     ON e.id = u.employee_id
JOIN dim_shift s        ON s.id = e.shift_id
JOIN org_workshop w     ON w.id = e.workshop_id
WHERE u.id = @1", userId);

        if (row == null) return null;

        return new CurrentUser
        {
            UserId = row.Int("user_id"),
            EmployeeId = row.Int("employee_id"),
            RoleId = row.Int("role_id"),
            StatusCode = row.Str("status_code"),
            RoleCode = row.Str("role_code"),
            RoleName = row.Str("role_name"),
            DataScope = row.Str("data_scope"),
            EmployeeNo = row.Str("employee_no"),
            Name = row.Str("name"),
            WorkshopId = row.Int("workshop_id"),
            LineId = row.IntOrNull("line_id"),
            ShiftId = row.Int("shift_id"),
            EmployeeActive = row.Bool("emp_active"),
            ShiftCode = row.Str("shift_code"),
            ShiftStart = row.Raw("shift_start") is TimeSpan ts ? ts : new TimeSpan(20, 0, 0),
            ShiftCrossDay = row.Bool("shift_cross_day"),
            WorkshopCode = row.Str("workshop_code")
        };
    }
}

// 7. 中间件 —— ExceptionMiddleware + AuthMiddleware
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
        catch (InvalidDataException ex) when (ex.Message.Contains("length", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
        {
            await Err.WriteAsync(context, 413, "The uploaded file exceeds the maximum allowed size.");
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

        // 登录、ping 与静态附件无需令牌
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
            await Err.WriteAsync(context, 403, "This account is disabled.");
            return;
        }

        context.Items["currentUser"] = user;
        await _next(context);
    }
}

// 8. Idempotency —— 并发安全幂等缓存（同键同体返回 200；同键异体返回 409）
public static class Idempotency
{
    private sealed record Entry(string RequestHash, string ResponseJson);
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.Ordinal);

    public static string RequireKey(HttpRequest request)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 64 || key.Any(char.IsWhiteSpace))
            throw new ApiException(400, "Idempotency-Key header is missing or malformed.");
        return key;
    }

    public static IActionResult Run(
        string scope,
        int userId,
        string key,
        object? requestObj,
        int createStatus,
        Func<object> execute)
    {
        var compositeKey = $"{scope}:{userId}:{key}";
        var reqJson = JsonSerializer.Serialize(requestObj, Err.JsonOptions);
        var reqHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}|{reqJson}")));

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

// 9. ApiControllerBase + Validate —— 控制器基类与校验工具
public abstract class ApiControllerBase : ControllerBase
{
    // 故意隐藏 ControllerBase.User（ClaimsPrincipal），控制器里一律用当前业务用户
    protected new CurrentUser User => (CurrentUser)HttpContext.Items["currentUser"]!;

    protected static IActionResult Error(int status, string message, object? details = null) =>
        new ErrResult(status, message, details);

    protected void EnsureWorkOrderInScope(Row wo)
    {
        if (!User.CanAccessWorkOrder(wo.Int("workshop_id"), wo.Int("line_id")))
            throw new ApiException(403, "Work order is outside your data scope.");
    }
}

public static class Validate
{
    public static void Required(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ApiException(400, $"{field} is required.");
    }

    public static void Paging(int page, int pageSize, int maxSize = 100)
    {
        if (page < 1 || pageSize < 1 || pageSize > maxSize)
            throw new ApiException(400, "page or pageSize is malformed.");
    }

    public static bool HasAtMostFourDecimals(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero) == value;

    public static DateTime? ParseDate(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new ApiException(400, $"{field} must be in yyyy-MM-dd format.");
        return d;
    }
}

// 10. FefoHelper —— 快照 BOM 计算 & FEFO 批次评估（工单详情/领料进度/领料/发料共用）
public static class FefoHelper
{
    public sealed record SnapshotMaterial(
        int BomLineId,
        int MaterialId,
        string MaterialCode,
        string MaterialName,
        int UnitId,
        string UnitCode,
        string UnitName,
        decimal RequiredQty,
        decimal IssuedQty,
        decimal RemainingToIssueQty,
        bool IsSubstitute);

    public sealed record EvaluatedLot(
        int LotId,
        int MaterialId,
        string LotNo,
        string? ProductionDate,
        string? ExpiryDate,
        DateTime? ExpiryDateVal,
        decimal OnHandQty,
        decimal ReservedQty,
        decimal AvailableQty,
        string StatusCode,
        string QcStatusCode,
        bool Eligible,
        string? IneligibleReason,
        int IneligibleRank,
        bool Recommended);

    /// <summary>严格按工单快照 BOM 与快照损耗率计算物料需求，绝不读取产品当前最新 BOM。</summary>
    public static List<SnapshotMaterial> GetSnapshotMaterials(SqlConnection conn, SqlTransaction? tx, int workOrderId, int snapshotBomId, decimal plannedQty)
    {
        var baseQty = Convert.ToDecimal(Db.Scalar(conn, tx, "SELECT base_qty FROM md_bom WHERE id = @1", snapshotBomId) ?? 1m);
        if (baseQty <= 0) baseQty = 1m;

        var rows = Db.Rows(conn, tx, @"
SELECT bl.id AS bom_line_id,
       COALESCE(wom.material_id, bl.component_material_id) AS material_id,
       m.code AS material_code, m.name AS material_name,
       u.id AS unit_id, u.code AS unit_code, u.name AS unit_name,
       bl.qty_per_base,
       COALESCE(wom.snapshot_loss_rate, bl.loss_rate) AS loss_rate,
       ISNULL(wom.issued_qty, 0) AS issued_qty,
       COALESCE(wom.is_substitute, bl.is_alternate) AS is_substitute
FROM md_bom_line bl
LEFT JOIN wo_work_order_material wom ON wom.work_order_id = @1 AND wom.bom_line_id = bl.id
JOIN md_material m ON m.id = COALESCE(wom.material_id, bl.component_material_id)
JOIN dim_unit u    ON u.id = COALESCE(wom.unit_id, bl.unit_id)
WHERE bl.bom_id = @2
ORDER BY bl.seq_no ASC", workOrderId, snapshotBomId);

        var list = new List<SnapshotMaterial>();
        foreach (var r in rows)
        {
            var required = decimal.Round(plannedQty / baseQty * r.Dec("qty_per_base") * (1m + r.Dec("loss_rate")), 4, MidpointRounding.AwayFromZero);
            var issued = r.Dec("issued_qty");
            list.Add(new SnapshotMaterial(
                r.Int("bom_line_id"),
                r.Int("material_id"),
                r.Str("material_code"),
                r.Str("material_name"),
                r.Int("unit_id"),
                r.Str("unit_code"),
                r.Str("unit_name"),
                required,
                issued,
                Math.Max(0m, required - issued),
                r.Bool("is_substitute")));
        }
        return list;
    }

    public static List<EvaluatedLot> EvaluateLots(SqlConnection conn, SqlTransaction? tx, int materialId, DateTime businessDate)
    {
        var bd = businessDate.Date;
        var rows = Db.Rows(conn, tx, @"
SELECT l.id AS lot_id, l.material_id, l.lot_no, l.production_date, l.expiry_date,
       ls.code AS status_code, ls.is_available, ls.is_hold,
       qr.code AS qc_status_code,
       ISNULL(sb.on_hand_qty, 0) AS on_hand_qty,
       ISNULL(sb.reserved_qty, 0) AS reserved_qty,
       CASE WHEN EXISTS (
           SELECT 1 FROM inv_lot_hold lh JOIN dim_hold_status hs ON hs.id = lh.status_id
           WHERE lh.lot_id = l.id AND hs.code = 'ACTIVE'
       ) OR EXISTS (
           SELECT 1 FROM qc_hold qh JOIN dim_hold_status hs ON hs.id = qh.hold_status_id
           WHERE qh.lot_id = l.id AND hs.code = 'ACTIVE'
       ) THEN 1 ELSE 0 END AS has_active_hold
FROM inv_material_lot l
JOIN dim_lot_status ls ON ls.id = l.status_id
JOIN dim_qc_result qr  ON qr.id = l.qc_status_id
LEFT JOIN (
    SELECT lot_id, SUM(on_hand_qty) AS on_hand_qty, SUM(reserved_qty) AS reserved_qty
    FROM inv_stock_balance GROUP BY lot_id
) sb ON sb.lot_id = l.id
WHERE l.material_id = @1 AND l.is_deleted = 0", materialId);

        var items = new List<EvaluatedLot>();
        foreach (var r in rows)
        {
            var exp = r.Date("expiry_date")?.Date;
            var onHand = r.Dec("on_hand_qty");
            var reserved = r.Dec("reserved_qty");
            var avail = Math.Max(0m, onHand - reserved);
            var statusCode = r.Str("status_code");
            var qcCode = r.Str("qc_status_code");

            var isExpired = (exp.HasValue && exp.Value < bd) || statusCode == "EXPIRED";
            var isFrozen = r.Bool("has_active_hold") || r.Bool("is_hold") || statusCode == "HOLD";
            var isQcFail = qcCode != "PASS";
            var isZeroStock = avail <= 0m;
            var isOther = !r.Bool("is_available");

            var eligible = !isExpired && !isFrozen && !isQcFail && !isZeroStock && !isOther;
            string? reason = null;
            var rank = 0;
            if (!eligible)
            {
                if (isExpired) { reason = "EXPIRED"; rank = 1; }
                else if (isFrozen) { reason = "FROZEN"; rank = 2; }
                else if (isQcFail) { reason = "QC_FAIL"; rank = 3; }
                else if (isZeroStock) { reason = "ZERO_STOCK"; rank = 4; }
                else { reason = "OTHER"; rank = 5; }
            }

            items.Add(new EvaluatedLot(
                r.Int("lot_id"), r.Int("material_id"), r.Str("lot_no"),
                r.DateText("production_date"), r.DateText("expiry_date"), exp,
                onHand, reserved, avail, statusCode, qcCode, eligible, reason, rank, false));
        }

        // 可用优先：先到期先出，无到期日放最后，同日按批次号升序；不可用按 已过期→冻结→质检不合格→库存为零→其他，同组按批次号升序
        var sorted = items
            .OrderByDescending(x => x.Eligible)
            .ThenBy(x => x.Eligible ? (x.ExpiryDateVal.HasValue ? 0 : 1) : x.IneligibleRank)
            .ThenBy(x => x.Eligible ? (x.ExpiryDateVal ?? DateTime.MaxValue) : DateTime.MaxValue)
            .ThenBy(x => x.LotNo, StringComparer.Ordinal)
            .ToList();

        for (var i = 0; i < sorted.Count; i++)
        {
            if (sorted[i].Eligible)
            {
                sorted[i] = sorted[i] with { Recommended = true };
                break;
            }
        }

        return sorted;
    }

    public static EvaluatedLot? EvaluateSingleLot(SqlConnection conn, SqlTransaction? tx, int lotId, DateTime businessDate)
    {
        var matId = Db.Scalar(conn, tx, "SELECT material_id FROM inv_material_lot WHERE id = @1 AND is_deleted = 0", lotId);
        if (matId == null) return null;
        return EvaluateLots(conn, tx, Convert.ToInt32(matId), businessDate).FirstOrDefault(x => x.LotId == lotId);
    }
}
