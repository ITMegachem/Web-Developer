// AuthTokenHandler.cs
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Mgt.Lit.WebFront.Auth;

public class AuthTokenHandler : DelegatingHandler
{
    private readonly AuthState _auth;
    private readonly ProtectedLocalStorage _storage;   // ★ login เก็บใน local storage ที่เดียว (ดู AuthState)
    private readonly IHttpClientFactory _factory;

    // ✅ ลบ _httpContextAccessor ออกแล้ว ไม่ต้องใช้อีก
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private Task<bool>? _refreshTask;

    public AuthTokenHandler(
        AuthState auth,
        ProtectedLocalStorage storage,
        IHttpClientFactory factory)
    // ✅ ลบ IHttpContextAccessor httpContextAccessor ออก
    {
        _auth = auth;
        _storage = storage;
        _factory = factory;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // ★ buffer body ไว้ก่อนส่ง — หลัง SendAsync ครั้งแรก HttpClient จะ dispose content ทิ้ง
        //   ถ้าไปอ่านซ้ำตอน retry จะได้ ObjectDisposedException (Cannot access a closed Stream)
        byte[]? bodyBytes = null;
        List<KeyValuePair<string, IEnumerable<string>>>? contentHeaders = null;
        if (request.Content != null)
        {
            bodyBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            contentHeaders = request.Content.Headers
                .Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, h.Value.ToList()))
                .ToList();
        }

        AttachToken(request, _auth.Token);

        var response = await base.SendAsync(request, cancellationToken);

        // ★ 401 จาก endpoint ของ auth = credential ผิด ไม่ใช่ token หมดอายุ → ห้าม refresh/retry
        //   ไม่งั้น "รหัสผ่านผิด" จะถูกเข้าใจผิดว่า token หมดอายุ แล้วยิง login ซ้ำ
        if (response.StatusCode != HttpStatusCode.Unauthorized || IsAuthEndpoint(request))
            return response;

        Console.WriteLine("[AuthTokenHandler] Got 401 → Starting refresh...");

        var refreshed = await RefreshWithQueueAsync(cancellationToken);

        if (!refreshed)
            return response;

        Console.WriteLine("[AuthTokenHandler] Retrying request with new token...");
        using var retryRequest = CloneRequest(request, bodyBytes, contentHeaders);
        AttachToken(retryRequest, _auth.Token);

        return await base.SendAsync(retryRequest, cancellationToken);
    }

    /// <summary>
    /// endpoint ที่ตอบ 401 เพราะ "ข้อมูลที่กรอกผิด" ไม่ใช่ "token หมดอายุ"
    /// — ต้องปล่อย response กลับไปตรง ๆ ให้ชั้นบนอ่าน body เอง
    /// </summary>
    private static bool IsAuthEndpoint(HttpRequestMessage request)
    {
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        return path.EndsWith("/member/login", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/member/refresh-explicit", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/member/microsoft-callback", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/member/microsoft-login-url", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/member/logout", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> RefreshWithQueueAsync(CancellationToken cancellationToken)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_refreshTask != null && !_refreshTask.IsCompleted)
                return await _refreshTask;

            _refreshTask = DoRefreshAsync(cancellationToken);
            return await _refreshTask;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<bool> DoRefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            var rtResult = await _storage.GetAsync<string>("refreshToken");
            var refreshToken = rtResult.Success ? rtResult.Value : null;

            Console.WriteLine($"[REFRESH] Token in storage: " +
                $"{(!string.IsNullOrWhiteSpace(refreshToken) ? "FOUND" : "NOT FOUND")}");

            if (string.IsNullOrWhiteSpace(refreshToken))
                return false;

            var client = _factory.CreateClient("RefreshClient");
            var response = await client.PostAsJsonAsync(
                "api/member/refresh-explicit",
                new { RefreshToken = refreshToken },
                cancellationToken);

            Console.WriteLine($"[REFRESH] Status: {response.StatusCode}");

            if (!response.IsSuccessStatusCode)
                return false;

            var result = await response.Content
                .ReadFromJsonAsync<RefreshResponse>(cancellationToken: cancellationToken);

            if (string.IsNullOrWhiteSpace(result?.Token))
                return false;

            _auth.Token = result.Token;
            await _storage.SetAsync("authToken", result.Token);

            Console.WriteLine("[REFRESH] Success — new token saved");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[REFRESH ERROR] {ex.Message}");
            return false;
        }
        finally
        {
            _refreshTask = null;
        }
    }

    private static void AttachToken(HttpRequestMessage request, string? token)
    {
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
    }

    private static HttpRequestMessage CloneRequest(
        HttpRequestMessage original,
        byte[]? bodyBytes,
        List<KeyValuePair<string, IEnumerable<string>>>? contentHeaders)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri);

        foreach (var header in original.Headers)
        {
            if (header.Key == "Authorization") continue;
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (bodyBytes != null)
        {
            clone.Content = new ByteArrayContent(bodyBytes);

            if (contentHeaders != null)
            {
                foreach (var h in contentHeaders)
                    clone.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
        }

        return clone;
    }

    private sealed class RefreshResponse
    {
        public string? Token { get; set; }
    }
}
