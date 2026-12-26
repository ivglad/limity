using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Limity.Models;

namespace Limity.Services;

public sealed class ConnectionInfo
{
    public string Id { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Plan { get; set; }
    public DateTimeOffset? TokenExpiresAt { get; set; }
    public string? TestStatus { get; set; }
    public bool IsActive { get; set; } = true;
    public int Priority { get; set; }
    public string DisplayName => string.IsNullOrWhiteSpace(Email) ? Name : Email;
}

public sealed class OmniRouteAuthException : Exception
{
    public string? HaveScope { get; }
    public string? RequiredScope { get; }
    public bool IsScopeInsufficient => !string.IsNullOrEmpty(RequiredScope);

    public OmniRouteAuthException(string message) : base(message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            message,
            @"scope\s+'([^']+)'\s+is insufficient;\s+'([^']+)'\s+required",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success)
        {
            HaveScope = match.Groups[1].Value;
            RequiredScope = match.Groups[2].Value;
        }
    }
}

public sealed class OmniRouteException : Exception
{
    public HttpStatusCode? StatusCode { get; }
    public OmniRouteException(string message, HttpStatusCode? code = null, Exception? inner = null) : base(message, inner)
    {
        StatusCode = code;
    }
}

public sealed class OmniRouteClient : IDisposable
{
    private readonly HttpClient _http;
    private string _baseUrl = "http://localhost:20128";
    private string? _token;

