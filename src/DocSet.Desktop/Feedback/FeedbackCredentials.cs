using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DocSet.Desktop.Feedback;

internal sealed record FeedbackConnectionSettings(string? GoogleClientId = null, string? DriveFolderId = null, string? RelayUrl = null);

/// <summary>Separate current-user protected credentials and non-secret Drive configuration for feedback only.</summary>
internal sealed class FeedbackCredentialStore(string? root = null)
{
    private static readonly byte[] DriveEntropy = "DocSet Feedback Google Drive OAuth"u8.ToArray();
    private static readonly byte[] GoogleSecretEntropy = "DocSet Feedback Google OAuth Client Secret"u8.ToArray();
    private static readonly byte[] GitHubEntropy = "DocSet Feedback GitHub Issues"u8.ToArray();
    private readonly string _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet", "Feedback", "Credentials");
    private string DriveTokenPath => Path.Combine(_root, "drive-refresh.dpapi");
    private string GoogleSecretPath => Path.Combine(_root, "google-client-secret.dpapi");
    private string IssuesTokenPath => Path.Combine(_root, "github-issues.dpapi");
    private string SettingsPath => Path.Combine(_root, "connection.json");

    internal FeedbackConnectionSettings ReadSettings()
    {
        try { return JsonSerializer.Deserialize<FeedbackConnectionSettings>(File.ReadAllText(SettingsPath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    internal void SaveSettings(FeedbackConnectionSettings settings)
    {
        Directory.CreateDirectory(_root);
        string temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings));
        File.Move(temp, SettingsPath, overwrite: true);
    }

    internal bool HasDriveRefreshToken => File.Exists(DriveTokenPath);
    internal bool HasIssuesToken => File.Exists(IssuesTokenPath);
    internal void SaveDriveRefreshToken(string token) => SaveProtected(token, DriveTokenPath, DriveEntropy);
    internal string ReadDriveRefreshToken() => ReadProtected(DriveTokenPath, DriveEntropy);
    internal void RemoveDriveRefreshToken() { if (File.Exists(DriveTokenPath)) File.Delete(DriveTokenPath); }
    internal bool HasGoogleClientSecret => File.Exists(GoogleSecretPath);
    internal void SaveGoogleClientSecret(string secret) => SaveProtected(secret, GoogleSecretPath, GoogleSecretEntropy);
    internal string ReadGoogleClientSecret() => ReadProtected(GoogleSecretPath, GoogleSecretEntropy);
    internal void RemoveGoogleClientSecret() { if (File.Exists(GoogleSecretPath)) File.Delete(GoogleSecretPath); }
    internal void SaveIssuesToken(string token)
    {
        ValidateIssuesToken(token);
        SaveProtected(token, IssuesTokenPath, GitHubEntropy);
    }
    internal static void ValidateIssuesToken(string token)
    {
        token = token.Trim();
        if (token.Length is < 20 or > 256 || token.Any(char.IsWhiteSpace) ||
            !(token.StartsWith("github_pat_", StringComparison.Ordinal) || token.StartsWith("ghp_", StringComparison.Ordinal)))
            throw new ArgumentException("Введите отдельный GitHub PAT для Issues (fine-grained или classic). Не используйте токен обновлений.");
    }

    internal void SaveConnection(FeedbackConnectionSettings settings, string? issuesToken)
    {
        if (!string.IsNullOrWhiteSpace(issuesToken)) ValidateIssuesToken(issuesToken);
        Directory.CreateDirectory(_root);
        byte[]? oldSettings = File.Exists(SettingsPath) ? File.ReadAllBytes(SettingsPath) : null;
        byte[]? oldToken = File.Exists(IssuesTokenPath) ? File.ReadAllBytes(IssuesTokenPath) : null;
        string settingsTemp = SettingsPath + ".tmp-" + Guid.NewGuid().ToString("N");
        string? tokenTemp = null;
        bool settingsChanged = false;
        bool tokenChanged = false;
        try
        {
            File.WriteAllText(settingsTemp, JsonSerializer.Serialize(settings));
            if (!string.IsNullOrWhiteSpace(issuesToken))
            {
                byte[] plain = Encoding.UTF8.GetBytes(issuesToken.Trim());
                byte[] encrypted;
                try { encrypted = WindowsUserProtection.Protect(plain, GitHubEntropy, decrypt: false); }
                finally { CryptographicOperations.ZeroMemory(plain); }
                tokenTemp = IssuesTokenPath + ".tmp-" + Guid.NewGuid().ToString("N");
                try { File.WriteAllBytes(tokenTemp, encrypted); }
                finally { CryptographicOperations.ZeroMemory(encrypted); }
            }
            File.Move(settingsTemp, SettingsPath, overwrite: true);
            settingsChanged = true;
            if (tokenTemp is not null)
            {
                File.Move(tokenTemp, IssuesTokenPath, overwrite: true);
                tokenChanged = true;
            }
        }
        catch
        {
            if (settingsChanged) Restore(SettingsPath, oldSettings);
            if (tokenChanged) Restore(IssuesTokenPath, oldToken);
            throw;
        }
        finally
        {
            if (File.Exists(settingsTemp)) File.Delete(settingsTemp);
            if (tokenTemp is not null && File.Exists(tokenTemp)) File.Delete(tokenTemp);
        }
    }
    internal string ReadIssuesToken() => ReadProtected(IssuesTokenPath, GitHubEntropy);
    internal void RemoveIssuesToken() { if (File.Exists(IssuesTokenPath)) File.Delete(IssuesTokenPath); }

    private void SaveProtected(string token, string path, byte[] entropy)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("Токен не может быть пустым.");
        byte[] plain = Encoding.UTF8.GetBytes(token.Trim());
        try
        {
            byte[] encrypted = WindowsUserProtection.Protect(plain, entropy, decrypt: false);
            Directory.CreateDirectory(_root);
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try { File.WriteAllBytes(temp, encrypted); File.Move(temp, path, overwrite: true); }
            finally { if (File.Exists(temp)) File.Delete(temp); CryptographicOperations.ZeroMemory(encrypted); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static void Restore(string path, byte[]? contents)
    {
        if (contents is null) { if (File.Exists(path)) File.Delete(path); return; }
        string temp = path + ".rollback-" + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, contents); File.Move(temp, path, overwrite: true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string ReadProtected(string path, byte[] entropy)
    {
        byte[] clear = WindowsUserProtection.Protect(File.ReadAllBytes(path), entropy, decrypt: true);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
