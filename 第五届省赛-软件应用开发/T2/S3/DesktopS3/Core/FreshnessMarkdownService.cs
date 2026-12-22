using System.Data;
using Microsoft.Data.SqlClient;

namespace DesktopS3.Core;

public sealed record FreshnessEval(
    double Share,           // 0.0 to 1.0
    double SharePct,        // 0.0 to 100.0
    int RemainingMinutes,   // >= 0
    string Grade,           // "A", "B", "C", "D"
    int MarkdownLevel,      // 0, 1, 2
    decimal DiscountPct);   // 0, 20, 40

public sealed record ActiveLabelInfo(
    int MarkdownId,
    string MarkdownNo,
    int MarkdownLevel,
    decimal OriginalPrice,
    decimal MarkdownPrice,
    decimal DiscountPct,
    DateTime EffectiveFrom,
    DateTime EffectiveTo)
{
    public string DisplayText => $"L{MarkdownLevel} ({DiscountPct:0}% off)";
}

public sealed record FreshnessBatchRow(
    int BatchId,
    string BatchNo,
    int ProductId,
    string ProductName,
    DateTime? BakedAt,
    DateTime? ExpiryAt,
    int RemainingMinutes,
    double RemainingSharePct,
    string Grade,
    int TargetMarkdownLevel,
    decimal TargetDiscountPct,
    decimal? OriginalPrice,
    decimal? MarkdownPrice,
    decimal? CostPrice,
    ActiveLabelInfo? CurrentLabel,
    decimal GoodQty,
    decimal SoldQty,
    decimal AvailableQty,
    bool CanApplyMarkdown,
    bool CanWithdraw);

public sealed record FreshnessSnapshot(
    DateTime ReferenceTime,
    int OnShelfCount,
    int GradeACount,
    int ActiveLabelCount,
    int GradeDCount,
    int BcdCount,
    List<FreshnessBatchRow> Rows);

/// <summary>
/// 1.8 Freshness & Markdown grading, listing, markdown application, and withdrawal service.
/// </summary>
public static class FreshnessMarkdownService
{
    /// <summary>
    /// Computes remaining shelf-life share in [0%, 100%] and freshness grade A/B/C/D per spec 1.8.
    /// </summary>
    public static FreshnessEval EvaluateFreshness(DateTime? bakedAt, DateTime? expiryAt, DateTime refTime)
    {
        if (!bakedAt.HasValue || !expiryAt.HasValue)
            return new FreshnessEval(0.0, 0.0, 0, "D", 0, 0m);

        var totalMinutes = (expiryAt.Value - bakedAt.Value).TotalMinutes;
        var remRawMinutes = (expiryAt.Value - refTime).TotalMinutes;
        var remMinutes = Math.Max(0, (int)Math.Floor(remRawMinutes));

        double share;
        if (totalMinutes <= 0)
            share = remRawMinutes > 0 ? 1.0 : 0.0;
        else
            share = Math.Clamp(remRawMinutes / totalMinutes, 0.0, 1.0);

        var sharePct = Math.Round(share * 100.0, 1, MidpointRounding.AwayFromZero);

        if (share >= 0.60)
            return new FreshnessEval(share, sharePct, remMinutes, "A", 0, 0m);
        if (share >= 0.30)
            return new FreshnessEval(share, sharePct, remMinutes, "B", 1, 20m);
        if (share >= 0.10)
            return new FreshnessEval(share, sharePct, remMinutes, "C", 2, 40m);

        return new FreshnessEval(share, sharePct, remMinutes, "D", 0, 0m);
    }

