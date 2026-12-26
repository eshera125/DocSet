using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocSet.Desktop.Feedback;

internal sealed partial class GoogleDriveOAuth(FeedbackCredentialStore credentials, HttpClient? http = null,
    Action<Uri>? openBrowser = null)
{
    internal const string Scope = "https://www.googleapis.com/auth/drive.file";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

    internal async Task ConnectAsync(string clientId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId) || !clientId.Trim().EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Укажите OAuth Client ID типа Desktop app из Google Cloud Console.");
        using var tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((System.Net.IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        string redirect = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(redirect);
        listener.Start();
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomNumberGenerator.GetBytes(24));
        string url = "https://accounts.google.com/o/oauth2/v2/auth?" + BuildQuery(new Dictionary<string, string>
        {
            ["client_id"] = clientId.Trim(), ["redirect_uri"] = redirect, ["response_type"] = "code",
            ["scope"] = Scope, ["access_type"] = "offline", ["prompt"] = "consent",
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["state"] = state,
        });
        if (openBrowser is null) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        else openBrowser(new Uri(url));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        HttpListenerContext context;
        try { context = await listener.GetContextAsync().WaitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Авторизация Google не завершилась за 3 минуты."); }
        string? code = context.Request.QueryString["code"];
        string? returnedState = context.Request.QueryString["state"];
        string? oauthError = context.Request.QueryString["error"];
        string? oauthDescription = context.Request.QueryString["error_description"];
        bool callbackValid = string.IsNullOrWhiteSpace(oauthError) && !string.IsNullOrWhiteSpace(code) && FixedEquals(state, returnedState);
        string page = callbackValid
            ? "<!doctype html><meta charset=utf-8><title>DocSet</title><p>Разрешение Google получено. Это окно можно закрыть.</p>"
            : "<!doctype html><meta charset=utf-8><title>DocSet</title><p>Google Drive не подключён. Вернитесь в DocSet.</p>";
        byte[] response = Encoding.UTF8.GetBytes(page);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = response.Length;
        await context.Response.OutputStream.WriteAsync(response, timeout.Token).ConfigureAwait(false);
        context.Response.Close();
        if (!FixedEquals(state, returnedState)) throw new InvalidOperationException("Ответ OAuth не прошёл проверку state.");
        if (!string.IsNullOrEmpty(oauthError))
            throw new InvalidOperationException("Google отклонил разрешение для DocSet. " +
                DescribeError(oauthError, oauthDescription, clientId.Trim(), code, verifier, state, challenge));
        if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Ответ OAuth не содержит код авторизации.");
        var exchange = new Dictionary<string, string>
        {
            ["client_id"] = clientId.Trim(), ["code"] = code, ["code_verifier"] = verifier,
            ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code",
        };
        AddConfiguredClientSecret(exchange);
        using var tokenResponse = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(exchange), timeout.Token).ConfigureAwait(false);
        string body = await tokenResponse.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!tokenResponse.IsSuccessStatusCode)
            throw SafeGoogleError("обмен кода", tokenResponse.StatusCode, body, clientId.Trim(), code, verifier, state, challenge);
        using var json = JsonDocument.Parse(body);
        if (json.RootElement.TryGetProperty("scope", out var grantedScope))
        {
            string[] scopes = grantedScope.GetString()?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
            if (!scopes.Contains(Scope, StringComparer.Ordinal) || scopes.Any(scope => scope.StartsWith("https://www.googleapis.com/auth/drive", StringComparison.Ordinal) && scope != Scope))
                throw new InvalidOperationException("Google вернул разрешения Drive, отличающиеся от минимального scope drive.file.");
        }
        if (!json.RootElement.TryGetProperty("refresh_token", out var refresh) || string.IsNullOrWhiteSpace(refresh.GetString()))
            throw new InvalidOperationException("Google не вернул refresh token. Повторите подключение с offline access.");
        credentials.SaveDriveRefreshToken(refresh.GetString()!);
    }

    internal async Task<string> GetAccessTokenAsync(string clientId, CancellationToken cancellationToken)
    {
        if (!credentials.HasDriveRefreshToken) throw new InvalidOperationException("Google Drive не подключён. Подключите аккаунт в настройках обратной связи.");
        string refreshToken = credentials.ReadDriveRefreshToken();
        var refresh = new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["refresh_token"] = refreshToken, ["grant_type"] = "refresh_token",
        };
        AddConfiguredClientSecret(refresh);
        using var response = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(refresh), cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw SafeGoogleError("обновление токена", response.StatusCode, body, clientId, refreshToken);
        using var json = JsonDocument.Parse(body);
        if (json.RootElement.TryGetProperty("refresh_token", out var rotated) && !string.IsNullOrWhiteSpace(rotated.GetString()))
            credentials.SaveDriveRefreshToken(rotated.GetString()!);
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    private void AddConfiguredClientSecret(IDictionary<string, string> form)
    {
        if (!credentials.HasGoogleClientSecret) return;
        string secret = credentials.ReadGoogleClientSecret();
        if (!string.IsNullOrWhiteSpace(secret)) form["client_secret"] = secret;
    }

    private static Exception SafeGoogleError(string stage, HttpStatusCode code, string body, params string?[] confidential)
    {
        string? error = null, description = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (json.RootElement.TryGetProperty("error", out var value) && value.ValueKind == JsonValueKind.String)
                    error = value.GetString();
                if (json.RootElement.TryGetProperty("error_description", out var detail) && detail.ValueKind == JsonValueKind.String)
                    description = detail.GetString();
            }
        }
        catch (JsonException) { }
        string detailText = $"Google Drive OAuth ({stage}): HTTP {(int)code}. " + DescribeError(error, description, confidential);
        return error switch
        {
            "invalid_grant" => new InvalidOperationException("Авторизация Google истекла или была отозвана. Подключите Google Drive повторно. " + detailText),
            "access_denied" => new InvalidOperationException("Нет доступа к Google Drive API для этой учётной записи или папки. " + detailText),
            _ => new HttpRequestException(detailText, null, code),
        };
    }

    private static string DescribeError(string? error, string? description, params string?[] confidential)
    {
        string label = error switch
        {
            "invalid_request" or "invalid_client" or "invalid_grant" or "unauthorized_client" or "unsupported_grant_type" or
            "unsupported_response_type" or "invalid_scope" or "access_denied" or "redirect_uri_mismatch" or
            "server_error" or "temporarily_unavailable" => error,
            _ => "Ошибка авторизации",
        };
        if (string.IsNullOrWhiteSpace(description)) return label + ".";

        const string redacted = "[скрыто]";
        foreach (string? value in confidential.OrderByDescending(value => value?.Length ?? 0))
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            description = description.Replace(value, redacted, StringComparison.Ordinal)
                .Replace(Uri.EscapeDataString(value), redacted, StringComparison.OrdinalIgnoreCase);
        }
        description = OAuthCredentials().Replace(description, redacted);
        description = SensitiveParameters().Replace(description, "$1" + redacted);
        description = string.Concat(description.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (OpaqueDescription().IsMatch(description)) description = redacted;
        return string.IsNullOrWhiteSpace(description) ? label + "." : label + ". " + description;
    }

    [GeneratedRegex("""(?i)\b((?:code(?:_verifier|_challenge)?|authorization[_ -]?code|client[_ -]?(?:id|secret)|(?:(?:access|refresh|id)[_ -]?)?token|state|authorization|password)\s*["']?\s*(?:[:=]|%3[ad])\s*)(?:"[^"\r\n]*"|'[^'\r\n]*'|[^\s&,;"'<>]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveParameters();

    [GeneratedRegex("""(?i)\b(?:Bearer\s+|ya29\.|GOCSPX-|[14]/+)[A-Z0-9._~+/=%-]+|\beyJ[A-Z0-9_-]+\.[A-Z0-9_-]+\.[A-Z0-9_-]+""", RegexOptions.CultureInvariant)]
    private static partial Regex OAuthCredentials();

    [GeneratedRegex("""^[a-zA-Z0-9._~+/=:%-]{8,}$""", RegexOptions.CultureInvariant)]
    private static partial Regex OpaqueDescription();

    private static bool FixedEquals(string expected, string? actual) => actual is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string BuildQuery(IReadOnlyDictionary<string, string> values) => string.Join("&", values.Select(p =>
        Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
}
