using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1.Controllers;

[ApiController]
public sealed class ExceptionsController : ApiControllerBase
{
    private static readonly Dictionary<string, int> StatusNameToId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Submitted"] = 2,
        ["Acknowledged"] = 8,
        ["Assigned"] = 9,
        ["In progress"] = 10,
        ["Closed"] = 7,
        ["Cancelled"] = 6
    };

    private static readonly Dictionary<int, string> StatusIdToName = new()
    {
        [2] = "Submitted",
        [8] = "Acknowledged",
        [9] = "Assigned",
        [10] = "In progress",
        [7] = "Closed",
        [6] = "Cancelled"
    };

    /// <summary>1.9.1 Report an exception: POST /api/v1/exceptions</summary>
    [HttpPost("api/v1/exceptions")]
    public async Task<IActionResult> Report()
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        var typeCode = Validate.GetRequiredString(body, "typeCode");
        var severityCode = Validate.GetRequiredString(body, "severityCode");
        var description = Validate.GetRequiredString(body, "description");
        var batchNo = Validate.GetOptionalString(body, "batchNo")?.Trim();

        if (description.Length < 10 || description.Length > 500)
            return Error(400, "description must be 10 to 500 characters.");

        var rawPhotoUrls = new List<string>();
        if (body.TryGetProperty("photoUrls", out var photosEl) && photosEl.ValueKind != JsonValueKind.Null)
        {
            if (photosEl.ValueKind != JsonValueKind.Array)
                return Error(400, "photoUrls must be an array.");

            foreach (var pEl in photosEl.EnumerateArray())
            {
                if (pEl.ValueKind != JsonValueKind.String)
                    return Error(422, "Every photo URL must be a string.");
                rawPhotoUrls.Add(pEl.GetString() ?? "");
            }

            if (rawPhotoUrls.Count > 3)
                return Error(400, "At most 3 photoUrls may be supplied.");
        }

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run("exceptions:create", User.UserId, idemKey, canonical, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                var typeRow = Db.First(conn, tx, @"
SELECT td.id
FROM dim_type_detail td
JOIN dim_type_main tm ON tm.id = td.main_id
WHERE tm.group_code = 'EXC_TYPE' AND LOWER(td.code) = LOWER(@1) AND td.is_active = 1", typeCode);
                if (typeRow == null)
                    throw new ApiException(422, $"Exception type '{typeCode}' is unknown or inactive.");

                var sevRow = Db.First(conn, tx, @"
SELECT sd.id, sd.code
FROM dim_severity_detail sd
JOIN dim_severity_main sm ON sm.id = sd.main_id
WHERE sm.group_code = 'ISSUE_SEVERITY' AND LOWER(sd.code) = LOWER(@1) AND sd.is_active = 1", severityCode);
                if (sevRow == null)
                    throw new ApiException(422, $"Severity '{severityCode}' is unknown or inactive.");

                var resolvedPhotos = new List<(string Url, string FileName, string FileType, int FileSize)>();
                foreach (var url in rawPhotoUrls)
                {
                    if (!FileStorage.TryResolveUploadedPhoto(url, out var normUrl, out var fname, out var ftype, out var fsize))
                        throw new ApiException(422, $"Invalid or non-existent photo URL: '{url}'.");
                    resolvedPhotos.Add((normUrl, fname, ftype, fsize));
                }

                var storeId = User.StoreId;
                int? batchId = null;
                string? actualBatchNo = null;

                if (!string.IsNullOrWhiteSpace(batchNo))
                {
                    var batch = Db.First(conn, tx,
                        "SELECT id, batch_no, store_id FROM prd_bake_batch_main WHERE LOWER(batch_no) = LOWER(@1) AND is_deleted = 0",
                        batchNo);
                    if (batch == null)
                        throw new ApiException(404, $"Batch '{batchNo}' does not exist.");

                    if (!User.CanAccessStore(batch.Int("store_id")))
                        throw new ApiException(403, "Batch is outside your data scope.");

                    batchId = batch.Int("id");
                    actualBatchNo = batch.Str("batch_no");
                    storeId = batch.Int("store_id");
                }

                var now = DateTime.Now;
                var businessDate = now.Date;
                var exceptionNo = Db.NextDailyNo(conn, tx, "exc_exception_main", "exception_no", "EX", businessDate, 4);

                var excId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO exc_exception_main (exception_no, store_id, exception_type_detail_id, severity_detail_id, status_detail_id, work_date, reported_by, assigned_to, batch_id, description, created_at, closed_at)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, 2, @5, @6, NULL, @7, @8, @9, NULL)",
                    exceptionNo, storeId, typeRow.Int("id"), sevRow.Int("id"),
                    businessDate, User.EmployeeId, batchId, description, now));

                Db.NonQuery(conn, tx, @"
INSERT INTO exc_exception_detail (exception_id, location_text, station_id, impact_text, root_cause, corrective_action, photo_url)
VALUES (@1, '', NULL, '', NULL, NULL, @2)",
                    excId, resolvedPhotos.Count > 0 ? resolvedPhotos[0].Url : null);

                Db.NonQuery(conn, tx, @"
INSERT INTO exc_exception_history (exception_id, seq_no, action_code, from_status_id, to_status_id, employee_id, action_time, note)
VALUES (@1, 1, 'REPORT', NULL, 2, @2, @3, NULL)",
                    excId, User.EmployeeId, now);

                foreach (var p in resolvedPhotos)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO exc_attachment (exception_id, file_name, file_url, file_type, file_size, uploaded_by, uploaded_at)
