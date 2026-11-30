using System;
using System.Collections.Generic;

namespace Mgt.Lit.Core.DTOs.Md04
{
    // ─────────────────────────────────────────────────────────────────────────────
    // MD04 — Popup รายละเอียดเอกสารจากคอลัมน์ MRP Element Data
    //   CusOrd → Sales Order  (SAP API_SALES_ORDER_SRV: A_SalesOrder + to_Item/to_ScheduleLine + to_Partner)
    //   POitem → Purchase Order (SAP API_PURCHASEORDER_PROCESS_SRV: A_PurchaseOrder + to_PurchaseOrderItem/to_ScheduleLine)
    // ─────────────────────────────────────────────────────────────────────────────

    public class Md04DocumentRequest
    {
        /// <summary>เลขเอกสาร (SO หรือ PO) ไม่รวม item</summary>
        public string? Document { get; set; }
    }

    public class SalesOrderDetailDto
    {
        public string SalesOrder { get; set; } = "";
        public string? SalesOrderType { get; set; }
        public DateTime? SalesOrderDate { get; set; }
        public string? SalesOrganization { get; set; }
        public string? SalesGroup { get; set; }

        /// <summary>null เมื่อผู้ใช้ไม่มีสิทธิ์เห็นลูกค้ารายนี้ (กติกาเดียวกับหน้า MD04)</summary>
        public string? SoldToParty { get; set; }
        public string? SoldToName { get; set; }
        public bool CustomerHidden { get; set; }

        public string? CustomerPurchaseOrder { get; set; }
        public string? SalesEmployeeCode { get; set; }
        public string? SalesEmployeeName { get; set; }
        public DateTime? RequestedDeliveryDate { get; set; }
        public string? OverallStatus { get; set; }
        public string? DeliveryStatus { get; set; }
        public string? RejectionStatus { get; set; }
        public string? PaymentTerms { get; set; }
        public string? Incoterms { get; set; }
        public string? CreatedBy { get; set; }

        /// <summary>null เมื่อไม่มีสิทธิ์ CanViewCost</summary>
        public decimal? TotalNetAmount { get; set; }
        public string? Currency { get; set; }
        public bool CanViewCost { get; set; }

        public List<SalesOrderItemDetailDto> Items { get; set; } = new();
    }

    public class SalesOrderItemDetailDto
    {
        public string Item { get; set; } = "";
        public string? Material { get; set; }
        public string? Description { get; set; }
        public decimal? OrderQuantity { get; set; }
        public decimal? ConfirmedQuantity { get; set; }
        public string? Unit { get; set; }
        public DateTime? RequestedDeliveryDate { get; set; }
        public DateTime? ConfirmedDeliveryDate { get; set; }
        public string? Plant { get; set; }
        public string? DeliveryStatus { get; set; }
        public string? RejectionReason { get; set; }
        public decimal? NetAmount { get; set; }
        public string? Currency { get; set; }
    }

    public class PurchaseOrderDetailDto
    {
        public string PurchaseOrder { get; set; } = "";
        public string? PurchaseOrderType { get; set; }
        public DateTime? PurchaseOrderDate { get; set; }

        /// <summary>null เมื่อไม่มีสิทธิ์ CanViewVendor</summary>
        public string? Supplier { get; set; }
        public bool SupplierHidden { get; set; }

        public string? PurchasingOrganization { get; set; }
        public string? PurchasingGroup { get; set; }
        public string? PaymentTerms { get; set; }
        public string? Incoterms { get; set; }
        public string? CreatedBy { get; set; }

        /// <summary>null เมื่อไม่มีสิทธิ์ CanViewCost</summary>
        public decimal? TotalNetAmount { get; set; }
        public string? Currency { get; set; }
        public bool CanViewCost { get; set; }

        public List<PurchaseOrderItemDetailDto> Items { get; set; } = new();
    }

    public class PurchaseOrderItemDetailDto
    {
        public string Item { get; set; } = "";
        public string? Material { get; set; }
        public string? Description { get; set; }
        public decimal? OrderQuantity { get; set; }
        public string? Unit { get; set; }
        public DateTime? DeliveryDate { get; set; }
        public string? Plant { get; set; }
        public string? StorageLocation { get; set; }

        /// <summary>ราคาต่อ PriceQuantity × PriceUnit เช่น 120.00 / 1 KG — null เมื่อไม่มีสิทธิ์ CanViewCost</summary>
        public decimal? NetPrice { get; set; }
        public decimal? PriceQuantity { get; set; }
        public string? PriceUnit { get; set; }
        public decimal? NetAmount { get; set; }

        /// <summary>Open / Delivered / Deleted / Blocked</summary>
        public string? Status { get; set; }
    }
}
