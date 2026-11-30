using Mgt.Lit.Core.DTOs.SalesByTransaction;
using Mgt.Lit.WebFront.Auth;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Mgt.Lit.WebFront.Services
{
    public interface ISalesByTransactionService
    {
        Task<SbtSummaryResponse> GetSummaryAsync(SbtSummaryRequest request, CancellationToken ct = default);
        Task<SbtTransactionsResponse> GetTransactionsAsync(SbtTransactionsRequest request, CancellationToken ct = default);
        Task<SbtOptionsResponse> GetOptionsAsync(CancellationToken ct = default);
    }

    /// <summary>เรียก API Sales by Transaction (sub tab ต่อจาก Sales Report) — แบบเดียวกับ NofReportService</summary>
    public sealed class SalesByTransactionService : ISalesByTransactionService
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        private readonly HttpClient _http;
        private readonly AuthState _auth;

        public SalesByTransactionService(HttpClient http, AuthState auth)
        {
            _http = http;
            _auth = auth;
        }

        public async Task<SbtSummaryResponse> GetSummaryAsync(SbtSummaryRequest request, CancellationToken ct = default)
        {
            using var msg = CreateRequest(HttpMethod.Post, "api/SalesByTransaction/summary", request);
            using var response = await _http.SendAsync(msg, ct);
            return await ReadAsync<SbtSummaryResponse>(response, ct) ?? new SbtSummaryResponse();
        }

        public async Task<SbtTransactionsResponse> GetTransactionsAsync(SbtTransactionsRequest request, CancellationToken ct = default)
        {
            using var msg = CreateRequest(HttpMethod.Post, "api/SalesByTransaction/transactions", request);
            using var response = await _http.SendAsync(msg, ct);
            return await ReadAsync<SbtTransactionsResponse>(response, ct) ?? new SbtTransactionsResponse();
        }

        public async Task<SbtOptionsResponse> GetOptionsAsync(CancellationToken ct = default)
        {
            using var msg = CreateRequest<object?>(HttpMethod.Get, "api/SalesByTransaction/options", null);
            using var response = await _http.SendAsync(msg, ct);
            return await ReadAsync<SbtOptionsResponse>(response, ct) ?? new SbtOptionsResponse();
        }

        private HttpRequestMessage CreateRequest<T>(HttpMethod method, string url, T? body)
        {
            if (string.IsNullOrWhiteSpace(_auth.Token))
                throw new UnauthorizedAccessException("Token is missing");

            var request = new HttpRequestMessage(method, url);
            if (body is not null)
                request.Content = JsonContent.Create(body);

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _auth.Token);
            request.Headers.TryAddWithoutValidation("X-Menu", "Sales");
            request.Headers.TryAddWithoutValidation("X-Page", "Sales by Transaction");
            return request;
        }

        private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new UnauthorizedAccessException();

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        }
    }
}
