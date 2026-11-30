using Mgt.Lit.WebFront.Auth;
using Mgt.Lit.WebFront.Models.SalesOrder;
using Mgt.Lit.WebFront.Services;
using Mgt.Lit.WebFront.Services.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Mgt.Lit.WebFront.Pages.NofReport;

public sealed class NofReportService : INofReportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly AuthState _auth;

    public NofReportService(HttpClient http, AuthState auth)
    {
        _http = http;
        _auth = auth;
    }

    public async Task<PagedResult<NofReportRowDto>> GetNofReportAsync(
        NofReportFilter filter,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateAuthorizedPost(
            "api/MGT_SalesOrder/nofreport",
            new NofReportSearchRequest
            {
                productGroup = filter.ProductGroup,
                DateFrom = filter.DateFrom,
                DateTo = filter.DateTo,
                Page = filter.Page,
                PageSize = filter.PageSize
            });

        using var response = await _http.SendAsync(request, cancellationToken);

        var apiResult = await ReadResponseAsync<NofApiPagedResponse>(response, cancellationToken)
                        ?? new NofApiPagedResponse();

        // วัสดุที่แปลงเป็น KG ไม่ได้ (ไม่มีข้อมูลน้ำหนัก/หน่วย) — ไม่นำมารวมในยอด KG และแจ้งเตือนบนหน้าจอ
        var unconverted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // จัด group items → MonthlyQty dict
        // ✅ 1 แถว = รหัสสินค้า + รหัสลูกค้า (ชื่อต่างกันในบิลแต่รหัสเดียวกัน → รวมเป็นแถวเดียว)
        var rows = apiResult.Items?
            .GroupBy(x => new
            {
                Material = (x.Material ?? "").Trim().ToUpperInvariant(),
                SoldToParty = (x.SoldToParty ?? "").Trim().ToUpperInvariant()
            })
            .Select(g =>
            {
                var monthlyQty = new Dictionary<string, decimal>();

                foreach (var item in g)
                {
                    if (item.BillingDocumentDate.HasValue)
                    {
                        // ✅ ใช้ QuantityKG เท่านั้น — แปลงไม่ได้ไม่เอาจำนวนหน่วยเดิม (PC/DR ฯลฯ) มารวมเป็น KG
                        if (!item.QuantityKG.HasValue)
                        {
                            if ((item.Quantity ?? 0) != 0)
                                unconverted.Add(string.IsNullOrWhiteSpace(item.Material) ? "(no material)" : item.Material.Trim());
                            continue;
                        }

                        var key = item.BillingDocumentDate.Value.ToString("yyyy/MM");
                        monthlyQty.TryGetValue(key, out var existing);
                        monthlyQty[key] = existing + item.QuantityKG.Value;
                    }
                }

                var first = g.First();
                return new NofReportRowDto
                {
                    Material = first.Material,
                    MaterialName = g.Select(x => x.MaterialName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? first.MaterialName,
                    SoldToParty = first.SoldToParty,
                    SoldToName = g.Select(x => x.SoldToName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? first.SoldToName,
                    MonthlyQty = monthlyQty
                };
            })
            .ToList() ?? new List<NofReportRowDto>();

        return new PagedResult<NofReportRowDto>
        {
            Items = rows,
            TotalItems = apiResult.TotalCount,
            AvailableMonths = apiResult.AvailableMonths ?? new(),
            UnconvertedMaterials = unconverted.OrderBy(m => m).ToList()
        };
    }

    public async Task<List<ProductGroupLookup>> SearchProductGroupAsync(string keyword)
    {
        await _auth.InitializeAsync();
        if (string.IsNullOrWhiteSpace(_auth.Token))
            throw new UnauthorizedAccessException();

        _http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _auth.Token);

        var url = $"api/MGT_SalesOrder/ProductGroupLookup?keyword={Uri.EscapeDataString(keyword)}";
        var response = await _http.GetAsync(url);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException();

        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<List<ProductGroupLookup>>(json, JsonOptions)
               ?? new List<ProductGroupLookup>();
    }

    // ── Private Helpers ───────────────────────────────────────────────────────

    private HttpRequestMessage CreateAuthorizedPost<TRequest>(string url, TRequest body)
    {
        EnsureAuthenticated();

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body)
        };

        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _auth.Token);
        request.Headers.TryAddWithoutValidation("X-Menu", "Sales");
        request.Headers.TryAddWithoutValidation("X-Page", "NOF Report");

        return request;
    }

    private void EnsureAuthenticated()
    {
        if (string.IsNullOrWhiteSpace(_auth.Token))
            throw new UnauthorizedAccessException("Token is missing");
    }

    private static async Task<T?> ReadResponseAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken = default)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException();

        response.EnsureSuccessStatusCode();

        if (response.Content is null)
            return default;

        return await response.Content
            .ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
    }

    // ── Inner Request/Response Models ─────────────────────────────────────────
    private sealed class MaterialLookupApiItem
    {
        [JsonPropertyName("code")]
        public string? Code { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }
    private sealed class NofReportSearchRequest
    {
        [JsonPropertyName("material")]
        public string? Material { get; set; }

        [JsonPropertyName("dateFrom")]
        public DateTime? DateFrom { get; set; }

        [JsonPropertyName("dateTo")]
        public DateTime? DateTo { get; set; }

        [JsonPropertyName("page")]
        public int Page { get; set; }

        [JsonPropertyName("pageSize")]
        public int PageSize { get; set; }

        [JsonPropertyName("productGroup")]
        public string? productGroup { get; set; }
    }

    private sealed class NofApiPagedResponse
    {
        [JsonPropertyName("totalCount")]
        public int TotalCount { get; set; }

        [JsonPropertyName("availableMonths")]  // ✅ เพิ่ม
        public List<string>? AvailableMonths { get; set; }

        [JsonPropertyName("items")]
        public List<NofApiItem>? Items { get; set; }
    }

    private sealed class NofApiItem
    {
        [JsonPropertyName("billingDocument")]
        public string? BillingDocument { get; set; }

        [JsonPropertyName("billingDocumentDate")]
        public DateTime? BillingDocumentDate { get; set; }

        [JsonPropertyName("material")]
        public string? Material { get; set; }

        [JsonPropertyName("materialName")]
        public string? MaterialName { get; set; }

        [JsonPropertyName("soldToParty")]
        public string? SoldToParty { get; set; }

        [JsonPropertyName("soldToName")]
        public string? SoldToName { get; set; }

        [JsonPropertyName("quantity")]
        public decimal? Quantity { get; set; }

        [JsonPropertyName("unit")]
        public string? Unit { get; set; }
        [JsonPropertyName("quantityKG")]   // ✅ เพิ่ม
        public decimal? QuantityKG { get; set; }
    }
}