    public OmniRouteClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
    }

    public void Configure(string baseUrl, string? token)
    {
        _baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
    }

    private HttpRequestMessage Build(HttpMethod method, string path, string? jsonBody = null)
    {
        if (string.IsNullOrWhiteSpace(_baseUrl))
            throw new OmniRouteException("Server URL is empty");
        if (!Uri.TryCreate(_baseUrl + path, UriKind.Absolute, out var uri))
            throw new OmniRouteException("Invalid server URL");
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(_token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        if (jsonBody != null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return req;
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, CancellationToken ct, string? jsonBody = null)
    {
        if (string.IsNullOrWhiteSpace(_token))
            throw new OmniRouteAuthException("No access token configured");
        HttpResponseMessage resp;
        try
        {
            using var req = Build(method, path, jsonBody);
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new OmniRouteException("Request timed out", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OmniRouteException(ex.Message, null, ex);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                string msg = "Access token rejected";
                try
                {
                    using var errDoc = JsonDocument.Parse(text);
                    if (errDoc.RootElement.TryGetProperty("error", out var e))
                    {
                        if (e.ValueKind == JsonValueKind.String) msg = e.GetString() ?? msg;
                        else if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m))
                            msg = m.GetString() ?? msg;
                    }
                }
                catch { }
                throw new OmniRouteAuthException(msg);
            }
            if (!resp.IsSuccessStatusCode)
            {
                throw new OmniRouteException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}", resp.StatusCode);
            }
            if (string.IsNullOrWhiteSpace(text))
                return JsonDocument.Parse("{}");
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException ex)
            {
                throw new OmniRouteException("Invalid JSON from server", resp.StatusCode, ex);
            }
        }
    }

    public async Task<List<ConnectionInfo>> GetConnectionsAsync(CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/api/providers", ct);
        var root = doc.RootElement;
        JsonElement arr;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("connections", out var c) && c.ValueKind == JsonValueKind.Array)
            arr = c;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("providers", out var p) && p.ValueKind == JsonValueKind.Array)
            arr = p;
        else if (root.ValueKind == JsonValueKind.Array)
            arr = root;
        else
            return new List<ConnectionInfo>();

        var list = new List<ConnectionInfo>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var info = new ConnectionInfo
            {
                Id = Str(el, "id"),
                Provider = Str(el, "provider"),
                Name = Str(el, "name"),
                Email = Str(el, "email"),
                TestStatus = Str(el, "testStatus"),
                TokenExpiresAt = Date(el, "tokenExpiresAt"),
                Priority = (int)Math.Round(Num(el, "priority") ?? 0),
            };
            if (string.IsNullOrEmpty(info.Id) || string.IsNullOrEmpty(info.Provider)) continue;
            bool isActive = true;
            if (el.TryGetProperty("isActive", out var ia))
            {
                if (ia.ValueKind == JsonValueKind.False) isActive = false;
                else if (ia.ValueKind == JsonValueKind.True) isActive = true;
                else if (ia.ValueKind == JsonValueKind.String && bool.TryParse(ia.GetString(), out var b)) isActive = b;
            }
            info.IsActive = isActive;
            list.Add(info);
        }
        return list;
    }

    public async Task<Dictionary<string, AccountSnapshot>> GetCachedLimitsAsync(
        IReadOnlyDictionary<string, ConnectionInfo> connections, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/api/usage/provider-limits", ct);
        var result = new Dictionary<string, AccountSnapshot>();
        if (!doc.RootElement.TryGetProperty("caches", out var caches) || caches.ValueKind != JsonValueKind.Object)
            return result;
        foreach (var prop in caches.EnumerateObject())
        {
            if (!connections.TryGetValue(prop.Name, out var conn)) continue;
            result[prop.Name] = ParseAccount(conn, prop.Value, null);
        }
        return result;
    }

    public async Task<AccountSnapshot> GetLiveUsageAsync(ConnectionInfo conn, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, $"/api/usage/{Uri.EscapeDataString(conn.Id)}", ct);
        return ParseAccount(conn, doc.RootElement, null);
    }

    public async Task<RoutingState> GetRoutingStateAsync(CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/api/settings", ct);
        return ParseRoutingState(doc.RootElement);
    }

    public async Task<TokenAccessInfo> GetTokenAccessAsync(CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/api/cli/whoami", ct);
        var root = doc.RootElement;
        var info = new TokenAccessInfo();
        if (root.ValueKind == JsonValueKind.Object)
        {
            info.ViaAccessToken = Bool(root, "viaAccessToken");
            var scope = Str(root, "scope");
            info.Scope = string.IsNullOrWhiteSpace(scope) ? null : scope;
        }
        return info;
    }

    public static RoutingState ParseRoutingState(JsonElement root)
    {
        var state = new RoutingState();
        if (root.ValueKind != JsonValueKind.Object) return state;
        state.CodexServiceMode = ReadCodexServiceMode(root);
        state.GlobalFallbackStrategy = NullIfEmpty(Str(root, "fallbackStrategy")) ?? "";
        var sticky = Num(root, "stickyRoundRobinLimit");
        state.GlobalStickyRoundRobinLimit = sticky.HasValue ? (int)Math.Round(sticky.Value) : null;
        var revision = Num(root, "settingsRevision") ?? Num(root, "revision");
        state.Revision = revision.HasValue ? (long)Math.Round(revision.Value) : 0;
        if (root.TryGetProperty("providerStrategies", out var strategies) && strategies.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in strategies.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var strategy = NullIfEmpty(Str(prop.Value, "fallbackStrategy"));
                var limit = Num(prop.Value, "stickyRoundRobinLimit");
                if (string.IsNullOrWhiteSpace(strategy) && !limit.HasValue) continue;
                state.ProviderStrategies[prop.Name] = new ProviderRoutingOverride
                {
                    FallbackStrategy = strategy,
                    StickyRoundRobinLimit = limit.HasValue ? (int)Math.Round(limit.Value) : null,
                };
            }
        }
        return state;
    }

    private static string? ReadCodexServiceMode(JsonElement settings)
    {
        if (settings.TryGetProperty("codexServiceTier", out var tier))
        {
            if (tier.ValueKind == JsonValueKind.True) return "priority";
            if (tier.ValueKind == JsonValueKind.False) return "none";
            if (tier.ValueKind == JsonValueKind.Object)
            {
                if (!tier.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.True)
                    return "none";
                return Str(tier, "tier")?.Trim().ToLowerInvariant() switch
                {
                    "default" => "default",
                    "flex" => "flex",
                    "ultrafast" => "ultrafast",
                    _ => "priority"
                };
            }
        }
        if (settings.TryGetProperty("codexFastServiceTier", out var legacy))
        {
            if (legacy.ValueKind == JsonValueKind.True) return "priority";
            if (legacy.ValueKind == JsonValueKind.False) return "none";
        }
        return null;
    }

    /// <summary>
    /// Updates the per-provider account strategy override. Reads the current settings
    /// first so other providers, plan weights and unknown fields survive the write.
    /// Retries when OmniRoute reports an optimistic-concurrency conflict.
    /// </summary>
    public Task<RoutingState> SetProviderStrategyAsync(string provider, string? strategy, CancellationToken ct = default)
    {
        var clean = string.IsNullOrWhiteSpace(strategy) ? "" : strategy.Trim().ToLowerInvariant();
        return UpdateRoutingSettingsAsync(root =>
        {
            var strategies = new JsonObject();
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("providerStrategies", out var current) &&
                current.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in current.EnumerateObject())
                {
                    var node = JsonNode.Parse(prop.Value.GetRawText());
                    if (node != null) strategies[prop.Name] = node;
                }
            }

            JsonObject target = strategies[provider] is JsonObject existing
                ? (JsonObject)existing.DeepClone()
                : new JsonObject();

            if (clean.Length > 0) target["fallbackStrategy"] = clean;
            else target.Remove("fallbackStrategy");

            if (clean == "round-robin")
            {
                // The existing sticky limit (if any) is kept; otherwise the global value applies.
            }
            else
            {
                target.Remove("stickyRoundRobinLimit");
            }

            if (clean.Length == 0 && target.Count == 0) strategies.Remove(provider);
            else strategies[provider] = target;

            return new JsonObject { ["providerStrategies"] = strategies };
        }, ct);
    }

    public async Task<RoutingState> SetCodexFastModeAsync(bool enabled, CancellationToken ct = default)
    {
        var state = await UpdateRoutingSettingsAsync(root =>
        {
            var mode = root.ValueKind == JsonValueKind.Object ? ReadCodexServiceMode(root) : null;
            if (mode == null) throw new OmniRouteException("Codex service tier setting is unavailable");
            if (enabled == (mode == "priority")) return null;

            var tier = root.TryGetProperty("codexServiceTier", out var current) &&
                current.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(current.GetRawText())!.AsObject()
                : new JsonObject();
            tier["enabled"] = enabled;
            if (enabled) tier["tier"] = "priority";
            return new JsonObject { ["codexServiceTier"] = tier };
        }, ct);
        if (state.CodexServiceMode == null || (state.CodexServiceMode == "priority") != enabled)
            throw new OmniRouteException("OmniRoute did not confirm the requested Codex fast mode");
        return state;
    }

    private async Task<RoutingState> UpdateRoutingSettingsAsync(
        Func<JsonElement, JsonObject?> createPatch, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var doc = await SendAsync(HttpMethod.Get, "/api/settings", ct);
            var root = doc.RootElement;
            var body = createPatch(root);
            if (body == null) return ParseRoutingState(root);
            var revision = Num(root, "settingsRevision") ?? Num(root, "revision");
            if (revision.HasValue) body["expectedRevision"] = (long)Math.Round(revision.Value);

            try
            {
                using var resp = await SendAsync(HttpMethod.Patch, "/api/settings", ct, body.ToJsonString());
                return ParseRoutingState(resp.RootElement);
            }
            catch (OmniRouteException ex) when (ex.StatusCode == HttpStatusCode.Conflict && attempt < 2)
            {
                // Settings changed in the dashboard between our GET and PATCH; retry with fresh data.
            }
        }
        throw new OmniRouteException("Settings changed concurrently");
    }

    public async Task UpdateConnectionPriorityAsync(string connectionId, int priority, CancellationToken ct = default)
    {
        var body = new JsonObject { ["priority"] = priority };
        using var _ = await SendAsync(
            HttpMethod.Put,
            $"/api/providers/{Uri.EscapeDataString(connectionId)}",
            ct,
            body.ToJsonString());
    }

    public async Task UpdateConnectionActiveAsync(string connectionId, bool isActive, CancellationToken ct = default)
    {
        var body = new JsonObject { ["isActive"] = isActive };
        using var _ = await SendAsync(
            HttpMethod.Put,
            $"/api/providers/{Uri.EscapeDataString(connectionId)}",
            ct,
            body.ToJsonString());
    }

    public AccountSnapshot ParseAccount(ConnectionInfo conn, JsonElement el, string? fallbackError = null)
    {
        var snap = new AccountSnapshot
        {
            Id = conn.Id,
            Provider = conn.Provider,
            Name = conn.Name,
            Email = conn.Email,
            Plan = conn.Plan,
            TokenExpiresAt = conn.TokenExpiresAt,
            IsActive = conn.IsActive,
            Priority = conn.Priority,
            Error = fallbackError,
        };
        if (el.ValueKind != JsonValueKind.Object)
        {
            snap.Error ??= "No quota data";
            return snap;
        }

        var plan = Str(el, "plan");
        if (!string.IsNullOrWhiteSpace(plan)) snap.Plan = plan;
        snap.BankedResetCredits = (int)Math.Round(Num(el, "bankedResetCredits") ?? 0);
        snap.FetchedAt = Date(el, "fetchedAt");
        snap.Source = Str(el, "source");
        snap.LimitReached = Bool(el, "limitReached");
        if (el.TryGetProperty("paidCredits", out var pc) && pc.ValueKind == JsonValueKind.Object)
            snap.HasCredits = Bool(pc, "hasCredits");
        var message = Str(el, "message");
        if (!string.IsNullOrWhiteSpace(message)) snap.Error = message;

        if (el.TryGetProperty("quotas", out var quotas) && quotas.ValueKind == JsonValueKind.Object)
        {
            foreach (var q in quotas.EnumerateObject())
            {
                if (q.Value.ValueKind != JsonValueKind.Object) continue;
                var qv = q.Value;
                var key = q.Name;
                var used = Num(qv, "used") ?? 0;
                var total = Num(qv, "total") ?? 0;
                var pct = Num(qv, "remainingPercentage");
                if (!pct.HasValue)
                {
                    var rem = Num(qv, "remaining");
                    if (rem.HasValue && total > 0) pct = rem.Value / total * 100;
                    else if (qv.TryGetProperty("remainingPercentage", out _)) pct = 0;
                    else if (total > 0) pct = Math.Max(0, (total - used) / total * 100);
                }
                var display = Str(qv, "displayName");
                if (string.IsNullOrWhiteSpace(display)) display = FallbackDisplayName(key, conn.Provider);
                snap.Quotas.Add(new QuotaSnapshot
                {
                    Key = key,
                    DisplayName = display,
                    Used = used,
                    Total = total,
                    Remaining = Num(qv, "remaining"),
                    RemainingPercentage = Math.Clamp(pct ?? 0, 0, 100),
                    ResetAt = Date(qv, "resetAt"),
                    ObservedAt = Date(qv, "observedAt"),
                    Currency = Str(qv, "currency"),
                    Unlimited = Bool(qv, "unlimited"),
                });
            }
        }
        if (snap.FetchedAt == null && snap.Quotas.Count > 0)
            snap.FetchedAt = snap.Quotas.Select(q => q.ObservedAt).Where(d => d.HasValue).Max();
        return snap;
    }

    private static string FallbackDisplayName(string key, string provider)
    {
        return key switch
        {
            "weekly" => "Weekly",
            "session" => provider == "opencode-go" ? "$12 / 5-hour" : "Session",
            "mcp_monthly" => provider == "opencode-go" ? "$60 / month" : "Monthly",
            "monthly" => "Monthly",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(key.Replace('_', ' '))
        };
    }

    private static string Str(JsonElement el, string name)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v))
        {
            if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
            if (v.ValueKind == JsonValueKind.Number) return v.GetRawText();
        }
        return "";
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static double? Num(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)) return ds;
        return null;
    }

    private static bool Bool(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return false;
        return v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b);
    }

    private static DateTimeOffset? Date(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind != JsonValueKind.String) return null;
        var s = v.GetString();
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return dto;
        return null;
    }

    public void Dispose() => _http.Dispose();
}