    public static FreshnessSnapshot GetSnapshot(CurrentUser user, int storeId, DateTime now)
    {
        var bizDate = now.Date;
        using var conn = Db.Open();

        const string sql = """
            SELECT b.id, b.batch_no, b.product_id, p.product_name,
                   b.baked_at, b.expiry_at, b.good_qty, b.markdown_level,
                   ISNULL(sold.sold_qty, 0) AS sold_qty,
                   pr.list_price, pr.cost_price,
                   md.id AS md_id, md.markdown_no, md.markdown_level AS md_level,
                   md.original_price AS md_orig_price, md.markdown_price AS md_price,
                   ISNULL(mdd.discount_pct, CASE md.markdown_level WHEN 1 THEN 20 WHEN 2 THEN 40 ELSE 0 END) AS md_disc,
                   md.effective_from, md.effective_to
            FROM prd_bake_batch_main b
            JOIN md_product_main p ON p.id = b.product_id
            OUTER APPLY (
                SELECT SUM(l.qty) AS sold_qty
                FROM sal_sales_order_line l
                JOIN sal_sales_order o ON o.id = l.order_id
                WHERE l.batch_id = b.id AND o.status_detail_id = @paidStatus
            ) sold
            OUTER APPLY (
                SELECT TOP 1 pp.list_price, pp.cost_price
                FROM md_product_price pp
                WHERE pp.store_id = b.store_id AND pp.product_id = b.product_id
                  AND pp.effective_from <= @bizDate
                  AND (pp.effective_to IS NULL OR pp.effective_to >= @bizDate)
                ORDER BY pp.effective_from DESC, pp.id DESC
            ) pr
            OUTER APPLY (
                SELECT TOP 1 m.id, m.markdown_no, m.markdown_level, m.original_price, m.markdown_price,
                             m.effective_from, m.effective_to
                FROM sal_markdown_main m
                WHERE m.batch_id = b.id
                  AND m.status_detail_id = @approvedStatus
                  AND m.effective_from <= @now
                  AND m.effective_to >= @now
                ORDER BY m.id DESC
            ) md
            OUTER APPLY (
                SELECT TOP 1 d.discount_pct
                FROM sal_markdown_detail d
                WHERE d.markdown_id = md.id
                ORDER BY d.id ASC
            ) mdd
            WHERE b.store_id = @storeId
              AND b.status_detail_id = @onShelfStatus
              AND b.is_deleted = 0
            ORDER BY b.expiry_at ASC, b.batch_no ASC
            """;

        var canAct = user.CanApplyMarkdownOrWithdraw(storeId);
        var rows = Db.Query(conn, sql, r =>
        {
            var batchId = r.GetInt32(0);
            var batchNo = r.GetString(1);
            var productId = r.GetInt32(2);
            var productName = r.GetString(3);
            var bakedAt = r.IsDBNull(4) ? (DateTime?)null : r.GetDateTime(4);
            var expiryAt = r.IsDBNull(5) ? (DateTime?)null : r.GetDateTime(5);
            var goodQty = r.GetDecimal(6);
            var soldQty = r.GetDecimal(8);
            var origPrice = r.IsDBNull(9) ? (decimal?)null : r.GetDecimal(9);
            var costPrice = r.IsDBNull(10) ? (decimal?)null : r.GetDecimal(10);

            ActiveLabelInfo? activeLabel = null;
            if (!r.IsDBNull(11))
            {
                activeLabel = new ActiveLabelInfo(
                    r.GetInt32(11),
                    r.GetString(12),
                    r.GetInt32(13),
                    r.GetDecimal(14),
                    r.GetDecimal(15),
                    r.GetDecimal(16),
                    r.GetDateTime(17),
                    r.GetDateTime(18));
            }

            var eval = EvaluateFreshness(bakedAt, expiryAt, now);
            var availQty = goodQty - soldQty;

            decimal? mdPrice = null;
            if (activeLabel != null)
            {
                mdPrice = activeLabel.MarkdownPrice;
            }
            else if (origPrice.HasValue && eval.Grade is "B" or "C")
            {
                mdPrice = Math.Round(origPrice.Value * (1m - eval.DiscountPct / 100m), 2, MidpointRounding.AwayFromZero);
            }

            var canApplyMd = canAct && availQty > 0m && eval.Grade is "B" or "C" && activeLabel == null && origPrice.HasValue;
            var canWithdraw = canAct && availQty > 0m && eval.Grade == "D";

            return new FreshnessBatchRow(
                batchId, batchNo, productId, productName,
                bakedAt, expiryAt, eval.RemainingMinutes, eval.SharePct,
                eval.Grade, eval.MarkdownLevel, eval.DiscountPct,
                origPrice, mdPrice, costPrice,
                activeLabel, goodQty, soldQty, availQty,
                canApplyMd, canWithdraw);
        }, null,
        Db.Param("@storeId", storeId),
        Db.Param("@bizDate", bizDate),
        Db.Param("@now", now),
        Db.Param("@paidStatus", DictIds.PayPaid),
        Db.Param("@approvedStatus", DictIds.StApproved),
        Db.Param("@onShelfStatus", DictIds.BatchOnShelf));

        var gradeACount = rows.Count(x => x.Grade == "A");
        var activeLabelCount = rows.Count(x => x.CurrentLabel != null);
        var gradeDCount = rows.Count(x => x.Grade == "D");
        var bcdCount = rows.Count(x => x.Grade is "B" or "C" or "D");

        return new FreshnessSnapshot(now, rows.Count, gradeACount, activeLabelCount, gradeDCount, bcdCount, rows);
    }

