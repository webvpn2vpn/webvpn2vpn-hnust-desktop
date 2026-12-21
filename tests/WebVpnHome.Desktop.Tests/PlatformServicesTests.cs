using Microsoft.Win32;

namespace WebVpnHome.Desktop.Tests;

public sealed class PlatformServicesTests
{
    [Fact]
    public void AnsiSanitizer_StripsCsiOscAndControlCharacters()
    {
        var raw = "\u001b[36mINFO\u001b[0m started\n\u001b[31mFATAL\u001b[0m bind: address already in use\u001b]0;title\u0007 tail\u0008";
        var clean = AnsiTextSanitizer.Clean(raw);
        Assert.Equal(-1, clean.IndexOf((char)0x1B));
        Assert.DoesNotContain("[36m", clean);
        Assert.DoesNotContain("[0m", clean);
        Assert.DoesNotContain("[31m", clean);
        Assert.DoesNotContain("title", clean);
        Assert.Contains("INFO started", clean);
        Assert.Contains("FATAL bind: address already in use", clean);
        Assert.Contains("tail", clean);
        Assert.Equal("", AnsiTextSanitizer.Clean(null));
        Assert.Equal("普通中文", AnsiTextSanitizer.Clean("普通中文"));
    }

    [Fact]
    public void CorePathService_DefaultAndValidation_BehaveAsExpected()
    {
        using var temp = new TempDirectory();
        var defaultPath = CorePathService.DefaultCorePath(temp.DirectoryPath);
        Assert.Equal(Path.Combine(temp.DirectoryPath, "core", CorePathService.BinaryName), defaultPath);

        Assert.False(CorePathService.Validate("", out var emptyError));
        Assert.Contains("内核路径", emptyError);
        Assert.False(CorePathService.Validate(Path.Combine(temp.DirectoryPath, "missing.exe"), out var missingError));
        Assert.Equal(CorePathService.MissingMessage, missingError);

        var file = temp.Combine("custom-sing-box");
        File.WriteAllText(file, "binary");
        Assert.True(CorePathService.Validate(file, out var okError));
        Assert.Equal("", okError);

        var custom = Path.Combine(temp.DirectoryPath, "my-core");
        Assert.Equal(custom, CorePathService.ResolveEffectivePath(custom, temp.DirectoryPath));
        Assert.Equal(defaultPath, CorePathService.ResolveEffectivePath("", temp.DirectoryPath));

        Directory.CreateDirectory(Path.Combine(temp.DirectoryPath, "core"));
        File.WriteAllText(defaultPath, "binary");
        Assert.Equal(defaultPath, CorePathService.ResolveEffectivePath("", temp.DirectoryPath));
    }

    [Fact]
    public void CorePathService_EnvFallback_UsedOnlyWhenPackagedDefaultMissing()
    {
        using var temp = new TempDirectory();
        var previous = Environment.GetEnvironmentVariable(CorePathService.EnvOverrideName);
        try
        {
            var envPath = Path.Combine(temp.DirectoryPath, "env-sing-box");
            Environment.SetEnvironmentVariable(CorePathService.EnvOverrideName, envPath);
            Assert.Equal(envPath, CorePathService.ResolveEffectivePath("", temp.DirectoryPath));

            var defaultPath = CorePathService.DefaultCorePath(temp.DirectoryPath);
            Directory.CreateDirectory(Path.GetDirectoryName(defaultPath)!);
            File.WriteAllText(defaultPath, "binary");
            Assert.Equal(defaultPath, CorePathService.ResolveEffectivePath("", temp.DirectoryPath));
        }
        finally
        {
            Environment.SetEnvironmentVariable(CorePathService.EnvOverrideName, previous);
        }
    }

