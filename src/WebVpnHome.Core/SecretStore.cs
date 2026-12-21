using System.Text.RegularExpressions;

namespace WebVpnHome.Core;

/// <summary>
/// Stored reusable login credential entry. Portal is always the fixed HNUST portal.
/// There is intentionally no plaintext password field or method anywhere in this type.
/// </summary>
public sealed record StoredLoginCredential
{
    public string Portal { get; init; } = WebVpnConstants.PortalHost;

    public string Username { get; init; } = "";

    /// <summary>The reusable intermediate value "__RSA__...". Never a plaintext password.</summary>
    public string CredentialValue { get; init; } = "";

    public string PublicKeyFingerprint { get; init; } = "";

    public DateTimeOffset SavedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Validates the entry and returns a normalized copy (fixed portal, trimmed username).</summary>
    public StoredLoginCredential Normalize()
    {
        var portal = WebVpnConfigValidator.NormalizePortal(Portal);
        var username = (Username ?? "").Trim();
        if (username.Length == 0)
        {
            throw new WebVpnValidationException("登录用户名不能为空");
        }

        var value = (CredentialValue ?? "").Trim();
        if (!value.StartsWith(WebVpnConstants.CredentialPrefix, StringComparison.Ordinal)
            || value.Length <= WebVpnConstants.CredentialPrefix.Length)
        {
            throw new WebVpnValidationException("登录凭据中间值无效");
        }

        var fingerprint = (PublicKeyFingerprint ?? "").Trim();
        if (!Regex.IsMatch(fingerprint, "^sha256:[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant))
        {
            throw new WebVpnValidationException("公钥指纹格式无效");
        }

        return this with
        {
            Portal = portal,
            Username = username,
            CredentialValue = value,
            PublicKeyFingerprint = fingerprint
        };
    }
}

/// <summary>
/// System secure storage abstraction for the reusable credential intermediate value.
/// OS implementations (Windows DPAPI / macOS Keychain / Linux libsecret) are provided by ISS-009.
/// Failures must show a readable Chinese error and must never fall back to plaintext storage.
/// </summary>
public interface SecretStore
{
    Task<StoredLoginCredential?> LoadAsync(CancellationToken ct = default);

    Task SaveAsync(StoredLoginCredential credential, CancellationToken ct = default);

    Task DeleteAsync(CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);
}

/// <summary>Thread-safe in-memory secret store (tests / non-persistent fallback; stores no plaintext password).</summary>
public sealed class InMemorySecretStore : SecretStore
{
    private readonly object _gate = new();
    private StoredLoginCredential? _credential;

    public Task<StoredLoginCredential?> LoadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_credential);
        }
    }

    public Task SaveAsync(StoredLoginCredential credential, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (credential is null)
        {
            throw new WebVpnValidationException("登录凭据不能为空");
        }

        var normalized = credential.Normalize();
        lock (_gate)
        {
            _credential = normalized;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _credential = null;
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct = default) => DeleteAsync(ct);
}
