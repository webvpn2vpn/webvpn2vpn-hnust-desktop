using System.Security.AccessControl;
using System.Security.Principal;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

public sealed class RuntimeConfigStoreTests
{
    [Fact]
    public async Task Write_Overwrite_Delete_IsAtomicAndLeavesNoTempFiles()
    {
        using var temp = new TempDirectory();
        var runtimeDir = temp.Combine("runtime");
        var store = new RuntimeConfigStore(runtimeDir);
        var first = "{\"log\":{\"level\":\"warn\"},\"value\":\"first\"}";
        var second = "{\"log\":{\"level\":\"warn\"},\"value\":\"second\"}";

        Assert.False(store.Exists);
        var path = await store.WriteAsync(first);

        Assert.Equal(store.ConfigPath, path);
        Assert.True(store.Exists);
        Assert.Equal(first, await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(runtimeDir, "*.tmp"));

        await store.WriteAsync(second);
        Assert.Equal(second, await File.ReadAllTextAsync(store.ConfigPath));
        var entries = Directory.GetFiles(runtimeDir);
        Assert.Single(entries);
        Assert.Equal(store.ConfigPath, entries[0]);

        store.Delete();
        Assert.False(store.Exists);
        Assert.False(File.Exists(store.ConfigPath));
        Assert.Empty(Directory.GetFiles(runtimeDir, "*.tmp"));

        store.Delete();
        Assert.False(store.Exists);
    }

    [Fact]
    public async Task Write_DeletesStaleTempFiles_OnDelete()
    {
        using var temp = new TempDirectory();
        var runtimeDir = temp.Combine("runtime");
        var store = new RuntimeConfigStore(runtimeDir);
        Directory.CreateDirectory(runtimeDir);
        var stale = Path.Combine(runtimeDir, "runtime-config.json.deadbeef.tmp");
        await File.WriteAllTextAsync(stale, "stale");

        store.Delete();

        Assert.False(File.Exists(stale));
    }

    [Fact]
    public async Task Write_EmptyConfig_IsRejectedInChinese()
    {
        using var temp = new TempDirectory();
        var store = new RuntimeConfigStore(temp.Combine("runtime"));

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => store.WriteAsync("  "));

        Assert.Contains("运行期配置", ex.Message);
    }

    [Fact]
    public async Task Write_Failure_DoesNotLeakConfigContent()
    {
        using var temp = new TempDirectory();
        var blocker = temp.Combine("not-a-directory");
        await File.WriteAllTextAsync(blocker, "x");
        var store = new RuntimeConfigStore(blocker);
        const string secretTicket = "wrdvpn1-ULTRA-SECRET-TICKET";
        var json = "{\"Cookie\":\"" + WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost) + "=" + secretTicket + "\"}";

        var ex = await Assert.ThrowsAsync<WebVpnConfigException>(() => store.WriteAsync(json));

        Assert.Contains("运行期配置", ex.Message);
        Assert.DoesNotContain(secretTicket, ex.Message);
        Assert.DoesNotContain("Cookie", ex.Message);
        Assert.DoesNotContain("wengine_vpn_ticket", ex.Message);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public async Task Write_AppliesPrivatePermissions()
    {
        using var temp = new TempDirectory();
        var runtimeDir = temp.Combine("runtime");
        var store = new RuntimeConfigStore(runtimeDir);

        await store.WriteAsync("{}");

        Assert.True(Directory.Exists(runtimeDir));
        Assert.True(File.Exists(store.ConfigPath));
        if (OperatingSystem.IsWindows())
        {
#pragma warning disable CA1416 // Guarded by OperatingSystem.IsWindows(); analyzer does not flow through ACL lambdas.
            // Windows: current-user-only ACL is applied best effort; verify the protected ACE when supported.
            var user = WindowsIdentity.GetCurrent().User;
            Assert.NotNull(user);

            var dirSecurity = new DirectoryInfo(runtimeDir).GetAccessControl();
            Assert.True(dirSecurity.AreAccessRulesProtected);
            var dirRules = dirSecurity.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.Contains(dirRules, r => r.IdentityReference.Equals(user) && r.AccessControlType == AccessControlType.Allow);
            Assert.DoesNotContain(dirRules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)));

            var fileSecurity = new FileInfo(store.ConfigPath).GetAccessControl();
            Assert.True(fileSecurity.AreAccessRulesProtected);
            var fileRules = fileSecurity.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.Contains(fileRules, r => r.IdentityReference.Equals(user) && r.AccessControlType == AccessControlType.Allow);
            Assert.DoesNotContain(fileRules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)));
#pragma warning restore CA1416
        }
        else
        {
            // POSIX 0700 directory and 0600 file (not executed on Windows; marked in the handoff report).
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(runtimeDir));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(store.ConfigPath));
        }
    }
}
