# Change Log — งานที่ Claude แก้ (MGT - DASHBOARDS)

บันทึกทุกครั้งที่แก้โค้ด: วันที่ · หน้า/ฟีเจอร์ · ไฟล์ · แก้อะไร · เหตุผล
ไม่เข้าถึง Database / SAP โดยตรง — ข้อมูลที่ใช้ตัดสินใจมาจากผล query ที่ผู้ใช้รันเอง

---

## 2026-12-01 (2) — Sales by Transaction: ช่วงแรกเปิดให้เฉพาะฝ่าย IT

- **เงื่อนไขใหม่:** ต้องเป็น UserRole = Admin **และ** Department = IT (ไม่สนตัวพิมพ์เล็ก/ใหญ่) — Admin ฝ่ายอื่นมองไม่เห็นและเข้าไม่ได้
- **ไฟล์:**
  - `Mgt.Lit.WebFront/Auth/PermissionHelper.cs` → เพิ่ม `CanViewSalesByTransaction`; `CanAccessRoute` เช็ก `sales-by-transaction*` / `nof-report/*` ก่อน shortcut ของ Admin
  - `Mgt.Lit.WebFront/Components/Layout/MainLay/SideMenu.razor` → `CanSalesByTransaction` ใช้ `CanViewSalesByTransaction` (ซ่อนเมนู)
  - `Mgt.Lit.WebApi/Controllers/SalesOrder/SalesByTransactionController.cs` → `IsAdminUser` เพิ่มเงื่อนไข Department = IT (API summary / transactions / options ตอบ 403 ถ้าไม่ใช่ IT)
- **Department อ่านจาก:** `View_UserPermission.Department` และ claim `Department` ใน JWT (มาจาก `MsUser.Department`)
- **ข้อสังเกต:** ค่า Department ใน DB ต้องเป็น `IT` ตรงตัว ถ้าเป็นชื่ออื่น (เช่น "Information Technology") ต้องแก้ค่าที่เทียบในทั้ง 2 ไฟล์

---

## 2026-12-01 — ย้าย Sales by Transaction ไปเป็นเมนูใน Sidebar

### 1. เมนูใหม่ "Sales by Transaction" ใน Sidebar
- **ไฟล์:** `Mgt.Lit.WebFront/Components/Layout/MainLay/SideMenu.razor`
- **แก้:** เพิ่มเมนู "Sales by Transaction" ต่อจาก "Sales Report" ในกลุ่ม Management (ทั้งแบบเมนูกาง และ flyout ตอนย่อ Sidebar)
- **สิทธิ์:** `CanSalesByTransaction` = UserRole Admin เท่านั้น (เช็กแบบเดียวกับแท็บเดิม: ClaimTypes.Role / userRole / role + Permission.UserRole / RoleKey)

### 2. หน้า Sales by Transaction ใช้ URL ใหม่ + แท็บของตัวเอง
- **ไฟล์:**
  - `Mgt.Lit.WebFront/Components/Pages/SalesByTransaction.razor`
  - `Mgt.Lit.WebFront/Components/Pages/SbtTabs.razor` (ใหม่)
- **แก้:**
  - Route ใหม่ `/sales-by-transaction` และ `/sales-by-transaction/{salesperson|material|customer}` (ไม่ระบุมุมมอง → ไป By Salesperson)
  - หัวหน้าเปลี่ยนจาก "Sales Report" เป็น "Sales by Transaction"
  - แท็บบนหน้าเหลือ 3 แท็บ: By Salesperson | By Material | By Customer (ไม่มีแท็บ Sales Report แล้ว)
  - URL เดิม `/nof-report/{View}` ยังเปิดได้ แต่จะ redirect ไป URL ใหม่ (กัน bookmark เดิมเสีย)

### 3. หน้า Sales Report ไม่มีแถบแท็บแล้ว
- **ไฟล์:** `Mgt.Lit.WebFront/Components/Pages/NofReport.razor`
- **แก้:** ลบ `<SalesReportTabs />` ออกจากหัวหน้า → ทุกคน (รวม Admin) เห็นหน้า Sales Report แบบเดิม

### 4. สิทธิ์ route
- **ไฟล์:** `Mgt.Lit.WebFront/Auth/PermissionHelper.cs` → `CanAccessRoute`
- **แก้:** `sales-by-transaction` และ `sales-by-transaction/*` = Admin เท่านั้น (คง `nof-report/*` = Admin ไว้สำหรับ URL เดิมที่ redirect)

### ที่ยังค้าง / ข้อสังเกต
- `Mgt.Lit.WebFront/Components/Pages/SalesReportTabs.razor` ไม่ถูกใช้แล้ว — ลบไฟล์ทิ้งได้ (Claude ลบไฟล์ในเครื่องเองไม่ได้)

---

## 2026-11-30 — Sales Report (`/nof-report`)

### 1. ใช้ข้อมูล MGT อย่างเดียว
- **ไฟล์:** `Mgt.Lit.WebApi/Controllers/SalesOrder/SalesOrderController.cs` → `GetNofReport`, `GetProductGroupLookup`
- **แก้:** เปลี่ยนแหล่งข้อมูลจาก `View_MGT_GLC_ALL_Sales` (MGT + GLC) เป็น `MGT_Sale`
- **สิทธิ์:** ใช้ `ApplySalesReportPermission` แบบเดียวกับ Comprehensive Report

