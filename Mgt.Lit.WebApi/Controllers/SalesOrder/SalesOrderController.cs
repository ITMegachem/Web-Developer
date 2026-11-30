using Mgt.Lit.Core.Data;
using Mgt.Lit.Core.DTOs;
using Mgt.Lit.Core.Entities;
using Mgt.Lit.Core.Services;
using Mgt.Lit.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System.Net.ServerSentEvents;
using System.Runtime;
using System.Security.Claims;
using System.Text.Json;
using static Microsoft.EntityFrameworkCore.DbLoggerCategory.Database;
using static SapService;

namespace Mgt.Lit.WebApi.Controllers.SalesOrder
{
    [ServiceFilter(typeof(ActivityLogFilter))]
    [ApiController]
    [Route("api/MGT_SalesOrder")]
    public class SalesOrderController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly SapService _sapService;


        public SalesOrderController(AppDbContext context, SapService sapService)
        {
            _context = context;
            _sapService = sapService;
        }
        [Authorize]
        [HttpPost("Saleslist")]
        public async Task<IActionResult> GetSalesOrderList([FromBody] SalesOrderRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            Console.WriteLine($"Username: {permission.Username}");
            Console.WriteLine($"CompanyID: {permission.CompanyID}");
            Console.WriteLine($"Division: {permission.Division}");
            Console.WriteLine($"DataScope(raw): {permission.DataScope}");
            Console.WriteLine($"DataScope(normalized): {DataScopes.Normalize(permission.DataScope)}");

            var query = BuildSalesBaseQuery(request, permission);
            query = ApplySalesPermission(query, permission);

            Console.WriteLine($"FullName: {permission.FullName}");
            Console.WriteLine($"SalesOrganizationCode: {permission.SalesOrganizationCode}");

            var distinctQuery = BuildDistinctSalesOrderQuery(query);

            var totalCount = await distinctQuery.CountAsync();

            var items = await distinctQuery
    .OrderByDescending(x => x.BillingDocumentDate)
    .ThenBy(x => x.BillingDocument)
    .ThenBy(x => x.SalesOrderDocument)
    .ThenBy(x => x.Material)
    .Skip((request.Page - 1) * request.PageSize)
    .Take(request.PageSize)
    .Select(x => new SalesOrderResponseDto
    {
        BillingDocument = x.BillingDocument,
        BillingDocumentDate = x.BillingDocumentDate,
        DeliveryDate = x.DeliveryDate,         // ← เพิ่ม
        SalesOrderDocument = x.SalesOrderDocument,
        SoldToParty = x.SoldToParty,
        SoldToName = x.SoldToName,
        SoldToMappingAddress = x.SoldToMappingAddress,
        ShiptoCode = x.ShiptoCode,
        ShipToName = x.ShipToName,
        ShipToMappingAddress = x.ShipToMappingAddress,
        Material = x.Material,
        MaterialName = x.MaterialName,
        SalesEmployeeID = x.SalesEmployeeID
    })
    .ToListAsync();

            return Ok(new
            {
                totalCount,
                page = request.Page,
                pageSize = request.PageSize,
                items
            });
        }
        private IQueryable<View_MGT_GLC_ALL_Sales> BuildSalesBaseQuery(
    SalesOrderRequestDto request,
    View_UserPermission permission)
        {
            var query = _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.BillingDocument != null);

            if (!string.IsNullOrEmpty(request.SalesOrganization))
                query = query.Where(x => x.SalesOrganization == request.SalesOrganization);

            if (request.DeliveryDateFrom.HasValue)
            {
                var from = request.DeliveryDateFrom.Value.Date;
                query = query.Where(x => x.DeliveryDate >= from);
            }

            if (request.DeliveryDateTo.HasValue)
            {
                var to = request.DeliveryDateTo.Value.Date.AddDays(1);
                query = query.Where(x => x.DeliveryDate < to);
            }

            if (!string.IsNullOrWhiteSpace(request.Document))
            {
                var keyword = $"%{request.Document.Trim()}%";
                query = query.Where(x =>
                    EF.Functions.Like(x.BillingDocument, keyword) ||
                    EF.Functions.Like(x.SalesDocument, keyword));
            }

            if (!string.IsNullOrWhiteSpace(request.SoldToParty))
            {
                var keyword = $"%{request.SoldToParty.Trim()}%";
                query = query.Where(x =>
                    EF.Functions.Like(x.SoldToParty, keyword) ||
                    EF.Functions.Like(x.SoldToName, keyword));
            }

            if (!string.IsNullOrWhiteSpace(request.Material))
            {
                var keyword = $"%{request.Material.Trim()}%";
                query = query.Where(x =>
                    EF.Functions.Like(x.Material, keyword) ||
                    EF.Functions.Like(x.MaterialName, keyword));
            }

