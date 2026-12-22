using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1.Controllers;

[ApiController]
public sealed class IngredientsController : ApiControllerBase
{
    /// <summary>1.4.1 Query ingredient list: GET /api/v1/stores/{storeCode}/ingredients</summary>
    [HttpGet("api/v1/stores/{storeCode}/ingredients")]
    public IActionResult List(
        string storeCode,
        [FromQuery] string? keyword,
        [FromQuery] string? categoryCode,
        [FromQuery] string? lowStockOnly,
        [FromQuery] string? page,
        [FromQuery] string? pageSize)
    {
        var pageNum = Validate.ParsePage(page);
        var sizeNum = Validate.ParsePageSize(pageSize);
        var lowOnly = Validate.ParseBool(lowStockOnly, "lowStockOnly", false);

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var store = LoadAndAuthorizeStore(conn, storeCode);
        var warehouseIds = LoadStoreWarehouseIds(conn, store.Int("id"));
        var refDate = DateTime.Now.Date;

        var allLots = LoadLotsForWarehouses(conn, warehouseIds, null, refDate);
        var lotsByIng = allLots.GroupBy(l => l.IngredientId).ToDictionary(g => g.Key, g => g.ToList());

        var sql = @"
SELECT m.id, m.ingredient_code, m.ingredient_name,
       c.code AS category_code, c.name AS category_name,
       u.name AS unit_name,
       d.safety_stock, d.reorder_point, d.max_stock
FROM md_ingredient_main m
JOIN md_ingredient_detail d ON d.ingredient_id = m.id
JOIN dim_category_detail c  ON c.id = m.category_detail_id
JOIN dim_unit_detail u      ON u.id = m.unit_detail_id
WHERE m.is_active = 1";

        var args = new List<object?>();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            args.Add($"%{keyword.Trim()}%");
            sql += $" AND (m.ingredient_code LIKE @{args.Count} OR m.ingredient_name LIKE @{args.Count})";
        }
        if (!string.IsNullOrWhiteSpace(categoryCode))
        {
            args.Add(categoryCode.Trim());
            sql += $" AND LOWER(c.code) = LOWER(@{args.Count})";
        }
        sql += " ORDER BY m.ingredient_code ASC";

        var rows = Db.Rows(conn, null, sql, args.ToArray());
        var list = new List<object>();

        foreach (var r in rows)
        {
            var ingId = r.Int("id");
            var lots = lotsByIng.TryGetValue(ingId, out var found) ? found : new List<FefoHelper.EvaluatedLot>();
            var usable = lots.Where(l => l.Usable).ToList();

            var onHand = usable.Sum(l => l.OnHandQty);
            var reserved = usable.Sum(l => l.ReservedQty);
            var available = usable.Sum(l => l.AvailableQty);
            var reorderPoint = r.Dec("reorder_point");

            if (lowOnly && available >= reorderPoint)
                continue;

            list.Add(BuildIngredientDto(r, usable, onHand, reserved, available));
        }

        var total = list.Count;
        var paged = list.Skip((pageNum - 1) * sizeNum).Take(sizeNum).ToList();

