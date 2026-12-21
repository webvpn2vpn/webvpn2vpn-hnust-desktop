using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WebVpnHome.Core;

/// <summary>
/// Reusable credential derived from a password: "__RSA__" + Base64(RSA/ECB/PKCS1Padding(password))
/// (Base64 without line breaks) plus a SHA-256 fingerprint of the CAS RSA public key.
/// The plaintext password is never stored in this type.
/// </summary>
public sealed record WebVpnCredential(string Value, string PublicKeyFingerprint);

/// <summary>Result of a successful WebVPN login.</summary>
public sealed record LoginResult(string Ticket, WebVpnCredential Credential, string Username);

/// <summary>
/// RSA credential helper shared by the login client and tests.
/// Public key fingerprint definition (stable across sessions):
/// "sha256:" + lowercase hex(SHA-256(DER-encoded SubjectPublicKeyInfo bytes of the RSA public key)).
/// The PEM text is parsed first, so whitespace/newline/header differences do not affect the fingerprint.
/// </summary>
public static class WebVpnCredentialCrypto
{
    public const string FingerprintPrefix = "sha256:";

    private static readonly Regex FingerprintRegex =
        new(@"^sha256:[0-9a-fA-F]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Imports an RSA public key from PEM (or bare Base64 SPKI/PKCS#1).</summary>
    public static RSA ImportPublicKey(string? publicKeyPem)
    {
        var text = (publicKeyPem ?? "").Trim().TrimStart('\uFEFF').Trim();
        if (text.Length == 0)
        {
            throw new WebVpnLoginException("统一身份认证公钥解析失败");
        }

        text = text.Replace("\r\n", "\n").Replace('\r', '\n');

        try
        {
            if (text.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                var rsa = RSA.Create();
                try
                {
                    rsa.ImportFromPem(text);
                    return rsa;
                }
                catch
                {
                    rsa.Dispose();
                    throw;
                }
            }

            var compact = Regex.Replace(text, @"\s+", "");
            var der = Convert.FromBase64String(compact);

            var spki = RSA.Create();
            try
            {
                spki.ImportSubjectPublicKeyInfo(der, out _);
                return spki;
            }
            catch
            {
                spki.Dispose();
            }

            var pkcs1 = RSA.Create();
            try
            {
                pkcs1.ImportRSAPublicKey(der, out _);
                return pkcs1;
            }
            catch
            {
                pkcs1.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            throw new WebVpnLoginException("统一身份认证公钥解析失败");
        }
    }

    /// <summary>
    /// Computes the public key fingerprint: "sha256:" + lowercase hex of SHA-256 over the
    /// DER-encoded SubjectPublicKeyInfo (SPKI) bytes. Stable regardless of PEM formatting.
    /// </summary>
    public static string ComputeFingerprint(string? publicKeyPem)
    {
        using var rsa = ImportPublicKey(publicKeyPem);
        var der = rsa.ExportSubjectPublicKeyInfo();
        var hash = SHA256.HashData(der);
        return FingerprintPrefix + Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Encrypts the UTF-8 password with RSA/ECB/PKCS1Padding and returns Base64 without line breaks.</summary>
    public static string EncryptPassword(string? publicKeyPem, string password)
    {
        using var rsa = ImportPublicKey(publicKeyPem);
        var plain = Encoding.UTF8.GetBytes(password);
        var cipher = rsa.Encrypt(plain, RSAEncryptionPadding.Pkcs1);
        return Convert.ToBase64String(cipher);
    }

    /// <summary>
    /// Creates the reusable credential from a plaintext password.
    /// <paramref name="encryptPassword"/> (optional, for tests) receives the plaintext password and returns
    /// the Base64 RSA ciphertext WITHOUT the "__RSA__" prefix; when omitted the real RSA public key is used.
    /// </summary>
    public static WebVpnCredential CreateCredential(
        string? publicKeyPem,
        string password,
        Func<string, string>? encryptPassword = null)
    {
        var fingerprint = ComputeFingerprint(publicKeyPem);
        var encrypted = encryptPassword is not null
            ? encryptPassword(password)
            : EncryptPassword(publicKeyPem, password);
        return new WebVpnCredential(WebVpnConstants.CredentialPrefix + encrypted, fingerprint);
    }

    public static bool IsValidFingerprint(string? fingerprint) =>
        !string.IsNullOrWhiteSpace(fingerprint) && FingerprintRegex.IsMatch(fingerprint);
}
