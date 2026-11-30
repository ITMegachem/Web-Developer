using System;
using System.Collections.Generic;

namespace Mgt.Lit.Core.DTOs.SalesByTransaction
{
    // ─────────────────────────────────────────────────────────────────────────────
    // Sales by Transaction — 3 มุมมอง (Salesperson / Material / Customer)
    // แหล่งข้อมูล: dbo.MGT_Sale เท่านั้น (ข้อมูล MGT — ยังไม่รวม GLC_Sales)
    //   • Salesperson ณ วันที่ขาย = MGT_Sale.SalesEmployeeTX  (ใช้นับผลงาน)
    //   • ผู้รับผิดชอบปัจจุบัน      = MGT_Sale.SalesEmployeeBP  (ใช้กรอง/แสดงผู้ดูแลต่อ)
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// แถวดิบจาก dbo.MGT_Sale ที่อ่านผ่าน Database.SqlQueryRaw — ชื่อ property ต้องตรงกับ alias ใน SELECT
    /// (แยกจาก entity MGT_Sale ที่ Dashboard ทุกหน้าใช้ร่วมกัน เพื่อไม่กระทบหน้าอื่น)
    /// </summary>
    public class MgtSaleTxnRow
    {
        public string? BillingDocument { get; set; }
        public DateTime? BillingDocumentDate { get; set; }
        public string? SalesOrganization { get; set; }
        public string? SalesGroup { get; set; }
        public string? SoldToParty { get; set; }
        public string? SoldToName { get; set; }
        public string? Material { get; set; }
        public string? MaterialName { get; set; }
        public string? ProductGroup { get; set; }
        public string? SalesEmployeeTX { get; set; }
        public string? SalesEmployeeBP { get; set; }
        public decimal NetAmount { get; set; }
        public decimal CostAmount { get; set; }
        public decimal GrossProfit { get; set; }
        public decimal Quantity { get; set; }
        public string? Unit { get; set; }
    }

    public static class SbtDimensions
    {
        public const string Salesperson = "salesperson";
        public const string Material = "material";
        public const string Customer = "customer";

        /// <summary>ค่าพิเศษสำหรับกรอง "ไม่ระบุ" (ค่าว่าง/NULL)</summary>
        public const string NoneKey = "__NONE__";

        public static string? Normalize(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
        {
            Salesperson => Salesperson,
            Material => Material,
            Customer => Customer,
            _ => null
        };
    }

    public class SbtFilter
    {
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }
        public string? ProductGroup { get; set; }

        /// <summary>Salesperson ณ วันที่ขาย (SalesEmployeeTX)</summary>
        public string? SalespersonTx { get; set; }

        /// <summary>ผู้รับผิดชอบปัจจุบัน (SalesEmployeeBP)</summary>
        public string? CurrentOwner { get; set; }

        public string? Customer { get; set; }
        public string? Material { get; set; }
    }

    public class SbtSummaryRequest : SbtFilter
    {
        /// <summary>salesperson | material | customer</summary>
        public string? GroupBy { get; set; }
    }

    public class SbtTransactionsRequest : SbtFilter
    {
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 200;
    }

    public class SbtTotals
    {
        public decimal NetSales { get; set; }
        public decimal? CostOfSales { get; set; }
        public decimal? GrossProfit { get; set; }
        public decimal? GpPercent { get; set; }
        public decimal QuantityKg { get; set; }
        public int Transactions { get; set; }
        public int Customers { get; set; }
        public int Materials { get; set; }
        public int Salespersons { get; set; }

        /// <summary>จำนวนรายการที่ CostAmount = 0 (GP% ของรายการเหล่านี้อาจสูงเกินจริง)</summary>
        public int ZeroCostLines { get; set; }
    }

    public class SbtSummaryRow
    {
        /// <summary>คีย์สำหรับ drill down (SalesEmployeeTX / SoldToParty / Material) — ค่าว่างใช้ NoneKey</summary>
        public string Key { get; set; } = "";
        public string? Code { get; set; }
        public string? Name { get; set; }

        /// <summary>Product Group ของสินค้า (มุมมอง Material) หรือรายการกลุ่มสินค้าที่ขาย/ซื้อ</summary>
        public List<string> ProductGroups { get; set; } = new();

        /// <summary>ผู้รับผิดชอบปัจจุบันของลูกค้า (มุมมอง Customer) — จากรายการล่าสุดของลูกค้า</summary>
        public string? CurrentOwner { get; set; }

        public int Customers { get; set; }
        public int Materials { get; set; }
        public int Salespersons { get; set; }
        public int Transactions { get; set; }
        public decimal QuantityKg { get; set; }
        public decimal? AvgPricePerKg { get; set; }
        public decimal NetSales { get; set; }
        public decimal? CostOfSales { get; set; }
        public decimal? GrossProfit { get; set; }
        public decimal? GpPercent { get; set; }

        /// <summary>สัดส่วนยอดขาย (0-100) เทียบยอดรวมตามตัวกรองที่เลือก</summary>
        public decimal ContributionPercent { get; set; }

        public DateTime? LastBillingDate { get; set; }
    }

    public class SbtSummaryResponse
    {
        public string GroupBy { get; set; } = "";
        public List<SbtSummaryRow> Rows { get; set; } = new();
        public SbtTotals Totals { get; set; } = new();
        public bool CanViewCost { get; set; }
    }

    public class SbtTransactionRow
    {
        public string? BillingDocument { get; set; }
        public DateTime? BillingDocumentDate { get; set; }
        public string? SoldToParty { get; set; }
        public string? SoldToName { get; set; }
        public string? Material { get; set; }
        public string? MaterialName { get; set; }
        public string? ProductGroup { get; set; }
        public decimal Quantity { get; set; }
        public string? Unit { get; set; }
        public decimal? QuantityKg { get; set; }
        public decimal NetSales { get; set; }
        public decimal? CostOfSales { get; set; }
        public decimal? GrossProfit { get; set; }
        public decimal? GpPercent { get; set; }
        public string? SalespersonTx { get; set; }
        public string? CurrentOwner { get; set; }
    }

    public class SbtTransactionsResponse
    {
        public int TotalCount { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
        public List<SbtTransactionRow> Items { get; set; } = new();
        public SbtTotals Totals { get; set; } = new();
        public bool CanViewCost { get; set; }
    }

    public class SbtOptionsResponse
    {
        public List<string> Salespersons { get; set; } = new();
        public List<string> CurrentOwners { get; set; } = new();
        public List<string> ProductGroups { get; set; } = new();
    }
}