        return Ok(new
        {
            page = pageNum,
            pageSize = sizeNum,
            total,
            items = paged
        });
    }

    /// <summary>1.4.2 Query ingredient detail: GET /api/v1/stores/{storeCode}/ingredients/{ingredientCode}</summary>
    [HttpGet("api/v1/stores/{storeCode}/ingredients/{ingredientCode}")]
    public IActionResult Detail(string storeCode, string ingredientCode)
    {
        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var store = LoadAndAuthorizeStore(conn, storeCode);
        var storeId = store.Int("id");
        var ing = LoadActiveIngredient(conn, ingredientCode);
        var ingId = ing.Int("id");

        var warehouseIds = LoadStoreWarehouseIds(conn, storeId);
        var refDate = DateTime.Now.Date;
        var lots = LoadLotsForWarehouses(conn, warehouseIds, ingId, refDate);
        var usable = lots.Where(l => l.Usable).ToList();

        var ingredientDto = BuildIngredientDto(
            ing,
            usable,
            usable.Sum(l => l.OnHandQty),
            usable.Sum(l => l.ReservedQty),
            usable.Sum(l => l.AvailableQty));

        var visibleLots = lots.Where(l => l.AvailableQty > 0m).Select(FefoHelper.ToLotDto).ToList();

        var recentRows = Db.Rows(conn, null, @"
SELECT TOP 5 io.issue_no, io.issued_at, l.lot_no, il.issued_qty
FROM inv_issue_line il
JOIN inv_issue_order io ON io.id = il.issue_id
JOIN inv_lot l          ON l.id = il.lot_id
WHERE io.store_id = @1 AND il.ingredient_id = @2 AND io.issued_at IS NOT NULL
ORDER BY io.issued_at DESC, il.id DESC", storeId, ingId);

        var recentIssues = recentRows.Select(r => new
        {
            issueNo = r.Str("issue_no"),
            issuedAt = r.DateTimeText("issued_at"),
            lotNo = r.Str("lot_no"),
            quantity = r.Dec("issued_qty")
        }).ToList();

        return Ok(new
        {
            ingredient = ingredientDto,
            lots = visibleLots,
            recentIssues
        });
    }

    /// <summary>1.4.3 Query lots in FEFO order: GET /api/v1/stores/{storeCode}/ingredients/{ingredientCode}/lots</summary>
    [HttpGet("api/v1/stores/{storeCode}/ingredients/{ingredientCode}/lots")]
    public IActionResult Lots(
        string storeCode,
        string ingredientCode,
        [FromQuery] string? usableOnly,
        [FromQuery] string? includeEmpty)
    {
        var onlyUsable = Validate.ParseBool(usableOnly, "usableOnly", false);
        var withEmpty = Validate.ParseBool(includeEmpty, "includeEmpty", false);

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var store = LoadAndAuthorizeStore(conn, storeCode);
        var ing = LoadActiveIngredient(conn, ingredientCode);

        var warehouseIds = LoadStoreWarehouseIds(conn, store.Int("id"));
        var lots = LoadLotsForWarehouses(conn, warehouseIds, ing.Int("id"), DateTime.Now.Date);

        IEnumerable<FefoHelper.EvaluatedLot> filtered = lots;
        if (onlyUsable)
            filtered = filtered.Where(l => l.Usable);
        else if (!withEmpty)
            filtered = filtered.Where(l => l.AvailableQty > 0m);

        return Ok(new
        {
            lots = filtered.Select(FefoHelper.ToLotDto).ToList()
        });
    }

    private Row LoadAndAuthorizeStore(SqlConnection conn, string storeCode)
    {
        var store = Db.First(conn, null,
            "SELECT id, store_code, store_name FROM org_store_main WHERE LOWER(store_code) = LOWER(@1)",
            storeCode.Trim());
        if (store == null)
            throw new ApiException(404, $"Store '{storeCode}' does not exist.");

        if (!User.CanAccessStore(store.Int("id")))
            throw new ApiException(403, "Store is outside your data scope.");

        return store;
    }

    private static Row LoadActiveIngredient(SqlConnection conn, string ingredientCode)
    {
        var ing = Db.First(conn, null, @"
SELECT m.id, m.ingredient_code, m.ingredient_name,
       c.code AS category_code, c.name AS category_name,
       u.name AS unit_name,
       d.safety_stock, d.reorder_point, d.max_stock
FROM md_ingredient_main m
JOIN md_ingredient_detail d ON d.ingredient_id = m.id
JOIN dim_category_detail c  ON c.id = m.category_detail_id
JOIN dim_unit_detail u      ON u.id = m.unit_detail_id
WHERE LOWER(m.ingredient_code) = LOWER(@1) AND m.is_active = 1", ingredientCode.Trim());

        if (ing == null)
            throw new ApiException(404, $"Ingredient '{ingredientCode}' does not exist or is deactivated.");

        return ing;
    }

    private static List<int> LoadStoreWarehouseIds(SqlConnection conn, int storeId)
    {
        return Db.Rows(conn, null,
            "SELECT id FROM inv_warehouse_main WHERE store_id = @1 AND is_active = 1", storeId)
            .Select(r => r.Int("id")).ToList();
    }

    private static List<FefoHelper.EvaluatedLot> LoadLotsForWarehouses(
        SqlConnection conn,
        List<int> warehouseIds,
        int? ingredientId,
        DateTime refDate)
    {
        var combined = new List<FefoHelper.EvaluatedLot>();
        foreach (var whId in warehouseIds)
            combined.AddRange(FefoHelper.EvaluateWarehouseLots(conn, null, whId, ingredientId, refDate));
        return FefoHelper.SortAndMarkRecommended(combined);
    }

    private static object BuildIngredientDto(
        Row r,
        List<FefoHelper.EvaluatedLot> usable,
        decimal onHand,
        decimal reserved,
        decimal available)
    {
        var safety = r.Dec("safety_stock");
        var nearestExpiry = usable
            .Where(l => l.ExpiryDateVal.HasValue)
            .OrderBy(l => l.ExpiryDateVal!.Value)
            .FirstOrDefault()?.ExpiryDate;

        return new
        {
            ingredientCode = r.Str("ingredient_code"),
            ingredientName = r.Str("ingredient_name"),
            category = r.Str("category_name"),
            unit = r.Str("unit_name"),
            onHandQty = onHand,
            reservedQty = reserved,
            availableQty = available,
            safetyStock = safety,
            reorderPoint = r.Dec("reorder_point"),
            maxStock = r.Dec("max_stock"),
            belowSafety = available < safety,
            lotCount = usable.Count,
            nearestExpiryDate = nearestExpiry
        };
    }
}