            return query;
        }
        [Authorize]
        [HttpPost("ExportSales")]
        public async Task<IActionResult> ExportSales([FromBody] SalesOrderRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            var query = BuildSalesBaseQuery(request, permission);
            query = ApplySalesPermission(query, permission);

            var items = await BuildDistinctSalesOrderQuery(query)
                .OrderByDescending(x => x.BillingDocumentDate)
                .ThenBy(x => x.BillingDocument)
                .ThenBy(x => x.SalesOrderDocument)
                .ThenBy(x => x.Material)
                .Select(x => new
                {
                    x.BillingDocument,
                    x.BillingDocumentDate,
                    x.SalesOrderDocument,
                    x.SoldToParty,
                    x.SoldToName,
                    x.SoldToMappingAddress,
                    x.ShiptoCode,
                    x.ShipToName,
                    x.ShipToMappingAddress,
                    x.Material,
                    x.MaterialName,
                    x.SalesEmployeeID
                })
                .ToListAsync();

            return Ok(items);
        }
        [Authorize]
        [HttpPost("StockofMaterial")]
        public async Task<IActionResult> GetStockofMaterial([FromBody] MaterialStockRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page2Access) return Forbid();

            // ✅ DataScope กรอง Material
            var material = request.Material?.Trim();
            //var scope = ResolveScope(permission);
            //var skipMaterialFilter = scope == DataScopes.Company
            //                      || scope == DataScopes.CrossCompany
            //                      || scope == DataScopes.Division; // ← เพิ่มตรงนี้

            //if (!skipMaterialFilter)
            //{
            //    var allowedMaterials = await GetAllowedMaterialsAsync(permission);
            //    if (allowedMaterials != null &&
            //        !string.IsNullOrWhiteSpace(material) &&
            //        !allowedMaterials.Contains(material))
            //        return Forbid();
            //}
            var sqlItems = await _context.View_MaterialStock_WeightKG
                .AsNoTracking()
                .Where(x =>
                    (string.IsNullOrEmpty(request.Plant) || x.Plant == request.Plant) &&
                    (string.IsNullOrEmpty(material) || x.Material == material))
                .ToListAsync();

            var sqlDict = sqlItems
                .GroupBy(x => x.Material!)
                .ToDictionary(g => g.Key, g => g.First());

            var sapJson = await _sapService
                .GetWarehouseStockCostByBatchAsync(request.Material, request.Batch);

            var sapResponse = JsonSerializer.Deserialize<SapWarehouseStockResponseDto>(
                sapJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            var sapData = sapResponse?._Detail ?? new List<SapWarehouseStockDetailDto>();

            var salesOrg = GetCompanySalesOrg(permission.CompanyID);

            var materialGroups = await _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.Material != null && x.SalesGroup != null)
                .Where(x => string.IsNullOrWhiteSpace(salesOrg) || x.SalesOrganization == salesOrg)
                .Select(x => new
                {
                    x.Material,
                    x.ProductGroup,
                    x.SalesGroup,
                    x.IndustryName,
                    x.SalesEmployeeID
                })
                .ToListAsync();

            var materialGroupDict = materialGroups
                .GroupBy(x => x.Material!)
                .ToDictionary(
                    g => g.Key,
                    g => new
                    {
                        MaterialGroupName = g.First().ProductGroup ?? "",
                        SalesGroup = string.Join(", ",
                            g.Where(x => !string.IsNullOrWhiteSpace(x.SalesGroup))
                             .Select(x => x.SalesGroup)
                             .Distinct())
                    });
            var msProductDict = await _context.Ms_Product
    .AsNoTracking()
    .Where(x => string.IsNullOrEmpty(material) || x.Product == material)
    .Select(x => new { x.Product, x.NetWeight })
    .ToListAsync();

            // ✅ Parse ใน memory แทน ไม่ให้ EF แปลงใน SQL
            var msProductLookup = msProductDict
                .Where(x => x.Product != null)
                .Select(x => new
                {
                    x.Product,
                    NetWeightDecimal = decimal.TryParse(
                        x.NetWeight,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var v) && v > 0 ? v : (decimal?)null
                })
                .Where(x => x.NetWeightDecimal != null)
                .GroupBy(x => x.Product!)
                .ToDictionary(g => g.Key, g => g.First().NetWeightDecimal);

            var items = sapData
                .Where(s => string.IsNullOrEmpty(request.Plant) ||
                s.Plant == request.Plant ||
                s.Plant == GetCompanySalesOrg(permission.CompanyID))  
    .Select(s =>
    {
        sqlDict.TryGetValue(s.Material_Code ?? "", out var sql);
        materialGroupDict.TryGetValue(s.Material_Code ?? "", out var matInfo);

        decimal unitKg = 0;
        decimal? netWeight = sql?.NetWeight;

        if (netWeight == null || netWeight <= 0)
            msProductLookup.TryGetValue(s.Material_Code ?? "", out netWeight);

        if (netWeight != null && netWeight > 0)
            unitKg = s.Price_KG / netWeight.Value;
        return new MaterialStockResponseDto
        {
            MaterialCode = s.Material_Code,
            MaterialDescription = s.Material_Name,
            BatchNo = s.Batch_Code?.Trim(),
            Plant = s.Plant,
            StorageLocation = s.Storage_Loc ?? "-",  // ✅ ส่งค่าจริง
            Unrestricted_Stock = s.Unrestricted_Stock,
           // Blocked_Stock = s.Blocked_Stock,
            QualityInspection = s.Stock_in_QI,
            TotalValue = permission.CanViewCost
                ? s.Value_of_Unrestricted_Stock + s.Value_of_Blocked_Stock + s.Value_of_Stock_in_QI
                : 0,
            CostPerKg = permission.CanViewCost ? s.Price_KG : 0,
            ExpDate = s.EXP_Date,
            Unit = sql?.Unit ?? s.Unit,
            MaterialGroup = matInfo?.MaterialGroupName,
            SalesGroup = matInfo?.SalesGroup,
            ConversionText = sql?.NetWeight?.ToString("G29") ?? "0",
            UnitKg = unitKg
        };
    })
    .OrderBy(x => x.BatchNo)
    .ThenBy(x => x.StorageLocation)
    .ToList();

            return Ok(new
            {
                totalCount = items.Count,
                page = request.Page,
                pageSize = request.PageSize,
                items
            });
        }
        //Api MD04 Warehouse Stock Movement
        [Authorize]
        [HttpPost("StockMovement")]
        public async Task<IActionResult> GetStockRequirementSap([FromBody] StockMovementRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page3Access) return Forbid();

            var material = request.Material?.Trim();
            var requestedPlant = request.Plant?.Trim();

            if (string.IsNullOrWhiteSpace(material))
                return BadRequest(new { message = "Material is required." });

            var allowedMaterials = await GetAllowedMaterialsForMovementAsync(permission);
            if (allowedMaterials != null && !allowedMaterials.Contains(material))
                return Forbid();

            var plantsToQuery = GetPlantsForStockMovement(permission, requestedPlant).ToList();
            if (!plantsToQuery.Any()) return Forbid();

            try
            {
                StockRequirementResponse? mergedSapData = null;

                foreach (var plant in plantsToQuery)
                {
                    var jsonResult = await _sapService.GetStockRequirementAsync(material, plant);
                    var currentSapData = JsonSerializer.Deserialize<StockRequirementResponse>(
                        jsonResult,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (currentSapData == null) continue;

                    if (mergedSapData == null)
                        mergedSapData = currentSapData;
                    else if (currentSapData._Detail != null && currentSapData._Detail.Any())
                    {
                        if (mergedSapData._Detail == null)
                            mergedSapData._Detail = currentSapData._Detail;
                        else
                            mergedSapData._Detail.AddRange(currentSapData._Detail);
                    }
                }

                if (mergedSapData == null || mergedSapData._Detail == null || !mergedSapData._Detail.Any())
                    return Ok(new
                    {
                        material_Code = material,
                        plant = requestedPlant ?? string.Join(",", plantsToQuery),
                        _Detail = new List<object>()
                    });
                if (mergedSapData._Detail != null)
                {
                    mergedSapData._Detail = mergedSapData._Detail
                        .Where(x => !string.Equals(x.Plant, "1900", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                // ✅ (ชั่วคราว) ตัด ShpgNt ของ PO ที่ถูก cancel/Block (เช็กสดกับ SAP) — ลบบรรทัดนี้ได้เมื่อทีม SAP แก้ ZC_MMI101 แล้ว
                if (mergedSapData._Detail != null)
                    await RemoveShpgNtOfCancelledPoAsync(mergedSapData._Detail);

                // ✅ เช็คอีกครั้งหลัง filter
                if (!mergedSapData._Detail.Any())
                    return Ok(new
                    {
                        material_Code = material,
                        plant = requestedPlant ?? string.Join(",", plantsToQuery),
                        _Detail = new List<object>()
                    });
                // ── Material Group ────────────────────────────────────────────────────
                var materialCodes = mergedSapData._Detail
                    .Select(x => x.Material_Code)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct()
                    .ToList();

                if (materialCodes.Any())
                {
                    var salesOrg = GetCompanySalesOrg(permission.CompanyID);
                    var materialQuery = _context.View_MGT_GLC_ALL_Sales
                        .AsNoTracking()
                        .Where(x => materialCodes.Contains(x.Material));

                    if (ResolveScope(permission) != DataScopes.CrossCompany &&
                        !string.IsNullOrWhiteSpace(salesOrg))
                        materialQuery = materialQuery.Where(x => x.SalesOrganization == salesOrg);

                    var materialInfo = await materialQuery
                        .Select(x => new { x.Material, x.ProductGroup, x.SalesGroup })
                        .Distinct()
                        .ToListAsync();

                    var materialDict = materialInfo
                        .GroupBy(x => x.Material)
                        .ToDictionary(g => g.Key, g => new
                        {

                            g.First().ProductGroup,
                            SalesGroup = string.Join(", ",
                                g.Where(x => !string.IsNullOrWhiteSpace(x.SalesGroup))
                                 .Select(x => x.SalesGroup).Distinct())
                        });

                    foreach (var item in mergedSapData._Detail)
                    {
                        if (!string.IsNullOrWhiteSpace(item.Material_Code) &&
                            materialDict.TryGetValue(item.Material_Code, out var info))
                        {
                            Console.WriteLine($"[SAP] RefDoc={item.Ref_Doc} Plant={item.Plant} Customer={item.Customer_Code}");
                            item.MaterialGroupDescription = info.ProductGroup;
                            item.SalesGroup = info.SalesGroup;
                        }
                    }
                }

                // ── เทียบ RefDoc กับ OpSalesOrder ─────────────────────────────────────
                var refDocs = mergedSapData._Detail
                    .Where(x => !string.IsNullOrWhiteSpace(x.Ref_Doc))
                    .Select(x => x.Ref_Doc!.Trim())
                    .Distinct()
                    .ToList();

                var currentScope = ResolveScope(permission);

                // ✅ ดึง SalesDocument ที่ user นี้มีสิทธิ์จริงๆ
                HashSet<string> ownRefDocs = new(StringComparer.OrdinalIgnoreCase);
                if (refDocs.Any() &&
    currentScope != DataScopes.CrossCompany &&
    currentScope != DataScopes.Company)
                {
                    // ✅ หา SalesOrder จาก refDocs ผ่าน Op_SalesOrder ก่อน
                    var salesOrdersFromRefDocs = await _context.View_Sales_with_Op_SalesOrder
                        .AsNoTracking()
                        .Where(x => x.PartnerFunction == "Z2" &&
                                    x.Customer != null &&
                                   (EF.Functions.Like(x.Customer, "MGT%") ||
                                    EF.Functions.Like(x.Customer, "GLC%")) &&
                                    x.SalesOrder != null &&
                                    refDocs.Contains(x.SalesOrder))
                        .Select(x => x.SalesOrder!)
                        .Distinct()
                        .ToListAsync();
                    // ก่อน if (salesOrdersFromRefDocs.Any())

                    if (salesOrdersFromRefDocs.Any())
                    {
                        if (currentScope == DataScopes.Division)
                        {
                            var division = permission.Division?.Trim().ToUpper() ?? "";

                            ownRefDocs = (await _context.View_Sales_with_Op_SalesOrder
                                .AsNoTracking()
                                .Where(x => x.SalesGroup != null &&
                                            x.SalesGroup.Trim().ToUpper() == division &&
                                            x.SalesOrder != null &&
                                            refDocs.Contains(x.SalesOrder))
                                .Select(x => x.SalesOrder!)
                                .Distinct()
                                .ToListAsync())
                                .ToHashSet(StringComparer.OrdinalIgnoreCase);

                            var billedDocs = await _context.View_MGT_GLC_ALL_Sales
                                .AsNoTracking()
                                .Where(x => x.SalesDocument != null &&
                                            x.SalesGroup != null &&
                                            x.SalesGroup.Trim().ToUpper() == division &&
                                            refDocs.Contains(x.SalesDocument))
                                .Select(x => x.SalesDocument!)
                                .Distinct()
                                .ToListAsync();

                            foreach (var doc in billedDocs)
                                ownRefDocs.Add(doc);
                        }
                        else if (currentScope == DataScopes.Own)
                        {
                            var userUsername = permission.Username?.Trim().ToUpper();

                            // ❌ ลบ Step 1 (View_MGT_GLC_ALL_Sales historical)
                            // ❌ ลบ Step 2 (Z2 Username จาก View_Sales_with_Op_SalesOrder ข้อมูลเก่า)

                            // ✅ Step 3 เท่านั้น: Customer Master ปัจจุบัน
                            if (!string.IsNullOrWhiteSpace(userUsername))
                            {
                                var sapCustomerCodes = mergedSapData._Detail
                                    .Where(x => !string.IsNullOrWhiteSpace(x.Customer_Code))
                                    .Select(x => x.Customer_Code!.Trim())
                                    .Distinct()
                                    .ToList();

                                if (sapCustomerCodes.Any())
                                {
                                    var myCustomerMaster = await _context.Ms_BusinessPartnerCustSalesPartnerFunc
                                        .AsNoTracking()
                                        .Where(x => x.PartnerFunction == "Z2" &&
                                                    x.BPCustomerNumber != null &&
                                                    x.BPCustomerNumber.Trim().ToUpper() == userUsername &&
                                                    x.Customer != null &&
                                                    sapCustomerCodes.Contains(x.Customer.Trim()))
                                        .Select(x => x.Customer!.Trim())
                                        .Distinct()
                                        .ToListAsync();

                                    Console.WriteLine($"[OWN] CustomerMaster={string.Join(",", myCustomerMaster)}");

                                    foreach (var item in mergedSapData._Detail)
                                    {
                                        if (!string.IsNullOrWhiteSpace(item.Ref_Doc) &&
                                            !string.IsNullOrWhiteSpace(item.Customer_Code) &&
                                            myCustomerMaster.Contains(item.Customer_Code.Trim()))
                                        {
                                            ownRefDocs.Add(item.Ref_Doc.Trim());
                                            Console.WriteLine($"[OWN] Added: {item.Ref_Doc} Customer={item.Customer_Code}");
                                        }
                                    }
                                }
                            }

                            Console.WriteLine($"[OWN] ownRefDocs.Count={ownRefDocs.Count}");
                        }
                    }
                       
                }

                if (refDocs.Any())
                {
                    var opSalesData = await _context.View_Sales_with_Op_SalesOrder
                        .AsNoTracking()
                        .Where(x => x.PartnerFunction == "Z2" &&
                                    x.Customer != null &&
                                   (EF.Functions.Like(x.Customer, "MGT%") ||
                                    EF.Functions.Like(x.Customer, "GLC%")) &&
                                    x.SalesOrder != null &&
                                    refDocs.Contains(x.SalesOrder))
                        .Select(x => new {
                            x.SalesOrder,
                            x.Customer,
                            x.SoldToParty,
                            x.PurchaseOrderByCustomer
                        })
                        .ToListAsync();

                    var opSalesLookup = opSalesData
                        .GroupBy(x => x.SalesOrder!)
                        .ToDictionary(g => g.Key, g => g.First());

                    // ✅ trimmed → ใช้ใน dict key
                    var soldToParties = opSalesData
                        .Select(x => x.SoldToParty?.Trim())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(x => x!)
                        .Distinct()
                        .ToList();

                    // ✅ raw (ไม่ trim) → ใช้ใน SQL Contains
                    var soldToPartiesRaw = opSalesData
                        .Select(x => x.SoldToParty)
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(x => x!)
                        .Distinct()
                        .ToList();

                    var customerInfoDict = new Dictionary<string, (string FullName, string IndustryCode, string IndustryName)>
                        (StringComparer.OrdinalIgnoreCase);

                    if (soldToParties.Any())
                    {
                        var customerData = await _context.View_MGT_GLC_ALL_Sales
                            .AsNoTracking()
                            .Where(x => x.SoldToParty != null &&
                                        soldToPartiesRaw.Contains(x.SoldToParty))
                            .Select(x => new
                            {
                                SoldToParty = x.SoldToParty!.Trim(),
                                x.CustomerFullName,
                                x.IndustryCode,
                                x.IndustryName
                            })
                            .Distinct()
                            .ToListAsync();

                        customerInfoDict = customerData
                            .Where(x => !string.IsNullOrWhiteSpace(x.SoldToParty))
                            .GroupBy(x => x.SoldToParty.Trim())
                            .ToDictionary(
                                g => g.Key,
                                g => (
                                    FullName: g.First().CustomerFullName ?? "",
                                    IndustryCode: g.First().IndustryCode ?? "",
                                    IndustryName: g.First().IndustryName ?? ""
                                )
                            );

                        // ✅ fallback จาก Mapping_Soldtos สำหรับ SO ที่ยังไม่ Billing
                        var missingSoldTos = soldToParties
                            .Where(s => !customerInfoDict.ContainsKey(s))
                            .ToList();

                        if (missingSoldTos.Any())
                        {
                            var mappingData = await _context.Mapping_Soldtos
                                .AsNoTracking()
                                .Where(x => x.Customer != null &&
                                            missingSoldTos.Contains(x.Customer.Trim()))
                                .Select(x => new
                                {
                                    Customer = x.Customer!.Trim(),
                                    x.FullName
                                })
                                .Distinct()
                                .ToListAsync();
                            Console.WriteLine($"[DEBUG MAPPING] mappingData.Count={mappingData.Count}");
                            foreach (var m in mappingData.Take(5))
                                Console.WriteLine($"[DEBUG MAPPING] Customer={m.Customer} FullName={m.FullName}");
                            foreach (var m in mappingData)
                            {
                                if (!string.IsNullOrWhiteSpace(m.Customer) &&
                                    !customerInfoDict.ContainsKey(m.Customer))
                                {
                                    customerInfoDict[m.Customer] = (
                                        FullName: m.FullName ?? "",
                                        IndustryCode: "",
                                        IndustryName: ""
                                    );
                                }
                            }
                        }
                    }

                    var dept = permission.Department?.ToLower() ?? "";
                    var isPurchase = dept == "purchase";

                    foreach (var item in mergedSapData._Detail)
                    {
                        var refDoc = item.Ref_Doc?.Trim() ?? "";
                        if (string.IsNullOrWhiteSpace(refDoc)) continue;

                        bool canViewCustomer =
    currentScope == DataScopes.CrossCompany ||
    currentScope == DataScopes.Company ||
    // ✅ Division — เห็นทุก SO ใน BU ตัวเอง ไม่ต้องเช็ค CanViewCustomer
    (currentScope == DataScopes.Division && ownRefDocs.Contains(refDoc)) ||
    (currentScope == DataScopes.Own && ownRefDocs.Contains(refDoc));
                        if (opSalesLookup.TryGetValue(refDoc, out var opSales))
                        {
                            var soldTo = opSales.SoldToParty?.Trim() ?? "";

                            if (canViewCustomer)
                            {
                                if (customerInfoDict.TryGetValue(soldTo, out var info))
                                {
                                    item.Customer_Code = soldTo;
                                    item.Customer_Name = info.FullName;
                                    item.IndustryCode = info.IndustryCode;
                                    item.IndustryName = info.IndustryName;
                                }
                                else
                                {
                                    item.Customer_Code = soldTo;
                                    item.Customer_Name = soldTo;
                                }
                            }
                            else
                            {
                                // ✅ Purchase เห็น Code, Sales ซ่อนทั้งหมด
                                item.Customer_Code = isPurchase ? soldTo : null;
                                item.Customer_Name = null;
                                item.IndustryCode = null;
                                if (customerInfoDict.TryGetValue(soldTo, out var info))
                                    item.IndustryName = info.IndustryName;
                            }
                        }
                        else
                        {
                            if (!canViewCustomer)
                            {
                                // ✅ Purchase คง SAP Code ไว้, Sales ซ่อนหมด
                                if (!isPurchase)
                                    item.Customer_Code = null;
                                item.Customer_Name = null;
                                item.IndustryCode = null;
                                //item.IndustryName = null;
                            }
                        }
                    }
                }

                // ── CanViewVendor ──────────────────────────────────────────────────────
                if (!permission.CanViewVendor)
                    foreach (var item in mergedSapData._Detail)
                    {
                        item.Vendor_Code = null;
                        item.Vendor_Name = null;
                    }

               
                // และเช็ค canViewCustomer
                foreach (var item in mergedSapData._Detail)
                {
                    var refDoc = item.Ref_Doc?.Trim() ?? "";
                    Console.WriteLine($"[CHECK] RefDoc={refDoc} inOwnRefDocs={ownRefDocs.Contains(refDoc)} canView=?");
                }
                // ── CanViewCustomer ────────────────────────────────────────────────
                if (!permission.CanViewCustomer)
                {
                    var dept = permission.Department?.ToLower() ?? "";

                    // ✅ Admin (CrossCompany) และ Manager (Company) ไม่ต้อง hide
                    var skipHide = currentScope == DataScopes.CrossCompany
                               || currentScope == DataScopes.Company;

                    if (!skipHide)
                    {
                        foreach (var item in mergedSapData._Detail)
                        {
                            item.Customer_Name = null;
                            item.IndustryCode = null;

                            if (dept != "purchase")
                                item.Customer_Code = null;
                        }
                    }
                }

                mergedSapData.Plant = requestedPlant ?? string.Join(",", plantsToQuery);
                // ก่อน return Ok(mergedSapData)
                /*foreach (var d in mergedSapData._Detail)
                {
                    Console.WriteLine($"[STOCK] Ref={d.Ref_Doc} Industry={d.IndustryCode}/{d.IndustryName}");
                }*/
                return Ok(mergedSapData);
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        //Api MB52 Warehouse Stock Movement
        [Authorize]
        [HttpPost("Stockmaterial")]
        public async Task<IActionResult> GetStockMaterialSap([FromBody] MaterialStockRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page2Access)
                return Forbid();

            try
            {
                var jsonResult = await _sapService
                    .GetWarehouseStockCostByBatchAsync(request.Material_Code, request.Batch_Code);

                return Content(jsonResult, "application/json");
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        // Api MB51 Material Document List
        [Authorize]
        [HttpPost("MaterialDocumentList")]
        public async Task<IActionResult> GetMaterialDocumentList(
            [FromBody] MaterialDocumentRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page2Access) return Forbid();

            var material = request.Material?.Trim();
            var hasDoc = !string.IsNullOrWhiteSpace(request.MaterialDocument);

            // ✅ กันยิงเปล่า — SAP จะ timeout ถ้าไม่มี filter
            if (!hasDoc && string.IsNullOrWhiteSpace(material) &&
                !request.PostingDateFrom.HasValue)
                return BadRequest(new { message = "กรุณาระบุ Material หรือช่วง Posting Date อย่างน้อย 1 อย่าง" });

            // ── Plant ตาม scope (ใช้ helper เดิม) ────────────────────────────────
            var plantsToQuery = GetPlantsForStockMovement(permission, request.Plant?.Trim()).ToList();
            if (!plantsToQuery.Any()) return Forbid();

            try
            {
                static DateTime? ParseSapDate(string? raw)
                {
                    if (string.IsNullOrWhiteSpace(raw)) return null;
                    var m = System.Text.RegularExpressions.Regex.Match(raw, @"-?\d+");
                    return m.Success && long.TryParse(m.Value, out var ms)
                        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime
                        : null;
                }

                static decimal? ParseDec(JsonElement el, string key)
                {
                    if (!el.TryGetProperty(key, out var p)) return null;
                    var raw = p.ValueKind == JsonValueKind.String ? p.GetString() : p.GetRawText();
                    return decimal.TryParse(raw,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var v) ? v : null;
                }

                static string? Str(JsonElement el, string key) =>
                    el.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String
                        ? p.GetString() : null;

                // ── 1. ยิง SAP ทีละ Plant แล้ว merge ─────────────────────────────
                var rows = new List<SapService.SapMaterialDocumentRow>();

                foreach (var p in plantsToQuery)
                {
                    var r = await _sapService.GetMaterialDocumentRowsAsync(
                        material: material,
                        plant: p,
                        storageLocation: request.StorageLocation?.Trim(),
                        batch: request.Batch?.Trim(),
                        postingDateFrom: request.PostingDateFrom,
                        postingDateTo: request.PostingDateTo,
                        movementType: request.MovementType?.Trim(),
                        materialDocument: request.MaterialDocument?.Trim(),
                        materialDocumentYear: request.MaterialDocumentYear?.Trim(),
                        top: 2000);

                    rows.AddRange(r);
                }

                rows = rows
                    .Where(x => !string.Equals(x.Plant, "1900", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (!rows.Any())
                    return Ok(new
                    {
                        totalCount = 0,
                        page = request.Page,
                        pageSize = request.PageSize,
                        items = new List<MaterialDocumentItemDto>()
                    });

                // ── 2. Material Description (ใช้ pattern fallback เดิม) ──────────
                var materialCodes = rows.Select(x => x.Material)
     .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())
     .Distinct().ToList();
                var materialDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (materialCodes.Any())
                {
                    var fromDesc = await _context.Ms_ProductDescription
                        .AsNoTracking()
                        .Where(x => x.Product != null &&
                                    materialCodes.Contains(x.Product) &&
                                    x.Language == "EN")
                        .Select(x => new { x.Product, x.ProductDescription })
                        .ToListAsync();

                    foreach (var f in fromDesc)
                        if (!string.IsNullOrEmpty(f.Product))
                            materialDict[f.Product] = f.ProductDescription ?? "";

                    var missing = materialCodes.Where(m => !materialDict.ContainsKey(m)).ToList();
                    if (missing.Any())
                    {
                        var fromSales = await _context.View_MGT_GLC_ALL_Sales
                            .AsNoTracking()
                            .Where(x => x.Material != null && missing.Contains(x.Material))
                            .Select(x => new { x.Material, x.MaterialName })
                            .Distinct()
                            .ToListAsync();

                        foreach (var f in fromSales)
                            if (!string.IsNullOrEmpty(f.Material) && !materialDict.ContainsKey(f.Material))
                                materialDict[f.Material] = f.MaterialName ?? "";
                    }
                }

                // ── 3. Map → DTO ─────────────────────────────────────────────────
                var items = rows.Select(x =>
                {
                    var sign = string.Equals(x.DebitCreditCode, "H", StringComparison.OrdinalIgnoreCase) ? -1m : 1m;
                    materialDict.TryGetValue(x.Material ?? "", out var matDesc);

                    return new MaterialDocumentItemDto
                    {
                        MaterialDocument = x.MaterialDocument,
                        MaterialDocumentYear = x.MaterialDocumentYear,
                        MaterialDocumentItem = x.MaterialDocumentItem,
                        PostingDate = x.PostingDate,
                        DocumentDate = x.DocumentDate,
                        CreatedByUser = x.CreatedByUser,

                        Material = x.Material,
                        MaterialDescription = matDesc,
                        Plant = x.Plant,
                        StorageLocation = x.StorageLocation,
                        Batch = x.Batch,

                        MovementType = x.GoodsMovementType,
                        MovementTypeDescription = _sapService.GetMovementTypeDescription(x.GoodsMovementType),
                        DebitCreditCode = x.DebitCreditCode,

                        // SAP ส่ง quantity เป็นบวกเสมอ → ใส่เครื่องหมายตาม D/C (S=รับ, H=จ่าย)
                        Quantity = x.QuantityInEntryUnit * sign,
                        EntryUnit = x.EntryUnit,
                        QuantityInBaseUnit = x.QuantityInBaseUnit * sign,
                        BaseUnit = x.MaterialBaseUnit,

                        Amount = permission.CanViewCost ? x.ExternalAmount : null,
                        Currency = permission.CanViewCost ? x.CompanyCodeCurrency : null,

                        RefDocType = x.GoodsMovementRefDocType,
                        PurchaseOrder = x.PurchaseOrder,
                        DeliveryDocument = x.Delivery,
                        SalesOrder = x.SalesOrder,
                        Customer = permission.CanViewCustomer ? x.Customer : null,
                        Supplier = permission.CanViewVendor ? x.Supplier : null,
                        Reservation = x.Reservation,

                        ItemText = x.ItemText,
                        ShelfLifeExpirationDate = x.ShelfLifeExpirationDate,
                        IsCancelled = x.IsCancelled,
                        ReversedMaterialDocument = x.ReversedMaterialDocument
                    };
                })
 .OrderByDescending(x => x.PostingDate)
 .ThenBy(x => x.MaterialDocument)
 .ThenBy(x => x.MaterialDocumentItem)
 .ToList();

                var totalCount = items.Count;
                var paged = items
                    .Skip((request.Page - 1) * request.PageSize)
                    .Take(request.PageSize)
                    .ToList();

                return Ok(new
                {
                    totalCount,
                    page = request.Page,
                    pageSize = request.PageSize,
                    items = paged
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        // movement type ที่นับเป็น consumption: ขาย + เบิกใช้ (ไม่รวมโอนย้าย/ตรวจนับ)
        private static readonly HashSet<string> ConsumptionMovementTypes =
     new(StringComparer.OrdinalIgnoreCase)
     { "601", "602", "261", "262", "201", "202" };

        [Authorize]
        [HttpPost("MaterialConsumption")]
        public async Task<IActionResult> GetMaterialConsumption([FromBody] MaterialConsumptionRequest request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page3Access) return Forbid();

            var material = request.Material?.Trim();
            if (string.IsNullOrWhiteSpace(material))
                return BadRequest(new { message = "Material is required" });

            var plants = GetPlantsForStockMovement(permission, null).ToList();
            if (!plants.Any()) return Forbid();

            var yearFrom = request.YearFrom ?? 2020;
            var yearTo = request.YearTo ?? DateTime.Now.Year;
            if (yearFrom > yearTo) (yearFrom, yearTo) = (yearTo, yearFrom);

            // ✅ จุดตัดระหว่าง 2 แหล่งข้อมูล
            // ✅ จุดตัดระหว่าง 2 แหล่งข้อมูล
            var goLive = _sapService.MaterialDocumentGoLiveDate;

            try
            {
                // ── A. MB51 (ตั้งแต่ go-live) ─────────────────────────────────────
                var rows = new List<SapService.SapMaterialDocumentRow>();
                foreach (var p in plants)
                    rows.AddRange(await _sapService.GetMaterialDocumentRowsAsync(
                        material: material, plant: p, top: 5000));

                rows = rows
                    .Where(x => !string.Equals(x.Plant, "1900", StringComparison.OrdinalIgnoreCase))
                    .Where(x => x.PostingDate.HasValue)
                    .Where(x => x.PostingDate!.Value >= goLive)
                    .Where(x => x.PostingDate!.Value.Year >= yearFrom &&
                                x.PostingDate!.Value.Year <= yearTo)
                    .Where(x => !string.IsNullOrWhiteSpace(x.GoodsMovementType) &&
                                ConsumptionMovementTypes.Contains(x.GoodsMovementType!))
                    .ToList();

                static decimal Consumed(SapService.SapMaterialDocumentRow r)
                {
                    var q = Math.Abs(r.QuantityInBaseUnit ?? 0);
                    return string.Equals(r.DebitCreditCode, "H", StringComparison.OrdinalIgnoreCase)
                        ? q : -q;
                }

                var sapByMonth = rows
                    .GroupBy(x => (x.PostingDate!.Value.Year, x.PostingDate!.Value.Month))
                    .ToDictionary(g => g.Key, g => g.Sum(Consumed));

                // ── B. DWH billing (ก่อน go-live) ────────────────────────────────
                var legacyRaw = await _context.View_MGT_GLC_ALL_Sales
                    .AsNoTracking()
                    .Where(x => x.Material == material &&
                                x.x_Year >= yearFrom && x.x_Year <= yearTo)
                    .GroupBy(x => new { x.x_Year, x.x_Month })
                    .Select(g => new
                    {
                        Year = g.Key.x_Year,
                        Month = g.Key.x_Month,
                        Qty = g.Sum(x => x.Quantity) ?? 0
                    })
                    .ToListAsync();

                var legacyByMonth = legacyRaw
                    .Where(x => x.Year.HasValue && x.Month.HasValue)
                    .Where(x => new DateTime(x.Year!.Value, x.Month!.Value, 1) < goLive)
                    .ToDictionary(x => (x.Year!.Value, x.Month!.Value), x => x.Qty);

                // ── C. Material name + NetWeight ─────────────────────────────────
                var materialName = await _context.Ms_ProductDescription
                    .AsNoTracking()
                    .Where(x => x.Product == material && x.Language == "EN")
                    .Select(x => x.ProductDescription)
                    .FirstOrDefaultAsync();

                if (string.IsNullOrWhiteSpace(materialName))
                    materialName = await _context.View_MGT_GLC_ALL_Sales
                        .AsNoTracking()
                        .Where(x => x.Material == material)
                        .Select(x => x.MaterialName)
                        .FirstOrDefaultAsync();

                decimal? netWeight = await _context.View_MaterialStock_WeightKG
                    .AsNoTracking()
                    .Where(x => x.Material == material)
                    .Select(x => x.NetWeight)
                    .FirstOrDefaultAsync();

                if (netWeight == null || netWeight <= 0)
                {
                    var raw = await _context.Ms_Product
                        .AsNoTracking()
                        .Where(x => x.Product == material)
                        .Select(x => x.NetWeight)
                        .FirstOrDefaultAsync();

                    netWeight = decimal.TryParse(raw,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var nw) && nw > 0 ? nw : null;
                }

                var baseUnit = rows.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.MaterialBaseUnit))
                                   ?.MaterialBaseUnit;
                var baseIsKg = string.Equals(baseUnit, "KG", StringComparison.OrdinalIgnoreCase);

                decimal? ToKg(decimal v) =>
                    baseIsKg ? v
                  : netWeight.HasValue ? v * netWeight.Value
                  : (decimal?)null;

                // ── D. รวม 2 แหล่ง แล้วไล่ทุกปีในช่วง ─────────────────────────────
                decimal Qty(int year, int month)
                {
                    var key = (year, month);
                    if (new DateTime(year, month, 1) >= goLive)
                        return sapByMonth.TryGetValue(key, out var s) ? s : 0m;
                    return legacyByMonth.TryGetValue(key, out var l) ? l : 0m;
                }

                var result = Enumerable.Range(yearFrom, yearTo - yearFrom + 1)
                    .Select(year =>
                    {
                        var m = Enumerable.Range(1, 12).Select(i => Qty(year, i)).ToArray();
                        var total = m.Sum();

                        return new
                        {
                            Material = material,
                            MaterialName = materialName ?? "",
                            Year = year,

                            January = m[0],
                            JanuaryKG = ToKg(m[0]),
                            February = m[1],
                            FebruaryKG = ToKg(m[1]),
                            March = m[2],
                            MarchKG = ToKg(m[2]),
                            April = m[3],
                            AprilKG = ToKg(m[3]),
                            May = m[4],
                            MayKG = ToKg(m[4]),
                            June = m[5],
                            JuneKG = ToKg(m[5]),
                            July = m[6],
                            JulyKG = ToKg(m[6]),
                            August = m[7],
                            AugustKG = ToKg(m[7]),
                            September = m[8],
                            SeptemberKG = ToKg(m[8]),
                            October = m[9],
                            OctoberKG = ToKg(m[9]),
                            November = m[10],
                            NovemberKG = ToKg(m[10]),
                            December = m[11],
                            DecemberKG = ToKg(m[11]),

                            Total = total,
                            TotalKG = ToKg(total),

                            NetWeight = netWeight,
                            BaseUnit = baseUnit,
                            SourceCutover = goLive.ToString("yyyy-MM-dd")   // ✅ ให้ Excel เอาไปโชว์ได้
                        };
                    })
                    .ToList();

                return Ok(result);
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        [HttpGet("MaterialLookup")]
        public async Task<IActionResult> GetMaterialLookup([FromQuery] string keyword)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();

            if (!permission.Page3Access && !permission.Page2Access)
                return Forbid();

            keyword = keyword?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(keyword) || keyword.Length < 2)
                return Ok(new List<object>());

            var likeStart = $"{keyword}%";
            var likeAny = $"%{keyword}%";
            _context.Database.SetCommandTimeout(60);

            // ── Source 1: View_MGT_GLC_ALL_Sales ────────────────────────────────────
            var query = _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.Material != null);

            var scope = ResolveScope(permission);
            if (scope != DataScopes.CrossCompany)
            {
                query = query.Where(x => x.SalesOrganization ==
                          NormalizeKey(permission.SalesOrganizationCode));
            }

            var salesItems = await query
                .Where(x =>
                    EF.Functions.Like(x.Material, likeAny) ||
                    EF.Functions.Like(x.MaterialName, likeAny))
                .Select(x => new
                {
                    Code = x.Material!,
                    Name = x.MaterialName ?? "",
                    Priority = EF.Functions.Like(x.Material, likeStart) ? 0
                             : EF.Functions.Like(x.MaterialName, likeStart) ? 1
                             : 2
                })
                .Distinct()
                .OrderBy(x => x.Priority)
                .ThenBy(x => x.Code)
                .Take(20)
                .Select(x => new { x.Code, x.Name })
                .ToListAsync();

            // ── Source 2: Ms_ProductDescription (fallback / supplement) ─────────────
            var productDescItems = await _context.Ms_ProductDescription
                .AsNoTracking()
                .Where(x => x.Product != null && x.Language == "EN" &&
                            (EF.Functions.Like(x.Product, likeAny) ||
                             EF.Functions.Like(x.ProductDescription, likeAny)))
                .Select(x => new { Code = x.Product!, Name = x.ProductDescription ?? "" })
                .Take(30)
                .ToListAsync();

            // ── Merge: prefer salesItems, supplement with productDescItems ───────────
            var existingCodes = salesItems
                .Select(x => x.Code.Trim().ToUpperInvariant())
                .ToHashSet();

            var merged = salesItems
                .Concat(productDescItems
                    .Where(x => !existingCodes.Contains(x.Code.Trim().ToUpperInvariant())))
                .OrderBy(x => x.Code.StartsWith(keyword, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(x => x.Code)
                .Take(20)
                .Select(x => new { x.Code, x.Name })
                .ToList();

            return Ok(merged);
        }
        [HttpGet("MaterialDescription")]
        public async Task<IActionResult> GetMaterialDescription([FromQuery] string code)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();

            code = code?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(code)) return Ok(new { description = "" });

            // Try View_MGT_GLC_ALL_Sales first
            var fromSales = await _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.Material == code)
                .Select(x => x.MaterialName)
                .FirstOrDefaultAsync();

            if (!string.IsNullOrWhiteSpace(fromSales))
                return Ok(new { description = fromSales });

            // Fallback: Ms_ProductDescription
            var fromDesc = await _context.Ms_ProductDescription
                .AsNoTracking()
                .Where(x => x.Product == code && x.Language == "EN")
                .Select(x => x.ProductDescription)
                .FirstOrDefaultAsync();

            return Ok(new { description = fromDesc ?? "" });
        }
        [Authorize]
        [HttpPost("nofreport")]
        public async Task<IActionResult> GetNofReport([FromBody] NofReportRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            // ── Base query ────────────────────────────────────────────────────────────
            // ★ ข้อมูล MGT อย่างเดียว (MGT_Sale) — ไม่รวม GLC_Sales
            //   (เดิมใช้ View_MGT_GLC_ALL_Sales ซึ่ง UNION ALL ข้อมูล GLC เข้ามาด้วย)
            var query = _context.MGT_Sale
                .AsNoTracking()
                .Where(x => x.ProductGroup != null && x.ProductGroup != "");

            if (!string.IsNullOrWhiteSpace(request.ProductGroup))
            {
                query = query.Where(x => x.ProductGroup == request.ProductGroup.Trim());
            }

            if (request.DateFrom.HasValue)
            {
                var from = request.DateFrom.Value.Date;
                query = query.Where(x => x.BillingDocumentDate >= from);
            }

            if (request.DateTo.HasValue)
            {
                var to = request.DateTo.Value.Date.AddDays(1);
                query = query.Where(x => x.BillingDocumentDate < to);
            }

            query = ApplySalesReportPermission(query, permission);   // สิทธิ์แบบเดียวกับ Comprehensive Report (MGT_Sale)

            // ── Step 1: count + availableMonths (ก่อน pagination) ────────────────────
            var totalCount = await query.CountAsync();

            var rawDates = await query
                .Where(x => x.BillingDocumentDate != null)
                .Select(x => x.BillingDocumentDate!.Value)
                .Distinct()
                .ToListAsync();

            var availableMonths = rawDates
                .Select(d => d.ToString("yyyy/MM"))
                .Distinct()
                .OrderBy(m => m)
                .ToList();

            // ── Step 2: salesItems (หลัง pagination) ──────────────────────────────────
            var salesItems = await query
                .OrderByDescending(x => x.BillingDocumentDate)
                .ThenBy(x => x.BillingDocument)
                .ThenBy(x => x.Material)
                .Skip((request.Page - 1) * request.PageSize)
                .Take(request.PageSize)
                .Select(x => new
                {
                    x.BillingDocument,
                    x.BillingDocumentDate,
                    x.SoldToParty,
                    SoldToName = x.SoldtoName,
                    x.Material,
                    x.MaterialName,
                    x.ProductGroup,
                    x.Quantity,
                    x.Unit,
                    x.NetAmount,
                    x.CostAmount,
                    x.GrossProfit,
                    SalesEmployeeID = x.SalesEmployeeBP
                })
                .ToListAsync();

            // ── Step 2.5: ชื่อลูกค้า = ชื่อจากบิลล่าสุดของรหัสนั้น ───────────────────────
            //    รหัสลูกค้าเดียวกันแต่ชื่อในบิลต่างกัน (เปลี่ยนชื่อ/สะกดต่าง) → แสดงชื่อเดียว และรวมเป็นแถวเดียว
            //    (แบบเดียวกับ Comprehensive Report)
            var codesOnPage = salesItems
                .Where(x => !string.IsNullOrWhiteSpace(x.SoldToParty))
                .Select(x => x.SoldToParty!)
                .Distinct()
                .ToList();

            var latestSoldToName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (codesOnPage.Any())
            {
                var nameRows = await _context.MGT_Sale
                    .AsNoTracking()
                    .Where(s => s.SoldToParty != null && s.SoldtoName != null &&
                                codesOnPage.Contains(s.SoldToParty))
                    .GroupBy(s => new { s.SoldToParty, s.SoldtoName })
                    .Select(g => new
                    {
                        g.Key.SoldToParty,
                        g.Key.SoldtoName,
                        LastDate = g.Max(s => s.BillingDocumentDate)
                    })
                    .ToListAsync();

                foreach (var g in nameRows.GroupBy(r => r.SoldToParty!.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    var latest = g
                        .Where(r => !string.IsNullOrWhiteSpace(r.SoldtoName))
                        .OrderByDescending(r => r.LastDate ?? DateTime.MinValue)
                        .FirstOrDefault();
                    if (latest != null)
                        latestSoldToName[g.Key] = latest.SoldtoName!.Trim();
                }
            }

            // ── Step 3: แปลงหน่วยเป็น KG — วิธีเดียวกับ Comprehensive Report ─────────────
            //    1) Unit เป็นหน่วยน้ำหนักอยู่แล้ว  2) Ms_ProductUnitsOfMeasure (Unit → Base Unit / หน่วยน้ำหนัก)
            //    3) Ms_Product.NetWeight × จำนวน Base Unit   (รหัสหน่วย ISO เช่น BG = BAG ของ SAP)
            //    แปลงไม่ได้ → QuantityKG = null (ไม่ประมาณ, ไม่เอาจำนวนหน่วยเดิมมาแทน)
            var kgPerUnit = await BuildKgPerUnitResolverAsync(salesItems.Select(x => x.Material));

            // ── Step 4: map ───────────────────────────────────────────────────────────
            var items = salesItems.Select(x =>
            {
                var kg = kgPerUnit(x.Material, x.Unit);

                return new NofReportResponseDto
                {
                    BillingDocument = x.BillingDocument,
                    BillingDocumentDate = x.BillingDocumentDate,
                    SoldToParty = x.SoldToParty,
                    SoldToName = !string.IsNullOrWhiteSpace(x.SoldToParty) &&
                                 latestSoldToName.TryGetValue(x.SoldToParty.Trim(), out var latestName)
                        ? latestName
                        : x.SoldToName,
                    Material = x.Material,
                    MaterialName = x.MaterialName,
                    ProductGroup = x.ProductGroup,
                    Quantity = (decimal?)x.Quantity,
                    Unit = x.Unit,
                    NetAmount = x.NetAmount,
                    CostAmount = x.CostAmount,
                    GrossProfit = x.GrossProfit,
                    SalesEmployeeID = x.SalesEmployeeID,
                    NetWeight = kg.HasValue ? (decimal?)kg.Value : null,   // KG ต่อ 1 หน่วยขาย
                    QuantityKG = (x.Quantity.HasValue && kg.HasValue)
                        ? (decimal?)Math.Round(x.Quantity.Value * kg.Value, 4)
                        : null
                };
            }).ToList();

            // ── Response ──────────────────────────────────────────────────────────────
            return Ok(new
            {
                totalCount,
                page = request.Page,
                pageSize = request.PageSize,
                availableMonths,
                items
            });
        }
        [Authorize]
        [HttpPost("OpSalesOrder")]
        public async Task<IActionResult> GetOpSalesOrder([FromBody] OpSalesOrderRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            var query = _context.View_Sales_with_Op_SalesOrder
                .AsNoTracking()
                .Where(x => x.Customer != null &&
                           (EF.Functions.Like(x.Customer, "MGT%") ||
                            EF.Functions.Like(x.Customer, "GLC%")));

            // ✅ Filter PartnerFunction = Z2 เฉพาะ MGT/GLC
            query = query.Where(x => x.PartnerFunction == "Z2");

            if (!string.IsNullOrWhiteSpace(request.SalesOrder))
                query = query.Where(x => x.SalesOrder == request.SalesOrder.Trim());

            if (!string.IsNullOrWhiteSpace(request.SoldToParty))
                query = query.Where(x => x.SoldToParty == request.SoldToParty.Trim());

            if (request.DateFrom.HasValue)
                query = query.Where(x => x.SalesOrderDate >= request.DateFrom.Value.Date);

            if (request.DateTo.HasValue)
                query = query.Where(x => x.SalesOrderDate < request.DateTo.Value.Date.AddDays(1));

            var totalCount = await query.CountAsync();

            var items = await query
                .OrderByDescending(x => x.SalesOrderDate)
                .ThenBy(x => x.SalesOrder)
                .Skip((request.Page - 1) * request.PageSize)
                .Take(request.PageSize)
                .Select(x => new
                {
                    x.SalesOrder,
                    x.System_Name,
                    x.SalesOrderDate,
                    x.SalesOrderType,
                    x.SalesOrganization,
                    x.DistributionChannel,
                    x.SalesGroup,
                    x.SoldToParty,
                    x.PurchaseOrderByCustomer,
                    x.TotolNetAmont,
                    x.OverallDeliveryStatus,
                    x.RequestedDeliveryDate,
                    x.CustomerPaymentTerms,
                    x.BillingDoucumentDate,
                    x.PartnerFunction,
                    x.Customer,
                    x.AddressID
                })
                .ToListAsync();

            return Ok(new
            {
                totalCount,
                page = request.Page,
                pageSize = request.PageSize,
                items
            });
        }
        [Authorize]
        [HttpPost("SalesOrderDetail")]
        public async Task<IActionResult> GetSalesOrderDetail([FromBody] SalesOrderDetailRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            try
            {
                var result = await _sapService.GetSalesOrderByIdAsync(request.SalesOrder);
                return Content(result, "application/json");
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        [Authorize]
        [HttpPost("SalesOrderItem")]
        public async Task<IActionResult> GetSalesOrderItem([FromBody] SalesOrderDetailRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            try
            {
                var result = await _sapService.GetSalesOrderItemAsync(request.SalesOrder);
                return Content(result, "application/json");
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        [Authorize]
        [HttpGet("ProductGroupLookup")]
        public async Task<IActionResult> GetProductGroupLookup([FromQuery] string keyword)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();

            if (!permission.Page1Access && !permission.Page2Access) return Forbid();

            keyword = keyword?.Trim() ?? "";

            if (keyword.Length < 2)
                return Ok(new List<object>());

            var likeAny = $"%{keyword}%";
            var likeStart = $"{keyword}%";

            _context.Database.SetCommandTimeout(60);

            // ★ MGT อย่างเดียว (MGT_Sale) ให้ตรงกับข้อมูลของ Sales Report
            var query = _context.MGT_Sale
                .AsNoTracking()
                .Where(x => x.ProductGroup != null && x.ProductGroup != "");

            // ✅ ลบ ApplySalesPermission ออก — filter แค่ SalesOrg ของตัวเอง
            var scope = ResolveScope(permission);
            if (scope != DataScopes.CrossCompany)
            {
                var salesOrg = NormalizeKey(permission.SalesOrganizationCode);
                if (!string.IsNullOrWhiteSpace(salesOrg))
                    query = query.Where(x => x.SalesOrganization == salesOrg);
            }
            // ✅ ไม่มี ApplySalesPermission แล้ว → เห็น ProductGroup ทั้งหมดใน SalesOrg

            var items = await query
                .Where(x => EF.Functions.Like(x.ProductGroup, likeAny))
                .Select(x => new
                {
                    Code = x.ProductGroup!,
                    Priority = EF.Functions.Like(x.ProductGroup, likeStart) ? 0 : 1
                })
                .Distinct()
                .OrderBy(x => x.Priority)
                .ThenBy(x => x.Code)
                .Take(20)
                .Select(x => new { x.Code, Name = x.Code })
                .ToListAsync();

            return Ok(items);
        }
        [Authorize]
        [HttpGet("SoldToLookup")]
        public async Task<IActionResult> GetSoldToLookup([FromQuery] string keyword)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            keyword = keyword?.Trim() ?? "";

            if (keyword.Length < 2)
                return Ok(new List<object>());

            var likeStart = $"{keyword}%";
            var likeAny = $"%{keyword}%";

            var query = _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.SoldToParty != null);

            query = ApplySalesPermission(query, permission);

            _context.Database.SetCommandTimeout(60);

            // ค้นจากทั้งรหัสและทุกชื่อที่ลูกค้าเคยใช้ (ชื่อเก่าก็ยังค้นเจอ)
            var matches = await query
                .Where(x =>
                    EF.Functions.Like(x.SoldToParty, likeAny) ||
                    EF.Functions.Like(x.SoldToName, likeAny))
                .Select(x => new
                {
                    Code = x.SoldToParty,
                    Name = x.SoldToName,
                    Priority = EF.Functions.Like(x.SoldToParty, likeStart) ? 0  // code ขึ้นต้นตรง
                             : EF.Functions.Like(x.SoldToName, likeStart) ? 1  // name ขึ้นต้นตรง
                             : 2                                                  // contains เฉยๆ
                })
                .Distinct()
                .OrderBy(x => x.Priority)
                .ThenBy(x => x.Code)
                .Take(200)
                .ToListAsync();

            // ✅ รวมเป็น 1 แถวต่อ 1 รหัสลูกค้า (ลูกค้าที่เปลี่ยนชื่อแต่ใช้รหัสเดิม จะไม่ขึ้นซ้ำ)
            var codes = matches
                .Where(x => !string.IsNullOrWhiteSpace(x.Code))
                .GroupBy(x => x.Code!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Code = g.Key, Priority = g.Min(x => x.Priority) })
                .OrderBy(x => x.Priority)
                .ThenBy(x => x.Code)
                .Take(20)
                .ToList();

            // ✅ ชื่อที่แสดง = ชื่อจากบิลล่าสุดของรหัสนั้น
            var latestNames = await GetLatestSoldToNamesAsync(codes.Select(x => x.Code).ToList());

            var items = codes
                .Select(x => new
                {
                    x.Code,
                    Name = latestNames.TryGetValue(x.Code, out var name)
                        ? name
                        : matches.First(m => string.Equals(m.Code?.Trim(), x.Code, StringComparison.OrdinalIgnoreCase)).Name
                })
                .ToList();

            return Ok(items);
        }

        // ── ชื่อล่าสุดของลูกค้าแต่ละรหัส (จากบิลล่าสุดใน View_MGT_GLC_ALL_Sales) ─────────
        private async Task<Dictionary<string, string>> GetLatestSoldToNamesAsync(List<string> codes)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (codes.Count == 0) return result;

            var rows = await _context.View_MGT_GLC_ALL_Sales
                .AsNoTracking()
                .Where(x => x.SoldToParty != null && x.SoldToName != null &&
                            codes.Contains(x.SoldToParty))
                .GroupBy(x => new { x.SoldToParty, x.SoldToName })
                .Select(g => new
                {
                    g.Key.SoldToParty,
                    g.Key.SoldToName,
                    LastDate = g.Max(x => x.BillingDocumentDate)
                })
                .ToListAsync();

            foreach (var g in rows.GroupBy(x => x.SoldToParty!.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                var latest = g
                    .Where(x => !string.IsNullOrWhiteSpace(x.SoldToName))
                    .OrderByDescending(x => x.LastDate ?? DateTime.MinValue)
                    .FirstOrDefault();
                if (latest != null)
                    result[g.Key] = latest.SoldToName!.Trim();
            }

            return result;
        }
        [Authorize]
        [HttpPost("SalesOrderFull")]
        public async Task<IActionResult> GetSalesOrderFull([FromBody] SalesOrderRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            bool hasDocument = !string.IsNullOrWhiteSpace(request.Document);
            bool hasDeliveryDate = request.DeliveryDateFrom.HasValue && request.DeliveryDateTo.HasValue;

            if (!hasDocument && !hasDeliveryDate)
                return BadRequest(new { message = "Please provide Sales Order number or Delivery Date range" });

            try
            {
                var scope = ResolveScope(permission);

                // Step 1: ดึงจาก Op_SalesOrder
                var soQuery = _context.Op_SalesOrder.AsNoTracking();

                if (!string.IsNullOrEmpty(request.SalesOrganization))
                    soQuery = soQuery.Where(x => x.SalesOrganization == request.SalesOrganization);

                if (hasDocument)
                    soQuery = soQuery.Where(x => x.SalesOrder.Contains(request.Document!.Trim()));

                if (hasDeliveryDate)
                {
                    soQuery = soQuery.Where(x => x.RequestedDeliveryDate >= request.DeliveryDateFrom!.Value.Date);
                    soQuery = soQuery.Where(x => x.RequestedDeliveryDate < request.DeliveryDateTo!.Value.Date.AddDays(1));
                }

                if (!string.IsNullOrWhiteSpace(request.SoldToParty))
                    soQuery = soQuery.Where(x => x.SoldToParty == request.SoldToParty.Trim());

                // ✅ Filter SalesOrganization ตาม Company (ยกเว้น CrossCompany)
                if (scope != DataScopes.CrossCompany)
                {
                    var salesOrg = NormalizeKey(permission.SalesOrganizationCode);
                    if (string.IsNullOrWhiteSpace(salesOrg))
                        return Ok(new { totalCount = 0, page = request.Page, pageSize = request.PageSize, items = new List<object>() });

                    soQuery = soQuery.Where(x => x.SalesOrganization == salesOrg);
                }

                // ✅ Filter ตาม Division/Own scope
                if (scope == DataScopes.Own || scope == DataScopes.Division)
                {
                    var allowedUsernames = await GetAllowedUsernamesAsync(permission, scope);

                    var allowedSalesOrders = await _context.View_Sales_with_Op_SalesOrder
                        .AsNoTracking()
                        .Where(x => x.PartnerFunction == "Z2" &&
                                    x.Customer != null &&
                                    allowedUsernames.Contains(x.Customer.Trim().ToUpper()) &&
                                    x.SalesOrder != null)
                        .Select(x => x.SalesOrder!)
                        .Distinct()
                        .ToListAsync();

                    soQuery = soQuery.Where(x => allowedSalesOrders.Contains(x.SalesOrder));
                }

                var soList = await soQuery
                    .OrderByDescending(x => x.RequestedDeliveryDate)
                    .Select(x => new
                    {
                        x.SalesOrder,
                        x.RequestedDeliveryDate,
                        x.SoldToParty,
                        x.SalesOrderDate,
                        x.SalesOrganization
                    })
                    .ToListAsync();

                // ✅ ถ้า Document ไม่มีใน DB → ดึงจาก SAP โดยตรง (เฉพาะ scope ที่เหมาะสม)
                if (hasDocument && !soList.Any())
                {
                    // ✅ SAP fallback — ตรวจสอบว่า sales employee ใน SAP อยู่ใน scope ไหม
                    try
                    {
                        var sapJson = await _sapService.GetSalesOrderFullAsync(request.Document!.Trim());
                        var sapDoc = JsonDocument.Parse(sapJson);
                        var d = sapDoc.RootElement.GetProperty("d");

                        Console.WriteLine($"[DEBUG SAP] {sapJson}");

                        var soNumber = d.GetProperty("SalesOrder").GetString() ?? "";
                        var soldToParty = d.TryGetProperty("SoldToParty", out var sp) ? sp.GetString() ?? "" : "";
                        var salesOrg = d.TryGetProperty("SalesOrganization", out var so) ? so.GetString() ?? "" : "";

                        DateTime? parsedDelivery = null;
                        DateTime? parsedSoDate = null;

                        if (d.TryGetProperty("RequestedDeliveryDate", out var dd))
                        {
                            var ms = System.Text.RegularExpressions.Regex.Match(dd.GetString() ?? "", @"\d+");
                            if (ms.Success && long.TryParse(ms.Value, out var ticks))
                                parsedDelivery = DateTimeOffset.FromUnixTimeMilliseconds(ticks).UtcDateTime;
                        }

                        if (d.TryGetProperty("SalesOrderDate", out var sd))
                        {
                            var ms = System.Text.RegularExpressions.Regex.Match(sd.GetString() ?? "", @"\d+");
                            if (ms.Success && long.TryParse(ms.Value, out var ticks))
                                parsedSoDate = DateTimeOffset.FromUnixTimeMilliseconds(ticks).UtcDateTime;
                        }

                        string shipToCode = "";
                        string salesEmployeeCode = "";

                        if (d.TryGetProperty("to_Partner", out var toPartner) &&
                            toPartner.TryGetProperty("results", out var partners))
                        {
                            foreach (var p in partners.EnumerateArray())
                            {
                                var pfc = p.TryGetProperty("PartnerFunctionInternalCode", out var pfcVal)
                                               ? pfcVal.GetString() : "";
                                var customer = p.TryGetProperty("Customer", out var cVal)
                                               ? cVal.GetString() ?? "" : "";

                                if (pfc == "WE") shipToCode = customer;
                                if (pfc == "Z2") salesEmployeeCode = customer;
                            }
                        }

                        // ✅ ตรวจสอบ scope สำหรับ SAP fallback
                        if (scope == DataScopes.Own || scope == DataScopes.Division)
                        {
                            var allowedUsernames = await GetAllowedUsernamesAsync(permission, scope);
                            if (!string.IsNullOrWhiteSpace(salesEmployeeCode) &&
                                !allowedUsernames.Contains(salesEmployeeCode.Trim().ToUpper()))
                            {
                                return Ok(new { totalCount = 0, page = request.Page, pageSize = request.PageSize, items = new List<object>() });
                            }
                        }

                        string soldToName = "", soldToAddress = "";
                        if (!string.IsNullOrEmpty(soldToParty))
                        {
                            var dbSoldTo = await _context.View_MGT_GLC_ALL_Sales
                                .AsNoTracking()
                                .Where(x => x.SoldToParty == soldToParty)
                                .Select(x => new { x.SoldToName, SoldToAddress = x.SoldtoMappingAddress })
                                .FirstOrDefaultAsync();
                            soldToName = dbSoldTo?.SoldToName ?? "";
                            soldToAddress = dbSoldTo?.SoldToAddress ?? "";
                        }

                        string shipToName = "", shipToAddress = "";
                        if (!string.IsNullOrEmpty(shipToCode))
                        {
                            var dbShipTo = await _context.View_MGT_GLC_ALL_Sales
                                .AsNoTracking()
                                .Where(x => x.ShiptoCode == shipToCode)
                                .Select(x => new { x.ShipToName, ShipToAddress = x.ShiptoMappingAddress })
                                .FirstOrDefaultAsync();
                            shipToName = dbShipTo?.ShipToName ?? "";
                            shipToAddress = dbShipTo?.ShipToAddress ?? "";
                        }

                        string salesEmployeeName = "";
                        if (!string.IsNullOrEmpty(salesEmployeeCode))
                        {
                            var dbUser = await _context.MsUsers
                                .AsNoTracking()
                                .Where(x => x.Username == salesEmployeeCode)
                                .Select(x => x.FullName)
                                .FirstOrDefaultAsync();
                            salesEmployeeName = dbUser ?? salesEmployeeCode;
                        }

                        string sapMaterial = "", sapMaterialName = "";
                        string sapPurchaseOrderByCustomer = "", sapRequestedQuantityUnit = "";
                        decimal? sapOrderQuantity = null;

                        if (d.TryGetProperty("to_Item", out var toItem) &&
                            toItem.TryGetProperty("results", out var sapItems2) &&
                            sapItems2.GetArrayLength() > 0)
                        {
                            var firstItem = sapItems2[0];
                            sapMaterial = firstItem.TryGetProperty("Material", out var matProp) ? matProp.GetString() ?? "" : "";
                            sapPurchaseOrderByCustomer = firstItem.TryGetProperty("PurchaseOrderByCustomer", out var pocProp) ? pocProp.GetString() ?? "" : "";
                            sapRequestedQuantityUnit = firstItem.TryGetProperty("RequestedQuantityUnit", out var rquProp) ? rquProp.GetString() ?? "" : "";

                            if (firstItem.TryGetProperty("RequestedQuantity", out var rqProp) &&
                                decimal.TryParse(rqProp.GetString(), System.Globalization.NumberStyles.Any,
                                    System.Globalization.CultureInfo.InvariantCulture, out var rqVal))
                                sapOrderQuantity = rqVal;

                            if (!string.IsNullOrEmpty(sapMaterial))
                            {
                                var matDesc = await _context.View_MaterialStock_WeightKG
                                    .AsNoTracking()
                                    .Where(x => x.Material == sapMaterial)
                                    .Select(x => x.MaterialDescription)
                                    .FirstOrDefaultAsync();
                                sapMaterialName = matDesc ?? "";
                            }
                        }

                        if (!string.IsNullOrEmpty(soNumber))
                        {
                            return Ok(new
                            {
                                totalCount = 1,
                                page = request.Page,
                                pageSize = request.PageSize,
                                items = new[]
                                {
                            new
                            {
                                SalesOrderDocument       = soNumber,
                                DocDate                  = parsedSoDate,
                                DeliveryDate             = parsedDelivery,
                                BillingDocument          = "",
                                BillingDocumentDate      = (DateTime?)null,
                                SoldToParty              = soldToParty,
                                SoldToName               = soldToName,
                                SoldToAddress            = soldToAddress,
                                ShiptoCode               = shipToCode,
                                ShipToName               = shipToName,
                                ShipToAddress            = shipToAddress,
                                Material                 = sapMaterial,
                                MaterialName             = sapMaterialName,
                                SalesEmployee            = salesEmployeeName,
                                PurchaseOrderByCustomer  = sapPurchaseOrderByCustomer,
                                OrderQuantity            = sapOrderQuantity,
                                RequestedQuantityUnit    = sapRequestedQuantityUnit
                            }
                        }
                            });
                        }
                    }
                    catch { }
                }

                if (!soList.Any())
                    return Ok(new { totalCount = 0, page = request.Page, pageSize = request.PageSize, items = new List<object>() });

                var soNumbers = soList.Select(x => x.SalesOrder).ToList();

                // Step 2: ดึงจาก View_MGT_GLC_ALL_Sales
                var viewData = await _context.View_MGT_GLC_ALL_Sales
                    .AsNoTracking()
                    .Where(x => x.SalesDocument != null && soNumbers.Contains(x.SalesDocument))
                    .Select(x => new
                    {
                        x.SalesDocument,
                        x.BillingDocument,
                        x.BillingDocumentDate,
                        x.SoldToParty,
                        x.SoldToName,
                        SoldToAddress = x.SoldtoMappingAddress,
                        x.ShiptoCode,
                        x.ShipToName,
                        ShipToAddress = x.ShiptoMappingAddress,
                        x.Material,
                        x.MaterialName,
                        x.SalesEmployeeID
                    })
                    .ToListAsync();

                // Step 3: ดึงชื่อ/ที่อยู่จาก Mapping
                var mappingSoldTo = await _context.Mapping_Soldtos
                    .AsNoTracking()
                    .Where(x => soNumbers.Contains(x.SalesOrder!))
                    .Select(x => new { x.SalesOrder, x.Customer, x.FullName, x.Address })
                    .ToListAsync();

                var mappingShipTo = await _context.Mapping_Shiptos
                    .AsNoTracking()
                    .Where(x => soNumbers.Contains(x.SalesOrder!) && x.PartnerFunctionInternalCode == "WE")
                    .Select(x => new { x.SalesOrder, x.Customer, x.FullName, x.Address })
                    .ToListAsync();

                // Step 4: ดึง SalesEmployee + PurchaseOrderByCustomer
                
                var z2Partners = await _context.View_Sales_with_Op_SalesOrder
                    .AsNoTracking()
                    .Where(x => x.PartnerFunction == "Z2" && soNumbers.Contains(x.SalesOrder!))
                    .Select(x => new { x.SalesOrder, x.Customer, x.PurchaseOrderByCustomer })
                    .ToListAsync();

                // ✅ filter z2Partners ตาม scope
                if (scope == DataScopes.Own || scope == DataScopes.Division)
                {
                    var allowedUsernames = await GetAllowedUsernamesAsync(permission, scope);
                    z2Partners = z2Partners
                        .Where(x => allowedUsernames.Contains(x.Customer?.Trim().ToUpper() ?? ""))
                        .ToList();
                }

                var z2Usernames = z2Partners.Select(x => x.Customer).Distinct().ToList();
                var users = await _context.MsUsers
                    .AsNoTracking()
                    .Where(x => z2Usernames.Contains(x.Username))
                    .Select(x => new { x.Username, x.FullName })
                    .ToListAsync();
                // ✅ เพิ่มหลัง Step 4
                Console.WriteLine($"[Z2] count={z2Partners.Count}");
                foreach (var z in z2Partners)
                    Console.WriteLine($"[Z2] SO={z.SalesOrder} Customer='{z.Customer}'");

                Console.WriteLine($"[USERS] z2Usernames={string.Join(",", z2Usernames)}");
                Console.WriteLine($"[USERS] found={users.Count}");
                foreach (var u in users)
                    Console.WriteLine($"[USERS] Username='{u.Username}' FullName='{u.FullName}'");
                // Step 5: ดึง MaterialName
                // Step 5b: ย้ายขึ้นมาก่อน เพื่อให้ได้ sapItemList
                var sapItemList = await _sapService.GetSalesOrderItemsAsync(soNumbers);
                foreach (var item in sapItemList)
                {
                    Console.WriteLine($"[SAP ITEM] SO={item.SalesOrder} Material={item.Material} Qty={item.OrderQuantity}");
                }
                Console.WriteLine($"[SAP ITEM] Total={sapItemList.Count}");

                // Step 5: รวม material codes จากทั้ง 2 แหล่ง
                var materialCodes = viewData.Select(x => x.Material)
                    .Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

                var sapMaterialCodesForDesc = sapItemList
                    .Where(x => !string.IsNullOrWhiteSpace(x.Material))
                    .Select(x => x.Material!).Distinct().ToList();

                
                var allMaterialCodes = materialCodes.Union(sapMaterialCodesForDesc).Distinct().ToList();

                var materialDict = new Dictionary<string, string>();
                if (allMaterialCodes.Any())  // ✅ เปลี่ยนจาก materialCodes.Any()
                {
                    var materialInfo = await _context.View_MaterialStock_WeightKG
                        .AsNoTracking()
                        .Where(x => x.Material != null && allMaterialCodes.Contains(x.Material)) // ✅ ใช้ allMaterialCodes
                        .GroupBy(x => x.Material)
                        .Select(g => new { Material = g.Key, MaterialDescription = g.First().MaterialDescription })
                        .ToListAsync();

                    materialDict = materialInfo
                        .Where(x => x.Material != null)
                        .ToDictionary(x => x.Material!, x => x.MaterialDescription ?? "");

                    
                    var missing = allMaterialCodes
                        .Where(m => !string.IsNullOrEmpty(m) && !materialDict.ContainsKey(m!))
                        .ToList();

                    
                    if (missing.Any())
                    {
                        var weightFallback = await _context.View_MaterialStock_WeightKG
                            .AsNoTracking()
                            .Where(x => x.Material != null && missing.Contains(x.Material))
                            .Select(x => new { x.Material, x.MaterialDescription })
                            .ToListAsync();

                        foreach (var f in weightFallback)
                            if (!string.IsNullOrEmpty(f.Material) && !materialDict.ContainsKey(f.Material))
                                materialDict[f.Material] = f.MaterialDescription ?? "";

                        
                        var stillMissing = missing.Where(m => !materialDict.ContainsKey(m!)).ToList();
                        if (stillMissing.Any())
                        {
                            
                            var productDescFallback = await _context.Ms_ProductDescription
                                .AsNoTracking()
                                .Where(x => x.Product != null &&
                                            stillMissing.Contains(x.Product) &&
                                            x.Language == "EN")  
                                .Select(x => new { Product = x.Product, Description = x.ProductDescription })
                                .ToListAsync();

                            foreach (var f in productDescFallback)
                                if (!string.IsNullOrEmpty(f.Product) && !materialDict.ContainsKey(f.Product))
                                    materialDict[f.Product] = f.Description ?? "";

                            
                            var stillMissing2 = stillMissing.Where(m => !materialDict.ContainsKey(m!)).ToList();
                            if (stillMissing2.Any())
                            {
                                var salesFallback = await _context.View_MGT_GLC_ALL_Sales
                                    .AsNoTracking()
                                    .Where(x => x.Material != null && stillMissing2.Contains(x.Material))
                                    .Select(x => new { x.Material, x.MaterialName })
                                    .Distinct()
                                    .ToListAsync();

                                foreach (var f in salesFallback)
                                    if (!string.IsNullOrEmpty(f.Material) && !materialDict.ContainsKey(f.Material))
                                        materialDict[f.Material] = f.MaterialName ?? "";
                            }
                        }
                    }
                }

                // sapMaterialDict ไม่จำเป็นต้องแยกอีกต่อไป เพราะรวมใน materialDict แล้ว
                var sapMaterialDict = materialDict; // ✅ ใช้ dict เดียวกัน
                var sapMaterialCodes = sapMaterialCodesForDesc;

                // Step 6: รวมข้อมูล — ✅ filter เฉพาะ SO ที่มี z2 ที่ allowed
                var allowedSalesOrderNumbers = scope == DataScopes.Own || scope == DataScopes.Division
                    ? z2Partners.Select(x => x.SalesOrder).ToHashSet()
                    : null;

                // Step 6: รวมข้อมูล
                // Step 6: รวมข้อมูล — flatten SO × Items
                var items = soList
                    .Where(so => allowedSalesOrderNumbers == null ||
                                 allowedSalesOrderNumbers.Contains(so.SalesOrder))
                    .SelectMany(so =>
                    {
                        var view = viewData.Where(v => v.SalesDocument == so.SalesOrder).ToList();
                        var soldTo = mappingSoldTo.FirstOrDefault(m => m.SalesOrder == so.SalesOrder);
                        var shipTo = mappingShipTo.FirstOrDefault(m => m.SalesOrder == so.SalesOrder);
                        var z2 = z2Partners.FirstOrDefault(p => p.SalesOrder == so.SalesOrder);
                        var user = users.FirstOrDefault(u => u.Username == z2?.Customer);

                        // ✅ ดึง SAP items ทั้งหมดของ SO นี้ (ไม่ใช่ FirstOrDefault)
                        var sapItems = sapItemList.Where(s => s.SalesOrder == so.SalesOrder).ToList();

                        // ✅ ถ้ามี SAP items → ใช้ SAP items เป็น basis
                        var sourceItems = sapItems.Any()
    ? sapItems
    : new List<(string SalesOrder, string Material, decimal? OrderQuantity, string RequestedQuantityUnit, string PurchaseOrderByCustomer)>
      { (so.SalesOrder, "", null, "", "") };

                        return sourceItems.Select(sapItem =>
                        {
                            // ✅ หา view ที่ตรง material ด้วย (ถ้ามี billing แล้ว)
                            var matchedView = view.FirstOrDefault(v => v.Material == sapItem.Material)
                                              ?? view.FirstOrDefault();

                            var material = matchedView?.Material ?? sapItem.Material ?? "";
                            string materialName = "";

                            if (!string.IsNullOrEmpty(material))
                            {
                                if (!materialDict.TryGetValue(material, out materialName!)
                                    || string.IsNullOrEmpty(materialName))
                                    materialName = matchedView?.MaterialName ?? "";
                            }

                            return new
                            {
                                SalesOrderDocument = so.SalesOrder,
                                DocDate = so.SalesOrderDate,
                                DeliveryDate = so.RequestedDeliveryDate,
                                BillingDocument = matchedView?.BillingDocument ?? "",
                                BillingDocumentDate = matchedView?.BillingDocumentDate,
                                SoldToParty = matchedView?.SoldToParty ?? so.SoldToParty ?? "",
                                SoldToName = matchedView?.SoldToName ?? soldTo?.FullName ?? "",
                                SoldToAddress = matchedView?.SoldToAddress ?? soldTo?.Address ?? "",
                                ShiptoCode = matchedView?.ShiptoCode ?? shipTo?.Customer ?? "",
                                ShipToName = matchedView?.ShipToName ?? shipTo?.FullName ?? "",
                                ShipToAddress = matchedView?.ShipToAddress ?? shipTo?.Address ?? "",
                                Material = material,
                                MaterialName = materialName ?? "",
                                SalesEmployee = user?.FullName ?? z2?.Customer ?? "",
                                // ✅ ดึงจาก SAP item ก่อน fallback ไป z2Partners
                                PurchaseOrderByCustomer = !string.IsNullOrEmpty(sapItem.PurchaseOrderByCustomer)
                                 ? sapItem.PurchaseOrderByCustomer
                                 : z2?.PurchaseOrderByCustomer ?? "",
                                OrderQuantity = sapItem.OrderQuantity,
                                RequestedQuantityUnit = sapItem.RequestedQuantityUnit ?? ""
                            };
                        });
                    }).ToList();

                // ✅ filter ออกถ้าไม่มี Material (SAP ไม่มีข้อมูล)
                items = items
                    .Where(x => !string.IsNullOrWhiteSpace(x.Material))
                    .ToList();

                // ✅ เพิ่ม — filter ออกถ้า SAP ไม่มี item เลย (results: [])
                Console.WriteLine($"[ITEMS FINAL] Count={items.Count}");
                if (!string.IsNullOrWhiteSpace(request.Material))
                {
                    var matKeyword = request.Material.Trim().ToUpper();
                    items = items
                        .Where(x =>
                            (x.Material ?? "").ToUpper().Contains(matKeyword) ||
                            (x.MaterialName ?? "").ToUpper().Contains(matKeyword))
                        .ToList();
                }
               
                var filteredTotal = items.Count;
                var pagedItems = items
                    .Skip((request.Page - 1) * request.PageSize)
                    .Take(request.PageSize)
                    .ToList();

                return Ok(new
                {
                    totalCount = filteredTotal,
                    page = request.Page,
                    pageSize = request.PageSize,
                    items = pagedItems
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        // ✅ Helper Method
        private async Task<HashSet<string>> GetAllowedUsernamesAsync(
            View_UserPermission permission, string scope)
        {
            if (scope == DataScopes.Own)
            {
                return new HashSet<string>(
                    new[] { permission.Username?.Trim().ToUpper() ?? "" },
                    StringComparer.OrdinalIgnoreCase);
            }

            if (scope == DataScopes.Division)
            {
                var division = permission.Division?.Trim().ToUpper() ?? "";
                var salesOrg = permission.SalesOrganizationCode?.Trim().ToUpper() ?? "";

                var usernames = await _context.View_UserPermissions
                    .AsNoTracking()
                    .Where(x =>
                        x.CompanyID == permission.CompanyID &&
                        x.Division != null &&
                        x.Division.Trim().ToUpper() == division &&
                        x.SalesOrganizationCode != null &&
                        x.SalesOrganizationCode.Trim().ToUpper() == salesOrg)
                    .Select(x => x.Username!.Trim().ToUpper())
                    .Distinct()
                    .ToListAsync();

                return new HashSet<string>(usernames, StringComparer.OrdinalIgnoreCase);
            }

            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        private IQueryable<View_MGT_GLC_ALL_Sales> ApplySalesPermission(
     IQueryable<View_MGT_GLC_ALL_Sales> query,
     View_UserPermission permission)
        {
            var scope = ResolveScope(permission);
            var salesOrg = NormalizeKey(permission.SalesOrganizationCode);

            if (scope != DataScopes.CrossCompany)
            {
                if (string.IsNullOrWhiteSpace(salesOrg))
                    return query.Where(x => false);

                query = query.Where(x =>
                    x.SalesOrganization != null &&
                    x.SalesOrganization.Trim().ToUpper() == salesOrg);
            }

            return scope switch
            {
                DataScopes.CrossCompany => query,
                DataScopes.Company => query,
                DataScopes.Division => ApplyDivisionScope(query, permission),
                _ => ApplyOwnScope(query, permission)
            };
        }

        private string ResolveScope(View_UserPermission permission)
        {
            var rawScope = permission.DataScope?.Trim();

            // ใช้ DataScope จาก View_UserPermission ก่อน
            // จะรองรับ Ms_UserPermissionOverride ได้ทันที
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

            if (tier == "TIER1")
                return DataScopes.Own;

            return DataScopes.Own;
        }

        private IQueryable<View_MGT_GLC_ALL_Sales> ApplyDivisionScope(
    IQueryable<View_MGT_GLC_ALL_Sales> query,
    View_UserPermission permission)
        {
            var salesOrg = NormalizeKey(permission.SalesOrganizationCode);
            var division = NormalizeKey(permission.Division);

            if (string.IsNullOrWhiteSpace(salesOrg) || string.IsNullOrWhiteSpace(division))
                return query.Where(x => false);

            // MGT = 1000 ใช้แบบเดิม
            if (salesOrg == "1000")
            {
                return query.Where(x =>
                    x.SalesGroup != null &&
                    x.SalesGroup.Trim().ToUpper() == division);
            }

            // GLC = 2000 ใช้ mapping ตามสิทธิ์ของกลุ่มคน
            if (salesOrg == "2000")
            {
                return ApplyGlcDivisionScope(query, permission, division, salesOrg);
            }

            return query.Where(x => false);
        }
        private IQueryable<View_MGT_GLC_ALL_Sales> ApplyGlcDivisionScope(
    IQueryable<View_MGT_GLC_ALL_Sales> query,
    View_UserPermission permission,
    string division,
    string salesOrg)
        {
            if (!permission.CompanyID.HasValue)
                return query.Where(x => false);

            var allowedDivisions = GetGlcLeaderDivisions(division);

            var allowedEmployeesQuery = _context.View_UserPermissions
                .AsNoTracking()
                .Where(p =>
                    p.CompanyID == permission.CompanyID.Value &&
                    p.FullName != null &&
                    p.Division != null &&
                    p.SalesOrganizationCode != null &&
                    p.SalesOrganizationCode.Trim().ToUpper() == salesOrg &&
                    allowedDivisions.Contains(p.Division.Trim().ToUpper()))
                .Select(p => p.FullName!.Trim().ToUpper())
                .Distinct();

            return query.Where(x =>
                x.SalesEmployeeID != null &&
                allowedEmployeesQuery.Contains(x.SalesEmployeeID.Trim().ToUpper()));
        }
        private static string[] GetGlcLeaderDivisions(string division)
        {
            return division switch
            {
                "FD" => new[] { "FD", "FD1" },
                "PH" => new[] { "PH1", "PH2", "PH3" },
                "SK" => new[] { "SK" },
                _ => new[] { division }
            };
        }

        private static string NormalizeKey(string? value)
        {
            return value?.Trim().ToUpperInvariant() ?? string.Empty;
        }
        private IQueryable<View_MGT_GLC_ALL_Sales> ApplyOwnScope(
    IQueryable<View_MGT_GLC_ALL_Sales> query,
    View_UserPermission permission)
        {
            var fullName = NormalizeKey(permission.FullName);
            var username = NormalizeKey(permission.Username);

            if (!string.IsNullOrWhiteSpace(fullName))
            {
                return query.Where(x =>
                    x.SalesEmployeeID != null &&
                    x.SalesEmployeeID.Trim().ToUpper() == fullName);
            }

            if (!string.IsNullOrWhiteSpace(username))
            {
                return query.Where(x =>
                    x.SalesEmployeeID != null &&
                    x.SalesEmployeeID.Trim().ToUpper() == username);
            }

            return query.Where(x => false);
        }
        private async Task<View_UserPermission?> GetCurrentPermissionAsync()
        {
            var username = User.FindFirst(ClaimTypes.Name)?.Value;
            var companyIdText = User.FindFirst("CompanyID")?.Value;

            if (string.IsNullOrWhiteSpace(username))
                return null;

            if (!int.TryParse(companyIdText, out var companyId))
                return null;

            return await _context.View_UserPermissions
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Username == username && x.CompanyID == companyId);
        }

        private static readonly Dictionary<int, HashSet<string>> CompanyPlants = new()
        {
            [1] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "1100", "1900" },
            [2] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2100" }
        };

        private static string? GetCompanySalesOrg(int? companyId) => companyId switch
        {
            1 => "1000",
            2 => "2000",
            _ => null
        };

        private IEnumerable<string> GetPlantsForStockMovement(
     View_UserPermission permission,
     string? requestedPlant)
        {
            var scope = ResolveScope(permission);

            var allPlants = CompanyPlants
                .Values
                .SelectMany(x => x)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (scope == DataScopes.CrossCompany)
            {
                // ✅ ถ้าไม่ระบุ plant → ดึงทุก plant ที่มีสิทธิ์
                if (string.IsNullOrWhiteSpace(requestedPlant))
                    return allPlants;

                return allPlants.Contains(requestedPlant)
                    ? new[] { requestedPlant }
                    : Enumerable.Empty<string>();
            }

            if (!permission.CompanyID.HasValue)
                return Enumerable.Empty<string>();

            if (!CompanyPlants.TryGetValue(permission.CompanyID.Value, out var companyPlants))
                return Enumerable.Empty<string>();

            // ✅ ถ้าไม่ระบุ plant → ดึงทุก plant ของ company นั้น
            if (string.IsNullOrWhiteSpace(requestedPlant))
                return companyPlants;

            return companyPlants.Contains(requestedPlant)
                ? new[] { requestedPlant }
                : Enumerable.Empty<string>();
        }
        private IQueryable<SalesOrderResponseDto> BuildDistinctSalesOrderQuery(
     IQueryable<View_MGT_GLC_ALL_Sales> query)
        {
            return query
                .GroupBy(x => new
                {
                    x.BillingDocumentDate,
                    x.BillingDocument,
                    x.SalesDocument,
                    x.SoldToParty,
                    x.SoldToName,
                    x.SoldtoMappingAddress,   // ✅ ชื่อตรงกับ Entity
                    x.ShiptoCode,
                    x.ShipToName,
                    x.ShiptoMappingAddress,   // ✅ ชื่อตรงกับ Entity
                    x.Material
                })
                .Select(g => new SalesOrderResponseDto
                {
                    BillingDocument = g.Key.BillingDocument ?? "-",
                    BillingDocumentDate = g.Key.BillingDocumentDate ?? DateTime.MinValue,
                    SalesOrderDocument = g.Key.SalesDocument ?? "-",
                    SoldToParty = g.Key.SoldToParty ?? "-",
                    SoldToName = g.Key.SoldToName ?? "-",
                    SoldToMappingAddress = g.Key.SoldtoMappingAddress ?? "-",
                    ShiptoCode = g.Key.ShiptoCode ?? "-",
                    ShipToName = g.Key.ShipToName ?? "-",
                    ShipToMappingAddress = g.Key.ShiptoMappingAddress ?? "-",
                    Material = g.Key.Material ?? "-",
                    MaterialName = g.Max(x => x.MaterialName) ?? "-",
                    DeliveryDate = g.Max(x => x.DeliveryDate),

                    // ✅ แก้จาก x.SalesEmployee → x.SalesEmployeeID
                    SalesEmployeeID = g.Max(x => x.SalesEmployeeID) ?? "-"
                });
        }

        // ✅ สำหรับ StockMovement — Division ดูได้หมดเหมือน StockofMaterial
        private async Task<HashSet<string>?> GetAllowedMaterialsForMovementAsync(View_UserPermission permission)
        {
            // ทุก scope ดู material ได้หมด ไม่จำกัด
            return null;
        }
        
        [Authorize]
        [HttpPost("OutboundDeliveryItems")]
        public async Task<IActionResult> GetOutboundDeliveryItems(
    [FromBody] OutboundDeliveryRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();

            try
            {
                var skip = (request.Page - 1) * request.PageSize;

                // กรอง Plant ตาม Company scope
                var plant = request.Plant?.Trim();
                var scope = ResolveScope(permission);

                if (scope != DataScopes.CrossCompany && !string.IsNullOrWhiteSpace(plant))
                {
                    if (!permission.CompanyID.HasValue)
                        return Forbid();

                    if (!CompanyPlants.TryGetValue(permission.CompanyID.Value, out var allowed)
                        || !allowed.Contains(plant))
                        return Forbid();
                }

                // ถ้าไม่ระบุ Plant → ใช้ Plant ของ Company ตัวเอง
                if (string.IsNullOrWhiteSpace(plant) && scope != DataScopes.CrossCompany)
                {
                    if (!permission.CompanyID.HasValue ||
                        !CompanyPlants.TryGetValue(permission.CompanyID.Value, out var companyPlants))
                        return Forbid();

                    // ดึง Plant แรกของ Company (ยกเว้น 1900)
                    plant = companyPlants
                        .FirstOrDefault(p => !p.Equals("1900", StringComparison.OrdinalIgnoreCase));
                }

                var jsonResult = await _sapService.GetOutboundDeliveryItemsAsync(
                    deliveryDocument: request.DeliveryDocument,
                    material: request.Material,
                    plant: plant,
                    top: request.PageSize,
                    skip: skip);

                // Parse เพื่อ wrap response
                var sapDoc = JsonDocument.Parse(jsonResult);
                var results = sapDoc.RootElement
                                     .GetProperty("d")
                                     .GetProperty("results");
                var materialCodesFromDelivery = results.EnumerateArray()
     .Select(x => x.TryGetProperty("Material", out var m) ? m.GetString() : null)
     .Where(x => !string.IsNullOrWhiteSpace(x))
     .Select(x => x!)
     .Distinct()
     .ToList();

                // ดึง Storage Class จาก Product Master
                var storageClassDict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                if (materialCodesFromDelivery.Any())
                {
                    try
                    {
                        var pmJson = await _sapService.GetProductMasterAsync(materialCodesFromDelivery);
                        var pmDoc = JsonDocument.Parse(pmJson);
                        var pmResults = pmDoc.RootElement
                            .GetProperty("d")
                            .GetProperty("results")
                            .EnumerateArray();

                        foreach (var pm in pmResults)
                        {
                            var product = pm.TryGetProperty("Product", out var pp) ? pp.GetString() : null;
                            var scCode = pm.TryGetProperty("YY1_MM_STORAGECLASS_PRD", out var sc) ? sc.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(product))
                                storageClassDict[product!] = scCode;
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] StorageClass lookup: {ex.Message}");
                    }
                }
                var items = new List<object>();
                foreach (var item in results.EnumerateArray())
                {
                    // Parse /Date(ticks)/ → DateTime
                    static DateTime? ParseSapDate(string? raw)
                    {
                        if (string.IsNullOrWhiteSpace(raw)) return null;
                        var m = System.Text.RegularExpressions.Regex.Match(raw, @"\d+");
                        return m.Success && long.TryParse(m.Value, out var ms)
                            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime
                            : null;
                    }
                    var material = item.TryGetProperty("Material", out var matProp) ? matProp.GetString() : null;

                    storageClassDict.TryGetValue(material ?? "", out var storageClassCode);
                    items.Add(new
                    {
                        DeliveryDocument = item.GetProperty("DeliveryDocument").GetString(),
                        DeliveryDocumentItem = item.GetProperty("DeliveryDocumentItem").GetString(),
                        Material = item.GetProperty("Material").GetString(),
                        MaterialDescription = item.TryGetProperty("DeliveryDocumentItemText", out var desc)
                                                   ? desc.GetString() : null,
                        Plant = item.GetProperty("Plant").GetString(),
                        StorageLocation = item.TryGetProperty("StorageLocation", out var sl)
                                                   ? sl.GetString() : null,
                        Batch = item.TryGetProperty("Batch", out var b)
                                                   ? b.GetString() : null,
                        ActualDeliveryQuantity = item.TryGetProperty("ActualDeliveryQuantity", out var q)
                                                     && decimal.TryParse(q.GetString(),
                                                            System.Globalization.NumberStyles.Any,
                                                            System.Globalization.CultureInfo.InvariantCulture,
                                                            out var qVal) ? qVal : (decimal?)null,
                        DeliveryQuantityUnit = item.TryGetProperty("DeliveryQuantityUnit", out var u)
                                                   ? u.GetString() : null,
                        GoodsMovementStatus = item.TryGetProperty("GoodsMovementStatus", out var gms)
                                                   ? gms.GetString() : null,
                        SDProcessStatus = item.TryGetProperty("SDProcessStatus", out var sds)
                                                   ? sds.GetString() : null,
                        PickingStatus = item.TryGetProperty("PickingStatus", out var ps)
                                                   ? ps.GetString() : null,
                        ReferenceSDDocument = item.TryGetProperty("ReferenceSDDocument", out var ref1)
                                                   ? ref1.GetString() : null,
                        ManufactureDate = ParseSapDate(
                                                   item.TryGetProperty("ManufactureDate", out var md)
                                                       ? md.GetString() : null),
                        ShelfLifeExpirationDate = ParseSapDate(
                                                      item.TryGetProperty("ShelfLifeExpirationDate", out var exp)
                                                          ? exp.GetString() : null),
                        StorageClassCode = storageClassCode,
                        StorageClassDescription = _sapService.GetStorageClassDescription(storageClassCode),
                        StorageType = item.TryGetProperty("StorageType", out var st)
                                                   ? st.GetString() : null,
                        SalesGroup = item.TryGetProperty("SalesGroup", out var sg)
                                                   ? sg.GetString() : null,
                        SalesOffice = item.TryGetProperty("SalesOffice", out var so)
                                                   ? so.GetString() : null,
                    });
                }

                return Ok(new
                {
                    page = request.Page,
                    pageSize = request.PageSize,
                    count = items.Count,
                    items
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        [Authorize]
        [HttpGet("Customer")]
        public async Task<IActionResult> GetCustomer([FromQuery] string customerId)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();

            if (string.IsNullOrWhiteSpace(customerId))
                return BadRequest(new { message = "CustomerId is required." });

            try
            {
                var jsonResult = await _sapService.GetCustomerByIdAsync(customerId);
                var doc = JsonDocument.Parse(jsonResult);
                var d = doc.RootElement.GetProperty("d");

                static DateTime? ParseSapDate(string? raw)
                {
                    if (string.IsNullOrWhiteSpace(raw)) return null;
                    var m = System.Text.RegularExpressions.Regex.Match(raw, @"\d+");
                    return m.Success && long.TryParse(m.Value, out var ms)
                        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime
                        : null;
                }

                // ✅ ใช้ CustomerFullName แทน BPCustomerFullName
                var customerFullName = d.TryGetProperty("CustomerFullName", out var cfnProp)
                    ? cfnProp.GetString() : null;

                var result = new
                {
                    Customer = d.GetProperty("Customer").GetString(),
                    CustomerName = d.TryGetProperty("CustomerName", out var cn) ? cn.GetString() : null,
                    CustomerFullName = customerFullName,
                    CustomerThaiName = ExtractThaiName(customerFullName), // ✅ แก้แล้ว
                    BPCustomerName = d.TryGetProperty("BPCustomerName", out var bpn) ? bpn.GetString() : null,
                    CustomerAccountGroup = d.TryGetProperty("CustomerAccountGroup", out var cag) ? cag.GetString() : null,
                    CustomerCorporateGroup = d.TryGetProperty("CustomerCorporateGroup", out var ccg) ? ccg.GetString() : null,
                    TaxNumber3 = d.TryGetProperty("TaxNumber3", out var t3) ? t3.GetString() : null,
                    Industry = d.TryGetProperty("Industry", out var ind) ? ind.GetString() : null,
                    DeletionIndicator = d.TryGetProperty("DeletionIndicator", out var del) && del.GetBoolean(),
                    CreationDate = ParseSapDate(
                                                 d.TryGetProperty("CreationDate", out var cd)
                                                     ? cd.GetString() : null),
                    CreatedByUser = d.TryGetProperty("CreatedByUser", out var cbu) ? cbu.GetString() : null,
                };

                return Ok(result);
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        static string? ExtractThaiName(string? fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName)) return null;

            var thaiStart = fullName
                .Select((c, i) => new { c, i })
                .FirstOrDefault(x => x.c >= '\u0E00' && x.c <= '\u0E7F');

            if (thaiStart == null) return null;

            var thaiPart = fullName.Substring(thaiStart.i);

            var slashIndex = thaiPart.IndexOf('/');
            if (slashIndex >= 0)
                thaiPart = thaiPart.Substring(0, slashIndex);

            return thaiPart.Trim();
        }

        [Authorize]
        [HttpPost("CustomerList")]
        public async Task<IActionResult> GetCustomerList([FromBody] CustomerRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();

            try
            {
                var skip = (request.Page - 1) * request.PageSize;

                var jsonResult = await _sapService.GetCustomerListAsync(
                    keyword: request.Keyword,
                    top: request.PageSize,
                    skip: skip);

                var doc = JsonDocument.Parse(jsonResult);
                var results = doc.RootElement
                                 .GetProperty("d")
                                 .GetProperty("results");

                var items = results.EnumerateArray().Select(item =>
                {
                    var fullName = item.TryGetProperty("CustomerFullName", out var cfn)
                        ? cfn.GetString() : null;

                    return new
                    {
                        Customer = item.GetProperty("Customer").GetString(),
                        CustomerName = item.TryGetProperty("CustomerName", out var cn) ? cn.GetString() : null,
                        CustomerFullName = fullName,
                        CustomerThaiName = ExtractThaiName(fullName), // ✅ เพิ่มแล้ว
                        CustomerAccountGroup = item.TryGetProperty("CustomerAccountGroup", out var cag) ? cag.GetString() : null,
                        CustomerCorporateGroup = item.TryGetProperty("CustomerCorporateGroup", out var ccg) ? ccg.GetString() : null,
                        TaxNumber3 = item.TryGetProperty("TaxNumber3", out var t3) ? t3.GetString() : null,
                        DeletionIndicator = item.TryGetProperty("DeletionIndicator", out var del) && del.GetBoolean(),
                    };
                }).ToList();

                return Ok(new
                {
                    page = request.Page,
                    pageSize = request.PageSize,
                    count = items.Count,
                    items
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        [Authorize]
        [HttpPost("OutboundDeliveryReport")]
        public async Task<IActionResult> GetOutboundDeliveryReport(
    [FromBody] OutboundDeliveryReportRequestDto request)
        {

            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();
            if (!permission.Page1Access) return Forbid();
            // ✅ เพิ่มหลัง permission check
            if (request.DeliveryDateFrom == null &&
                request.DeliveryDateTo == null &&
                request.DocumentDateFrom == null &&
                request.DocumentDateTo == null)
            {
                return BadRequest(new { message = "กรุณาระบุวันที่อย่างน้อย 1 ช่อง" });
            }
            try
            {
                // ── 1. กำหนด Plant ตาม scope ──────────────────────────────────────
                var plant = request.Plant?.Trim();
                var scope = ResolveScope(permission);

                if (string.IsNullOrWhiteSpace(plant) && scope != DataScopes.CrossCompany)
                {
                    if (!permission.CompanyID.HasValue ||
                        !CompanyPlants.TryGetValue(permission.CompanyID.Value, out var cp))
                        return Forbid();

                    plant = cp.FirstOrDefault(p =>
                        !p.Equals("1900", StringComparison.OrdinalIgnoreCase));
                }

                // ── 2. ดึง Outbound Delivery จาก SAP ─────────────────────────────
                var jsonResult = await _sapService.GetOutboundDeliveryItemsByFilterAsync(
     dateFrom: request.DeliveryDateFrom,
     dateTo: request.DeliveryDateTo,
     documentDateFrom: request.DocumentDateFrom,  // ✅ เพิ่ม
     documentDateTo: request.DocumentDateTo,      // ✅ เพิ่ม
     plant: plant,
     top: 49995,
     skip: 0);

                var sapDoc = JsonDocument.Parse(jsonResult);
                var sapItems = sapDoc.RootElement
                                     .GetProperty("d")
                                     .GetProperty("results")
                                     .EnumerateArray()
                                     .ToList();

                if (!sapItems.Any())
                    return Ok(new
                    {
                        totalCount = 0,
                        page = request.Page,
                        pageSize = request.PageSize,
                        items = new List<object>()
                    });

                // ── 3. Parse SAP Date helper ──────────────────────────────────────
                static DateTime? ParseSapDate(string? raw)
                {
                    if (string.IsNullOrWhiteSpace(raw)) return null;
                    var m = System.Text.RegularExpressions.Regex.Match(raw, @"\d+");
                    return m.Success && long.TryParse(m.Value, out var ms)
                        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime
                        : null;
                }

                // ── 4. รวบรวม Keys ────────────────────────────────────────────────
                var materialCodes = sapItems
                    .Select(x => x.TryGetProperty("Material", out var m) ? m.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x!)
                    .Distinct()
                    .ToList();

                var refSoNumbers = sapItems
                    .Select(x => x.TryGetProperty("ReferenceSDDocument", out var r) ? r.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x!)
                    .Distinct()
                    .ToList();
                // ── 4.5 หา Delivery ที่ไม่มี SoldToParty (ไม่มี refSo) ──────────
                var deliveryDocsWithoutSo = sapItems
                    .Where(x =>
                    {
                        var refSo = x.TryGetProperty("ReferenceSDDocument", out var r)
                            ? r.GetString() : null;
                        return string.IsNullOrWhiteSpace(refSo);
                    })
                    .Select(x => x.TryGetProperty("DeliveryDocument", out var d)
                        ? d.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct()
                    .ToList();

                // ✅ เพิ่ม log ตรงนี้
                Console.WriteLine($"[DEBUG] deliveryDocsWithoutSo count={deliveryDocsWithoutSo.Count}: {string.Join(", ", deliveryDocsWithoutSo)}");

                // ✅ เพิ่ม log ดู refSo ของทุก item
                foreach (var x in sapItems)
                {
                    var doc = x.TryGetProperty("DeliveryDocument", out var d) ? d.GetString() : "?";
                    var refSo = x.TryGetProperty("ReferenceSDDocument", out var r) ? r.GetString() : "?";
                    Console.WriteLine($"[DEBUG] Doc={doc} RefSO='{refSo}'");
                }

                // ── 4.6 ดึง Header ของ Delivery ที่ไม่มี SO ──────────────────────
                var deliveryHeaderDict = new Dictionary<string,
                    (string? SoldToParty, string? ShipToParty)>
                    (StringComparer.OrdinalIgnoreCase);

                if (deliveryDocsWithoutSo.Any())
                {
                    try
                    {
                        // เรียก API_OUTBOUND_DELIVERY_SRV/A_OutbDeliveryHeader
                        var headerJson = await _sapService
                            .GetOutboundDeliveryHeadersAsync(deliveryDocsWithoutSo);
                        var headerDoc = JsonDocument.Parse(headerJson);
                        var headerResults = headerDoc.RootElement
                            .GetProperty("d").GetProperty("results")
                            .EnumerateArray();

                        foreach (var h in headerResults)
                        {
                            var docNo = h.TryGetProperty("DeliveryDocument", out var dn)
                                ? dn.GetString() : null;
                            var soldTo = h.TryGetProperty("SoldToParty", out var st)
                                ? st.GetString() : null;
                            var shipTo = h.TryGetProperty("ShipToParty", out var sh)
                                ? sh.GetString() : null;

                            if (!string.IsNullOrWhiteSpace(docNo))
                                deliveryHeaderDict[docNo!] = (soldTo, shipTo);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] DeliveryHeader: {ex.Message}");
                    }
                }

                // ── 5. SO → SoldToParty ──────────────────────────────────────────
                var soDict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                if (refSoNumbers.Any())
                {
                    try
                    {
                        var soList = await _context.Op_SalesOrder
                            .AsNoTracking()
                            .Where(x => refSoNumbers.Contains(x.SalesOrder))
                            .Select(x => new { x.SalesOrder, x.SoldToParty })
                            .ToListAsync();

                        // ✅ Build soDict ก่อน
                        soDict = soList
                            .GroupBy(x => x.SalesOrder)
                            .ToDictionary(
                                g => g.Key,
                                g => g.First().SoldToParty,
                                StringComparer.OrdinalIgnoreCase);

                        // ✅ แล้วค่อย log และ fallback หลัง soDict พร้อมแล้ว
                        var missingSoNumbers = refSoNumbers
                            .Where(so => !soDict.ContainsKey(so))
                            .ToList();

                        Console.WriteLine($"[DEBUG] refSoNumbers count={refSoNumbers.Count}");
                        Console.WriteLine($"[DEBUG] soDict found={soDict.Count}");
                        Console.WriteLine($"[DEBUG] Missing SO in DB: {string.Join(", ", missingSoNumbers)}");

                        // ✅ Fallback ดึง SO ที่หาไม่เจอจาก SAP โดยตรง
                        if (missingSoNumbers.Any())
                        {
                            try
                            {
                                Console.WriteLine($"[DEBUG] Calling SAP SO fallback for: {string.Join(", ", missingSoNumbers)}");

                                var sapSoJson = await _sapService.GetSalesOrderSoldToAsync(missingSoNumbers);

                                Console.WriteLine($"[DEBUG] SAP SO RAW: {sapSoJson}"); // ✅ เพิ่ม log ดู response จริง

                                var sapSoDoc = JsonDocument.Parse(sapSoJson);
                                var sapSoResults = sapSoDoc.RootElement
                                    .GetProperty("d").GetProperty("results")
                                    .EnumerateArray();

                                foreach (var so in sapSoResults)
                                {
                                    var soNo = so.TryGetProperty("SalesOrder", out var sn)
                                        ? sn.GetString() : null;
                                    var soldTo = so.TryGetProperty("SoldToParty", out var st)
                                        ? st.GetString() : null;

                                    if (!string.IsNullOrWhiteSpace(soNo))
                                        soDict[soNo!] = soldTo;

                                    Console.WriteLine($"[DEBUG] SAP SO fallback: SO={soNo} SoldTo={soldTo}");
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[ERROR] SAP SO fallback: {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] soDict: {ex.Message}");
                    }
                }
                var soldToParties = soDict.Values
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x!)
                    .Distinct()
                    .ToList();

                // ── 6. Customer Thai Name ──────────────────────────────────────────
                var customerThaiDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                //var customerEnDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // ✅ เพิ่ม

                if (soldToParties.Any())
                {
                    try
                    {
                        var thaiNames = await _context.Ms_BusinessPartnerCustomerThaiName
                            .AsNoTracking()
                            .Where(x => soldToParties.Contains(x.CustomerCode.Trim())
                                     && x.CustomerFullThaiName != null
                                     && x.CustomerFullThaiName.Trim() != "")
                            .Select(x => new {
                                CustomerCode = x.CustomerCode.Trim(),
                                x.CustomerFullThaiName
                            })
                            .ToListAsync();

                        customerThaiDict = thaiNames
                            .GroupBy(x => x.CustomerCode)
                            .ToDictionary(
                                g => g.Key,
                                g => g.First().CustomerFullThaiName ?? "",
                                StringComparer.OrdinalIgnoreCase);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] customerThaiDict: {ex.Message}");
                    }

                    // ✅ ดึงชื่ออังกฤษจาก Mapping_Soldtos หรือ Mapping_Shiptos
                    try
                    {
                        var enNames = await _context.Mapping_Shiptos
                            .AsNoTracking()
                            .Where(x => x.Customer != null &&
                                        soldToParties.Contains(x.Customer.Trim()) &&
                                        x.FullName != null && x.FullName.Trim() != "")
                            .Select(x => new
                            {
                                Customer = x.Customer!.Trim(),
                                x.FullName
                            })
                            .Distinct()
                            .ToListAsync();

                       
                    }
                    catch (Exception ex)
                    {
                        
                    }
                }
                // ── 6.5 Fallback: customer ที่ไม่มีใน Ms_BusinessPartnerCustomerThaiName ──
                var missingCustomers = soldToParties
                    .Where(c => !customerThaiDict.ContainsKey(c))
                    .ToList();

                if (missingCustomers.Any())
                {
                    // ✅ Fallback 1: หาจาก Mapping_Shipto.Customer → FullName
                    try
                    {
                        var mappingNames = await _context.Mapping_Shiptos
                            .AsNoTracking()
                            .Where(x => x.Customer != null &&
                                        missingCustomers.Contains(x.Customer.Trim()) &&
                                        x.FullName != null &&
                                        x.FullName.Trim() != "")
                            .Select(x => new
                            {
                                Customer = x.Customer!.Trim(),
                                x.FullName
                            })
                            .Distinct()
                            .ToListAsync();

                        foreach (var m in mappingNames)
                        {
                            if (!customerThaiDict.ContainsKey(m.Customer))
                            {
                                customerThaiDict[m.Customer] = m.FullName!;
                                Console.WriteLine($"[DEBUG] ThaiName from Mapping_Shipto: {m.Customer} = {m.FullName}");
                            }
                        }

                        // ✅ ยังขาดอยู่ → fallback SAP
                        missingCustomers = missingCustomers
                            .Where(c => !customerThaiDict.ContainsKey(c))
                            .ToList();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] Mapping_Shipto fallback: {ex.Message}");
                    }

                    // ✅ Fallback 2: SAP
                    if (missingCustomers.Any())
                    {
                        try
                        {
                            var sapCustJson = await _sapService.GetCustomersByCodesAsync(missingCustomers);
                            var sapCustDoc = JsonDocument.Parse(sapCustJson);
                            var sapCustResults = sapCustDoc.RootElement
                                .GetProperty("d").GetProperty("results")
                                .EnumerateArray();

                            foreach (var cust in sapCustResults)
                            {
                                var custCode = cust.TryGetProperty("Customer", out var cc)
                                    ? cc.GetString() : null;
                                var fullName = cust.TryGetProperty("CustomerFullName", out var cfn)
                                    ? cfn.GetString() : null;
                                var thaiName = ExtractThaiName(fullName);

                                if (!string.IsNullOrWhiteSpace(custCode))
                                {
                                    customerThaiDict[custCode!] =
                                        !string.IsNullOrWhiteSpace(thaiName)
                                            ? thaiName
                                            : (fullName ?? custCode!);
                                    Console.WriteLine($"[DEBUG] SAP Customer fallback: {custCode} = {customerThaiDict[custCode!]}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[ERROR] Customer SAP fallback: {ex.Message}");
                        }
                    }
                }
                // ── 6.6 Customer English Name จาก Mapping_Soldtos ────────────────
                var customerEnDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (soldToParties.Any())
                {
                    try
                    {
                        var enFromSoldTo = await _context.Mapping_Soldtos
                            .AsNoTracking()
                            .Where(x => x.Customer != null &&          // ✅ เช็ค null ก่อน
                                        x.FullName != null &&
                                        x.FullName.Trim() != "" &&
                                        soldToParties.Contains(x.Customer.Trim()))
                            .Select(x => new
                            {
                                Customer = x.Customer!.Trim(),
                                x.FullName
                            })
                            .Distinct()
                            .ToListAsync();

                        Console.WriteLine($"[DEBUG] enFromSoldTo count={enFromSoldTo.Count}");
                        foreach (var e in enFromSoldTo.Take(5))
                            Console.WriteLine($"[DEBUG] EN: {e.Customer} = {e.FullName}");

                        foreach (var e in enFromSoldTo)
                            if (!customerEnDict.ContainsKey(e.Customer))
                                customerEnDict[e.Customer] = e.FullName!;

                        // ✅ ยังขาด → SAP
                        var stillMissing = soldToParties
                            .Where(c => !customerEnDict.ContainsKey(c))
                            .ToList();

                        Console.WriteLine($"[DEBUG] stillMissing EN: {string.Join(", ", stillMissing)}");

                        if (stillMissing.Any())
                        {
                            var sapCustJson = await _sapService.GetCustomersByCodesAsync(stillMissing);
                            var sapCustDoc = JsonDocument.Parse(sapCustJson);
                            var sapCustResults = sapCustDoc.RootElement
                                .GetProperty("d").GetProperty("results")
                                .EnumerateArray();

                            foreach (var cust in sapCustResults)
                            {
                                var custCode = cust.TryGetProperty("Customer", out var cc)
                                    ? cc.GetString() : null;
                                var fullName = cust.TryGetProperty("CustomerFullName", out var cfn)
                                    ? cfn.GetString() : null;

                                if (!string.IsNullOrWhiteSpace(custCode) &&
                                    !string.IsNullOrWhiteSpace(fullName))
                                {
                                    customerEnDict[custCode!] = fullName!;
                                    Console.WriteLine($"[DEBUG] EN from SAP: {custCode} = {fullName}");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] customerEnDict: {ex.Message}");
                    }
                }
                // ── 7. Material Master จาก SAP API_PRODUCT_SRV ───────────────────
                // Fields: NetWeight, GrossWeight, WeightUnit, YY1_MM_TRANSPORTCLASS_PRD (LICENSE)
                var productMasterDict = new Dictionary<string,
    (decimal? NetWeight, decimal? GrossWeight, string? WeightUnit,
     string? License, string? ClassNo, string? StorageClassCode)>(StringComparer.OrdinalIgnoreCase);

                if (materialCodes.Any())
                {
                    try
                    {
                        var pmJson = await _sapService.GetProductMasterAsync(materialCodes);
                        var pmDoc = JsonDocument.Parse(pmJson);
                        var pmResults = pmDoc.RootElement
                            .GetProperty("d")
                            .GetProperty("results")
                            .EnumerateArray();

                        foreach (var pm in pmResults)
                        {
                            var product = pm.TryGetProperty("Product", out var pp)
                                ? pp.GetString() : null;
                            if (string.IsNullOrWhiteSpace(product)) continue;

                            // ✅ รองรับทั้ง string และ number
                            static decimal? ParseDecimalProp(JsonElement el, string key)
                            {
                                if (!el.TryGetProperty(key, out var prop)) return null;
                                var raw = prop.ValueKind == JsonValueKind.String
                                    ? prop.GetString()
                                    : prop.GetRawText();
                                return decimal.TryParse(raw,
                                    System.Globalization.NumberStyles.Any,
                                    System.Globalization.CultureInfo.InvariantCulture,
                                    out var v) && v > 0 ? v : null;
                            }

                            var netWt = ParseDecimalProp(pm, "NetWeight");
                            var grossWt = ParseDecimalProp(pm, "GrossWeight");

                            var weightUnit = pm.TryGetProperty("WeightUnit", out var wup)
                                ? wup.GetString() : null;

                            // ✅ LICENSE
                            var license = pm.TryGetProperty("YY1_IMPORTLICENSE_PRD", out var lp)
                                ? lp.GetString() : null;

                            // ✅ Class No. = YY1_MM_TRANSPORTCLASS_PRD (ไม่ใช่ YY1_MM_CLASS_NO_PRD)
                            var classNo = pm.TryGetProperty("YY1_MM_TRANSPORTCLASS_PRD", out var cnp)
                                ? cnp.GetString() : null;
                            var storageClassCode = pm.TryGetProperty("YY1_MM_STORAGECLASS_PRD", out var scp)
    ? scp.GetString() : null;

                            Console.WriteLine($"[DEBUG] Product={product} Net={netWt} Gross={grossWt} License={license} ClassNo={classNo}");

                            productMasterDict[product!] = (netWt, grossWt, weightUnit, license, classNo, storageClassCode);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] ProductMaster: {ex.Message}");
                    }
                }

                // ── 8. Ship To ────────────────────────────────────────────────────────
                var shipToDict = new Dictionary<string,
      (string? FullName, string? AddressDb, string? AddressSap, string? AddressMerged)>(
      StringComparer.OrdinalIgnoreCase);

                if (refSoNumbers.Any())
                {
                    try
                    {
                        // ── 8.1 ดึง DeliveryDoc → ShipToParty จาก SAP Header ─────────
                        var deliveryDocs = sapItems
                            .Select(x => x.TryGetProperty("DeliveryDocument", out var d)
                                ? d.GetString() : null)
                            .Where(x => !string.IsNullOrWhiteSpace(x))
                            .Select(x => x!)
                            .Distinct()
                            .ToList();

                        var docToShipToCode = new Dictionary<string, string>(
                            StringComparer.OrdinalIgnoreCase);

                        if (deliveryDocs.Any())
                        {
                            try
                            {
                                var headerJson = await _sapService
                                    .GetOutboundDeliveryHeadersAsync(deliveryDocs);
                                var headerDoc = JsonDocument.Parse(headerJson);
                                foreach (var h in headerDoc.RootElement
                                    .GetProperty("d").GetProperty("results").EnumerateArray())
                                {
                                    var docNo = h.TryGetProperty("DeliveryDocument", out var dn)
                                        ? dn.GetString() : null;
                                    var shipToParty = h.TryGetProperty("ShipToParty", out var sh)
                                        ? sh.GetString() : null;
                                    if (!string.IsNullOrWhiteSpace(docNo) &&
                                        !string.IsNullOrWhiteSpace(shipToParty))
                                        docToShipToCode[docNo!] = shipToParty!;
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[ERROR] DeliveryHeader: {ex.Message}");
                            }
                        }

                        // ── 8.2 Map: RefSO → ShipToParty code ────────────────────────
                        var soToShipToCode = new Dictionary<string, string>(
                            StringComparer.OrdinalIgnoreCase);

                        foreach (var item in sapItems)
                        {
                            var refSo = item.TryGetProperty("ReferenceSDDocument", out var r)
                                ? r.GetString() : null;
                            var docNo = item.TryGetProperty("DeliveryDocument", out var d)
                                ? d.GetString() : null;
                            if (string.IsNullOrWhiteSpace(refSo) ||
                                string.IsNullOrWhiteSpace(docNo)) continue;

                            if (docToShipToCode.TryGetValue(docNo!, out var code))
                                soToShipToCode.TryAdd(refSo!, code);
                        }

                        // ── 8.3 ShipTo codes ทั้งหมด ──────────────────────────────────
                        var shipToCodes = soToShipToCode.Values.Distinct().ToList();

                        // ── 8.4 DB: Mapping_Shiptos WHERE Customer IN (codes) ─────────
                        var dbByCode = new Dictionary<string,
                            (string? FullName, string? Address)>(StringComparer.OrdinalIgnoreCase);

                        if (shipToCodes.Any())
                        {
                            var dbRows = await _context.Mapping_Shiptos
                                .AsNoTracking()
                                .Where(x => x.Customer != null &&
                                            shipToCodes.Contains(x.Customer.Trim()))
                                .Select(x => new { x.Customer, x.FullName, x.Address })
                                .ToListAsync();

                            dbByCode = dbRows
                                .GroupBy(x => x.Customer!.Trim())
                                .ToDictionary(
                                    g => g.Key,
                                    g => (g.First().FullName, g.First().Address),
                                    StringComparer.OrdinalIgnoreCase);
                        }

                        // ── 8.5 SAP: A_BusinessPartnerAddress fallback ────────────────
                        var sapByCode = new Dictionary<string, SapAddressResult>(
                            StringComparer.OrdinalIgnoreCase);

                        if (shipToCodes.Any())
                        {
                            try
                            {
                                sapByCode = await _sapService
                                    .GetShipToAddressesBatchAsync(shipToCodes); // ✅ ส่งทุก code
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[ERROR] SAP ShipTo: {ex.Message}");
                            }
                        }

                        // ── 8.6 Build shipToDict: เก็บทั้ง SAP และ DB แยกกัน ─────────────
                        // เปลี่ยน tuple เป็น 4 field


                        static bool HasHouseNumber(string? address)
                        {
                            if (string.IsNullOrWhiteSpace(address)) return false;
                            var trimmed = address.TrimStart();
                            return trimmed.Length > 0 && char.IsDigit(trimmed[0]);
                        }

                        foreach (var so in refSoNumbers)
                        {
                            if (!soToShipToCode.TryGetValue(so, out var code)) continue;

                            dbByCode.TryGetValue(code, out var db);
                            sapByCode.TryGetValue(code, out var sap);

                            var fullName = !string.IsNullOrWhiteSpace(db.FullName) ? db.FullName : null;

                            // ── SAP address ────────────────────────────────────────────────
                            string? addressSap = null;
                            if (sap != null)
                            {
                                var sapParts = new[]
                                {
            sap.HouseNumber,
            sap.HouseNumberSupplement,
            sap.StreetSuffix,
            sap.StreetName,
            sap.StreetPrefix,
            sap.District,
            sap.CityName,
            sap.PostalCode,
            sap.Country
        }.Where(x => !string.IsNullOrWhiteSpace(x));
                                addressSap = string.Join(" ", sapParts);
                                if (string.IsNullOrWhiteSpace(addressSap)) addressSap = null;
                            }

                            // ── DB address ─────────────────────────────────────────────────
                            string? addressDb = string.IsNullOrWhiteSpace(db.Address) ? null : db.Address;

                            // ── Merged address: เอาดีที่สุดจากทั้งคู่ ─────────────────────
                            string? addressMerged = null;

                            if (!string.IsNullOrWhiteSpace(addressDb))
                            {
                                if (HasHouseNumber(addressDb))
                                {
                                    addressMerged = addressDb;
                                }
                                else if (sap != null)
                                {
                                    var sapHouseNo = new[]
                                    {
                sap.HouseNumber,
                sap.HouseNumberSupplement,
                sap.StreetSuffix
            }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && HasHouseNumber(x));

                                    addressMerged = sapHouseNo != null
                                        ? $"{sapHouseNo} {addressDb}".Trim()
                                        : addressDb;
                                }
                                else
                                {
                                    addressMerged = addressDb;
                                }
                            }
                            else
                            {
                                addressMerged = addressSap;
                            }

                            shipToDict[so] = (fullName, addressDb, addressSap, addressMerged);
                        }
                        // ── 8.7 Fallback: SO ที่หา ShipTo code ไม่เจอ → ดึงจาก DB ด้วย SalesOrder ──
                        var stillMissingSo = refSoNumbers
     .Where(so => !shipToDict.ContainsKey(so))
     .ToList();

                        if (stillMissingSo.Any())
                        {
                            var dbBySo = await _context.Mapping_Shiptos
                                .AsNoTracking()
                                .Where(x => x.SalesOrder != null &&
                                            stillMissingSo.Contains(x.SalesOrder) &&
                                            x.PartnerFunctionInternalCode == "WE")
                                .Select(x => new { x.SalesOrder, x.FullName, x.Address })
                                .ToListAsync();

                            foreach (var row in dbBySo)
                                if (!string.IsNullOrWhiteSpace(row.SalesOrder))
                                    shipToDict.TryAdd(row.SalesOrder!,
                                        (row.FullName, row.Address, null, row.Address));
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ERROR] shipToDict main: {ex.Message}");
                    }
                }
                // ── 9. Map SAP items → DTO ────────────────────────────────────────
                var items = sapItems
      .Where(item =>
      {
          var qtyStr = item.TryGetProperty("ActualDeliveryQuantity", out var qp)
              ? qp.GetString() : "0";
          return decimal.TryParse(qtyStr,
              System.Globalization.NumberStyles.Any,
              System.Globalization.CultureInfo.InvariantCulture,
              out var qv) && qv > 0;
      })
     .Select(item =>
     {
         var material = item.TryGetProperty("Material", out var mat) ? mat.GetString() : null;
         var refSo = item.TryGetProperty("ReferenceSDDocument", out var ref1) ? ref1.GetString() : null;
         var dateRaw = item.TryGetProperty("ProductAvailabilityDate", out var dr) ? dr.GetString() : null;
         var deliveryDate = ParseSapDate(dateRaw);

         // ── 2. Sold-to ──────────────────────────────────────────────────
         soDict.TryGetValue(refSo ?? "", out var soldTo);
         customerThaiDict.TryGetValue(soldTo ?? "", out var thaiName);

         // ✅ Fallback 1: จาก Header lookup
         if (string.IsNullOrWhiteSpace(soldTo))
         {
             var deliveryDoc = item.TryGetProperty("DeliveryDocument", out var ddd)
                 ? ddd.GetString() : null;
             if (!string.IsNullOrWhiteSpace(deliveryDoc) &&
                 deliveryHeaderDict.TryGetValue(deliveryDoc!, out var hdr))
             {
                 soldTo = hdr.SoldToParty;
             }
         }
         // 6. Quantity
         var qtyStr = item.TryGetProperty("ActualDeliveryQuantity", out var qp)
            ? qp.GetString() : null;
         decimal? qty = decimal.TryParse(qtyStr,
            System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var qv)
            ? qv : null;

         // Material Master fields
         productMasterDict.TryGetValue(material ?? "", out var prod);
         var netWeight = prod.NetWeight;
         var grossWeight = prod.GrossWeight;

         // 13. Total Gross Weight = Qty * GrossWeight
         decimal? totalGross = (qty.HasValue && grossWeight.HasValue)
            ? qty.Value * grossWeight.Value
            : null;

         // ── 8. Ship To: ลองจาก shipToDict ก่อน ถ้าไม่มี fallback จาก SAP field โดยตรง ──
         shipToDict.TryGetValue(refSo ?? "", out var shipTo);
         if (string.IsNullOrWhiteSpace(shipTo.FullName))
         {
             var shipToParty = item.TryGetProperty("ShipToParty", out var shp) ? shp.GetString() : null;
             if (!string.IsNullOrWhiteSpace(shipToParty))
                 shipTo = (FullName: shipToParty, AddressDb: null,
                           AddressSap: null, AddressMerged: null);
         }

         // 3. Customer Thai Name
         customerThaiDict.TryGetValue(soldTo ?? "", out var customerThaiName);
         customerEnDict.TryGetValue(soldTo ?? "", out var customerEnName); // ✅ เพิ่ม
         return new OutboundDeliveryReportItemDto
         {
             DeliveryDate = deliveryDate,
             SoldToParty = soldTo,
             CustomerNameThai = thaiName,
             CustomerNameEn = customerEnName,
             MaterialDescription = item.TryGetProperty("DeliveryDocumentItemText", out var desc)
                                      ? desc.GetString() : null,
             BatchNo = item.TryGetProperty("Batch", out var b)
                                      ? b.GetString() : null,
             Quantity = qty,
             Unit = item.TryGetProperty("DeliveryQuantityUnit", out var u)
                                      ? u.GetString() : null,
             ShipToName = shipTo.FullName,
             ShipToAddress = shipTo.AddressMerged,  // merged (ใช้แสดงหลัก)
             ShipToAddressSap = shipTo.AddressSap,     // ✅ จาก SAP
             ShipToAddressDb = shipTo.AddressDb,      // ✅ จาก DB
            
             License = prod.License,
             ClassNo = prod.ClassNo,
             StorageClassCode = prod.StorageClassCode,
             StorageClassDescription = _sapService.GetStorageClassDescription(prod.StorageClassCode),
             NetWeight = netWeight,
             GrossWeight = grossWeight,
             TotalGrossWeight = totalGross,
             RouteNameThai = thaiName,
             Month = deliveryDate?.Month,
             Year = deliveryDate?.Year,
             DeliveryDocument = item.TryGetProperty("DeliveryDocument", out var dd)
                                      ? dd.GetString() : null,
             Material = material,
             ReferenceSODocument = refSo
         };
     }).ToList();

                // ── 10. Post-map filters ──────────────────────────────────────────
                if (!string.IsNullOrWhiteSpace(request.CustomerName))
                {
                    var kw = request.CustomerName.Trim().ToUpper();
                    items = items.Where(x =>
                        (x.CustomerNameThai ?? "").ToUpper().Contains(kw) ||
                        (x.SoldToParty ?? "").ToUpper().Contains(kw))
                        .ToList();
                }

                if (!string.IsNullOrWhiteSpace(request.Material))
                {
                    var kw = request.Material.Trim().ToUpper();
                    items = items.Where(x =>
                        (x.Material ?? "").ToUpper().Contains(kw) ||
                        (x.MaterialDescription ?? "").ToUpper().Contains(kw))
                        .ToList();
                }

                if (!string.IsNullOrWhiteSpace(request.RouteName))
                {
                    var kw = request.RouteName.Trim().ToUpper();
                    items = items.Where(x =>
                        (x.RouteNameThai ?? "").ToUpper().Contains(kw))
                        .ToList();
                }
                // ✅ เพิ่มบรรทัดนี้ใน Controller หลัง [FromBody]
                Console.WriteLine($"[DEBUG] DateFrom={request.DeliveryDateFrom} DateTo={request.DeliveryDateTo} Customer={request.CustomerName}");
                var totalCount = items.Count;
                var paged = items
                    .Skip((request.Page - 1) * request.PageSize)
                    .Take(request.PageSize)
                    .ToList();

                return Ok(new
                {
                    totalCount,
                    page = request.Page,
                    pageSize = request.PageSize,
                    items = paged
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        //[Authorize]
        //[HttpPost("SyncCustomerThaiName")]
        //public async Task<IActionResult> SyncCustomerThaiName()
        //{
        //    var permission = await GetCurrentPermissionAsync();
        //    if (permission == null) return Unauthorized();

        //    // ✅ ดึง customer ทั้งหมดที่ยังไม่มีชื่อไทย
        //    var existingCodes = await _context.Ms_BusinessPartnerCustomerThaiName
        //        .AsNoTracking()
        //        .Where(x => x.CustomerCode != null && x.CustomerCode != "")
        //        .Select(x => x.CustomerCode)
        //        .ToListAsync();

        //    var missingCustomers = await _context.View_MGT_GLC_ALL_Sales
        //        .AsNoTracking()
        //        .Where(x => x.SoldToParty != null &&
        //                    !existingCodes.Contains(x.SoldToParty))
        //        .Select(x => x.SoldToParty!)
        //        .Distinct()
        //        .ToListAsync();

        //    Console.WriteLine($"[SYNC] Missing customers: {missingCustomers.Count}");

        //    int inserted = 0;
        //    int failed = 0;

        //    foreach (var customerId in missingCustomers)
        //    {
        //        try
        //        {
        //            var custJson = await _sapService.GetCustomerByIdAsync(customerId);
        //            var custDoc = JsonDocument.Parse(custJson);
        //            var d = custDoc.RootElement.GetProperty("d");

        //            var fullName = d.TryGetProperty("CustomerFullName", out var cfn)
        //                ? cfn.GetString() : null;

        //            var thaiName = ExtractThaiName(fullName);

        //            var entry = new Ms_BusinessPartnerCustomerThaiName
        //            {
        //                CustomerCode = customerId,
        //                // ✅ เก็บเฉพาะชื่อไทย ถ้าไม่มีใส่ null
        //                CustomerFullThaiName = !string.IsNullOrWhiteSpace(thaiName) ? thaiName : null
        //            };

        //            _context.Ms_BusinessPartnerCustomerThaiName.Add(entry);
        //            inserted++;

        //            // batch save ทุก 50 records
        //            if (inserted % 50 == 0)
        //            {
        //                await _context.SaveChangesAsync();
        //                Console.WriteLine($"[SYNC] Saved {inserted}...");
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            failed++;
        //            Console.WriteLine($"[SYNC] Failed {customerId}: {ex.Message}");
        //        }
        //    }

        //    // save ที่เหลือ
        //    await _context.SaveChangesAsync();

        //    return Ok(new
        //    {
        //        message = "Sync completed",
        //        inserted,
        //        failed,
        //        total = missingCustomers.Count
        //    });
        //}
        [HttpGet("ProductDescription")]
        public async Task<IActionResult> GetProductDescription(
    [FromQuery] string material,
    [FromQuery] string language = "EN")
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null) return Unauthorized();

            if (string.IsNullOrWhiteSpace(material))
                return BadRequest(new { message = "Material is required." });

            try
            {
                // ── 1. ดึงจาก SAP ก่อน ────────────────────────────────────────
                var sapDesc = await _sapService.GetProductDescriptionAsync(material.Trim(), language);

                if (!string.IsNullOrWhiteSpace(sapDesc))
                    return Ok(new { material, language, description = sapDesc, source = "SAP" });

                // ── 2. Fallback: Ms_ProductDescription (DB) ───────────────────
                var dbDesc = await _context.Ms_ProductDescription
                    .AsNoTracking()
                    .Where(x => x.Product == material.Trim() && x.Language == language)
                    .Select(x => x.ProductDescription)
                    .FirstOrDefaultAsync();

                if (!string.IsNullOrWhiteSpace(dbDesc))
                    return Ok(new { material, language, description = dbDesc, source = "DB" });

                // ── 3. Fallback: View_MGT_GLC_ALL_Sales ──────────────────────
                var salesDesc = await _context.View_MGT_GLC_ALL_Sales
                    .AsNoTracking()
                    .Where(x => x.Material == material.Trim())
                    .Select(x => x.MaterialName)
                    .FirstOrDefaultAsync();

                return Ok(new { material, language, description = salesDesc ?? "", source = "Sales" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }
        [Authorize]
        [HttpPost("ComprehensiveReport")]
        public async Task<IActionResult> GetComprehensiveReport([FromBody] ComprehensiveReportRequestDto request)
        {
            var permission = await GetCurrentPermissionAsync();
            if (permission == null)
                return Unauthorized();

            if (!permission.Page1Access)
                return Forbid();

            // ── Base Query จาก MGT_Sale ──────────────────────────────────────────
            var query = _context.MGT_Sale
                .AsNoTracking()
                .Where(x => x.BillingDocument != null);

            // ── Filters ──────────────────────────────────────────────────────────
            if (request.BillingDateFrom.HasValue)
                query = query.Where(x => x.BillingDocumentDate >= request.BillingDateFrom.Value.Date);

            if (request.BillingDateTo.HasValue)
                query = query.Where(x => x.BillingDocumentDate < request.BillingDateTo.Value.Date.AddDays(1));
            if (request.DeliveryDateFrom.HasValue)
                query = query.Where(x => x.DeliveryDate >= request.DeliveryDateFrom.Value.Date);

            if (request.DeliveryDateTo.HasValue)
                query = query.Where(x => x.DeliveryDate < request.DeliveryDateTo.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(request.SoldToParty))
            {
                // ✅ หา "รหัสลูกค้า" ที่รหัสหรือชื่อใดชื่อหนึ่ง (รวมชื่อเก่า) ตรงคำค้น
                //    แล้วดึงทุกบิลของรหัสนั้น — ลูกค้าที่เปลี่ยนชื่อจะไม่หายไปบางปี
                var kw = $"%{request.SoldToParty.Trim()}%";
                var matchedCodes = _context.MGT_Sale
                    .AsNoTracking()
                    .Where(s => s.SoldToParty != null &&
                                (EF.Functions.Like(s.SoldToParty, kw) ||
                                 EF.Functions.Like(s.CustomerFullName, kw)))
                    .Select(s => s.SoldToParty)
                    .Distinct();

                query = query.Where(x => matchedCodes.Contains(x.SoldToParty));
            }

            if (!string.IsNullOrWhiteSpace(request.Material))
            {
                var kw = $"%{request.Material.Trim()}%";
                query = query.Where(x =>
                    EF.Functions.Like(x.Material, kw) ||
                    EF.Functions.Like(x.MaterialName, kw));
            }

            if (!string.IsNullOrWhiteSpace(request.SalesGroup))
                query = query.Where(x => x.SalesGroup == request.SalesGroup.Trim());

            if (!string.IsNullOrWhiteSpace(request.CustomerGroup))
            {
                var customerGroup = request.CustomerGroup.Trim();

                query =
                    from sale in query
                    join cg in _context.Ms_CustomerGroups
                        on sale.IndustryName equals cg.CustomerGroup
                    where cg.CustomerGroup == customerGroup
                    select sale;
            }

            // ── Apply Permission ─────────────────────────────────────────────────
            query = ApplySalesReportPermission(query, permission);

            // ── Count ────────────────────────────────────────────────────────────
            var totalCount = await query.CountAsync();

            // ── Fetch Sales Data ─────────────────────────────────────────────────
            var salesItems = await query
                .OrderByDescending(x => x.BillingDocumentDate)
                .ThenBy(x => x.BillingDocument)
                .ThenBy(x => x.Material)
                .Skip((request.Page - 1) * request.PageSize)
                .Take(request.PageSize)
                .Select(x => new
                {
                    x.BillingDocument,
                    x.BillingDocumentDate,
                    x.DeliveryDate,
                    x.SoldToParty,
                    x.CustomerFullName,
                    x.TransactionCurrency,
                    x.ReferenceSDDocument,
                    x.SalesGroup,
                    x.Material,
                    x.MaterialName,
                    x.ProductGroup,
                    x.SalesEmployeeBP,
                    SoldToName = x.SoldtoName,
                    SoldToAddress = x.SoldtoAdress,
                    x.NetAmount,
                    x.CostAmount,
                    x.GrossProfit,
                    x.Quantity,
                    x.Unit,
                    x.MaterialGroup1,    // ✅ เพิ่ม เช่น "003"
                    x.MaterialGroupName, // ✅ เพิ่ม เช่น "Construction"
                    x.MaterialGroup2,    // ✅ เพิ่ม
                    CustomerGroup = x.IndustryName // ✅ เพิ่ม

                })
                .ToListAsync();

            // ── ชื่อลูกค้าล่าสุดต่อรหัส (รหัสเดียวกัน = แสดงชื่อเดียวกัน ตามบิลล่าสุด) ──────
            var codesOnPage = salesItems
                .Where(x => !string.IsNullOrWhiteSpace(x.SoldToParty))
                .Select(x => x.SoldToParty!)
                .Distinct()
                .ToList();

            var latestCustomerName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (codesOnPage.Any())
            {
                var nameRows = await _context.MGT_Sale
                    .AsNoTracking()
                    .Where(s => s.SoldToParty != null && s.CustomerFullName != null &&
                                codesOnPage.Contains(s.SoldToParty))
                    .GroupBy(s => new { s.SoldToParty, s.CustomerFullName })
                    .Select(g => new
                    {
                        g.Key.SoldToParty,
                        g.Key.CustomerFullName,
                        LastDate = g.Max(s => s.BillingDocumentDate)
                    })
                    .ToListAsync();

                foreach (var g in nameRows.GroupBy(r => r.SoldToParty!.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    var latest = g
                        .Where(r => !string.IsNullOrWhiteSpace(r.CustomerFullName))
                        .OrderByDescending(r => r.LastDate ?? DateTime.MinValue)
                        .FirstOrDefault();
                    if (latest != null)
                        latestCustomerName[g.Key] = latest.CustomerFullName!.Trim();
                }
            }

            // ── JOIN LastPrice จาก View_ProductLastPrice (in-memory) ─────────────
            // ดึง combination CustomerCode + Material ที่ต้องการ
            var customerMaterialPairs = salesItems
                .Select(x => new { CustomerCode = x.SoldToParty, x.Material })
                .Where(x => !string.IsNullOrWhiteSpace(x.CustomerCode) &&
                            !string.IsNullOrWhiteSpace(x.Material))
                .Distinct()
                .ToList();

            var customerCodes = customerMaterialPairs
                .Select(x => x.CustomerCode!).Distinct().ToList();

            var materialCodes = customerMaterialPairs
                .Select(x => x.Material!).Distinct().ToList();

            // ดึง Price lookup
            var priceLookup = await _context.View_ProductLastPrice
                .AsNoTracking()
                .Where(x => customerCodes.Contains(x.CustomerCode) &&
                            materialCodes.Contains(x.Material))
                .Select(x => new
                {
                    x.CustomerCode,
                    x.Material,
                    x.LastSaleDate,
                    x.LastPricePerPack,
                    x.LastPrice_PerKG,
                    x.CostPerPack,
                    x.CostPerKG
                })
                .ToListAsync();

            // สร้าง Dictionary key = "CustomerCode|Material"
            var priceDict = priceLookup
                .GroupBy(x => $"{x.CustomerCode}|{x.Material}")
                .ToDictionary(g => g.Key, g => g.First());
            // ── ดึง MaterialGroup1 Description ──────────────────────────────────────
            var productGroups = salesItems
                .Where(x => !string.IsNullOrWhiteSpace(x.ProductGroup))
                .Select(x => x.ProductGroup!)
                .Distinct()
                .ToList();

            var materialGroup1Dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (productGroups.Any())
            {
                var mg1List = await _context.Ms_MaterialGroup1
                    .AsNoTracking()
                    .Where(x => productGroups.Contains(x.MaterialGroup))
                    .Select(x => new { x.MaterialGroup, x.Description })
                    .ToListAsync();

                materialGroup1Dict = mg1List
                    .GroupBy(x => x.MaterialGroup)
                    .ToDictionary(g => g.Key, g => g.First().Description ?? "");
            }

            // ── Price/KG = NetAmount ÷ ปริมาณ (KG) — ราคาขายจริงของบรรทัดบิลนั้น ──────────
            //    แปลงปริมาณเป็น KG ตามลำดับ:
            //    1) Unit เป็นหน่วยน้ำหนักอยู่แล้ว (KG / G / TO / LB)
            //    2) Ms_ProductUnitsOfMeasure: Unit → BaseUnit (Numerator/Denominator)
            //       แล้ว BaseUnit เป็นหน่วยน้ำหนัก หรือมี Alternative Unit ที่เป็นหน่วยน้ำหนัก
            //    3) Ms_Product.NetWeight (น้ำหนักสุทธิต่อ Base Unit) — แบบเดียวกับ NofReport
            //    แปลงไม่ได้ → Price/KG เป็นค่าว่าง (ไม่เดา)
            var materialsOnPage = salesItems
                .Where(x => !string.IsNullOrWhiteSpace(x.Material))
                .Select(x => x.Material!.Trim())
                .Distinct()
                .ToList();

            var uomLookup = (await _context.Ms_ProductUnitsOfMeasure
                    .AsNoTracking()
                    .Where(u => u.Product != null && materialsOnPage.Contains(u.Product))
                    .Select(u => new { u.Product, u.AlternativeUnit, u.QuantityNumerator, u.QuantityDenominator, u.BaseUnit })
                    .ToListAsync())
                .ToLookup(u => u.Product!.Trim(), StringComparer.OrdinalIgnoreCase);

            var netWeightDict = (await _context.Ms_Product
                    .AsNoTracking()
                    .Where(p => p.Product != null && materialsOnPage.Contains(p.Product))
                    .Select(p => new { p.Product, p.NetWeight, p.WeightUnit })
                    .ToListAsync())
                .GroupBy(p => p.Product.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            static string NormUnit(string? u) => (u ?? "").Trim().ToUpperInvariant();

            static double? WeightUnitToKg(string u) => u switch
            {
                "KG" or "KGM" => 1.0,
                "G" or "GRM" => 0.001,
                "TO" or "TON" or "MT" or "TNE" => 1000.0,
                "LB" or "LBR" => 0.45359237,
                _ => null
            };

            var kgPerUnitCache = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);

            double? KgPerUnit(string? material, string? unit)
            {
                var u = NormUnit(unit);
                if (u.Length == 0) return null;

                // 1) หน่วยน้ำหนักอยู่แล้ว
                var direct = WeightUnitToKg(u);
                if (direct.HasValue) return direct;

                var mat = (material ?? "").Trim();
                if (mat.Length == 0) return null;

                var cacheKey = $"{mat}|{u}";
                if (kgPerUnitCache.TryGetValue(cacheKey, out var cachedKg)) return cachedKg;

                double? resultKg = null;
                var rows = uomLookup[mat].ToList();
                var baseUnit = NormUnit(rows.Select(r => r.BaseUnit).FirstOrDefault(b => !string.IsNullOrWhiteSpace(b)));

                // จำนวน Base Unit ต่อ 1 หน่วยที่ระบุ (SAP: 1 AltUnit = Numerator/Denominator BaseUnit)
                double? BasePer(string altUnit)
                {
                    if (baseUnit.Length > 0 && altUnit == baseUnit) return 1.0;
                    var r = rows.FirstOrDefault(x => NormUnit(x.AlternativeUnit) == altUnit);
                    return r != null && r.QuantityNumerator > 0 && r.QuantityDenominator > 0
                        ? r.QuantityNumerator / r.QuantityDenominator
                        : null;
                }

                var basePerUnit = rows.Count > 0 ? BasePer(u) : null;

                if (basePerUnit.HasValue)
                {
                    // 2a) Base Unit เป็นหน่วยน้ำหนัก
                    var baseKg = WeightUnitToKg(baseUnit);
                    if (baseKg.HasValue)
                        resultKg = basePerUnit.Value * baseKg.Value;

                    // 2b) มี Alternative Unit ที่เป็นหน่วยน้ำหนัก เช่น KG
                    if (!resultKg.HasValue)
                    {
                        foreach (var r in rows)
                        {
                            var wKg = WeightUnitToKg(NormUnit(r.AlternativeUnit));
                            if (wKg.HasValue && r.QuantityNumerator > 0 && r.QuantityDenominator > 0)
                            {
                                var basePerWeightUnit = r.QuantityNumerator!.Value / r.QuantityDenominator!.Value;
                                resultKg = basePerUnit.Value / basePerWeightUnit * wKg.Value;
                                break;
                            }
                        }
                    }
                }

                // 3) Net Weight ต่อ Base Unit จาก Ms_Product
                //    (ไม่มีข้อมูล UoM → ถือว่า Unit คือ Base Unit แบบเดียวกับ NofReport)
                if (!resultKg.HasValue && (basePerUnit.HasValue || rows.Count == 0) &&
                    netWeightDict.TryGetValue(mat, out var pw) &&
                    decimal.TryParse(pw.NetWeight, System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out var nw) && nw > 0)
                {
                    var wUnitKg = WeightUnitToKg(NormUnit(string.IsNullOrWhiteSpace(pw.WeightUnit) ? "KG" : pw.WeightUnit));
                    if (wUnitKg.HasValue)
                        resultKg = (basePerUnit ?? 1.0) * (double)nw * wUnitKg.Value;
                }

                if (resultKg is <= 0) resultKg = null;
                kgPerUnitCache[cacheKey] = resultKg;
                return resultKg;
            }

            // ── Map Response ─────────────────────────────────────────────────────
            var items = salesItems.Select(x =>
            {
                var key = $"{x.SoldToParty}|{x.Material}";
                priceDict.TryGetValue(key, out var price);

                double? quantityKg = null;
                double? pricePerKg = null;
                var kgPerUnit = KgPerUnit(x.Material, x.Unit);
                if (kgPerUnit.HasValue && x.Quantity.HasValue && x.Quantity.Value != 0)
                {
                    quantityKg = Math.Round(x.Quantity.Value * kgPerUnit.Value, 4);
                    if (x.NetAmount.HasValue && quantityKg.Value != 0)
                        pricePerKg = Math.Round((double)x.NetAmount.Value / quantityKg.Value, 4);
                }

                double? grossMarginPct = null;
                if (x.NetAmount.HasValue && x.NetAmount.Value != 0 && x.GrossProfit.HasValue)
                    grossMarginPct = Math.Round(
                        (double)x.GrossProfit.Value / (double)x.NetAmount.Value * 100, 2);

                return new ComprehensiveReportResponseDto
                {
                    BillingDocument = x.BillingDocument,
                    BillingDocumentDate = x.BillingDocumentDate,
                    DeliveryDate = x.DeliveryDate,
                    SoldToParty = x.SoldToParty,
                    CustomerFullName = !string.IsNullOrWhiteSpace(x.SoldToParty) &&
                                       latestCustomerName.TryGetValue(x.SoldToParty.Trim(), out var latestName)
                        ? latestName
                        : x.CustomerFullName,
                    TransactionCurrency = x.TransactionCurrency,
                    ReferenceSDDocument = x.ReferenceSDDocument,
                    SalesGroup = x.SalesGroup,
                    Material = x.Material,
                    MaterialName = x.MaterialName,
                    MaterialGroup = x.ProductGroup,
                    SalesEmployeeBP = x.SalesEmployeeBP,
                    SoldToName = x.SoldToName,
                    SoldToAddress = x.SoldToAddress,
                    NetAmount = (double?)(permission.CanViewCost ? x.NetAmount : null),
                    CostAmount = (double?)(permission.CanViewCost ? x.CostAmount : null),
                    GrossProfit = (double?)(permission.CanViewCost ? x.GrossProfit : null),
                    Quantity = x.Quantity,
                    Unit = x.Unit,
                    // ── จาก View_ProductLastPrice ──
                    LastSaleDate = price?.LastSaleDate,
                    LastPricePerPack = price?.LastPricePerPack,
                    LastPrice_PerKG = price?.LastPrice_PerKG,
                    CostPerPack = permission.CanViewCost ? price?.CostPerPack : null,
                    CostPerKG = permission.CanViewCost ? price?.CostPerKG : null,
                    CustomerGroup = x.CustomerGroup,
                    MaterialGroup1Description = x.MaterialGroupName, // "Construction", "Ink" etc.
                    GrossMarginPct = permission.CanViewCost ? grossMarginPct : null,
                    // ── คำนวณเอง: NetAmount ÷ QuantityKG ──
                    QuantityKG = quantityKg,
                    PricePerKG = pricePerKg,
                    PricePerKGCurrency = pricePerKg.HasValue ? x.TransactionCurrency : null,
                };
            }).ToList();

            return Ok(new
            {
                totalCount,
                page = request.Page,
                pageSize = request.PageSize,
                items
            });
        }

        /// <summary>
        /// KG ต่อ 1 หน่วยขาย ต่อ (Material, Unit) — ใช้เฉพาะข้อมูลจริง ไม่ประมาณ:
        ///   1) Unit เป็นหน่วยน้ำหนักอยู่แล้ว (KG / G / TO / LB)
        ///   2) Ms_ProductUnitsOfMeasure: Unit → Base Unit (Numerator/Denominator) แล้ว Base Unit เป็นหน่วยน้ำหนัก
        ///      หรือมี Alternative Unit ที่เป็นหน่วยน้ำหนัก (เช่น KG / MT)
        ///   3) Ms_Product.NetWeight × จำนวน Base Unit — เฉพาะเมื่อรู้อัตราแปลงหน่วยขาย → Base Unit
        /// รหัสหน่วยใน MGT_Sale เป็นรหัส ISO (เช่น BG) ส่วน Ms_ProductUnitsOfMeasure เป็นรหัสของ SAP (เช่น BAG)
        /// → จับคู่ผ่าน unitAliases (เฉพาะคู่ที่ยืนยันแล้วว่าเป็นหน่วยเดียวกัน)
        /// แปลงไม่ได้ → null (หน้าจอแสดงในคำเตือน ไม่นับในยอด KG)
        /// </summary>
        private async Task<Func<string?, string?, double?>> BuildKgPerUnitResolverAsync(IEnumerable<string?> materials)
        {
            var materialList = materials
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m!.Trim())
                .Distinct()
                .ToList();

            var uomLookup = (await _context.Ms_ProductUnitsOfMeasure
                    .AsNoTracking()
                    .Where(u => u.Product != null && materialList.Contains(u.Product))
                    .Select(u => new { u.Product, u.AlternativeUnit, u.QuantityNumerator, u.QuantityDenominator, u.BaseUnit })
                    .ToListAsync())
                .ToLookup(u => u.Product!.Trim(), StringComparer.OrdinalIgnoreCase);

            var productDict = (await _context.Ms_Product
                    .AsNoTracking()
                    .Where(p => p.Product != null && materialList.Contains(p.Product))
                    .Select(p => new { p.Product, p.NetWeight, p.WeightUnit, p.BaseUnit })
                    .ToListAsync())
                .GroupBy(p => p.Product.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            static string NormUnit(string? u) => (u ?? "").Trim().ToUpperInvariant();

            static double? WeightUnitToKg(string u) => u switch
            {
                "KG" or "KGM" => 1.0,
                "G" or "GRM" => 0.001,
                "TO" or "TON" or "MT" or "TNE" => 1000.0,
                "LB" or "LBR" => 0.45359237,
                _ => null
            };

            // รหัสหน่วยเดียวกันที่เขียนต่างกัน (MGT_Sale = ISO, Ms_ProductUnitsOfMeasure = รหัสภายในของ SAP)
            // ✅ ยืนยันจากข้อมูลแล้ว: BG ↔ BAG, ACT ↔ AU — เพิ่มคู่ใหม่เมื่อยืนยันแล้วเท่านั้น
            var unitAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["BG"] = new[] { "BAG" },
                ["BAG"] = new[] { "BG" },
                ["ACT"] = new[] { "AU" },
                ["AU"] = new[] { "ACT" },
            };

            IEnumerable<string> UnitCandidates(string unitCode) =>
                unitAliases.TryGetValue(unitCode, out var alts)
                    ? new[] { unitCode }.Concat(alts)
                    : new[] { unitCode };

            var cache = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);

            return (material, unit) =>
            {
                var u = NormUnit(unit);
                if (u.Length == 0) return null;

                // 1) หน่วยน้ำหนักอยู่แล้ว
                var direct = WeightUnitToKg(u);
                if (direct.HasValue) return direct;

                var mat = (material ?? "").Trim();
                if (mat.Length == 0) return null;

                var cacheKey = $"{mat}|{u}";
                if (cache.TryGetValue(cacheKey, out var cachedKg)) return cachedKg;

                double? resultKg = null;
                var rows = uomLookup[mat].ToList();
                productDict.TryGetValue(mat, out var prd);

                var baseUnit = NormUnit(rows.Select(r => r.BaseUnit).FirstOrDefault(b => !string.IsNullOrWhiteSpace(b)));
                if (baseUnit.Length == 0)
                    baseUnit = NormUnit(prd?.BaseUnit);

                // จำนวน Base Unit ต่อ 1 หน่วยที่ระบุ (SAP: 1 AltUnit = Numerator/Denominator BaseUnit)
                double? BasePer(string altUnit)
                {
                    if (baseUnit.Length > 0 && altUnit == baseUnit) return 1.0;
                    var r = rows.FirstOrDefault(x => NormUnit(x.AlternativeUnit) == altUnit);
                    return r != null && r.QuantityNumerator > 0 && r.QuantityDenominator > 0
                        ? r.QuantityNumerator / r.QuantityDenominator
                        : null;
                }

                // ลองรหัสหน่วยเดิมก่อน แล้วค่อยรหัสที่เป็นหน่วยเดียวกัน (เช่น BG → BAG)
                double? basePerUnit = null;
                foreach (var candidate in UnitCandidates(u))
                {
                    basePerUnit = BasePer(candidate);
                    if (basePerUnit.HasValue) break;
                }

                if (basePerUnit.HasValue)
                {
                    // 2a) Base Unit เป็นหน่วยน้ำหนัก
                    var baseKg = WeightUnitToKg(baseUnit);
                    if (baseKg.HasValue)
                        resultKg = basePerUnit.Value * baseKg.Value;

                    // 2b) มี Alternative Unit ที่เป็นหน่วยน้ำหนัก เช่น KG / MT
                    if (!resultKg.HasValue)
                    {
                        foreach (var r in rows)
                        {
                            var wKg = WeightUnitToKg(NormUnit(r.AlternativeUnit));
                            if (wKg.HasValue && r.QuantityNumerator > 0 && r.QuantityDenominator > 0)
                            {
                                var basePerWeightUnit = r.QuantityNumerator!.Value / r.QuantityDenominator!.Value;
                                resultKg = basePerUnit.Value / basePerWeightUnit * wKg.Value;
                                break;
                            }
                        }
                    }

                    // 3) Net Weight ต่อ Base Unit จาก Ms_Product
                    if (!resultKg.HasValue && prd != null &&
                        decimal.TryParse(prd.NetWeight, System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out var nw) && nw > 0)
                    {
                        var wUnitKg = WeightUnitToKg(NormUnit(string.IsNullOrWhiteSpace(prd.WeightUnit) ? "KG" : prd.WeightUnit));
                        if (wUnitKg.HasValue)
                            resultKg = basePerUnit.Value * (double)nw * wUnitKg.Value;
                    }
                }

                if (resultKg is <= 0) resultKg = null;
                cache[cacheKey] = resultKg;
                return resultKg;
            };
        }

        private IQueryable<MGT_Sale> ApplySalesReportPermission(
     IQueryable<MGT_Sale> query,
     View_UserPermission permission)
        {
            var scope = ResolveScope(permission);
            var salesOrg = NormalizeKey(permission.SalesOrganizationCode);

            // ── กรอง SalesOrganization (ยกเว้น CrossCompany) ────────────────────
            if (scope != DataScopes.CrossCompany && !string.IsNullOrWhiteSpace(salesOrg))
                query = query.Where(x => x.SalesOrganization == salesOrg);

            return scope switch
            {
                // ✅ Admin — เห็นทุกอย่าง
                DataScopes.CrossCompany => query,

                // ✅ Manager — เห็นทั้ง Company (filter SalesOrg แล้วข้างบน)
                DataScopes.Company => query,

                // ✅ Leader/Division — เห็นแค่ BU ของตัวเอง
                DataScopes.Division => ApplyDivisionScopeForSale(query, permission),

                // ✅ User — เห็นแค่ของตัวเอง
                _ => ApplyOwnScopeForSale(query, permission)
            };
        }

        // ── Division scope สำหรับ MGT_Sale ──────────────────────────────────────
        private IQueryable<MGT_Sale> ApplyDivisionScopeForSale(
            IQueryable<MGT_Sale> query,
            View_UserPermission permission)
        {
            var salesOrg = NormalizeKey(permission.SalesOrganizationCode);
            var division = NormalizeKey(permission.Division);

            if (string.IsNullOrWhiteSpace(division))
                return query.Where(x => false);

            // MGT (1000) — filter ด้วย SalesGroup
            if (salesOrg == "1000")
            {
                return query.Where(x =>
                    x.SalesGroup != null &&
                    x.SalesGroup.Trim().ToUpper() == division);
            }

            // GLC (2000) — filter ด้วย SalesEmployeeBP ผ่าน View_UserPermissions
            if (salesOrg == "2000")
            {
                var allowedDivisions = GetGlcLeaderDivisions(division);

                var allowedEmployees = _context.View_UserPermissions
                    .AsNoTracking()
                    .Where(p =>
                        p.CompanyID == permission.CompanyID &&
                        p.FullName != null &&
                        p.Division != null &&
                        p.SalesOrganizationCode != null &&
                        p.SalesOrganizationCode.Trim().ToUpper() == salesOrg &&
                        allowedDivisions.Contains(p.Division.Trim().ToUpper()))
                    .Select(p => p.FullName!.Trim().ToUpper())
                    .Distinct();

                return query.Where(x =>
                    x.SalesEmployeeBP != null &&
                    allowedEmployees.Contains(x.SalesEmployeeBP.Trim().ToUpper()));
            }

            return query.Where(x => false);
        }

        // ── Own scope สำหรับ MGT_Sale ────────────────────────────────────────────
        private IQueryable<MGT_Sale> ApplyOwnScopeForSale(
            IQueryable<MGT_Sale> query,
            View_UserPermission permission)
        {
            var fullName = NormalizeKey(permission.FullName);
            var username = NormalizeKey(permission.Username);

            if (!string.IsNullOrWhiteSpace(fullName))
            {
                return query.Where(x =>
                    x.SalesEmployeeBP != null &&
                    x.SalesEmployeeBP.Trim().ToUpper() == fullName);
            }

            if (!string.IsNullOrWhiteSpace(username))
            {
                return query.Where(x =>
                    x.SalesEmployeeBP != null &&
                    x.SalesEmployeeBP.Trim().ToUpper() == username);
            }

            return query.Where(x => false);
        }                          

        // ═══════════════════════════════════════════════════════════════════════════
        // ★ (ชั่วคราว) ตัด ShpgNt ของ PO ที่ถูก cancel/Block ออกจากผล MD04 ★
        //   ZC_MMI101 บรรทัด 98-99 ตัด ShpgNt เฉพาะ PO ที่รับครบ แต่ไม่ได้ตัด PO ที่ถูกลบ
        //   → ระหว่างรอทีม SAP แก้ ให้ Dashboard เช็กสดกับ SAP API เอง
        //     (API_INBOUND_DELIVERY_SRV + API_PURCHASEORDER_PROCESS_SRV ยิงพร้อมกัน, cache 5 นาที)
        //   - แถว ShpgNt อ้างถึง Inbound Delivery → ดู PO item ที่ delivery item นั้นอ้างถึง
        //   - แถว ShpgNt อ้างถึงเลข PO ตรง ๆ   → ดู PO item ของ Material/Plant เดียวกัน
        //   ตัดทิ้งเมื่อ PO item ที่เกี่ยวข้อง "ทุกตัว" เป็น L หรือ S
        //   แล้วปรับ Available Qty ของแถวถัดไป (Plant เดียวกัน) ให้เหมือน MD04
        //   ถ้าเช็กไม่ได้ (ไม่มี config / SAP error / timeout) → แสดงตามเดิม หน้าจอไม่พัง
        //   ★ เมื่อทีม SAP แก้ ZC_MMI101 แล้ว ลบบรรทัดที่เรียก RemoveShpgNtOfCancelledPoAsync ออกได้เลย
        // ═══════════════════════════════════════════════════════════════════════════
        private static bool IsShpgNtRow(StockDetailDto row) =>
            !string.IsNullOrWhiteSpace(row.Element_Type) &&
            row.Element_Type.Trim().StartsWith("Shpg", StringComparison.OrdinalIgnoreCase);

        // เลขล้วนตัด 0 นำหน้า (SAP บางที่ส่ง "0180000111" บางที่ "180000111")
        private static string NormDoc(string? v)
        {
            var s = (v ?? "").Trim().ToUpperInvariant();
            return s.Length > 0 && s.All(char.IsDigit) ? s.TrimStart('0') : s;
        }

        private static string NormItem(string? v)
        {
            var s = (v ?? "").Trim();
            return int.TryParse(s, out var n) ? n.ToString() : s;
        }

        private static bool IsCancelledCode(string? code) => code == "L" || code == "S";

        /// <summary>แยกเลขเอกสารจาก Document_No / Ref_Doc เช่น "180000123/000010" → doc=180000123, item=10</summary>
        private static (List<string> Docs, string? ItemNo) ParseShpgNtRefs(StockDetailDto row)
        {
            var separators = new[] { '/', ' ', ',', ';' };
            var docs = new List<string>();
            string? itemNo = null;

            foreach (var (value, isDocumentNo) in new[] { (row.Document_No, true), (row.Ref_Doc, false) })
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                var parts = value.Split(separators, StringSplitOptions.RemoveEmptyEntries)
                                 .Select(p => p.Trim())
                                 .Where(p => p.Length > 0 && p.All(char.IsLetterOrDigit));

                foreach (var p in parts)
                {
                    // เลข item (ตัวเลข ≤ 6 หลัก) ไม่ใช่เลขเอกสาร
                    if (p.All(char.IsDigit) && p.Length <= 6)
                    {
                        if (isDocumentNo && itemNo == null) itemNo = NormItem(p);
                        continue;
                    }
                    docs.Add(NormDoc(p));
                }
            }
            return (docs.Distinct().ToList(), itemNo);
        }

        private async Task RemoveShpgNtOfCancelledPoAsync(List<StockDetailDto> details)
        {
            var shpgRows = details.Where(IsShpgNtRow).ToList();
            if (!shpgRows.Any()) return;

            if (!_sapService.IsShpgNtCheckConfigured)
            {
                Console.WriteLine("[WARN] ShpgNt check: ยังไม่ได้ตั้ง SapConfig:InboundDelivery / SapConfig:PurchaseOrder — แสดงตามเดิม");
                return;
            }

            try
            {
                var refs = shpgRows.ToDictionary(r => r, ParseShpgNtRefs);
                var allDocs = refs.Values.SelectMany(v => v.Docs).Distinct().ToList();
                if (!allDocs.Any()) return;

                var ct = HttpContext?.RequestAborted ?? CancellationToken.None;

                // 1) ยิงพร้อมกัน: เลขไหนเป็น Inbound Delivery (อ้างถึง PO item ไหน) + เลขไหนเป็น PO
                var inbTask = _sapService.GetInboundDeliveryItemRefsAsync(allDocs, ct);
                var poTask = _sapService.GetPurchaseOrderItemStatusAsync(allDocs, ct);
                await Task.WhenAll(inbTask, poTask);
                var inbItems = inbTask.Result;
                var poItems = poTask.Result;

                // 2) PO ที่ Inbound Delivery อ้างถึง แต่ยังไม่ได้สถานะ → ยิงเพิ่มเฉพาะที่ขาด
                var havePo = poItems.Select(p => NormDoc(p.PurchaseOrder)).ToHashSet();
                var missingPo = inbItems.Select(i => NormDoc(i.PurchaseOrder))
                    .Where(p => p.Length > 0 && !havePo.Contains(p))
                    .Distinct()
                    .ToList();
                if (missingPo.Any())
                    poItems.AddRange(await _sapService.GetPurchaseOrderItemStatusAsync(missingPo, ct));

                var poStatus = poItems
                    .GroupBy(p => $"{NormDoc(p.PurchaseOrder)}|{NormItem(p.PurchaseOrderItem)}")
                    .ToDictionary(g => g.Key, g => g.First());

                // 3) ตัดสินแต่ละแถว ShpgNt
                var toRemove = new HashSet<StockDetailDto>();
                foreach (var row in shpgRows)
                {
                    var (docs, itemNo) = refs[row];
                    var mat = NormDoc(row.Material_Code);

                    // a) อ้างถึง Inbound Delivery → PO item ที่ delivery item นั้นอ้างถึงต้องถูกลบ/Block ทั้งหมด
                    var dlvItems = inbItems
                        .Where(i => docs.Contains(NormDoc(i.DeliveryDocument)) &&
                                    !string.IsNullOrWhiteSpace(i.PurchaseOrder) &&
                                    (itemNo == null || NormItem(i.DeliveryDocumentItem) == itemNo) &&
                                    (mat.Length == 0 || NormDoc(i.Material) == mat))
                        .ToList();

                    bool cancelled;
                    if (dlvItems.Any())
                    {
                        cancelled = dlvItems.All(i =>
                            poStatus.TryGetValue($"{NormDoc(i.PurchaseOrder)}|{NormItem(i.PurchaseOrderItem)}", out var p) &&
                            IsCancelledCode(p.DeletionCode?.Trim()));
                    }
                    else
                    {
                        // b) อ้างถึงเลข PO ตรง ๆ → PO item ของ Material (และ Plant) เดียวกันต้องถูกลบ/Block ทั้งหมด
                        var related = poItems
                            .Where(p => docs.Contains(NormDoc(p.PurchaseOrder)) &&
                                        (mat.Length == 0 || NormDoc(p.Material) == mat) &&
                                        (string.IsNullOrWhiteSpace(p.Plant) || string.IsNullOrWhiteSpace(row.Plant) ||
                                         string.Equals(p.Plant.Trim(), row.Plant.Trim(), StringComparison.OrdinalIgnoreCase)))
                            .ToList();
                        cancelled = related.Any() && related.All(p => IsCancelledCode(p.DeletionCode?.Trim()));
                    }

                    if (cancelled) toRemove.Add(row);
                }

                if (!toRemove.Any()) return;

                // ปรับ Available Qty: แถวหลัง ShpgNt ที่ตัดทิ้ง (Plant เดียวกัน) ลดลงเท่ากับจำนวนที่ตัด
                var adjust = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in details)
                {
                    var plantKey = row.Plant?.Trim() ?? "";
                    if (toRemove.Contains(row))
                    {
                        adjust[plantKey] = adjust.GetValueOrDefault(plantKey) + row.Receipt_Reqmt_Qty;
                        continue;
                    }
                    if (adjust.TryGetValue(plantKey, out var a) && a != 0)
                        row.available_qty -= a;
                }

                details.RemoveAll(toRemove.Contains);

                foreach (var r in toRemove)
                    Console.WriteLine($"[ShpgNt] ตัดออก (PO cancel/Block): Doc={r.Document_No} Ref={r.Ref_Doc} " +
                                      $"Material={r.Material_Code} Plant={r.Plant} Qty={r.Receipt_Reqmt_Qty}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WARN] ShpgNt check ไม่สำเร็จ — แสดงตามเดิม: {ex.Message}");
            }
        }
    }
}
