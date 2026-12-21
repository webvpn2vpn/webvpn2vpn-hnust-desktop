using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

public sealed class WebVpnSessionManagerTests
{
    [Fact]
    public void Defaults_AndBackoffSchedule_MatchSpecifiedParameters()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), WebVpnSessionManager.DefaultProbeInterval);
        Assert.Equal(TimeSpan.FromSeconds(60), WebVpnSessionManager.DefaultMinLoginInterval);
        Assert.Equal(3, WebVpnSessionManager.DefaultMaxConsecutiveFailures);
        Assert.Equal(
            new[]
            {
                TimeSpan.FromMinutes(1),
                TimeSpan.FromMinutes(2),
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(10),
                TimeSpan.FromMinutes(20),
                TimeSpan.FromMinutes(30)
            },
            WebVpnSessionManager.DefaultFailureBackoff);

        Assert.Equal(TimeSpan.FromMinutes(1), WebVpnSessionManager.GetFailureBackoff(1));
        Assert.Equal(TimeSpan.FromMinutes(2), WebVpnSessionManager.GetFailureBackoff(2));
        Assert.Equal(TimeSpan.FromMinutes(5), WebVpnSessionManager.GetFailureBackoff(3));
        Assert.Equal(TimeSpan.FromMinutes(10), WebVpnSessionManager.GetFailureBackoff(4));
        Assert.Equal(TimeSpan.FromMinutes(20), WebVpnSessionManager.GetFailureBackoff(5));
        Assert.Equal(TimeSpan.FromMinutes(30), WebVpnSessionManager.GetFailureBackoff(6));
        Assert.Equal(TimeSpan.FromMinutes(30), WebVpnSessionManager.GetFailureBackoff(7));
    }

    [Fact]
    public async Task Probe_Valid_DoesNotLogin_AndClearsNetworkAnomalyAfterUnreachable()
    {
        await using var h = new SessionHarness();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.SetLoggedIn();
        var results = new Queue<SessionProbeResult>(new[]
        {
            SessionProbeResult.Unreachable,
            SessionProbeResult.Valid
        });
        h.ProbeHandler = (_, _) => Task.FromResult(results.Dequeue());

        var first = await h.Manager.ProbeAsync();

        Assert.Equal(SessionProbeResult.Unreachable, first);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.True(h.Manager.HasNetworkAnomaly);
        Assert.Contains("网络异常", h.Manager.NetworkAnomalyMessage);
        Assert.Contains("网络异常", h.Manager.StatusMessage);
        Assert.NotNull(h.Manager.CurrentSession);
        Assert.Equal(TestData.Ticket, h.Manager.CurrentSession!.Ticket);
        Assert.Equal(0, h.CredentialLoginCallCount);
        Assert.Equal(0, h.StopCoreCallCount);
        Assert.Equal(0, h.CredentialProviderCallCount);
        Assert.Equal(0, h.RestartCallCount);

        var second = await h.Manager.ProbeAsync();

        Assert.Equal(SessionProbeResult.Valid, second);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.False(h.Manager.HasNetworkAnomaly);
        Assert.Null(h.Manager.NetworkAnomalyMessage);
        Assert.Null(h.Manager.LastError);
        Assert.Equal("已登录", h.Manager.StatusMessage);
        Assert.Equal(2, h.ProbeCallCount);
        Assert.Equal(0, h.CredentialLoginCallCount);
        Assert.Equal(0, h.StopCoreCallCount);
    }

    [Fact]
    public async Task Probe_Expired_NoStoredCredential_StopsCoreClearsSessionAndPromptsRelogin()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        var result = await h.Manager.ProbeAsync();

        Assert.Equal(SessionProbeResult.Expired, result);
        Assert.Equal(SessionState.Expired, h.Manager.State);
        Assert.Null(h.Manager.CurrentSession);
        Assert.Null(h.Manager.CurrentTicket);
        Assert.Equal(0, h.CredentialLoginCallCount);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(0, h.RestartCallCount);
        Assert.Contains("登录已过期，请重新登录", h.Manager.LastError);
        Assert.Contains("登录已过期，请重新登录", h.Manager.StatusMessage);
        Assert.False(h.Manager.AutoRenewalPaused);
        Assert.Null(h.Manager.NextRetryAt);
        Assert.Equal(SessionProbeResult.Expired, h.Manager.LastProbeResult);
    }

    [Fact]
    public async Task Probe_Expired_WithStoredCredential_RenewsSessionAndInvokesRestart()
    {
        await using var h = new SessionHarness();
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        var result = await h.Manager.ProbeAsync();

        Assert.Equal(SessionProbeResult.Expired, result);
        Assert.Equal(1, h.ProbeCallCount);
        Assert.Equal(TestData.Ticket, h.ProbeTickets[0]);
        Assert.Equal(1, h.CredentialLoginCallCount);
        var attempt = Assert.Single(h.CredentialAttempts);
        Assert.Equal(TestData.Username, attempt.Username);
        Assert.Equal(TestData.CredentialValue, attempt.CredentialValue);
        Assert.Equal(TestData.Fingerprint, attempt.Fingerprint);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.Null(h.Manager.LastError);
        Assert.NotNull(h.Manager.CurrentSession);
        Assert.Equal(TestData.NewTicket, h.Manager.CurrentSession!.Ticket);
        Assert.Equal(TestData.Username, h.Manager.CurrentSession.Username);
        Assert.Equal(h.Clock.UtcNow, h.Manager.LastRenewedAt);
        Assert.Equal(h.Clock.UtcNow, h.Manager.CurrentSession.AcquiredAt);
        Assert.Equal(0, h.Manager.ConsecutiveFailures);
        Assert.False(h.Manager.AutoRenewalPaused);
        Assert.Null(h.Manager.NextRetryAt);
        Assert.Equal(1, h.RestartCallCount);
        Assert.Equal(TestData.NewTicket, Assert.Single(h.RestartSessions).Ticket);
        Assert.Equal(0, h.StopCoreCallCount);
    }

    [Fact]
    public async Task Probe_Expired_NormalizesStoredCredentialBeforeLogin()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(new StoredLoginCredential
        {
            Portal = "https://WEBVPN.HNUST.EDU.CN/",
            Username = "  " + TestData.Username + "  ",
            CredentialValue = "  __RSA__PADDED-VALUE  ",
            PublicKeyFingerprint = TestData.Fingerprint
        });
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        await h.Manager.ProbeAsync();

        Assert.Equal(1, h.CredentialLoginCallCount);
        var attempt = Assert.Single(h.CredentialAttempts);
        Assert.Equal(TestData.Username, attempt.Username);
        Assert.Equal("__RSA__PADDED-VALUE", attempt.CredentialValue);
        Assert.Equal(TestData.Fingerprint, attempt.Fingerprint);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
    }

    [Fact]
    public async Task Probe_Expired_StoredCredentialOutdated_StopsCorePromptsRelogin_NoAutoRetry()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        h.CredentialLoginHandler = (_, _, _) => throw new WebVpnCredentialOutdatedException();

        await h.Manager.ProbeAsync();

        Assert.Equal(1, h.CredentialLoginCallCount);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(0, h.RestartCallCount);
        Assert.Equal(SessionState.Expired, h.Manager.State);
        Assert.Null(h.Manager.CurrentSession);
        Assert.True(h.Manager.AutoRenewalPaused);
        Assert.Null(h.Manager.NextRetryAt);
        Assert.Contains("登录已过期，请重新登录", h.Manager.LastError);
        Assert.Contains("登录凭据已失效，请重新输入密码", h.Manager.LastError);

        h.Clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(30);
        Assert.Equal(1, h.CredentialLoginCallCount);
        Assert.Equal(SessionState.Expired, h.Manager.State);
    }

    [Fact]
    public async Task Probe_Expired_InvalidStoredCredential_RejectedBeforeAnyLogin()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential(credentialValue: "plaintext-not-allowed"));
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        await h.Manager.ProbeAsync();

        Assert.Equal(0, h.CredentialLoginCallCount);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(SessionState.Expired, h.Manager.State);
        Assert.Null(h.Manager.CurrentSession);
        Assert.Contains("登录已过期，请重新登录", h.Manager.LastError);
        Assert.Contains("登录凭据已失效，请重新输入密码", h.Manager.LastError);
        Assert.True(h.Manager.AutoRenewalPaused);
    }

    [Fact]
    public async Task Probe_Expired_CredentialForAnotherUser_IsRejectedBeforeLogin()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential(username: "other-user"));
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        await h.Manager.ProbeAsync();

        Assert.Equal(0, h.CredentialLoginCallCount);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(SessionState.Expired, h.Manager.State);
        Assert.Contains("登录凭据已失效，请重新输入密码", h.Manager.LastError);
    }

    [Fact]
    public async Task Probe_Expired_ServerRejectsCredential_StopsCoreAndPromptsRelogin()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        h.CredentialLoginHandler = (_, _, _) =>
            throw new WebVpnLoginException("登录失败：账号或密码错误，或需要验证码（HTTP 200）");

        await h.Manager.ProbeAsync();

        Assert.Equal(1, h.CredentialLoginCallCount);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(SessionState.Expired, h.Manager.State);
        Assert.Null(h.Manager.CurrentSession);
        Assert.Contains("登录已过期，请重新登录", h.Manager.LastError);
        Assert.Contains("登录凭据已失效，请重新输入密码", h.Manager.LastError);
        Assert.True(h.Manager.AutoRenewalPaused);

        h.Clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(30);
        Assert.Equal(1, h.CredentialLoginCallCount);
    }

    [Fact]
    public async Task Probe_Expired_RetryableFailures_Backoff1And2Minutes_PauseAfterThree_ThenManualRetrySucceeds()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        var attempts = 0;
        h.CredentialLoginHandler = (username, credential, _) =>
        {
            var attempt = Interlocked.Increment(ref attempts);
            if (attempt <= 3)
            {
                throw new WebVpnLoginException("WebVPN 登录网络错误，请检查网络后重试");
            }

            return Task.FromResult(new LoginResult(TestData.NewTicket, credential, username));
        };

        await h.Manager.ProbeAsync();

        Assert.Equal(1, h.CredentialLoginCallCount);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(SessionState.Failed, h.Manager.State);
        Assert.Null(h.Manager.CurrentSession);
        Assert.Equal(1, h.Manager.ConsecutiveFailures);
        Assert.Equal(TimeSpan.FromMinutes(1), h.Manager.LastFailureBackoff);
        Assert.Equal(h.Clock.UtcNow.AddMinutes(1), h.Manager.NextRetryAt);
        Assert.Contains("登录已过期，请重新登录", h.Manager.LastError);
        Assert.Contains("正在等待自动续签", h.Manager.LastError);

        h.Clock.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(30);
        Assert.Equal(1, h.CredentialLoginCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.WaitForCredentialLoginCallsAsync(2);
        await TestWait.UntilAsync(() => h.Manager.ConsecutiveFailures == 2 && h.Manager.NextRetryAt == h.Clock.UtcNow.AddMinutes(2));
        Assert.Equal(SessionState.Failed, h.Manager.State);
        Assert.Equal(2, h.StopCoreCallCount);
        Assert.Equal(TimeSpan.FromMinutes(2), h.Manager.LastFailureBackoff);
        Assert.Contains("第 2 次失败", h.Manager.LastError);

        h.Clock.Advance(TimeSpan.FromMinutes(2));
        await h.WaitForCredentialLoginCallsAsync(3);
        await TestWait.UntilAsync(() => h.Manager.State == SessionState.Paused);

        Assert.Equal(3, h.CredentialLoginCallCount);
        Assert.Equal(3, h.StopCoreCallCount);
        Assert.Equal(3, h.Manager.ConsecutiveFailures);
        Assert.True(h.Manager.AutoRenewalPaused);
        Assert.Null(h.Manager.NextRetryAt);
        Assert.Equal(TimeSpan.FromMinutes(5), h.Manager.LastFailureBackoff);
        Assert.Contains("登录已过期，请重新登录", h.Manager.LastError);
        Assert.Contains("已暂停自动续签", h.Manager.LastError);
        Assert.Contains("手动重试", h.Manager.LastError);

        // Manual retry within 60 seconds of the last attempt is rejected without calling login.
        var tooSoon = await h.Manager.RetryRenewalAsync();
        Assert.False(tooSoon);
        Assert.Equal(3, h.CredentialLoginCallCount);

        h.Clock.Advance(TimeSpan.FromMinutes(30));
        await Task.Delay(30);
        Assert.Equal(3, h.CredentialLoginCallCount);
        Assert.Equal(SessionState.Paused, h.Manager.State);

        var retried = await h.Manager.RetryRenewalAsync();
        Assert.True(retried);
        Assert.Equal(4, h.CredentialLoginCallCount);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.Null(h.Manager.LastError);
        Assert.Equal(TestData.NewTicket, h.Manager.CurrentSession!.Ticket);
        Assert.Equal(0, h.Manager.ConsecutiveFailures);
        Assert.False(h.Manager.AutoRenewalPaused);
        Assert.Null(h.Manager.NextRetryAt);
        Assert.Equal(1, h.RestartCallCount);
        Assert.Equal(3, h.StopCoreCallCount);
    }

    [Fact]
    public async Task ManualRetry_RespectsMinInterval_AndContinuesBackoffSequence_5_10_20_30()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        h.CredentialLoginHandler = (_, _, _) =>
            throw new WebVpnLoginException("WebVPN 登录网络错误，请检查网络后重试");

        await h.Manager.ProbeAsync();
        Assert.Equal(TimeSpan.FromMinutes(1), h.Manager.LastFailureBackoff);

        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await h.WaitForCredentialLoginCallsAsync(2);
        await TestWait.UntilAsync(() => h.Manager.ConsecutiveFailures == 2 && h.Manager.State == SessionState.Failed);
        Assert.Equal(TimeSpan.FromMinutes(2), h.Manager.LastFailureBackoff);

        h.Clock.Advance(TimeSpan.FromMinutes(2));
        await h.WaitForCredentialLoginCallsAsync(3);
        await TestWait.UntilAsync(() => h.Manager.State == SessionState.Paused);
        Assert.Equal(TimeSpan.FromMinutes(5), h.Manager.LastFailureBackoff);
        Assert.Null(h.Manager.NextRetryAt);

        // Immediately after the third failure: manual retry blocked by the 60-second minimum interval.
        Assert.False(await h.Manager.RetryRenewalAsync());
        Assert.Equal(3, h.CredentialLoginCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(await h.Manager.RetryRenewalAsync());
        Assert.Equal(3, h.CredentialLoginCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(await h.Manager.RetryRenewalAsync());
        await h.WaitForCredentialLoginCallsAsync(4);
        await TestWait.UntilAsync(() => h.Manager.ConsecutiveFailures == 4 && h.Manager.State == SessionState.Paused);
        Assert.Equal(TimeSpan.FromMinutes(10), h.Manager.LastFailureBackoff);
        Assert.Null(h.Manager.NextRetryAt);

        h.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.False(await h.Manager.RetryRenewalAsync());
        await h.WaitForCredentialLoginCallsAsync(5);
        await TestWait.UntilAsync(() => h.Manager.ConsecutiveFailures == 5);
        Assert.Equal(TimeSpan.FromMinutes(20), h.Manager.LastFailureBackoff);

        h.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.False(await h.Manager.RetryRenewalAsync());
        await h.WaitForCredentialLoginCallsAsync(6);
        await TestWait.UntilAsync(() => h.Manager.ConsecutiveFailures == 6);
        Assert.Equal(TimeSpan.FromMinutes(30), h.Manager.LastFailureBackoff);

        h.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.False(await h.Manager.RetryRenewalAsync());
        await h.WaitForCredentialLoginCallsAsync(7);
        await TestWait.UntilAsync(() => h.Manager.ConsecutiveFailures == 7);
        Assert.Equal(TimeSpan.FromMinutes(30), h.Manager.LastFailureBackoff);
        Assert.True(h.Manager.AutoRenewalPaused);
    }

    [Fact]
    public async Task Renewal_EnforcesMinLoginIntervalBetweenAttempts()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);

        await h.Manager.ProbeAsync();
        Assert.Equal(1, h.CredentialLoginCallCount);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.Equal(1, h.RestartCallCount);

        // A second expiry immediately after a successful renewal must not attempt another login
        // until 60 seconds have elapsed since the previous attempt.
        await h.Manager.ProbeAsync();
        Assert.Equal(1, h.CredentialLoginCallCount);
        Assert.Equal(1, h.RestartCallCount);
        Assert.Equal(SessionState.Failed, h.Manager.State);
        Assert.Equal(h.Clock.UtcNow.AddSeconds(60), h.Manager.NextRetryAt);
        Assert.Contains("等待自动续签", h.Manager.LastError);
        Assert.Equal(1, h.StopCoreCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(30);
        Assert.Equal(1, h.CredentialLoginCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.WaitForCredentialLoginCallsAsync(2);
        await TestWait.UntilAsync(() => h.Manager.State == SessionState.LoggedIn);
        Assert.Equal(2, h.RestartCallCount);
        Assert.Equal(TestData.NewTicket, h.Manager.CurrentSession!.Ticket);
    }

    [Fact]
    public async Task ConcurrentProbes_AreSingleFlight()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        var gate = new TaskCompletionSource<SessionProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.ProbeHandler = (_, _) => gate.Task;

        var first = h.Manager.ProbeAsync();
        await h.WaitForProbeCallsAsync(1);
        Assert.Equal(SessionState.Probing, h.Manager.State);

        var second = await h.Manager.ProbeAsync();
        Assert.Null(second);
        Assert.Equal(1, h.ProbeCallCount);
        Assert.Equal(0, h.CredentialLoginCallCount);

        gate.SetResult(SessionProbeResult.Valid);
        Assert.Equal(SessionProbeResult.Valid, await first);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.Equal(1, h.ProbeCallCount);
    }

    [Fact]
    public async Task ProbeAndRenewal_AreNotReentrantWhileRenewing()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        var loginGate = new TaskCompletionSource<LoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.CredentialLoginHandler = (_, _, _) => loginGate.Task;

        var probeTask = h.Manager.ProbeAsync();
        await h.WaitForCredentialLoginCallsAsync(1);
        await TestWait.UntilAsync(() => h.Manager.State == SessionState.Renewing);

        var secondProbe = await h.Manager.ProbeAsync();
        Assert.Null(secondProbe);
        Assert.Equal(1, h.ProbeCallCount);

        var manualRetry = await h.Manager.RetryRenewalAsync();
        Assert.False(manualRetry);
        Assert.Equal(1, h.CredentialLoginCallCount);

        loginGate.SetResult(new LoginResult(
            TestData.NewTicket,
            new WebVpnCredential(TestData.CredentialValue, TestData.Fingerprint),
            TestData.Username));
        await probeTask;
        await h.WaitForRestartCallsAsync(1);

        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.Equal(TestData.NewTicket, h.Manager.CurrentSession!.Ticket);
        Assert.Equal(1, h.RestartCallCount);
        Assert.Equal(1, h.CredentialLoginCallCount);
    }

    [Fact]
    public async Task Monitoring_ProbesEvery60Seconds_AndNeverLogsInWhileValid()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Valid);
        h.Manager.StartMonitoring();

        await Task.Delay(30);
        Assert.Equal(0, h.ProbeCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(30);
        Assert.Equal(0, h.ProbeCallCount);

        h.Clock.Advance(TimeSpan.FromSeconds(30));
        await h.WaitForProbeCallsAsync(1);
        await TestWait.UntilAsync(() => h.Manager.State == SessionState.LoggedIn && h.Clock.PendingWaiters >= 1);

        for (var minute = 2; minute <= 30; minute++)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(60));
            await h.WaitForProbeCallsAsync(minute);
            await TestWait.UntilAsync(() => h.Manager.State == SessionState.LoggedIn && h.Clock.PendingWaiters >= 1);
        }

        Assert.Equal(30, h.ProbeCallCount);
        Assert.Equal(0, h.CredentialLoginCallCount);
        Assert.Equal(0, h.RestartCallCount);
        Assert.Equal(0, h.CredentialProviderCallCount);
        Assert.Equal(0, h.StopCoreCallCount);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);

        await h.Manager.StopMonitoringAsync();
        Assert.Equal(0, h.Clock.PendingWaiters);
    }

    [Fact]
    public async Task NotifyCoreConnectionFailure_TriggersProbe_OnlyWhenLoggedIn()
    {
        await using var h = new SessionHarness();
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Valid);

        var whenLoggedOut = await h.Manager.NotifyCoreConnectionFailureAsync();
        Assert.Null(whenLoggedOut);
        Assert.Equal(0, h.ProbeCallCount);

        h.SetLoggedIn();
        var whenLoggedIn = await h.Manager.NotifyCoreConnectionFailureAsync();
        Assert.Equal(SessionProbeResult.Valid, whenLoggedIn);
        Assert.Equal(1, h.ProbeCallCount);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
    }

    [Fact]
    public async Task Logout_ClearsSession_StopsCore_AndStopsMonitoring()
    {
        await using var h = new SessionHarness();
        h.SetLoggedIn();
        h.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Valid);
        h.Manager.StartMonitoring();

        await h.Manager.LogoutAsync();

        Assert.Equal(SessionState.NotLoggedIn, h.Manager.State);
        Assert.Equal("未登录", h.Manager.StatusMessage);
        Assert.Null(h.Manager.CurrentSession);
        Assert.Null(h.Manager.LastError);
        Assert.Equal(1, h.StopCoreCallCount);
        Assert.Equal(0, h.RestartCallCount);
        Assert.Equal(0, h.Clock.PendingWaiters);

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(30);
        Assert.Equal(0, h.ProbeCallCount);
    }

    [Fact]
    public async Task LoginWithPassword_SetsSession_AndMapsFailuresToChineseWithoutStoringPassword()
    {
        await using var h = new SessionHarness();
        string? seenUser = null;
        string? seenPassword = null;
        h.PasswordLoginHandler = (username, password, _) =>
        {
            seenUser = username;
            seenPassword = password;
            return Task.FromResult(TestData.Login(username: username));
        };

        var result = await h.Manager.LoginWithPasswordAsync(" 2024001 ", "pw-in-memory");

        Assert.Equal("2024001", seenUser);
        Assert.Equal("pw-in-memory", seenPassword);
        Assert.Equal(TestData.Ticket, result.Ticket);
        Assert.Equal(SessionState.LoggedIn, h.Manager.State);
        Assert.Equal("2024001", h.Manager.CurrentSession!.Username);
        Assert.DoesNotContain("pw-in-memory", h.Manager.StatusMessage);
        Assert.DoesNotContain("pw-in-memory", h.Manager.LastError ?? "");

        await using var failing = new SessionHarness();
        failing.PasswordLoginHandler = (_, _, _) =>
            throw new WebVpnLoginException("登录失败：账号或密码错误，或需要验证码（HTTP 200）");

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() =>
            failing.Manager.LoginWithPasswordAsync("2024001", "wrong"));
        Assert.Contains("账号或密码错误", ex.Message);
        Assert.Equal(SessionState.NotLoggedIn, failing.Manager.State);
        Assert.Null(failing.Manager.CurrentSession);
        Assert.Contains("账号或密码错误", failing.Manager.LastError);
    }
}