    [Fact]
    public async Task CoreInfoService_ReadsManifest_AndReturnsNullWhenBinaryMissing()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.DirectoryPath, "core-manifest.json"), "{\"version\":\"9.9.9\"}");
        Assert.Equal("9.9.9", CoreInfoService.ReadManifestVersion(temp.DirectoryPath));
        Assert.Null(await CoreInfoService.GetInstalledVersionAsync(Path.Combine(temp.DirectoryPath, "missing")));
    }

    [Fact]
    public void AutoStartService_WindowsHkcuRun_RegistersAndRemovesCurrentUserEntry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var valueName = "WebVpnHome.Desktop.Tests." + Guid.NewGuid().ToString("N");
        var service = new AutoStartService(valueName);
        const string exe = @"C:\fake\WebVpnHome.Desktop.exe";
        try
        {
            service.SetEnabled(true, exe);
            Assert.True(service.IsEnabled());
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false))
            {
                Assert.Equal($"\"{exe}\"", key?.GetValue(valueName) as string);
            }

            service.SetEnabled(false, exe);
            Assert.False(service.IsEnabled());
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false))
            {
                Assert.Null(key?.GetValue(valueName));
            }
        }
        finally
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                key?.DeleteValue(valueName, throwOnMissingValue: false);
            }
            catch
            {
                // best effort cleanup
            }
        }
    }

    [Fact]
    public void SingleInstanceGuard_SecondAcquireFails_AndSignalActivatesPrimary()
    {
        var appId = "Test-" + Guid.NewGuid().ToString("N");
        var activated = new ManualResetEventSlim(false);
        var primary = SingleInstanceGuard.TryBecomePrimary(appId, () => activated.Set(), out var guard);
        Assert.True(primary);
        Assert.NotNull(guard);
        try
        {
            var second = SingleInstanceGuard.TryBecomePrimary(appId, () => { }, out var secondGuard);
            Assert.False(second);
            Assert.Null(secondGuard);

            Assert.True(SingleInstanceGuard.SignalExisting(appId));
            Assert.True(activated.Wait(3000));
        }
        finally
        {
            guard!.Dispose();
        }

        // After the primary releases its lock a new primary can be elected.
        var again = SingleInstanceGuard.TryBecomePrimary(appId, () => { }, out var guardAgain);
        try
        {
            Assert.True(again);
        }
        finally
        {
            guardAgain?.Dispose();
        }
    }

    [Fact]
    public async Task CredentialGuard_DeletesSecretOnOutdatedAndRejected_ButNotOnNetworkErrors()
    {
        var store = new InMemorySecretStore();
        await store.SaveAsync(TestData.StoredCredential());
        var outdatedEvents = new List<CredentialInvalidatedEventArgs>();

        var guard = new CredentialLoginGuard(
            (_, _, _) => throw new WebVpnCredentialOutdatedException(),
            store);
        guard.CredentialInvalidated += (_, e) => outdatedEvents.Add(e);

        await Assert.ThrowsAsync<WebVpnCredentialOutdatedException>(() =>
            guard.LoginAsync(TestData.Username, new WebVpnCredential(TestData.CredentialValue, TestData.Fingerprint), CancellationToken.None));
        Assert.Null(await store.LoadAsync());
        var outdated = Assert.Single(outdatedEvents);
        Assert.True(outdated.Outdated);
        Assert.Equal(WebVpnConstants.CredentialOutdatedMessage, outdated.Message);

        await store.SaveAsync(TestData.StoredCredential());
        var rejectedEvents = new List<CredentialInvalidatedEventArgs>();
        var rejectedGuard = new CredentialLoginGuard(
            (_, _, _) => throw new WebVpnLoginException("登录失败：账号或密码错误，或需要验证码（HTTP 401）"),
            store);
        rejectedGuard.CredentialInvalidated += (_, e) => rejectedEvents.Add(e);
        await Assert.ThrowsAsync<WebVpnLoginException>(() =>
            rejectedGuard.LoginAsync(TestData.Username, new WebVpnCredential(TestData.CredentialValue, TestData.Fingerprint), CancellationToken.None));
        Assert.Null(await store.LoadAsync());
        Assert.Single(rejectedEvents);
        Assert.False(rejectedEvents[0].Outdated);

        await store.SaveAsync(TestData.StoredCredential());
        var networkEvents = new List<CredentialInvalidatedEventArgs>();
        var networkGuard = new CredentialLoginGuard(
            (_, _, _) => throw new WebVpnLoginException("WebVPN 登录网络错误，请检查网络后重试"),
            store);
        networkGuard.CredentialInvalidated += (_, e) => networkEvents.Add(e);
        await Assert.ThrowsAsync<WebVpnLoginException>(() =>
            networkGuard.LoginAsync(TestData.Username, new WebVpnCredential(TestData.CredentialValue, TestData.Fingerprint), CancellationToken.None));
        Assert.NotNull(await store.LoadAsync());
        Assert.Empty(networkEvents);

        var okGuard = new CredentialLoginGuard(
            (username, credential, _) => Task.FromResult(new LoginResult(TestData.RenewedTicket, credential, username)),
            store);
        var result = await okGuard.LoginAsync(TestData.Username, new WebVpnCredential(TestData.CredentialValue, TestData.Fingerprint), CancellationToken.None);
        Assert.Equal(TestData.RenewedTicket, result.Ticket);
        Assert.NotNull(await store.LoadAsync());
    }
}
