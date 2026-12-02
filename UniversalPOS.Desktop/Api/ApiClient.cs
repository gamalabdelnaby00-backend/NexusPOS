using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Infrastructure.Catalog;

namespace UniversalPOS.Desktop.Api;

/// <summary>A failure answered by the API (or no answer at all, StatusCode 0).</summary>
public sealed class ApiException : Exception
{
    public int StatusCode { get; }
    public string Code { get; }
    public DateTime? LockedUntilUtc { get; init; }
    public string? Detail { get; init; }

    public ApiException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }
}

/// <summary>
/// Optional mode: when "Api:BaseUrl" is set in appsettings.json (or User Secrets / environment), the screens that have been moved
/// to the API talk to it instead of the database. When it is empty the program works directly on the database, as before.
/// </summary>
public static class ApiMode
{
    public static bool IsEnabled { get; private set; }
    public static ApiClient Client { get; private set; } = null!;

    public static void Configure(IConfiguration configuration)
    {
        string? url = configuration["Api:BaseUrl"]?.Trim();
        if (string.IsNullOrEmpty(url))
        {
            IsEnabled = false;
            return;
        }

        if (!url.EndsWith('/')) url += "/";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Api:BaseUrl must be an absolute http(s) address, for example https://pos-server:5001/");

        Client = new ApiClient(uri);
        IsEnabled = true;
    }
}

/// <summary>Small JSON-over-HTTP client with the signed-in user's bearer token. Every await uses ConfigureAwait(false).</summary>
public sealed class ApiClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly HttpClient _http;

    public ApiClient(Uri baseAddress) => _http = new HttpClient { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(30) };

    public void SetToken(string? token) =>
        _http.DefaultRequestHeaders.Authorization = string.IsNullOrEmpty(token) ? null : new AuthenticationHeaderValue("Bearer", token);

    public Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken = default) => SendAsync<T>(HttpMethod.Get, path, null, cancellationToken);
    public Task<T?> PostAsync<T>(string path, object? body = null, CancellationToken cancellationToken = default) => SendAsync<T>(HttpMethod.Post, path, body, cancellationToken);
    public Task PostAsync(string path, object? body = null, CancellationToken cancellationToken = default) => SendAsync<object>(HttpMethod.Post, path, body, cancellationToken);
    public Task PutAsync(string path, object? body, CancellationToken cancellationToken = default) => SendAsync<object>(HttpMethod.Put, path, body, cancellationToken);
    public Task<T?> PutAsync<T>(string path, object? body, CancellationToken cancellationToken = default) => SendAsync<T>(HttpMethod.Put, path, body, cancellationToken);
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => SendAsync<object>(HttpMethod.Delete, path, null, cancellationToken);

    /// <summary>Downloads a file; null when the server has none (404).</summary>
    public async Task<byte[]?> GetBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response;
        try { response = await _http.GetAsync(path.TrimStart('/'), cancellationToken).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new ApiException(0, "Unreachable", "The server could not be reached: " + ex.Message); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new ApiException(0, "Timeout", "The server did not answer in time."); }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw await ToExceptionAsync(response, cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Sends raw bytes (an image) as the request body and reads the JSON answer.</summary>
    public async Task<T?> PostBytesAsync<T>(string path, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/')) { Content = new StreamContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new ApiException(0, "Unreachable", "The server could not be reached: " + ex.Message); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new ApiException(0, "Timeout", "The server did not answer in time."); }
        using (response)
        {
            if (!response.IsSuccessStatusCode) throw await ToExceptionAsync(response, cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path.TrimStart('/'));
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(0, "Unreachable", "The server could not be reached: " + ex.Message);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(0, "Timeout", "The server did not answer in time.");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0) return default;
                return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
            }

            throw await ToExceptionAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<Exception> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string code = "", message = "";
        string? detail = null;
        DateTime? lockedUntil = null;
        try
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text))
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString() ?? "";
                    if (root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString() ?? "";
                    if (root.TryGetProperty("lockedUntilUtc", out var l) && l.TryGetDateTime(out var when)) lockedUntil = when;
                    if (root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) detail = d.GetString();
                    if (message.Length == 0 && root.TryGetProperty("errors", out var errors)) message = errors.ToString();
                }
            }
        }
        catch (JsonException)
        {
            // not JSON: the status code alone has to do
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Forbidden => new UnauthorizedAccessException("You do not have permission to do this."),
            HttpStatusCode.Unauthorized => new ApiException(401, "Unauthorized", "Your session ended. Sign in again."),
            _ => new ApiException((int)response.StatusCode, code.Length > 0 ? code : response.StatusCode.ToString(),
                message.Length > 0 ? message : $"The server answered {(int)response.StatusCode}.") { LockedUntilUtc = lockedUntil, Detail = detail }
        };
    }
}