VALUES (@1, @2, @3, @4, @5, @6, @7)",
                        excId, p.FileName, p.Url, p.FileType, p.FileSize, User.EmployeeId, now);
                }

                Db.WriteAudit(
                    conn, tx,
                    User.EmployeeId,
                    "EXCEPTION_REPORT",
                    "exc_exception_main",
                    excId,
                    null,
                    new { exceptionNo, status = "Submitted", severityCode = sevRow.Str("code"), batchNo = actualBatchNo },
                    null,
                    now);

                return new
                {
                    exceptionId = excId,
                    exceptionNo,
                    status = "Submitted",
                    severityCode = sevRow.Str("code"),
                    batchNo = actualBatchNo,
                    createdAt = Validate.FormatDateTime(now)
                };
            });
        });
    }

    /// <summary>1.9.2 Transition an exception: POST /api/v1/exceptions/{id}/transitions</summary>
    [HttpPost("api/v1/exceptions/{id:int}/transitions")]
    public async Task<IActionResult> Transition(int id)
    {
        // Role check BEFORE existence lookup
        if (!User.IsGlobalOrRole("STORE_MANAGER"))
            return Error(403, "Only STORE_MANAGER or global roles may transition an exception.");

        var body = await Validate.ReadJsonObjectAsync(Request);
        var action = Validate.GetRequiredString(body, "action").ToUpperInvariant();
        if (action is not ("ACKNOWLEDGE" or "ASSIGN" or "START" or "CLOSE" or "CANCEL"))
            return Error(400, "action must be ACKNOWLEDGE, ASSIGN, START, CLOSE or CANCEL.");

        var assigneeNo = Validate.GetOptionalString(body, "assigneeEmployeeNo")?.Trim();
        var note = Validate.GetOptionalString(body, "note")?.Trim();

        if (action == "ASSIGN" && string.IsNullOrWhiteSpace(assigneeNo))
            return Error(400, "assigneeEmployeeNo is required when action is ASSIGN.");

        if (action is "CLOSE" or "CANCEL")
        {
            if (string.IsNullOrWhiteSpace(note) || note.Length < 5 || note.Length > 200)
                return Error(400, "note is required for CLOSE or CANCEL and must be 5 to 200 characters.");
        }
        else if (note != null && note.Length > 200)
        {
            return Error(400, "note must not exceed 200 characters.");
        }

        var result = Db.Transaction((conn, tx) =>
        {
            Db.AppLock(conn, tx, $"EXC:{id}");

            var exc = Db.First(conn, tx, @"
SELECT e.id, e.exception_no, e.store_id, e.status_detail_id, e.assigned_to, e.closed_at
FROM exc_exception_main e WITH (UPDLOCK, HOLDLOCK)
WHERE e.id = @1", id);

            if (exc == null)
                throw new ApiException(404, $"Exception {id} does not exist.");

            var storeId = exc.Int("store_id");
            if (!User.CanAccessStore(storeId))
                throw new ApiException(403, "Exception is outside your data scope.");

            var curStatusId = exc.Int("status_detail_id");
            int targetStatusId = (curStatusId, action) switch
            {
                (2, "ACKNOWLEDGE") => 8,  // Submitted -> Acknowledged
                (8, "ASSIGN") => 9,       // Acknowledged -> Assigned
                (9, "START") => 10,       // Assigned -> In progress
                (10, "CLOSE") => 7,       // In progress -> Closed
                (2, "CANCEL") => 6,       // Submitted -> Cancelled
                (8, "CANCEL") => 6,       // Acknowledged -> Cancelled
                _ => -1
            };

            if (targetStatusId == -1)
                throw new ApiException(409, $"Action '{action}' is not allowed from current status '{StatusIdToName.GetValueOrDefault(curStatusId, "Unknown")}'.");

            int? newAssignedId = exc.IntOrNull("assigned_to");
            string? assignedEmployeeNo = null;

            if (action == "ASSIGN")
            {
                var emp = Db.First(conn, tx,
                    "SELECT id, employee_no, store_id, is_active FROM org_employee WHERE LOWER(employee_no) = LOWER(@1)",
                    assigneeNo);
                if (emp == null)
                    throw new ApiException(404, $"Assignee employee '{assigneeNo}' does not exist.");
                if (emp.Int("store_id") != storeId)
                    throw new ApiException(403, "Assignee employee does not belong to the exception's store.");
                if (!emp.Bool("is_active"))
                    throw new ApiException(422, $"Assignee employee '{assigneeNo}' is inactive.");

                newAssignedId = emp.Int("id");
                assignedEmployeeNo = emp.Str("employee_no");
            }
            else if (newAssignedId.HasValue)
            {
                assignedEmployeeNo = Convert.ToString(Db.Scalar(conn, tx,
                    "SELECT employee_no FROM org_employee WHERE id = @1", newAssignedId.Value));
            }

            var now = DateTime.Now;
            DateTime? closedAt = exc.Date("closed_at");
            if (targetStatusId is 7 or 6)
                closedAt = now;

            Db.NonQuery(conn, tx, @"
UPDATE exc_exception_main
SET status_detail_id = @1, assigned_to = @2, closed_at = @3
WHERE id = @4",
                targetStatusId, newAssignedId, closedAt, id);

            var nextSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) + 1 FROM exc_exception_history WITH (UPDLOCK, HOLDLOCK) WHERE exception_id = @1",
                id) ?? 1);

            Db.NonQuery(conn, tx, @"
INSERT INTO exc_exception_history (exception_id, seq_no, action_code, from_status_id, to_status_id, employee_id, action_time, note)
VALUES (@1, @2, @3, @4, @5, @6, @7, @8)",
                id, nextSeq, action, curStatusId, targetStatusId, User.EmployeeId, now, note);

            var fromName = StatusIdToName.GetValueOrDefault(curStatusId, "");
            var toName = StatusIdToName[targetStatusId];

            Db.WriteAudit(
                conn, tx,
                User.EmployeeId,
                $"EXCEPTION_{action}",
                "exc_exception_main",
                id,
                new { status = fromName },
                new { status = toName, assignedTo = assignedEmployeeNo },
                note,
                now);

            return new
            {
                exceptionId = id,
                exceptionNo = exc.Str("exception_no"),
                status = toName,
                assignedTo = assignedEmployeeNo,
                closedAt = closedAt.HasValue ? Validate.FormatDateTime(closedAt.Value) : null,
                actionTime = Validate.FormatDateTime(now)
            };
        });

        return Ok(result);
    }

    /// <summary>1.9.3 List and query exceptions: GET /api/v1/exceptions</summary>
    [HttpGet("api/v1/exceptions")]
    public IActionResult List(
        [FromQuery] string? status,
        [FromQuery] string? typeCode,
        [FromQuery] string? severityCode,
        [FromQuery] string? fromDate,
        [FromQuery] string? toDate,
        [FromQuery] string? batchNo,
        [FromQuery] string? keyword,
        [FromQuery] string? overdueOnly,
        [FromQuery] string? storeCode,
        [FromQuery] string? page,
        [FromQuery] string? pageSize)
    {
        var pageNum = Validate.ParsePage(page);
        var sizeNum = Validate.ParsePageSize(pageSize);
        var fromDt = Validate.ParseDate(fromDate, "fromDate");
        var toDt = Validate.ParseDate(toDate, "toDate");
        var onlyOverdue = Validate.ParseBool(overdueOnly, "overdueOnly", false);

        if (fromDt.HasValue && toDt.HasValue && fromDt.Value > toDt.Value)
            return Error(400, "fromDate must not be after toDate.");

        int? statusId = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!StatusNameToId.TryGetValue(status.Trim(), out var sid))
                return Error(400, "Invalid status filter.");
            statusId = sid;
        }

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        int? typeId = null;
        if (!string.IsNullOrWhiteSpace(typeCode))
        {
            var tr = Db.First(conn, null, @"
SELECT td.id FROM dim_type_detail td
JOIN dim_type_main tm ON tm.id = td.main_id
WHERE tm.group_code = 'EXC_TYPE' AND LOWER(td.code) = LOWER(@1)", typeCode.Trim());
            if (tr == null) return Error(400, "Invalid typeCode filter.");
            typeId = tr.Int("id");
        }

        int? sevId = null;
        if (!string.IsNullOrWhiteSpace(severityCode))
        {
            var sr = Db.First(conn, null, @"
SELECT sd.id FROM dim_severity_detail sd
JOIN dim_severity_main sm ON sm.id = sd.main_id
WHERE sm.group_code = 'ISSUE_SEVERITY' AND LOWER(sd.code) = LOWER(@1)", severityCode.Trim());
            if (sr == null) return Error(400, "Invalid severityCode filter.");
            sevId = sr.Int("id");
        }

        int? filterStoreId = null;
        if (!string.IsNullOrWhiteSpace(storeCode))
        {
            var st = Db.First(conn, null,
                "SELECT id FROM org_store_main WHERE LOWER(store_code) = LOWER(@1)", storeCode.Trim());
            if (st == null)
            {
                if (!User.IsGlobal)
                    return Error(403, "Store filter is outside your data scope.");
                return Ok(new { page = pageNum, pageSize = sizeNum, total = 0, items = Array.Empty<object>() });
            }
            if (!User.CanAccessStore(st.Int("id")))
                return Error(403, "Store filter is outside your data scope.");
            filterStoreId = st.Int("id");
        }

        var refTime = DateTime.Now;
        var where = new List<string> { User.StoreScopeSql("e") };
        var args = new List<object?>();

        if (statusId.HasValue)
        {
            args.Add(statusId.Value);
            where.Add($"e.status_detail_id = @{args.Count}");
        }
        if (typeId.HasValue)
        {
            args.Add(typeId.Value);
            where.Add($"e.exception_type_detail_id = @{args.Count}");
        }
        if (sevId.HasValue)
        {
            args.Add(sevId.Value);
            where.Add($"e.severity_detail_id = @{args.Count}");
        }
        if (filterStoreId.HasValue)
        {
            args.Add(filterStoreId.Value);
            where.Add($"e.store_id = @{args.Count}");
        }
        if (fromDt.HasValue)
        {
            args.Add(fromDt.Value.Date);
            where.Add($"e.work_date >= @{args.Count}");
        }
        if (toDt.HasValue)
        {
            args.Add(toDt.Value.Date);
            where.Add($"e.work_date <= @{args.Count}");
        }
        if (!string.IsNullOrWhiteSpace(batchNo))
        {
            args.Add(batchNo.Trim());
            where.Add($"LOWER(b.batch_no) = LOWER(@{args.Count})");
        }
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            args.Add($"%{keyword.Trim()}%");
            where.Add($"(e.exception_no LIKE @{args.Count} OR e.description LIKE @{args.Count})");
        }

        var whereClause = string.Join(" AND ", where);

        var rows = Db.Rows(conn, null, $@"
SELECT e.id, e.exception_no, td.code AS type_code, sd.code AS severity_code,
       e.status_detail_id, st.name AS status_name, b.batch_no,
       e.description, e.created_at, e.closed_at
FROM exc_exception_main e
JOIN dim_type_detail td     ON td.id = e.exception_type_detail_id
JOIN dim_severity_detail sd ON sd.id = e.severity_detail_id
JOIN dim_status_detail st   ON st.id = e.status_detail_id
LEFT JOIN prd_bake_batch_main b ON b.id = e.batch_id
WHERE {whereClause}
ORDER BY e.created_at DESC, e.id DESC", args.ToArray());

        var computed = new List<object>();
        foreach (var r in rows)
        {
            var createdAt = r.Date("created_at")!.Value;
            var closedAt = r.Date("closed_at");
            var stId = r.Int("status_detail_id");
            var isOverdue = stId == 2 && (refTime - createdAt).TotalMinutes > 120.0;
            if (onlyOverdue && !isOverdue) continue;

            var endRef = closedAt ?? refTime;
            var minutesOpen = Math.Max(0, (int)Math.Floor((endRef - createdAt).TotalMinutes));

            computed.Add(new
            {
                exceptionId = r.Int("id"),
                exceptionNo = r.Str("exception_no"),
                typeCode = r.Str("type_code"),
                severityCode = r.Str("severity_code"),
                status = r.Str("status_name"),
                batchNo = r.StrOrNull("batch_no"),
                description = r.Str("description"),
                createdAt = Validate.FormatDateTime(createdAt),
                minutesOpen,
                overdue = isOverdue
            });
        }

        var total = computed.Count;
        var items = computed.Skip((pageNum - 1) * sizeNum).Take(sizeNum).ToList();

        return Ok(new { page = pageNum, pageSize = sizeNum, total, items });
    }

    /// <summary>1.9.3 Get exception detail: GET /api/v1/exceptions/{id}</summary>
    [HttpGet("api/v1/exceptions/{id:int}")]
    public IActionResult Detail(int id)
    {
        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var r = Db.First(conn, null, @"
SELECT e.id, e.exception_no, e.store_id, td.code AS type_code, sd.code AS severity_code,
       e.status_detail_id, st.name AS status_name, b.batch_no,
       e.description, e.work_date, e.created_at, e.closed_at,
       rep.employee_no AS reported_by,
       asg.employee_no AS assigned_to,
       ed.photo_url AS fallback_photo
FROM exc_exception_main e
JOIN dim_type_detail td     ON td.id = e.exception_type_detail_id
JOIN dim_severity_detail sd ON sd.id = e.severity_detail_id
JOIN dim_status_detail st   ON st.id = e.status_detail_id
JOIN org_employee rep       ON rep.id = e.reported_by
LEFT JOIN org_employee asg  ON asg.id = e.assigned_to
LEFT JOIN prd_bake_batch_main b ON b.id = e.batch_id
LEFT JOIN exc_exception_detail ed ON ed.exception_id = e.id
WHERE e.id = @1", id);

        if (r == null)
            return Error(404, $"Exception {id} does not exist.");

        if (!User.CanAccessStore(r.Int("store_id")))
            return Error(403, "Exception is outside your data scope.");

        var refTime = DateTime.Now;
        var createdAt = r.Date("created_at")!.Value;
        var closedAt = r.Date("closed_at");
        var isOverdue = r.Int("status_detail_id") == 2 && (refTime - createdAt).TotalMinutes > 120.0;
        var endRef = closedAt ?? refTime;
        var minutesOpen = Math.Max(0, (int)Math.Floor((endRef - createdAt).TotalMinutes));

        var attRows = Db.Rows(conn, null,
            "SELECT file_url FROM exc_attachment WHERE exception_id = @1 ORDER BY id ASC", id);
        var photos = attRows.Select(a => a.Str("file_url")).ToList();
        if (photos.Count == 0 && !string.IsNullOrWhiteSpace(r.StrOrNull("fallback_photo")))
            photos.Add(r.Str("fallback_photo"));

        var histRows = Db.Rows(conn, null, @"
SELECT h.seq_no, h.action_code,
       fs.name AS from_status,
       ts.name AS to_status,
       emp.employee_no,
       h.action_time,
       h.note
FROM exc_exception_history h
LEFT JOIN dim_status_detail fs ON fs.id = h.from_status_id
JOIN dim_status_detail ts      ON ts.id = h.to_status_id
JOIN org_employee emp          ON emp.id = h.employee_id
WHERE h.exception_id = @1
ORDER BY h.seq_no ASC", id);

        var history = histRows.Select(h => new
        {
            seqNo = h.Int("seq_no"),
            action = h.Str("action_code"),
            fromStatus = h.StrOrNull("from_status"),
            toStatus = h.Str("to_status"),
            employeeNo = h.Str("employee_no"),
            actionTime = h.DateTimeText("action_time"),
            note = h.StrOrNull("note")
        }).ToList();

        return Ok(new
        {
            exceptionId = r.Int("id"),
            exceptionNo = r.Str("exception_no"),
            typeCode = r.Str("type_code"),
            severityCode = r.Str("severity_code"),
            status = r.Str("status_name"),
            batchNo = r.StrOrNull("batch_no"),
            description = r.Str("description"),
            createdAt = Validate.FormatDateTime(createdAt),
            minutesOpen,
            overdue = isOverdue,
            workDate = r.DateText("work_date"),
            reportedBy = r.Str("reported_by"),
            assignedTo = r.StrOrNull("assigned_to"),
            closedAt = closedAt.HasValue ? Validate.FormatDateTime(closedAt.Value) : null,
            photos,
            history
        });
    }
}
