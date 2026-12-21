using System.Reflection;

namespace WebVpnHome.Core.Tests;

public class SecretStoreTests
{
    private static StoredLoginCredential ValidCredential() => new()
    {
        Portal = WebVpnConstants.PortalHost,
        Username = "20230001",
        CredentialValue = "__RSA__QUJDREVGRw==",
        PublicKeyFingerprint = "sha256:" + new string('a', 64),
        SavedAt = new DateTimeOffset(2026, 12, 20, 8, 30, 0, TimeSpan.Zero)
    };

    [Fact]
    public void StoredLoginCredential_HasNoPlaintextPasswordField()
    {
        var properties = typeof(StoredLoginCredential).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var names = properties.Select(p => p.Name).ToArray();
        Assert.Contains(nameof(StoredLoginCredential.Portal), names);
        Assert.Contains(nameof(StoredLoginCredential.Username), names);
        Assert.Contains(nameof(StoredLoginCredential.CredentialValue), names);
        Assert.Contains(nameof(StoredLoginCredential.PublicKeyFingerprint), names);
        Assert.Contains(nameof(StoredLoginCredential.SavedAt), names);
        Assert.DoesNotContain(names, n => n.Contains("Password", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, n => n.Contains("Plain", StringComparison.OrdinalIgnoreCase));

        var storeMethods = typeof(SecretStore).GetMethods().Select(m => m.Name).ToArray();
        Assert.Contains("LoadAsync", storeMethods);
        Assert.Contains("SaveAsync", storeMethods);
        Assert.Contains("DeleteAsync", storeMethods);
        Assert.Contains("ClearAsync", storeMethods);
    }

    [Fact]
    public void Normalize_NormalizesPortalUsernameAndPreservesSavedAt()
    {
        var credential = ValidCredential() with
        {
            Portal = " HTTPS://WEBVPN.HNUST.EDU.CN/ ",
            Username = "  20230001  ",
            CredentialValue = "  __RSA__QUJD  "
        };

        var normalized = credential.Normalize();
        Assert.Equal(WebVpnConstants.PortalHost, normalized.Portal);
        Assert.Equal("20230001", normalized.Username);
        Assert.Equal("__RSA__QUJD", normalized.CredentialValue);
        Assert.Equal(credential.SavedAt, normalized.SavedAt);
    }

    [Fact]
    public void Normalize_RejectsInvalidPortalUsernameCredentialAndFingerprint()
    {
        var badPortal = ValidCredential() with { Portal = "evil.example.com" };
        var portalEx = Assert.Throws<WebVpnValidationException>(() => badPortal.Normalize());
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, portalEx.Message);

        Assert.Throws<WebVpnValidationException>(() => (ValidCredential() with { Username = "  " }).Normalize());
        Assert.Throws<WebVpnValidationException>(() => (ValidCredential() with { CredentialValue = "plain-password" }).Normalize());
        Assert.Throws<WebVpnValidationException>(() => (ValidCredential() with { CredentialValue = "__RSA__" }).Normalize());
        Assert.Throws<WebVpnValidationException>(() => (ValidCredential() with { PublicKeyFingerprint = "sha256:abc" }).Normalize());
        Assert.Throws<WebVpnValidationException>(() => (ValidCredential() with { PublicKeyFingerprint = "" }).Normalize());
    }

    [Fact]
    public async Task InMemoryStore_SaveLoadDeleteClear()
    {
        SecretStore store = new InMemorySecretStore();
        Assert.Null(await store.LoadAsync());

        var credential = ValidCredential();
        await store.SaveAsync(credential);

        var loaded = await store.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal(credential, loaded);

        // Saving again replaces the entry.
        var updated = credential with { Username = "20230002", SavedAt = credential.SavedAt.AddMinutes(1) };
        await store.SaveAsync(updated);
        var reloaded = await store.LoadAsync();
        Assert.NotNull(reloaded);
        Assert.Equal("20230002", reloaded.Username);

        await store.DeleteAsync();
        Assert.Null(await store.LoadAsync());

        await store.SaveAsync(credential);
        await store.ClearAsync();
        Assert.Null(await store.LoadAsync());
    }

    [Fact]
    public async Task InMemoryStore_InvalidSave_ThrowsAndKeepsPreviousEntry()
    {
        SecretStore store = new InMemorySecretStore();
        var valid = ValidCredential();
        await store.SaveAsync(valid);

        await Assert.ThrowsAsync<WebVpnValidationException>(() => store.SaveAsync(valid with { CredentialValue = "password" }));
        await Assert.ThrowsAsync<WebVpnValidationException>(() => store.SaveAsync(valid with { Portal = "other.example.com" }));
        await Assert.ThrowsAsync<WebVpnValidationException>(() => store.SaveAsync(null!));

        var loaded = await store.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal(valid.Username, loaded.Username);
        Assert.Equal(valid.CredentialValue, loaded.CredentialValue);
    }

    [Fact]
    public async Task InMemoryStore_DeleteAndClearOnEmpty_AreSafe()
    {
        SecretStore store = new InMemorySecretStore();
        await store.DeleteAsync();
        await store.ClearAsync();
        Assert.Null(await store.LoadAsync());
    }
}