/// <summary>Signs in through the API and fills the desktop session (user, roles, permissions, open shift) from the answers.</summary>
public static class ApiAuth
{
    private sealed record LoginResponse(string Token, DateTime ExpiresAtUtc, string UserName, string DisplayName, string[] Roles);
    private sealed record MeResponse(int UserId, string UserName, string DisplayName, string[] Roles, string[] Permissions);
    private sealed record ShiftResponse(int? CashShiftId, int? TerminalId);

    public static async Task<(bool Success, LoginFailure Failure, DateTime? LockedUntilUtc)> SignInAsync(
        string userName, string password, CurrentUserSession session)
    {
        var client = ApiMode.Client;
        client.SetToken(null);

        LoginResponse? login;
        try
        {
            login = await client.PostAsync<LoginResponse>("api/auth/login", new { userName, password }).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.StatusCode == 401) { return (false, LoginFailure.InvalidCredentials, null); }
        catch (ApiException ex) when (ex.StatusCode == 423) { return (false, LoginFailure.LockedOut, ex.LockedUntilUtc); }

        if (login is null) return (false, LoginFailure.InvalidCredentials, null);

        client.SetToken(login.Token);
        var me = await client.GetAsync<MeResponse>("api/me").ConfigureAwait(false)
            ?? throw new ApiException(0, "BadAnswer", "The server did not return the signed-in user.");
        session.SignIn(me.UserId, me.UserName, me.DisplayName, me.Roles ?? Array.Empty<string>(), me.Permissions ?? Array.Empty<string>());

        // The open shift is the server's knowledge: ask, never assume.
        var shift = await client.GetAsync<ShiftResponse>("api/shifts/active").ConfigureAwait(false);
        if (shift?.CashShiftId is int shiftId && shift.TerminalId is int terminalId)
            session.SetActiveShift(shiftId, terminalId);

        return (true, LoginFailure.None, null);
    }
}

/// <summary>Texts for API failures, in the language of the program.</summary>
public static class ApiErrors
{
    // The rule codes of the product catalog: they have a localized text (CatalogFactory), the same one the direct mode shows.
    private static readonly HashSet<string> CatalogCodes = new()
    {
        "CategoryNameExists", "CategoryCodeExists", "CategoryNotFound", "ProductNotFound", "ProductNotTracked", "UnitNotFound",
        "OpeningQuantityInvalid", "UnitFieldsRequired", "UnitFactorInvalid", "UnitCodeExists", "UnitBaseExists", "SupplierNotFound"
    };

    public static string ToUserMessage(Exception ex)
    {
        var inner = ex.GetBaseException();
        if (inner is UnauthorizedAccessException) return AppLanguage.R("Main_YouDoNotHavePermission");
        if (inner is ApiException api)
        {
            return api.StatusCode switch
            {
                0 => UI.UiKit.T("تعذر الوصول إلى السيرفر. تأكد من تشغيله ومن عنوانه في الإعدادات.", "The server could not be reached. Check that it is running and its address in the settings."),
                401 => UI.UiKit.T("انتهت الجلسة. سجّل الدخول من جديد.", "Your session ended. Sign in again."),
                _ => api.Code switch
                {
                    "SupplierInUse" => AppLanguage.R("Suppliers_TheSupplierCannotBeDeleted"),
                    "SupplierNotFound" => UI.UiKit.T("المورد غير موجود.", "The supplier was not found."),
                    "Duplicate" => UI.UiKit.T("يوجد سجل بنفس الكود أو الباركود بالفعل.", "A record with the same code or barcode already exists."),
                    "Concurrency" => UI.UiKit.T("تم تغيير السجل من شخص آخر. أعد التحميل وحاول مرة أخرى.", "The record was changed by someone else. Reload and try again."),
                    _ when CatalogCodes.Contains(api.Code) => UI.CatalogFactory.ToUserMessage(new CatalogException(api.Code, api.Message)),
                    _ => api.Message
                }
            };
        }
        return inner.Message;
    }
}
