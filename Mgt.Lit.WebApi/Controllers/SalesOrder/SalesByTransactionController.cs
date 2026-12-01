using Mgt.Lit.Core.Data;
using Mgt.Lit.Core.DTOs.SalesByTransaction;
using Mgt.Lit.Core.Entities;
using Mgt.Lit.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Mgt.Lit.WebApi.Controllers.SalesOrder
{
    // ─────────────────────────────────────────────────────────────────────────────
    // Sales by Transaction — sub tab ต่อจาก Sales Report (3 มุมมอง: Salesperson / Material / Customer)
    //
    // ★ แหล่งข้อมูล: dbo.MGT_Sale เท่านั้น (ข้อมูล MGT) — ยังไม่รวม GLC_Sales ตามที่ตกลงไว้
    //   (Sales Report เดิมใช้ View_MGT_GLC_ALL_Sales ซึ่งรวม GLC — ไม่แตะของเดิม)
    // ★ Salesperson ณ วันที่ขาย = SalesEmployeeTX → ใช้นับผลงาน
    //   ผู้รับผิดชอบปัจจุบัน      = SalesEmployeeBP → ใช้กรอง/แสดงผู้ดูแลต่อ
    // ★ อ่านผ่าน SqlQueryRaw + model แยก (MgtSaleTxnRow) ไม่แก้ entity MGT_Sale ที่ Dashboard ทุกหน้าใช้ร่วมกัน
    //   ถ้าคอลัมน์ใน SELECT ไม่มีจริง จะพังเฉพาะรายงานนี้ ไม่กระทบหน้าอื่น
    // ★ สิทธิ์: ช่วงแรกเฉพาะฝ่าย IT (UserRole = Admin + Department = IT) + Page1Access + DataScope ตาม View_UserPermission
    //   Own scope = เห็นรายการที่ตัวเองเป็นคนขาย (TX) หรือเป็นผู้ดูแลปัจจุบัน (BP)
    //   Cost / GP / GP% ซ่อนเมื่อ CanViewCost = false (แบบเดียวกับ Comprehensive Report)
    // ─────────────────────────────────────────────────────────────────────────────
    [ServiceFilter(typeof(ActivityLogFilter))]
    [ApiController]
    [Authorize]
    [Route("api/SalesByTransaction")]
    public class SalesByTransactionController : ControllerBase
    {
        private const string BaseSql = @"
SELECT
    CAST(S.[BillingDocument] AS varchar(20))                                AS BillingDocument,
    S.[BillingDocumentDate]                                                 AS BillingDocumentDate,
    UPPER(LTRIM(RTRIM(CAST(S.[SalesOrganization] AS varchar(10)))))         AS SalesOrganization,
    UPPER(LTRIM(RTRIM(CAST(S.[SalesGroup] AS varchar(10)))))                AS SalesGroup,
    NULLIF(LTRIM(RTRIM(CAST(S.[SoldToParty] AS varchar(20)))), '')          AS SoldToParty,
    CAST(ISNULL(NULLIF(LTRIM(RTRIM(S.[Soldto-name])), ''), S.[CustomerFullName]) AS nvarchar(200)) AS SoldToName,
    NULLIF(LTRIM(RTRIM(CAST(S.[Material] AS varchar(30)))), '')             AS Material,
    CAST(S.[MaterialName] AS nvarchar(200))                                 AS MaterialName,
    NULLIF(LTRIM(RTRIM(CAST(S.[ProductGroup] AS varchar(20)))), '')         AS ProductGroup,
    NULLIF(LTRIM(RTRIM(CAST(S.[SalesEmployeeTX] AS nvarchar(200)))), '')    AS SalesEmployeeTX,
    NULLIF(LTRIM(RTRIM(CAST(S.[SalesEmployeeBP] AS nvarchar(200)))), '')    AS SalesEmployeeBP,
    CAST(ISNULL(S.[NetAmount], 0) AS decimal(18,5))                         AS NetAmount,
    CAST(ISNULL(S.[CostAmount], 0) AS decimal(18,5))                        AS CostAmount,
    CAST(ISNULL(S.[GrossProfit], 0) AS decimal(18,5))                       AS GrossProfit,
    CAST(ISNULL(S.[Quantity], 0) AS decimal(18,5))                          AS Quantity,
    CAST(S.[Unit] AS varchar(10))                                           AS Unit
FROM dbo.MGT_Sale S";

        private const int MaxPageSize = 5000;

        private readonly AppDbContext _context;

        public SalesByTransactionController(AppDbContext context)
        {
            _context = context;
        }

        // ── 1) Summary ตามมิติ (ใช้ทั้งระดับบนสุดและทุกขั้นของ drill down) ─────────────
        [HttpPost("summary")]
        public async Task<IActionResult> GetSummary([FromBody] SbtSummaryRequest request, CancellationToken ct)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();
            if (!IsAdminUser(permission)) return Forbid();   // เฉพาะ Admin + Department = IT

            var groupBy = SbtDimensions.Normalize(request.GroupBy);
            if (groupBy == null) return BadRequest("groupBy must be salesperson | material | customer");

            _context.Database.SetCommandTimeout(120);

            var query = ApplyFilter(ApplyPermission(BaseQuery(), permission), request);

            var grain = await LoadGrainAsync(query, ct);
            var materialInfo = await LoadMaterialInfoAsync(query, ct);
            var weights = await LoadWeightsAsync(grain.Select(g => g.Material), ct);

            // ข้อมูลลูกค้า (ชื่อล่าสุด + ผู้ดูแลปัจจุบันจากรายการล่าสุด) ต้องใช้เฉพาะมุมมอง Customer
            var customerInfo = groupBy == SbtDimensions.Customer
                ? await LoadCustomerInfoAsync(query, ct)
                : new Dictionary<string, CustomerInfo>();

            var totals = BuildTotals(grain, weights, permission.CanViewCost);
            var totalNet = totals.NetSales;

            Func<GrainRow, string?> keyOf = groupBy switch
            {
                SbtDimensions.Salesperson => g => g.SalesEmployeeTX,
                SbtDimensions.Material => g => g.Material,
                _ => g => g.SoldToParty
            };

            var rows = grain
                .GroupBy(g => keyOf(g) ?? SbtDimensions.NoneKey)
                .Select(grp =>
                {
                    var items = grp.ToList();
                    var net = items.Sum(x => x.Net);
                    var cost = items.Sum(x => x.Cost);
                    var gp = items.Sum(x => x.Gp);
                    var qtyKg = items.Sum(x => QtyKg(x, weights));
                    var isNone = grp.Key == SbtDimensions.NoneKey;

                    var productGroups = items
                        .Select(x => x.Material != null && materialInfo.TryGetValue(x.Material, out var mi) ? mi.ProductGroup : null)
                        .Where(pg => !string.IsNullOrWhiteSpace(pg))
                        .Select(pg => pg!)
                        .Distinct()
                        .OrderBy(pg => pg)
                        .ToList();

                    var row = new SbtSummaryRow
                    {
                        Key = grp.Key,
                        ProductGroups = productGroups,
                        Customers = items.Select(x => x.SoldToParty ?? "").Distinct().Count(),
                        Materials = items.Select(x => x.Material ?? "").Distinct().Count(),
                        Salespersons = items.Select(x => x.SalesEmployeeTX ?? "").Distinct().Count(),
                        Transactions = items.Sum(x => x.Lines),
                        QuantityKg = Math.Round(qtyKg, 2),
                        AvgPricePerKg = qtyKg > 0 ? Math.Round(net / qtyKg, 2) : null,
                        NetSales = Math.Round(net, 2),
                        CostOfSales = permission.CanViewCost ? Math.Round(cost, 2) : null,
                        GrossProfit = permission.CanViewCost ? Math.Round(gp, 2) : null,
                        GpPercent = permission.CanViewCost && net != 0 ? Math.Round(gp / net * 100, 2) : null,
                        ContributionPercent = totalNet != 0 ? Math.Round(net / totalNet * 100, 2) : 0,
                        LastBillingDate = items.Max(x => x.LastBillingDate)
                    };

                    switch (groupBy)
                    {
                        case SbtDimensions.Salesperson:
                            row.Code = isNone ? null : grp.Key;
                            row.Name = isNone ? null : grp.Key;
                            break;

                        case SbtDimensions.Material:
                            row.Code = isNone ? null : grp.Key;
                            if (!isNone && materialInfo.TryGetValue(grp.Key, out var m))
                                row.Name = m.Name;
                            break;

                        default: // Customer — รหัสลูกค้าเดียวกันแสดงแถวเดียวด้วยชื่อล่าสุด
                            row.Code = isNone ? null : grp.Key;
                            if (!isNone && customerInfo.TryGetValue(grp.Key, out var c))
                            {
                                row.Name = c.Name;
                                row.CurrentOwner = c.Owner;
                            }
                            break;
                    }

                    return row;
                })
                .OrderByDescending(r => r.NetSales)
                .ToList();

            return Ok(new SbtSummaryResponse
            {
                GroupBy = groupBy,
                Rows = rows,
                Totals = totals,
                CanViewCost = permission.CanViewCost
            });
        }

        // ── 2) รายการ Billing (ระดับล่างสุดของ drill down) ─────────────────────────────
        [HttpPost("transactions")]
        public async Task<IActionResult> GetTransactions([FromBody] SbtTransactionsRequest request, CancellationToken ct)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();
            if (!IsAdminUser(permission)) return Forbid();   // เฉพาะ Admin + Department = IT

            var page = Math.Max(1, request.Page);
            var pageSize = Math.Clamp(request.PageSize, 1, MaxPageSize);

            _context.Database.SetCommandTimeout(120);

            var query = ApplyFilter(ApplyPermission(BaseQuery(), permission), request);

            var totalCount = await query.CountAsync(ct);

            var raw = await query
                .OrderByDescending(x => x.BillingDocumentDate)
                .ThenBy(x => x.BillingDocument)
                .ThenBy(x => x.Material)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);

            // Totals ของชุดตัวกรองเดียวกัน (สำหรับการ์ดสรุปด้านบน)
            var grain = await LoadGrainAsync(query, ct);
            var weights = await LoadWeightsAsync(
                grain.Select(g => g.Material).Concat(raw.Select(r => r.Material)), ct);

            var canViewCost = permission.CanViewCost;

            var items = raw.Select(x =>
            {
                decimal? netWeight = x.Material != null && weights.TryGetValue(x.Material, out var w) ? w : null;
                return new SbtTransactionRow
                {
                    BillingDocument = x.BillingDocument,
                    BillingDocumentDate = x.BillingDocumentDate,
                    SoldToParty = x.SoldToParty,
                    SoldToName = x.SoldToName,
                    Material = x.Material,
                    MaterialName = x.MaterialName,
                    ProductGroup = x.ProductGroup,
                    Quantity = x.Quantity,
                    Unit = x.Unit,
                    // แปลง KG แบบเดียวกับ Sales Report: Quantity × Ms_Product.NetWeight
                    QuantityKg = netWeight.HasValue ? Math.Round(x.Quantity * netWeight.Value, 2) : null,
                    NetSales = Math.Round(x.NetAmount, 2),
                    CostOfSales = canViewCost ? Math.Round(x.CostAmount, 2) : null,
                    GrossProfit = canViewCost ? Math.Round(x.GrossProfit, 2) : null,
                    GpPercent = canViewCost && x.NetAmount != 0 ? Math.Round(x.GrossProfit / x.NetAmount * 100, 2) : null,
                    SalespersonTx = x.SalesEmployeeTX,
                    CurrentOwner = x.SalesEmployeeBP
                };
            }).ToList();

            return Ok(new SbtTransactionsResponse
            {
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
                Items = items,
                Totals = BuildTotals(grain, weights, canViewCost),
                CanViewCost = canViewCost
            });
        }

        // ── 3) ตัวเลือก dropdown (ภายใต้สิทธิ์ของผู้ใช้) ────────────────────────────────
        [HttpGet("options")]
        public async Task<IActionResult> GetOptions(CancellationToken ct)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();
            if (!IsAdminUser(permission)) return Forbid();   // เฉพาะ Admin + Department = IT

            _context.Database.SetCommandTimeout(120);

            var query = ApplyPermission(BaseQuery(), permission);

            var salespersons = await query
                .Where(x => x.SalesEmployeeTX != null)
                .Select(x => x.SalesEmployeeTX!)
                .Distinct()
                .OrderBy(x => x)
                .ToListAsync(ct);

            var owners = await query
                .Where(x => x.SalesEmployeeBP != null)
                .Select(x => x.SalesEmployeeBP!)
                .Distinct()
                .OrderBy(x => x)
                .ToListAsync(ct);

            var productGroups = await query
                .Where(x => x.ProductGroup != null)
                .Select(x => x.ProductGroup!)
                .Distinct()
                .OrderBy(x => x)
                .ToListAsync(ct);

            return Ok(new SbtOptionsResponse
            {
                Salespersons = salespersons,
                CurrentOwners = owners,
                ProductGroups = productGroups
            });
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Query helpers
        // ─────────────────────────────────────────────────────────────────────────────

        private IQueryable<MgtSaleTxnRow> BaseQuery() =>
            _context.Database.SqlQueryRaw<MgtSaleTxnRow>(BaseSql);

        private static IQueryable<MgtSaleTxnRow> ApplyFilter(IQueryable<MgtSaleTxnRow> query, SbtFilter f)
        {
            if (f.DateFrom.HasValue)
            {
                var from = f.DateFrom.Value.Date;
                query = query.Where(x => x.BillingDocumentDate >= from);
            }

            if (f.DateTo.HasValue)
            {
                var to = f.DateTo.Value.Date.AddDays(1);
                query = query.Where(x => x.BillingDocumentDate < to);
            }

            if (!string.IsNullOrWhiteSpace(f.ProductGroup))
            {
                var pg = f.ProductGroup.Trim();
                query = query.Where(x => x.ProductGroup == pg);
            }

            if (!string.IsNullOrWhiteSpace(f.SalespersonTx))
            {
                var v = f.SalespersonTx.Trim();
                query = v == SbtDimensions.NoneKey
                    ? query.Where(x => x.SalesEmployeeTX == null)
                    : query.Where(x => x.SalesEmployeeTX == v);
            }

            if (!string.IsNullOrWhiteSpace(f.CurrentOwner))
            {
                var v = f.CurrentOwner.Trim();
                query = v == SbtDimensions.NoneKey
                    ? query.Where(x => x.SalesEmployeeBP == null)
                    : query.Where(x => x.SalesEmployeeBP == v);
            }

            if (!string.IsNullOrWhiteSpace(f.Customer))
            {
                var v = f.Customer.Trim();
                query = v == SbtDimensions.NoneKey
                    ? query.Where(x => x.SoldToParty == null)
                    : query.Where(x => x.SoldToParty == v);
            }

            if (!string.IsNullOrWhiteSpace(f.Material))
            {
                var v = f.Material.Trim();
                query = v == SbtDimensions.NoneKey
                    ? query.Where(x => x.Material == null)
                    : query.Where(x => x.Material == v);
            }

            return query;
        }

        private sealed class GrainRow
        {
            public string? SalesEmployeeTX { get; set; }
            public string? SoldToParty { get; set; }
            public string? Material { get; set; }
            public decimal Net { get; set; }
            public decimal Cost { get; set; }
            public decimal Gp { get; set; }
            public decimal Qty { get; set; }
            public int Lines { get; set; }
            public int ZeroCostLines { get; set; }
            public DateTime? LastBillingDate { get; set; }
        }

        private sealed record MaterialInfo(string? Name, string? ProductGroup);
        private sealed record CustomerInfo(string? Name, string? Owner);

        /// <summary>
        /// รวมยอดที่ grain (คนขาย × ลูกค้า × สินค้า) ใน SQL ครั้งเดียว แล้วประกอบทุกมุมมองต่อในหน่วยความจำ
        /// (grain นี้นับ distinct ลูกค้า/สินค้า/คนขาย ได้ถูกต้อง และแปลง KG ต่อสินค้าได้)
        /// </summary>
        private static async Task<List<GrainRow>> LoadGrainAsync(IQueryable<MgtSaleTxnRow> query, CancellationToken ct)
        {
            return await query
                .GroupBy(x => new { x.SalesEmployeeTX, x.SoldToParty, x.Material })
                .Select(g => new GrainRow
                {
                    SalesEmployeeTX = g.Key.SalesEmployeeTX,
                    SoldToParty = g.Key.SoldToParty,
                    Material = g.Key.Material,
                    Net = g.Sum(x => x.NetAmount),
                    Cost = g.Sum(x => x.CostAmount),
                    Gp = g.Sum(x => x.GrossProfit),
                    Qty = g.Sum(x => x.Quantity),
                    Lines = g.Count(),
                    ZeroCostLines = g.Count(x => x.CostAmount == 0),
                    LastBillingDate = g.Max(x => x.BillingDocumentDate)
                })
                .ToListAsync(ct);
        }

        /// <summary>ชื่อสินค้า/Product Group ล่าสุดของแต่ละสินค้า (ตามวันที่ Billing ล่าสุดในชุดตัวกรอง)</summary>
        private static async Task<Dictionary<string, MaterialInfo>> LoadMaterialInfoAsync(
            IQueryable<MgtSaleTxnRow> query, CancellationToken ct)
        {
            var list = await query
                .Where(x => x.Material != null)
                .GroupBy(x => x.Material!)
                .Select(g => new
                {
                    Key = g.Key,
                    Name = g.OrderByDescending(x => x.BillingDocumentDate).Select(x => x.MaterialName).FirstOrDefault(),
                    ProductGroup = g.OrderByDescending(x => x.BillingDocumentDate).Select(x => x.ProductGroup).FirstOrDefault()
                })
                .ToListAsync(ct);

            return list.ToDictionary(x => x.Key, x => new MaterialInfo(x.Name, x.ProductGroup));
        }

        /// <summary>
        /// ชื่อลูกค้าล่าสุด (กติกา: รหัสลูกค้าเดียวกันแสดงแถวเดียวด้วยชื่อล่าสุด)
        /// และผู้รับผิดชอบปัจจุบัน (SalesEmployeeBP) จากรายการล่าสุดของลูกค้า
        /// </summary>
        private static async Task<Dictionary<string, CustomerInfo>> LoadCustomerInfoAsync(
            IQueryable<MgtSaleTxnRow> query, CancellationToken ct)
        {
            var list = await query
                .Where(x => x.SoldToParty != null)
                .GroupBy(x => x.SoldToParty!)
                .Select(g => new
                {
                    Key = g.Key,
                    Name = g.OrderByDescending(x => x.BillingDocumentDate).Select(x => x.SoldToName).FirstOrDefault(),
                    Owner = g.OrderByDescending(x => x.BillingDocumentDate).Select(x => x.SalesEmployeeBP).FirstOrDefault()
                })
                .ToListAsync(ct);

            return list.ToDictionary(x => x.Key, x => new CustomerInfo(x.Name, x.Owner));
        }

        /// <summary>Ms_Product.NetWeight (KG ต่อ Base Unit) — แบบเดียวกับ Sales Report</summary>
        private async Task<Dictionary<string, decimal>> LoadWeightsAsync(IEnumerable<string?> materials, CancellationToken ct)
        {
            var codes = materials
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m!)
                .Distinct()
                .ToList();

            if (codes.Count == 0) return new Dictionary<string, decimal>();

            var weights = await _context.Ms_Product
                .AsNoTracking()
                .Where(x => x.Product != null && codes.Contains(x.Product))
                .Select(x => new { x.Product, x.NetWeight })
                .ToListAsync(ct);

            var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in weights)
            {
                if (result.ContainsKey(w.Product)) continue;
                if (decimal.TryParse(w.NetWeight,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var value))
                {
                    result[w.Product] = value;
                }
            }
            return result;
        }

        private static decimal QtyKg(GrainRow g, Dictionary<string, decimal> weights) =>
            g.Material != null && weights.TryGetValue(g.Material, out var w) ? g.Qty * w : 0m;

        private static SbtTotals BuildTotals(List<GrainRow> grain, Dictionary<string, decimal> weights, bool canViewCost)
        {
            var net = grain.Sum(x => x.Net);
            var cost = grain.Sum(x => x.Cost);
            var gp = grain.Sum(x => x.Gp);

            return new SbtTotals
            {
                NetSales = Math.Round(net, 2),
                CostOfSales = canViewCost ? Math.Round(cost, 2) : null,
                GrossProfit = canViewCost ? Math.Round(gp, 2) : null,
                GpPercent = canViewCost && net != 0 ? Math.Round(gp / net * 100, 2) : null,
                QuantityKg = Math.Round(grain.Sum(x => QtyKg(x, weights)), 2),
                Transactions = grain.Sum(x => x.Lines),
                Customers = grain.Where(x => x.SoldToParty != null).Select(x => x.SoldToParty).Distinct().Count(),
                Materials = grain.Where(x => x.Material != null).Select(x => x.Material).Distinct().Count(),
                Salespersons = grain.Where(x => x.SalesEmployeeTX != null).Select(x => x.SalesEmployeeTX).Distinct().Count(),
                ZeroCostLines = grain.Sum(x => x.ZeroCostLines)
            };
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Permission — ตรรกะเดียวกับ SalesOrderController.ApplySalesPermission (Sales Report)
        // ─────────────────────────────────────────────────────────────────────────────

        private IQueryable<MgtSaleTxnRow> ApplyPermission(IQueryable<MgtSaleTxnRow> query, View_UserPermission permission)
        {
            var scope = ResolveScope(permission);
            var salesOrg = NormalizeKey(permission.SalesOrganizationCode);

            if (scope != DataScopes.CrossCompany)
            {
                if (string.IsNullOrWhiteSpace(salesOrg))
                    return query.Where(x => false);

                query = query.Where(x => x.SalesOrganization == salesOrg);
            }

            switch (scope)
            {
                case DataScopes.CrossCompany:
                case DataScopes.Company:
                    return query;

                case DataScopes.Division:
                {
                    var division = NormalizeKey(permission.Division);
                    if (string.IsNullOrWhiteSpace(division))
                        return query.Where(x => false);

                    // MGT = 1000 ใช้ SalesGroup แบบเดียวกับ Sales Report
                    // (GLC = 2000 ยังไม่อยู่ในรายงานนี้ — ใช้ข้อมูล MGT เท่านั้น)
                    if (salesOrg == "1000")
                        return query.Where(x => x.SalesGroup == division);

                    return query.Where(x => false);
                }

                default:
                {
                    // Own: เห็นรายการที่ตัวเองเป็นคนขาย (TX) หรือเป็นผู้ดูแลปัจจุบัน (BP)
                    // → พนักงานที่รับช่วงลูกค้า เห็นประวัติการขายเดิมของลูกค้าที่ตัวเองดูแลได้
                    var me = NormalizeKey(permission.FullName);
                    if (string.IsNullOrWhiteSpace(me))
                        me = NormalizeKey(permission.Username);

                    if (string.IsNullOrWhiteSpace(me))
                        return query.Where(x => false);

                    return query.Where(x =>
                        (x.SalesEmployeeTX != null && x.SalesEmployeeTX.ToUpper() == me) ||
                        (x.SalesEmployeeBP != null && x.SalesEmployeeBP.ToUpper() == me));
                }
            }
        }

        private static string ResolveScope(View_UserPermission permission)
        {
            var rawScope = permission.DataScope?.Trim();
            if (!string.IsNullOrWhiteSpace(rawScope))
                return DataScopes.Normalize(rawScope);

            var tier = (permission.Tier ?? "").Trim().ToUpperInvariant();
            var roleKey = (permission.RoleKey ?? "").Trim().ToUpperInvariant();
            var userRole = (permission.UserRole ?? "").Trim().ToUpperInvariant();

            if (tier == "TIER4" && (roleKey == "ADMIN" || userRole == "ADMIN"))
                return DataScopes.CrossCompany;
            if (tier == "TIER3" && (roleKey == "MANAGER" || userRole == "MANAGER"))
                return DataScopes.Company;
            if (tier == "TIER2" && (roleKey == "LEADER" || userRole == "LEADER"))
                return DataScopes.Division;

            return DataScopes.Own;
        }

        /// <summary>
        /// Sales by Transaction — ช่วงแรกเปิดให้เฉพาะฝ่าย IT: UserRole = Admin และ Department = IT
        /// (ต้องตรงกับ PermissionHelper.CanViewSalesByTransaction ฝั่ง WebFront)
        /// </summary>
        private bool IsAdminUser(View_UserPermission permission)
        {
            static bool Is(string? v, string expected) => string.Equals(v?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
            var admin = Is(permission.UserRole, "admin")
                || Is(permission.RoleKey, "admin")
                || Is(User.FindFirst(ClaimTypes.Role)?.Value, "admin");
            var it = Is(permission.Department, "IT")
                || Is(User.FindFirst("Department")?.Value, "IT");
            return admin && it;
        }

        private static string NormalizeKey(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;

        private async Task<View_UserPermission?> GetCurrentPermissionAsync()
        {
            var username = User.FindFirst(ClaimTypes.Name)?.Value;
            var companyIdText = User.FindFirst("CompanyID")?.Value;

            if (string.IsNullOrWhiteSpace(username)) return null;
            if (!int.TryParse(companyIdText, out var companyId)) return null;

            return await _context.View_UserPermissions
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Username == username && x.CompanyID == companyId);
        }
    }
}