    public static string ApplyMarkdown(CurrentUser user, int storeId, int batchId)
    {
        if (!user.CanApplyMarkdownOrWithdraw(storeId))
            throw new BusinessException("You do not have permission to apply markdown labels for this store.");

        var now = BizClock.ReferenceTime();
        var bizDate = now.Date;

        using var conn = Db.Open();
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var batch = Db.QueryFirstOrDefault(conn, """
                SELECT b.id, b.batch_no, b.store_id, s.store_code, b.product_id, b.good_qty,
                       b.status_detail_id, b.baked_at, b.expiry_at, b.is_deleted
                FROM prd_bake_batch_main b WITH (UPDLOCK, HOLDLOCK)
                JOIN org_store_main s ON s.id = b.store_id
                WHERE b.id = @batchId AND b.store_id = @storeId
                """, r => new
            {
                Id = r.GetInt32(0),
                BatchNo = r.GetString(1),
                StoreId = r.GetInt32(2),
                StoreCode = r.GetString(3),
                ProductId = r.GetInt32(4),
                GoodQty = r.GetDecimal(5),
                StatusId = r.GetInt32(6),
                BakedAt = r.IsDBNull(7) ? (DateTime?)null : r.GetDateTime(7),
                ExpiryAt = r.IsDBNull(8) ? (DateTime?)null : r.GetDateTime(8),
                IsDeleted = r.GetBoolean(9)
            }, tx, Db.Param("@batchId", batchId), Db.Param("@storeId", storeId));

            if (batch == null || batch.IsDeleted)
                throw new BusinessException("Batch not found in the active store.");
            if (batch.StatusId != DictIds.BatchOnShelf)
                throw new BusinessException("Batch is no longer on the shelf (may have been changed by another user).");
            if (!batch.ExpiryAt.HasValue)
                throw new BusinessException("Batch expiry time is missing.");

            var eval = EvaluateFreshness(batch.BakedAt, batch.ExpiryAt, now);
            if (eval.Grade is not ("B" or "C"))
                throw new BusinessException($"Only Grade B or Grade C batches may receive a markdown label (current grade: {eval.Grade}).");

            var soldQty = Db.Scalar<decimal>(conn, """
                SELECT ISNULL(SUM(l.qty), 0)
                FROM sal_sales_order_line l
                JOIN sal_sales_order o ON o.id = l.order_id
                WHERE l.batch_id = @batchId AND o.status_detail_id = @paidStatus
                """, tx, Db.Param("@batchId", batchId), Db.Param("@paidStatus", DictIds.PayPaid));

            var availableQty = batch.GoodQty - soldQty;
            if (availableQty <= 0m)
                throw new BusinessException("Available quantity is zero or negative; markdown cannot be applied.");

            var existingActive = Db.Scalar<int>(conn, """
                SELECT COUNT(1)
                FROM sal_markdown_main WITH (UPDLOCK, HOLDLOCK)
                WHERE batch_id = @batchId
                  AND status_detail_id = @approvedStatus
                  AND effective_from <= @now
                  AND effective_to >= @now
                """, tx, Db.Param("@batchId", batchId), Db.Param("@approvedStatus", DictIds.StApproved), Db.Param("@now", now));

            if (existingActive > 0)
                throw new BusinessException("This batch already has an active markdown label.");

            var listPrice = Db.Scalar<decimal?>(conn, """
                SELECT TOP 1 list_price
                FROM md_product_price
                WHERE store_id = @storeId AND product_id = @productId
                  AND effective_from <= @bizDate
                  AND (effective_to IS NULL OR effective_to >= @bizDate)
                ORDER BY effective_from DESC, id DESC
                """, tx, Db.Param("@storeId", storeId), Db.Param("@productId", batch.ProductId), Db.Param("@bizDate", bizDate));

            if (!listPrice.HasValue)
                throw new BusinessException("No active store price found for this product on the current business date.");

            var markdownPrice = Math.Round(listPrice.Value * (1m - eval.DiscountPct / 100m), 2, MidpointRounding.AwayFromZero);
            var markdownNo = GenerateUniqueDocNo(conn, tx, "sal_markdown_main", "markdown_no",
                $"MD-{bizDate:yyyyMMdd}-{batch.StoreCode}-");

            var markdownId = Db.Scalar<int>(conn, """
                INSERT INTO sal_markdown_main
                    (markdown_no, store_id, batch_id, markdown_level, original_price, markdown_price,
                     effective_from, effective_to, created_by, status_detail_id)
                OUTPUT INSERTED.id
                VALUES
                    (@no, @storeId, @batchId, @level, @origPrice, @mdPrice,
                     @effFrom, @effTo, @createdBy, @statusId)
                """, tx,
                Db.Param("@no", markdownNo),
                Db.Param("@storeId", storeId),
                Db.Param("@batchId", batchId),
                Db.Param("@level", eval.MarkdownLevel),
                Db.Param("@origPrice", listPrice.Value),
                Db.Param("@mdPrice", markdownPrice),
                Db.Param("@effFrom", now),
                Db.Param("@effTo", batch.ExpiryAt.Value),
                Db.Param("@createdBy", user.EmployeeId),
                Db.Param("@statusId", DictIds.StApproved));

            Db.Exec(conn, """
                INSERT INTO sal_markdown_detail
                    (markdown_id, product_id, qty_available, qty_sold, discount_pct, reason)
                VALUES
                    (@mdId, @productId, @qtyAvail, 0, @discPct, @reason)
                """, tx,
                Db.Param("@mdId", markdownId),
                Db.Param("@productId", batch.ProductId),
                Db.Param("@qtyAvail", availableQty),
                Db.Param("@discPct", eval.DiscountPct),
                Db.Param("@reason", "Freshness markdown"));

            Db.Exec(conn, """
                UPDATE prd_bake_batch_main
                SET markdown_level = @level
                WHERE id = @batchId
                """, tx, Db.Param("@level", eval.MarkdownLevel), Db.Param("@batchId", batchId));

            tx.Commit();
            return $"Applied Level {eval.MarkdownLevel} ({eval.DiscountPct:0}% off) markdown label {markdownNo} to batch {batch.BatchNo}.";
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    public static string WithdrawBatch(CurrentUser user, int storeId, int batchId)
    {
        if (!user.CanApplyMarkdownOrWithdraw(storeId))
            throw new BusinessException("You do not have permission to withdraw batches for this store.");

        var now = BizClock.ReferenceTime();
        var bizDate = now.Date;

        using var conn = Db.Open();
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var batch = Db.QueryFirstOrDefault(conn, """
                SELECT b.id, b.batch_no, b.store_id, s.store_code, b.product_id, b.good_qty,
                       b.status_detail_id, b.baked_at, b.expiry_at, b.is_deleted
                FROM prd_bake_batch_main b WITH (UPDLOCK, HOLDLOCK)
                JOIN org_store_main s ON s.id = b.store_id
                WHERE b.id = @batchId AND b.store_id = @storeId
                """, r => new
            {
                Id = r.GetInt32(0),
                BatchNo = r.GetString(1),
                StoreId = r.GetInt32(2),
                StoreCode = r.GetString(3),
                ProductId = r.GetInt32(4),
                GoodQty = r.GetDecimal(5),
                StatusId = r.GetInt32(6),
                BakedAt = r.IsDBNull(7) ? (DateTime?)null : r.GetDateTime(7),
                ExpiryAt = r.IsDBNull(8) ? (DateTime?)null : r.GetDateTime(8),
                IsDeleted = r.GetBoolean(9)
            }, tx, Db.Param("@batchId", batchId), Db.Param("@storeId", storeId));

            if (batch == null || batch.IsDeleted)
                throw new BusinessException("Batch not found in the active store.");
            if (batch.StatusId != DictIds.BatchOnShelf)
                throw new BusinessException("Batch is no longer on the shelf (may have been withdrawn by another user).");

            var eval = EvaluateFreshness(batch.BakedAt, batch.ExpiryAt, now);
            if (eval.Grade != "D")
                throw new BusinessException($"Only Grade D batches may be withdrawn (current grade: {eval.Grade}).");

            var soldQty = Db.Scalar<decimal>(conn, """
                SELECT ISNULL(SUM(l.qty), 0)
                FROM sal_sales_order_line l
                JOIN sal_sales_order o ON o.id = l.order_id
                WHERE l.batch_id = @batchId AND o.status_detail_id = @paidStatus
                """, tx, Db.Param("@batchId", batchId), Db.Param("@paidStatus", DictIds.PayPaid));

            var availableQty = batch.GoodQty - soldQty;
            if (availableQty <= 0m)
                throw new BusinessException("Available quantity is zero or negative; withdrawal is disabled.");

            var unitCost = Db.Scalar<decimal?>(conn, """
                SELECT TOP 1 cost_price
                FROM md_product_price
                WHERE store_id = @storeId AND product_id = @productId
                  AND effective_from <= @bizDate
                  AND (effective_to IS NULL OR effective_to >= @bizDate)
                ORDER BY effective_from DESC, id DESC
                """, tx, Db.Param("@storeId", storeId), Db.Param("@productId", batch.ProductId), Db.Param("@bizDate", bizDate)) ?? 0m;

            var totalCost = Math.Round(availableQty * unitCost, 2, MidpointRounding.AwayFromZero);
            var wasteNo = GenerateUniqueDocNo(conn, tx, "sal_waste_main", "waste_no",
                $"WS-{bizDate:yyyyMMdd}-{batch.StoreCode}-");

            var wasteId = Db.Scalar<int>(conn, """
                INSERT INTO sal_waste_main
                    (waste_no, store_id, business_date, batch_id, total_cost,
                     reason_detail_id, reported_by, approved_by, status_detail_id)
                OUTPUT INSERTED.id
                VALUES
                    (@no, @storeId, @bizDate, @batchId, @totalCost,
                     @reasonId, @empId, @empId, @statusId)
                """, tx,
                Db.Param("@no", wasteNo),
                Db.Param("@storeId", storeId),
                Db.Param("@bizDate", bizDate),
                Db.Param("@batchId", batchId),
                Db.Param("@totalCost", totalCost),
                Db.Param("@reasonId", DictIds.ReasonExpired),
                Db.Param("@empId", user.EmployeeId),
                Db.Param("@statusId", DictIds.StApproved));

            Db.Exec(conn, """
                INSERT INTO sal_waste_detail
                    (waste_id, product_id, qty, unit_cost, waste_type_detail_id)
                VALUES
                    (@wasteId, @productId, @qty, @unitCost, @wasteTypeId)
                """, tx,
                Db.Param("@wasteId", wasteId),
                Db.Param("@productId", batch.ProductId),
                Db.Param("@qty", availableQty),
                Db.Param("@unitCost", unitCost),
                Db.Param("@wasteTypeId", DictIds.WasteTypeExpired));

            var nextSeq = Db.Scalar<int>(conn, """
                SELECT ISNULL(MAX(seq_no), 0) + 1
                FROM prd_batch_status_history WITH (UPDLOCK, HOLDLOCK)
                WHERE batch_id = @batchId
                """, tx, Db.Param("@batchId", batchId));

            Db.Exec(conn, """
                INSERT INTO prd_batch_status_history
                    (batch_id, seq_no, action_code, from_status_detail_id, to_status_detail_id,
                     employee_id, action_time, note)
                VALUES
                    (@batchId, @seqNo, 'WITHDRAW', @fromSt, @toSt, @empId, @now, @note)
                """, tx,
                Db.Param("@batchId", batchId),
                Db.Param("@seqNo", nextSeq),
                Db.Param("@fromSt", DictIds.BatchOnShelf),
                Db.Param("@toSt", DictIds.BatchDiscarded),
                Db.Param("@empId", user.EmployeeId),
                Db.Param("@now", now),
                Db.Param("@note", "Withdrawn from shelf (Grade D)"));

            Db.Exec(conn, """
                UPDATE prd_bake_batch_main
                SET status_detail_id = @discardedSt
                WHERE id = @batchId
                """, tx, Db.Param("@discardedSt", DictIds.BatchDiscarded), Db.Param("@batchId", batchId));

            tx.Commit();
            return $"Withdrew batch {batch.BatchNo} (Waste {wasteNo}, qty {Theme.FormatQty(availableQty)}).";
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static string GenerateUniqueDocNo(
        SqlConnection conn, SqlTransaction tx, string tableName, string columnName, string prefix)
    {
        var existing = Db.Query(conn,
            $"SELECT {columnName} FROM {tableName} WITH (UPDLOCK, HOLDLOCK) WHERE {columnName} LIKE @pfx",
            r => r.GetString(0), tx, Db.Param("@pfx", prefix + "%"));

        var maxNum = 0;
        foreach (var no in existing)
        {
            var suffix = no.Length > prefix.Length ? no[prefix.Length..] : "";
            if (int.TryParse(suffix, out var n) && n > maxNum) maxNum = n;
        }

        return $"{prefix}{(maxNum + 1):00}";
    }
}
