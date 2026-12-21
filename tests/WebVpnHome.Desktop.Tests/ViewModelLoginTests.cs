namespace WebVpnHome.Desktop.Tests;

public sealed class ViewModelLoginTests
{
    [Fact]
    public async Task Initialize_PrefillsUsernameAndAutoRenew_FromStoredCredential_AndDisablesAutoRunWithoutCredential()
    {
        var config = TestData.BasicConfig();
        config.Settings.AutoRunOnStart = true;
        await using var ctx = new DesktopTestContext(config);
        await ctx.Vm.InitializeAsync();
        Assert.False(ctx.Vm.HasStoredCredential);
        Assert.False(ctx.Vm.AutoRenewRequested);
        Assert.False(ctx.Vm.Config.Settings.AutoRunOnStart);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.False(saved.Settings.AutoRunOnStart);
        Assert.Equal(0, ctx.CredentialLoginCalls);

        await using var ctx2 = new DesktopTestContext(TestData.BasicConfig());
        await ctx2.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx2.Vm.InitializeAsync();
        Assert.True(ctx2.Vm.HasStoredCredential);
        Assert.True(ctx2.Vm.AutoRenewRequested);
        Assert.Equal(TestData.Username, ctx2.Vm.UsernamePrefill);
        Assert.Equal(TestData.NodeId, ctx2.Vm.Config.CurrentNodeId);
    }

    [Fact]
    public async Task Login_WithAutoRenewRequested_SavesOnlyIntermediateCredential_NoPasswordInConfigOrLogs()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.SetAutoRenewRequestedAsync(true);
        Assert.False(ctx.Vm.HasStoredCredential);

        var result = await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        Assert.Equal(TestData.Ticket, result.Ticket);
        Assert.Equal(TestData.Ticket, ctx.SessionManager.CurrentTicket);
        Assert.Equal(1, ctx.PasswordLoginCalls);
        Assert.True(ctx.Vm.IsLoggedIn);
        Assert.True(ctx.Vm.HasStoredCredential);
        Assert.Equal(LoginUiState.LoggedIn, ctx.Vm.LoginUiState);

        var stored = await ctx.SecretStore.LoadAsync();
        Assert.NotNull(stored);
        Assert.Equal(TestData.Username, stored!.Username);
        Assert.Equal(TestData.CredentialValue, stored.CredentialValue);
        Assert.Equal(TestData.Fingerprint, stored.PublicKeyFingerprint);
        Assert.StartsWith("__RSA__", stored.CredentialValue);
        Assert.Equal(WebVpnConstants.PortalHost, stored.Portal);

        var configJson = await File.ReadAllTextAsync(ctx.ConfigStore.ConfigFilePath);
        Assert.DoesNotContain(TestData.Password, configJson);
        Assert.DoesNotContain("__RSA__", configJson);
        Assert.DoesNotContain(TestData.CredentialValue, configJson);
        Assert.DoesNotContain(TestData.Ticket, configJson);

        var uiJson = await File.ReadAllTextAsync(ctx.UiState.FilePath);
        Assert.DoesNotContain(TestData.Password, uiJson);
        Assert.DoesNotContain("__RSA__", uiJson);
        Assert.Contains(TestData.Username, uiJson);

