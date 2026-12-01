using System.Security.Claims;

namespace Mgt.Lit.WebFront.Auth
{
    public static class PermissionHelper
    {
        private static bool IsAdmin(ClaimsPrincipal? user) =>
            string.Equals(
                user?.FindFirst(ClaimTypes.Role)?.Value,
                "admin",
                StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// UserRole = Admin (เช็กทั้ง ClaimTypes.Role, "userRole" และ "role" — บาง token ไม่ map claim "role" ให้)
        /// ใช้ร่วมกับ Department = IT ใน CanViewSalesByTransaction
        /// </summary>
        public static bool IsAdminRole(ClaimsPrincipal? user)
        {
            var role = user?.FindFirst(ClaimTypes.Role)?.Value
                ?? user?.FindFirst("userRole")?.Value
                ?? user?.FindFirst("role")?.Value;
            return string.Equals(role?.Trim(), "admin", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sales by Transaction — ช่วงแรกเปิดให้เฉพาะฝ่าย IT: ต้องเป็น UserRole = Admin และ Department = IT
        /// (Department อ่านจาก claim "Department" ใน JWT หรือ View_UserPermission.Department ถ้าส่งมา)
        /// ต้องตรงกับ SalesByTransactionController.IsAdminUser ฝั่ง WebApi
        /// </summary>
        public static bool CanViewSalesByTransaction(ClaimsPrincipal? user,
            string? permUserRole = null, string? permRoleKey = null, string? permDepartment = null)
        {
            static bool Is(string? v, string expected) => string.Equals(v?.Trim(), expected, StringComparison.OrdinalIgnoreCase);

            var admin = IsAdminRole(user) || Is(permUserRole, "admin") || Is(permRoleKey, "admin");
            var it = Is(permDepartment, "IT")
                     || Is(user?.FindFirst("Department")?.Value, "IT")
                     || Is(user?.FindFirst("department")?.Value, "IT");
            return admin && it;
        }

        public static bool HasPageAccess(ClaimsPrincipal? user, int pageNumber)
        {
            if (IsAdmin(user))
                return true;

            var claimType = pageNumber switch
            {
                1 => "Page1Access",
                2 => "Page2Access",
                3 => "Page3Access",
                4 => "Page4Access",
                _ => string.Empty
            };

            return HasBooleanClaim(user, claimType);
        }

        public static bool CanAccessRoute(ClaimsPrincipal? user, string? relativePath)
        {
            var path = NormalizePath(relativePath);

            // Sales by Transaction: Admin + Department = IT เท่านั้น — เช็กก่อน shortcut ของ Admin
            // (Admin ฝ่ายอื่นต้องเข้าไม่ได้)
            if (path == "sales-by-transaction" || path.StartsWith("sales-by-transaction/") || path.StartsWith("nof-report/"))
                return CanViewSalesByTransaction(user);

            if (IsAdmin(user))
                return true;

            if (path == "admin" || path.StartsWith("admin/"))
                return false;   // /admin/* = admin only

            return path switch
            {
                "sales-orders" => HasPageAccess(user, 1),
                "warehouse-stock-material" => HasPageAccess(user, 2),
                "warehouse-stock-movement" => HasPageAccess(user, 3),
                "nof-report" => HasPageAccess(user, 4),
                "dashboard" => true,
                "main" => true,
                "profile" => true,
                "unauthorized" => true,
                "" => true,
                _ => true
            };
        }

        public static bool HasBooleanClaim(ClaimsPrincipal? user, string claimType)
        {
            if (string.IsNullOrWhiteSpace(claimType))
                return false;

            var value = user?.FindFirst(claimType)?.Value;

            if (string.IsNullOrWhiteSpace(value))
                return false;

            if (bool.TryParse(value, out var result))
                return result;

            return value == "1" ||
                   value.Equals("y", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizePath(string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return string.Empty;

            var path = relativePath.Trim().Trim('/');

            var queryIndex = path.IndexOf('?');
            if (queryIndex >= 0)
                path = path[..queryIndex];

            return path.ToLowerInvariant();
        }
    }
}