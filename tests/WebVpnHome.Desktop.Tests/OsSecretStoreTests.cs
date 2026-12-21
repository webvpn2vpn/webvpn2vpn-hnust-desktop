using System.Text;

namespace WebVpnHome.Desktop.Tests;

public sealed class OsSecretStoreTests
{
    private static string TempSecretPath(TempDirectory temp) => temp.Combine("secrets", "credential.dat");

    [Fact]
    public async Task SaveLoadDeleteClear_RoundTrips_WithDpapiOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var path = TempSecretPath(temp);
        var store = new OsSecretStore(path);

        Assert.Null(await store.LoadAsync());
        await store.DeleteAsync();
        await store.ClearAsync();

        var credential = TestData.StoredCredential();
        await store.SaveAsync(credential);
        Assert.True(File.Exists(path));

        var loaded = await store.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal(WebVpnConstants.PortalHost, loaded!.Portal);
        Assert.Equal(TestData.Username, loaded.Username);
        Assert.Equal(TestData.CredentialValue, loaded.CredentialValue);
        Assert.Equal(TestData.Fingerprint, loaded.PublicKeyFingerprint);

        await store.DeleteAsync();
        Assert.False(File.Exists(path));
        Assert.Null(await store.LoadAsync());

        await store.SaveAsync(credential);
        await store.ClearAsync();
        Assert.Null(await store.LoadAsync());
    }

    [Fact]
    public async Task SavedFile_IsProtectedBlob_AndContainsNoPlaintextCredentialOrUsername()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var path = TempSecretPath(temp);
        var store = new OsSecretStore(path);
        await store.SaveAsync(TestData.StoredCredential());

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.NotEmpty(bytes);
        var latin = Encoding.Latin1.GetString(bytes);
        var utf8 = Encoding.UTF8.GetString(bytes);
        foreach (var marker in new[] { "__RSA__", "FAKECREDENTIAL", TestData.Username, TestData.Password, "CredentialValue", "credential" })
        {
            Assert.DoesNotContain(marker, latin, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, utf8, StringComparison.Ordinal);
        }

        // DPAPI blob is binary and starts with version/header bytes rather than JSON.
        Assert.False(bytes.Length > 2 && bytes[0] == (byte)'{' && bytes[1] == (byte)'"');
    }

    [Fact]
    public async Task Save_InvalidCredential_IsRejected_AndKeepsPreviousEntry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var store = new OsSecretStore(TempSecretPath(temp));
        await store.SaveAsync(TestData.StoredCredential());

        await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            store.SaveAsync(TestData.StoredCredential(credentialValue: "plain-password")));
        await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            store.SaveAsync(TestData.StoredCredential(username: "  ")));

        var loaded = await store.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal(TestData.CredentialValue, loaded!.CredentialValue);
    }

    [Fact]
    public async Task Load_CorruptedFile_ThrowsChineseError_AndNeverReturnsPlaintext()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var path = TempSecretPath(temp);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{\"Username\":\"2024001\",\"CredentialValue\":\"__RSA__leak\"}");

        var store = new OsSecretStore(path);
        var ex = await Assert.ThrowsAsync<SecretStoreException>(() => store.LoadAsync());
        Assert.Contains("安全存储", ex.Message);
        Assert.DoesNotContain("__RSA__", ex.Message);
        Assert.DoesNotContain("leak", ex.Message);
    }

    [Fact]
    public async Task ProtectFailure_ProducesUnavailableMessage_AndNoPlaintextFallback()
    {
        using var temp = new TempDirectory();
        var path = TempSecretPath(temp);
        var store = new OsSecretStore(
            path,
            protect: _ => throw new SecretStoreException(OsSecretStore.UnavailableMessage),
            unprotect: _ => throw new SecretStoreException(OsSecretStore.UnavailableMessage));

        var ex = await Assert.ThrowsAsync<SecretStoreException>(() => store.SaveAsync(TestData.StoredCredential()));
        Assert.Equal("此系统无法安全保存登录凭据", ex.Message);
        Assert.False(File.Exists(path));
        var leftovers = Directory.Exists(Path.GetDirectoryName(path))
            ? Directory.GetFiles(Path.GetDirectoryName(path)!)
            : Array.Empty<string>();
        Assert.Empty(leftovers);
    }

    [Fact]
    public async Task Save_NormalizesEmptyPortalToFixedPortal()
    {
        using var temp = new TempDirectory();
        var store = new OsSecretStore(
            TempSecretPath(temp),
            protect: bytes => bytes,
            unprotect: bytes => bytes);
        var credential = TestData.StoredCredential() with { Portal = "" };
        await store.SaveAsync(credential);
        var loaded = await store.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal(WebVpnConstants.PortalHost, loaded!.Portal);

        // Custom protect/unprotect overrides never write plaintext when using the real DPAPI protect functions;
        // this test only verifies normalization with injected transforms.
    }
}