        var logs = Directory.Exists(ctx.LogDirectory) ? Directory.GetFiles(ctx.LogDirectory) : Array.Empty<string>();
        foreach (var log in logs)
        {
            var text = await File.ReadAllTextAsync(log);
            Assert.DoesNotContain(TestData.Password, text);
            Assert.DoesNotContain("__RSA__", text);
            Assert.DoesNotContain(TestData.Ticket, text);
        }
    }

    [Fact]
    public async Task Login_WithoutAutoRenew_DoesNotSave_AndDeletesOldCredential()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        Assert.True(ctx.Vm.AutoRenewRequested);

        await ctx.Vm.SetAutoRenewRequestedAsync(false);
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.HasStoredCredential);

        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        Assert.True(ctx.Vm.IsLoggedIn);
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.HasStoredCredential);
        Assert.Equal(LoginUiState.LoggedIn, ctx.Vm.LoginUiState);
    }

    [Fact]
    public async Task UncheckAutoRenew_ImmediatelyDeletesSecret_AndDisablesAutoRunOnStart()
    {
        var config = TestData.BasicConfig();
        config.Settings.AutoRunOnStart = true;
        await using var ctx = new DesktopTestContext(config);
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        Assert.True(ctx.Vm.HasStoredCredential);
        Assert.True(ctx.Vm.Config.Settings.AutoRunOnStart);

        await ctx.Vm.SetAutoRenewRequestedAsync(false);
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.HasStoredCredential);
        Assert.False(ctx.Vm.AutoRenewRequested);
        Assert.False(ctx.Vm.Config.Settings.AutoRunOnStart);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.False(saved.Settings.AutoRunOnStart);
        Assert.Contains("取消自动续签", ctx.Vm.Notice!.Text);
    }

    [Fact]
    public async Task Logout_StopsCore_DeletesRuntime_SecretAndClearsSession()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        Assert.True(await ctx.Vm.StartForwardingAsync());
        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.True(ctx.RuntimeStore.Exists);
        Assert.NotNull(ctx.SessionManager.CurrentSession);

        await ctx.Vm.LogoutAsync();
        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.Null(ctx.SessionManager.CurrentSession);
        Assert.Null(ctx.SessionManager.CurrentTicket);
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.HasStoredCredential);
        Assert.False(ctx.Vm.AutoRenewRequested);
        Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.Equal(LoginUiState.NotLoggedIn, ctx.Vm.LoginUiState);
    }

    [Fact]
    public async Task Login_EmptyInputsAndServerFailure_ProduceReadableChineseErrors()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();

        var ex1 = await Assert.ThrowsAsync<WebVpnLoginException>(() => ctx.Vm.LoginAsync("", "pw"));
        Assert.Equal("请输入学号", ex1.Message);
        Assert.Equal("请输入学号", ctx.Vm.LoginFormError);
        var ex2 = await Assert.ThrowsAsync<WebVpnLoginException>(() => ctx.Vm.LoginAsync(TestData.Username, ""));
        Assert.Equal("请输入密码", ex2.Message);
        Assert.Equal(0, ctx.PasswordLoginCalls);

        ctx.PasswordLogin = (_, _, _) => throw new WebVpnLoginException("登录失败：账号或密码错误，或需要验证码（HTTP 401）");
        var ex3 = await Assert.ThrowsAsync<WebVpnLoginException>(() => ctx.Vm.LoginAsync(TestData.Username, TestData.Password));
        Assert.Contains("账号或密码错误", ex3.Message);
        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.Equal(LoginUiState.NotLoggedIn, ctx.Vm.LoginUiState);
        Assert.Contains("账号或密码错误", ctx.Vm.LoginErrorMessage ?? "");
        Assert.Equal(NoticeKind.Error, ctx.Vm.Notice!.Kind);
        Assert.DoesNotContain(TestData.Password, ctx.Vm.Notice.Text);
    }

    [Fact]
    public async Task AutoRunOnStart_WithCredential_LogsInAndStartsCore()
    {
        var config = TestData.BasicConfig();
        config.Settings.AutoRunOnStart = true;
        await using var ctx = new DesktopTestContext(config);
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        ctx.CredentialLogin = (username, credential, _) => Task.FromResult(new LoginResult(TestData.RenewedTicket, credential, username));

        await ctx.Vm.InitializeAsync();
        Assert.True(ctx.Vm.IsLoggedIn);
        Assert.Equal(TestData.RenewedTicket, ctx.SessionManager.CurrentTicket);
        Assert.Equal(1, ctx.CredentialLoginCalls);
        Assert.Equal(0, ctx.PasswordLoginCalls);
        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.True(ctx.RuntimeStore.Exists);
        Assert.Contains("自动登录", ctx.Vm.Notice!.Text);
        Assert.True(ctx.Vm.HasStoredCredential);
    }

    [Fact]
    public async Task AutoRunOnStart_Failure_StaysStoppedAndShowsReason()
    {
        var config = TestData.BasicConfig();
        config.Settings.AutoRunOnStart = true;
        await using var ctx = new DesktopTestContext(config);
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        ctx.CredentialLogin = (_, _, _) => throw new WebVpnLoginException("WebVPN 登录网络错误，请检查网络后重试");

        await ctx.Vm.InitializeAsync();
        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.NotEqual(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.Contains("自动运行失败", ctx.Vm.Notice!.Text);
        Assert.Contains("网络错误", ctx.Vm.Notice.Text);
        Assert.NotNull(await ctx.SecretStore.LoadAsync());
        Assert.Empty(ctx.Launcher.Processes);
    }

    [Fact]
    public async Task AutoRunOnStart_RequiresStoredCredential()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetAutoRunOnStartAsync(true));
        Assert.Equal(DesktopViewModel.AutoRunNeedsCredentialMessage, ex.Message);
        Assert.False(ctx.Vm.Config.Settings.AutoRunOnStart);

        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await using var ctx2 = new DesktopTestContext(TestData.BasicConfig());
        await ctx2.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx2.Vm.InitializeAsync();
        await ctx2.Vm.SetAutoRunOnStartAsync(true);
        Assert.True(ctx2.Vm.Config.Settings.AutoRunOnStart);
        var saved = await ctx2.ConfigStore.LoadAsync();
        Assert.True(saved.Settings.AutoRunOnStart);
    }

    [Fact]
    public async Task CredentialOutdated_DuringRenewal_DeletesSecret_UnchecksAutoRenew_DisablesAutoRun_AndPromptsPassword()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        await ctx.Vm.SetAutoRunOnStartAsync(true);
        Assert.True(await ctx.Vm.StartForwardingAsync());
        Assert.True(ctx.Vm.Config.Settings.AutoRunOnStart);

        ctx.CredentialLogin = (_, _, _) => throw new WebVpnCredentialOutdatedException();
        ctx.Probe = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        var probe = await ctx.SessionManager.ProbeAsync();
        Assert.Equal(SessionProbeResult.Expired, probe);
        await WaitHelper.UntilAsync(() =>
            ctx.Vm.SessionState == SessionState.Expired
            && !ctx.Vm.HasStoredCredential
            && !ctx.Vm.Config.Settings.AutoRunOnStart
            && ctx.Vm.Notice is not null
            && ctx.Vm.Notice.Text.Contains("请重新输入密码", StringComparison.Ordinal));

        Assert.Equal(1, ctx.CredentialLoginCalls);
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.AutoRenewRequested);
        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.Contains(WebVpnConstants.CredentialOutdatedMessage, ctx.Vm.LoginErrorMessage ?? "");
        Assert.Equal(LoginUiState.Expired, ctx.Vm.LoginUiState);
        Assert.False(ctx.Vm.Config.Settings.AutoRunOnStart);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.False(saved.Settings.AutoRunOnStart);
        Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.Contains("登录凭据已失效", ctx.Vm.Notice!.Text);
    }

    [Fact]
    public async Task CredentialRejectedByServer_DuringRenewal_DeletesSecret_AndPromptsPassword()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        Assert.True(await ctx.Vm.StartForwardingAsync());

        ctx.CredentialLogin = (_, _, _) => throw new WebVpnLoginException("登录失败：账号或密码错误，或需要验证码（HTTP 401）");
        ctx.Probe = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        await ctx.SessionManager.ProbeAsync();
        await WaitHelper.UntilAsync(() =>
            ctx.Vm.SessionState == SessionState.Expired
            && !ctx.Vm.HasStoredCredential
            && ctx.Vm.LoginErrorMessage is not null
            && ctx.Vm.LoginErrorMessage.Contains("请重新输入密码", StringComparison.Ordinal));

        Assert.Equal(1, ctx.CredentialLoginCalls);
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.AutoRenewRequested);
        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
    }

    [Fact]
    public async Task CredentialRenewal_NetworkError_KeepsStoredCredential_AndPausesOnlyAfterFailures()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        await ctx.Vm.SetAutoRunOnStartAsync(true);
        Assert.True(await ctx.Vm.StartForwardingAsync());

        ctx.CredentialLogin = (_, _, _) => throw new WebVpnLoginException("WebVPN 登录网络错误，请检查网络后重试");
        ctx.Probe = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        await ctx.SessionManager.ProbeAsync();
        Assert.Equal(SessionState.Failed, ctx.Vm.SessionState);
        Assert.NotNull(await ctx.SecretStore.LoadAsync());
        Assert.True(ctx.Vm.HasStoredCredential);
        Assert.True(ctx.Vm.AutoRenewRequested);
        Assert.True(ctx.Vm.Config.Settings.AutoRunOnStart);
        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.Equal(1, ctx.CredentialLoginCalls);
        Assert.Contains("正在等待自动续签", ctx.Vm.LoginErrorMessage ?? "");

        // Manual retry within the 60-second minimum interval is rejected without a new attempt.
        var retried = await ctx.Vm.RetryRenewalAsync();
        Assert.False(retried);
        Assert.Equal(1, ctx.CredentialLoginCalls);
        Assert.True(ctx.Vm.HasStoredCredential);
    }

    [Fact]
    public async Task RetryRenewal_WithoutCredential_AsksForPassword()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        var ok = await ctx.Vm.RetryRenewalAsync();
        Assert.False(ok);
        Assert.Contains("重新输入密码", ctx.Vm.LoginFormError ?? "");
        Assert.Equal(0, ctx.CredentialLoginCalls);
    }
}
