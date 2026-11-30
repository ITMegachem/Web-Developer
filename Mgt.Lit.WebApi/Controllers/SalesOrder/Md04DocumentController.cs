using Mgt.Lit.Core.Data;
using Mgt.Lit.Core.DTOs.Md04;
using Mgt.Lit.Core.Entities;
using Mgt.Lit.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mgt.Lit.WebApi.Controllers.SalesOrder
{
    // ─────────────────────────────────────────────────────────────────────────────
    // MD04 (หน้า warehouse-stock-movement) — Popup รายละเอียดเอกสาร Header + Item
    //   กดเลขในคอลัมน์ MRP Element Data:
    //     CusOrd → POST api/Md04Document/sales-order     (SAP API_SALES_ORDER_SRV)
    //     POitem → POST api/Md04Document/purchase-order  (SAP API_PURCHASEORDER_PROCESS_SRV)
    //   ใช้ config เดิมของโปรเจกต์: SapConfig:SalesOrder / SapConfig:PurchaseOrder (BaseUrl = ถึงชื่อ service)
    //
    // ★ สิทธิ์: Page3Access (เหมือน MD04)
    //   ลูกค้า  — กติกาเดียวกับ MD04: Cross/Company เห็น, Division เห็นถ้า SalesGroup ของ SO = Division,
    //            Own เห็นถ้าลูกค้าอยู่ใน Customer Master (Z2) ของตัวเอง; ไม่มี CanViewCustomer → ซ่อน
    //            (แผนก Purchase เห็นเฉพาะรหัส)
    //   ผู้ขาย  — ซ่อนถ้าไม่มี CanViewVendor
    //   ราคา/มูลค่า — ซ่อนถ้าไม่มี CanViewCost
    // ─────────────────────────────────────────────────────────────────────────────
    [ServiceFilter(typeof(ActivityLogFilter))]
    [ApiController]
    [Authorize]
    [Route("api/Md04Document")]
    public class Md04DocumentController : ControllerBase
    {
        private static readonly Regex DocumentPattern = new(@"^[A-Za-z0-9]{1,20}$", RegexOptions.Compiled);
        private static readonly TimeSpan SapTimeout = TimeSpan.FromSeconds(25);

        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;

        public Md04DocumentController(AppDbContext context, IConfiguration configuration, IHttpClientFactory httpClientFactory)
        {
            _context = context;
            _configuration = configuration;
            _httpClientFactory = httpClientFactory;
        }

        // ── Sales Order ──────────────────────────────────────────────────────────
        [HttpPost("sales-order")]
        public async Task<IActionResult> GetSalesOrder([FromBody] Md04DocumentRequest request, CancellationToken ct)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page3Access) return Forbid();

            var so = NormalizeDocument(request.Document);
            if (so == null) return BadRequest(new { message = "Invalid Sales Order number" });

            JsonElement? header;
            try
            {
                header = await GetSapEntityAsync(
                    "SapConfig:SalesOrder",
                    $"A_SalesOrder('{so}')?$expand=to_Item,to_Item/to_ScheduleLine,to_Partner&$format=json",
                    ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return StatusCode(504, new { message = "SAP took too long to respond. Please try again." });
            }
            catch (Exception ex)
            {
                return StatusCode(502, new { message = ex.Message });
            }

            if (header == null) return NotFound(new { message = $"Sales Order {so} was not found in SAP." });
            var h = header.Value;

            var canViewCost = permission.CanViewCost;
            var currency = Str(h, "TransactionCurrency");

            var dto = new SalesOrderDetailDto
            {
                SalesOrder = Str(h, "SalesOrder") ?? so,
                SalesOrderType = Str(h, "SalesOrderType"),
                SalesOrderDate = Date(h, "SalesOrderDate") ?? Date(h, "CreationDate"),
                SalesOrganization = Str(h, "SalesOrganization"),
                SalesGroup = Str(h, "SalesGroup"),
                CustomerPurchaseOrder = Str(h, "PurchaseOrderByCustomer"),
                RequestedDeliveryDate = Date(h, "RequestedDeliveryDate"),
                OverallStatus = ProcessStatusText(Str(h, "OverallSDProcessStatus")),
                DeliveryStatus = ProcessStatusText(Str(h, "OverallTotalDeliveryStatus")),
                RejectionStatus = RejectionStatusText(Str(h, "OverallSDDocumentRejectionSts")),
                PaymentTerms = Str(h, "CustomerPaymentTerms"),
                Incoterms = JoinNonEmpty(Str(h, "IncotermsClassification"), Str(h, "IncotermsLocation1")),
                CreatedBy = Str(h, "CreatedByUser"),
                TotalNetAmount = canViewCost ? Dec(h, "TotalNetAmount") : null,
                Currency = currency,
                CanViewCost = canViewCost
            };

            // ── Items + schedule line ──
            foreach (var it in Results(h, "to_Item"))
            {
                var lines = Results(it, "to_ScheduleLine").ToList();
                var firstLine = FirstOrNull(lines);
                var confirmedLine = FirstOrNull(lines, l => (Dec(l, "ConfdOrderQtyByMatlAvailCheck") ?? 0) > 0);

                dto.Items.Add(new SalesOrderItemDetailDto
                {
                    Item = Str(it, "SalesOrderItem") ?? "",
                    Material = Str(it, "Material"),
                    Description = Str(it, "SalesOrderItemText"),
                    OrderQuantity = Dec(it, "RequestedQuantity"),
                    Unit = Str(it, "RequestedQuantityUnit") ?? Str(it, "OrderQuantityUnit"),
                    ConfirmedQuantity = lines.Count > 0
                        ? lines.Sum(l => Dec(l, "ConfdOrderQtyByMatlAvailCheck") ?? 0)
                        : null,
                    RequestedDeliveryDate = firstLine.HasValue ? Date(firstLine.Value, "RequestedDeliveryDate") : null,
                    ConfirmedDeliveryDate = confirmedLine.HasValue ? Date(confirmedLine.Value, "ConfirmedDeliveryDate") : null,
                    Plant = Str(it, "ProductionPlant") ?? Str(it, "Plant"),
                    DeliveryStatus = ProcessStatusText(Str(it, "DeliveryStatus") ?? Str(it, "SDProcessStatus")),
                    RejectionReason = Str(it, "SalesDocumentRjcnReason"),
                    NetAmount = canViewCost ? Dec(it, "NetAmount") : null,
                    Currency = Str(it, "TransactionCurrency") ?? currency
                });
            }
            dto.Items = dto.Items.OrderBy(i => SortKey(i.Item)).ToList();

            // ── Sales Employee (Partner Function Z2 = username ของพนักงาน เช่น MGT000xxx) ──
            var salesEmp = FirstOrNull(Results(h, "to_Partner"),
                p => string.Equals(Str(p, "PartnerFunction"), "Z2", StringComparison.OrdinalIgnoreCase));
            if (salesEmp.HasValue)
            {
                var p = salesEmp.Value;
                dto.SalesEmployeeCode = Str(p, "Personnel") ?? Str(p, "Customer") ?? Str(p, "Supplier") ?? Str(p, "ContactPerson");
                if (!string.IsNullOrWhiteSpace(dto.SalesEmployeeCode))
                {
                    var code = dto.SalesEmployeeCode.Trim();
                    dto.SalesEmployeeName = await _context.View_UserPermissions
                        .AsNoTracking()
                        .Where(u => u.Username == code && u.FullName != null)
                        .Select(u => u.FullName)
                        .FirstOrDefaultAsync(ct);
                }
            }

            // ── ลูกค้า + สิทธิ์ ──
            var soldTo = Str(h, "SoldToParty")?.Trim();
            if (!string.IsNullOrWhiteSpace(soldTo))
            {
                var visibility = await ResolveCustomerVisibilityAsync(permission, soldTo, dto.SalesGroup, ct);
                if (visibility == CustomerVisibility.Full)
                {
                    dto.SoldToParty = soldTo;
                    dto.SoldToName = await LookupCustomerNameAsync(soldTo, ct);
                }
                else
                {
                    dto.SoldToParty = visibility == CustomerVisibility.CodeOnly ? soldTo : null;
                    dto.CustomerHidden = true;
                }
            }

            return Ok(dto);
        }

        // ── Purchase Order ───────────────────────────────────────────────────────
        [HttpPost("purchase-order")]
        public async Task<IActionResult> GetPurchaseOrder([FromBody] Md04DocumentRequest request, CancellationToken ct)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page3Access) return Forbid();

            var po = NormalizeDocument(request.Document);
            if (po == null) return BadRequest(new { message = "Invalid Purchase Order number" });

            JsonElement? header;
            try
            {
                header = await GetSapEntityAsync(
                    "SapConfig:PurchaseOrder",
                    $"A_PurchaseOrder('{po}')?$expand=to_PurchaseOrderItem,to_PurchaseOrderItem/to_ScheduleLine&$format=json",
                    ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return StatusCode(504, new { message = "SAP took too long to respond. Please try again." });
            }
            catch (Exception ex)
            {
                return StatusCode(502, new { message = ex.Message });
            }

            if (header == null) return NotFound(new { message = $"Purchase Order {po} was not found in SAP." });
            var h = header.Value;

            var canViewCost = permission.CanViewCost;
            var dto = new PurchaseOrderDetailDto
            {
                PurchaseOrder = Str(h, "PurchaseOrder") ?? po,
                PurchaseOrderType = Str(h, "PurchaseOrderType"),
                PurchaseOrderDate = Date(h, "PurchaseOrderDate") ?? Date(h, "CreationDate"),
                Supplier = permission.CanViewVendor ? Str(h, "Supplier") : null,
                SupplierHidden = !permission.CanViewVendor,
                PurchasingOrganization = Str(h, "PurchasingOrganization"),
                PurchasingGroup = Str(h, "PurchasingGroup"),
                PaymentTerms = Str(h, "PaymentTerms"),
                Incoterms = JoinNonEmpty(Str(h, "IncotermsClassification"), Str(h, "IncotermsLocation1")),
                CreatedBy = Str(h, "CreatedByUser"),
                Currency = Str(h, "DocumentCurrency"),
                CanViewCost = canViewCost
            };

            decimal total = 0;
            var hasAmount = false;

            foreach (var it in Results(h, "to_PurchaseOrderItem"))
            {
                var qty = Dec(it, "OrderQuantity");
                var price = Dec(it, "NetPriceAmount");
                var priceQty = Dec(it, "NetPriceQuantity");
                var amount = Dec(it, "NetAmount");
                if (amount == null && qty.HasValue && price.HasValue)
                    amount = Math.Round(qty.Value * price.Value / (priceQty is > 0 ? priceQty.Value : 1m), 2);

                var deletion = Str(it, "PurchasingDocumentDeletionCode");
                var status = deletion switch
                {
                    "L" => "Deleted",
                    "S" => "Blocked",
                    _ => Bool(it, "IsCompletelyDelivered") ? "Delivered" : "Open"
                };

                // ไม่นับรายการที่ถูกลบ เข้ามูลค่ารวม
                if (amount.HasValue && deletion != "L") { total += amount.Value; hasAmount = true; }

                var firstLine = FirstOrNull(Results(it, "to_ScheduleLine"));

                dto.Items.Add(new PurchaseOrderItemDetailDto
                {
                    Item = Str(it, "PurchaseOrderItem") ?? "",
                    Material = Str(it, "Material"),
                    Description = Str(it, "PurchaseOrderItemText"),
                    OrderQuantity = qty,
                    Unit = Str(it, "PurchaseOrderQuantityUnit"),
                    DeliveryDate = firstLine.HasValue ? Date(firstLine.Value, "ScheduleLineDeliveryDate") : null,
                    Plant = Str(it, "Plant"),
                    StorageLocation = Str(it, "StorageLocation"),
                    NetPrice = canViewCost ? price : null,
                    PriceQuantity = canViewCost ? priceQty : null,
                    PriceUnit = canViewCost ? (Str(it, "OrderPriceUnit") ?? Str(it, "PurchaseOrderQuantityUnit")) : null,
                    NetAmount = canViewCost ? amount : null,
                    Status = status
                });
            }

            dto.Items = dto.Items.OrderBy(i => SortKey(i.Item)).ToList();
            dto.TotalNetAmount = canViewCost && hasAmount ? total : null;

            return Ok(dto);
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // SAP OData V2
        // ─────────────────────────────────────────────────────────────────────────────

        /// <summary>GET entity เดี่ยว — คืน null เมื่อ 404 (ไม่พบเอกสาร)</summary>
        private async Task<JsonElement?> GetSapEntityAsync(string configSection, string relativeUrl, CancellationToken ct)
        {
            var baseUrl = _configuration[$"{configSection}:BaseUrl"];
            var authHeader = _configuration[$"{configSection}:AuthHeader"];
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(authHeader))
                throw new InvalidOperationException($"Missing config: {configSection} (BaseUrl/AuthHeader)");

            var client = _httpClientFactory.CreateClient();
            client.Timeout = Timeout.InfiniteTimeSpan; // คุมเวลาเองด้วย CancellationToken

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(SapTimeout);

            using var msg = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/{relativeUrl}");
            msg.Headers.TryAddWithoutValidation("Authorization", authHeader);
            msg.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var response = await client.SendAsync(msg, timeoutCts.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;

            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
                throw new Exception($"SAP error {(int)response.StatusCode}: {Truncate(body, 300)}");

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("d", out var d)) return null;
            return d.Clone();
        }

        private static IEnumerable<JsonElement> Results(JsonElement el, string nav)
        {
            if (!el.TryGetProperty(nav, out var n)) yield break;
            if (n.ValueKind == JsonValueKind.Object && n.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in r.EnumerateArray()) yield return x;
            }
            else if (n.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in n.EnumerateArray()) yield return x;
            }
        }

        private static JsonElement? FirstOrNull(IEnumerable<JsonElement> source, Func<JsonElement, bool>? predicate = null)
        {
            foreach (var x in source)
                if (predicate == null || predicate(x)) return x;
            return null;
        }

        private static string? Str(JsonElement el, string key)
        {
            if (!el.TryGetProperty(key, out var p) || p.ValueKind != JsonValueKind.String) return null;
            var s = p.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        private static decimal? Dec(JsonElement el, string key)
        {
            if (!el.TryGetProperty(key, out var p)) return null;
            var raw = p.ValueKind == JsonValueKind.String ? p.GetString() : p.ValueKind == JsonValueKind.Number ? p.GetRawText() : null;
            return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;
        }

        private static bool Bool(JsonElement el, string key) =>
            el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.True;

        /// <summary>OData V2 "/Date(1700000000000)/"</summary>
        private static DateTime? Date(JsonElement el, string key)
        {
            var raw = Str(el, key);
            if (raw == null) return null;
            var m = Regex.Match(raw, @"-?\d+");
            return m.Success && long.TryParse(m.Value, out var ms)
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.Date
                : null;
        }

        private static string? ProcessStatusText(string? code) => code switch
        {
            null => null,
            "A" => "Not yet processed",
            "B" => "Partially processed",
            "C" => "Completely processed",
            _ => code
        };

        private static string? RejectionStatusText(string? code) => code switch
        {
            null or "A" => null,
            "B" => "Partially rejected",
            "C" => "Completely rejected",
            _ => code
        };

        private static string? JoinNonEmpty(params string?[] parts)
        {
            var s = string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        private static int SortKey(string item) => int.TryParse(item, out var n) ? n : int.MaxValue;

        private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

        private static string? NormalizeDocument(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Contains('/')) s = s[..s.IndexOf('/')];   // กันกรณีส่ง "SO/Item/Schedule" มาทั้งก้อน
            return DocumentPattern.IsMatch(s) ? s.ToUpperInvariant() : null;
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // ลูกค้า — กติกาเดียวกับ SalesOrderController.GetStockRequirementSap (MD04)
        // ─────────────────────────────────────────────────────────────────────────────

        private enum CustomerVisibility { Full, CodeOnly, Hidden }

        private async Task<CustomerVisibility> ResolveCustomerVisibilityAsync(
            View_UserPermission permission, string soldTo, string? soSalesGroup, CancellationToken ct)
        {
            var scope = ResolveScope(permission);
            var isPurchase = string.Equals(permission.Department?.Trim(), "purchase", StringComparison.OrdinalIgnoreCase);
            var fullAccess = scope == DataScopes.CrossCompany || scope == DataScopes.Company;

            bool canView;
            if (fullAccess)
            {
                canView = true;
            }
            else if (scope == DataScopes.Division)
            {
                var division = (permission.Division ?? "").Trim().ToUpperInvariant();
                canView = division.Length > 0 &&
                          string.Equals((soSalesGroup ?? "").Trim(), division, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                // Own: ลูกค้าต้องอยู่ใน Customer Master (Partner Function Z2) ของตัวเอง
                var username = (permission.Username ?? "").Trim().ToUpper();
                canView = username.Length > 0 && await _context.Ms_BusinessPartnerCustSalesPartnerFunc
                    .AsNoTracking()
                    .AnyAsync(x => x.PartnerFunction == "Z2" &&
                                   x.BPCustomerNumber != null &&
                                   x.BPCustomerNumber.Trim().ToUpper() == username &&
                                   x.Customer != null &&
                                   x.Customer.Trim() == soldTo, ct);
            }

            // ไม่มี CanViewCustomer → ซ่อน (ยกเว้น Cross/Company) เหมือน MD04
            if (!permission.CanViewCustomer && !fullAccess) canView = false;

            if (canView) return CustomerVisibility.Full;
            return isPurchase ? CustomerVisibility.CodeOnly : CustomerVisibility.Hidden;
        }

        /// <summary>ชื่อลูกค้า: View_MGT_GLC_ALL_Sales → fallback Mapping_Soldtos (SO ที่ยังไม่ Billing)</summary>
        private async Task<string?> LookupCustomerNameAsync(string soldTo, CancellationToken ct)
        {
            var name = await _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.SoldToParty == soldTo && x.CustomerFullName != null)
                .OrderByDescending(x => x.BillingDocumentDate)
                .Select(x => x.CustomerFullName)
                .FirstOrDefaultAsync(ct);

            if (!string.IsNullOrWhiteSpace(name)) return name;

            return await _context.Mapping_Soldtos
                .AsNoTracking()
                .Where(x => x.Customer != null && x.Customer.Trim() == soldTo)
                .Select(x => x.FullName)
                .FirstOrDefaultAsync(ct);
        }

        private static string ResolveScope(View_UserPermission permission)
        {
            var rawScope = permission.DataScope?.Trim();
            if (!string.IsNullOrWhiteSpace(rawScope))
                return DataScopes.Normalize(rawScope);

            var tier = (permission.Tier ?? "").Trim().ToUpperInvariant();
            var roleKey = (permission.RoleKey ?? "").Trim().ToUpperInvariant();
            var userRole = (permission.UserRole ?? "").Trim().ToUpperInvariant();

            if (tier == "TIER4" && (roleKey == "ADMIN" || userRole == "ADMIN")) return DataScopes.CrossCompany;
            if (tier == "TIER3" && (roleKey == "MANAGER" || userRole == "MANAGER")) return DataScopes.Company;
            if (tier == "TIER2" && (roleKey == "LEADER" || userRole == "LEADER")) return DataScopes.Division;
            return DataScopes.Own;
        }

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