### 2. แปลงหน่วยเป็น KG จากข้อมูลจริง (ไม่ประมาณ)
- **ไฟล์:** `SalesOrderController.cs` → `BuildKgPerUnitResolverAsync` (ใหม่)
- **ลำดับการแปลง:**
  1. Unit เป็นหน่วยน้ำหนัก (KG / G / TO / LB)
  2. `Ms_ProductUnitsOfMeasure`: Unit → Base Unit แล้ว Base Unit เป็นหน่วยน้ำหนัก หรือมี Alternative Unit เป็น KG/MT
  3. `Ms_Product.NetWeight` × จำนวน Base Unit (เฉพาะเมื่อรู้อัตราแปลง)
- **แปลงไม่ได้:** ไม่นับในยอด KG และแสดงคำเตือนสีส้มใต้ตาราง
- **เลิกใช้:**
  - เดิมหน้าเว็บใช้ `QuantityKG ?? Quantity` ทำให้จำนวนดิบ (ถุง/ถัง) ปนในยอด KG
  - วิธีชั่วคราวที่ใช้ GrossWeight หรือเดาว่าหน่วยขาย = หน่วยฐาน ถูกถอดออกแล้ว เพราะเป็นค่าประมาณ

### 3. จับคู่รหัสหน่วย ISO ↔ SAP
- **ปัญหา:** `MGT_Sale.Unit` = `BG` แต่ `Ms_ProductUnitsOfMeasure` = `BAG` (ยืนยันจากผล query) ทำให้สินค้าถุงทั้งหมดแปลงไม่ได้และขึ้น "-"
- **แก้:** `unitAliases` ใน `BuildKgPerUnitResolverAsync` → `BG ↔ BAG`, `ACT ↔ AU` (เพิ่มเฉพาะคู่ที่ยืนยันแล้ว)
- **หมายเหตุ:** Comprehensive Report ยังมีปัญหา BG/BAG เดิมอยู่ (Price/KG ว่าง) — ยังไม่ได้แก้

### 4. `Ms_Product.BaseUnit`
- **ไฟล์:** `Mgt.Lit.Core/Entities/Ms_Product.cs`
- **แก้:** เพิ่ม property `BaseUnit` (คอลัมน์มีอยู่แล้ว ซิงก์โดย MGT_INTERFACE_DW)
- **ใช้ทำอะไร:** ตรวจหน่วยฐานเมื่อสินค้าไม่มีแถวใน `Ms_ProductUnitsOfMeasure`

### 5. รหัสลูกค้าเดียวกัน = แถวเดียว (ชื่อจากบิลล่าสุด)
- **ไฟล์:** `SalesOrderController.cs` → `GetNofReport` (Step 2.5)
- **แก้:** `SoldToName` = ชื่อจากบิลล่าสุดของ `SoldToParty` นั้น (แบบเดียวกับ Comprehensive Report)
- **ผล:** ลูกค้าที่เปลี่ยนชื่อหรือสะกดต่างกันแต่รหัสเดียวกัน จะรวมเป็นแถวเดียวทั้งบนหน้าจอและใน Excel

### 6. หน้าเว็บ
- **ไฟล์:**
  - `Mgt.Lit.WebFront/Services/NofReport.cs` → ใช้ `QuantityKG` อย่างเดียว และเก็บรายชื่อสินค้าที่แปลงไม่ได้ (`UnconvertedMaterials`)
  - `Mgt.Lit.WebFront/Models/SalesOrder/SalesOrder.cs` → `PagedResult.UnconvertedMaterials`
  - `Mgt.Lit.WebFront/Components/Pages/NofReport.razor` → คำเตือนสีส้มใต้ตาราง

### 7. Excel / ตารางบนจอ: รวมแถวด้วยรหัส ไม่ใช้ชื่อ
- **ไฟล์:**
  - `Mgt.Lit.WebFront/Components/Pages/NofReport.razor` → `GetAllForExport` (รวมแถวข้ามหน้าก่อนเขียน Excel)
  - `Mgt.Lit.WebFront/Services/NofReport.cs` → group ต่อหน้า
- **แก้:** key การรวมแถวเปลี่ยนจาก `Material + MaterialName + SoldToParty + SoldToName` เป็น `Material + SoldToParty`
- **เหตุผล:**
  - เดิมใช้ View_MGT_GLC_ALL_Sales ซึ่งชื่อลูกค้า (`Soldto-name`) น่าจะคงที่ต่อรหัส จึงรวมแถวได้
  - พอเปลี่ยนเป็น `MGT_Sale.SoldtoName` ที่เป็นชื่อตามบิล ชื่อต่างกันทำให้ Excel แยกแถว
  - ตอนนี้รวมด้วยรหัสอย่างเดียว และใช้ชื่อจากบิลล่าสุด (ข้อ 5)

### ที่ยังค้าง / ข้อสังเกต
- โปรแกรมซิงก์ไม่ได้บันทึก `Ms_Product.WeightUnit` → โค้ดถือว่า NetWeight เป็น KG (กระทบเฉพาะสินค้าที่ไม่มี KG/MT ในตาราง UoM)
- ถ้าสินค้ารหัสเดียวกันมีน้ำหนักต่อถุงไม่เท่ากัน ต้องใช้น้ำหนักจากบิล (`ItemNetWeight`) ซึ่งต้องแก้โปรแกรมซิงก์ก่อน
