namespace WebVpnHome.Desktop.Tests;

public sealed class ViewModelCrudTests
{
    [Fact]
    public async Task Nodes_Crud_Duplicate_Share_DeleteCurrentSelectsNext_AndPersists()
    {
        await using var ctx = new DesktopTestContext(new AppConfig());
        await ctx.Vm.InitializeAsync();
        Assert.Equal("", ctx.Vm.CurrentNodeName);
        Assert.False(ctx.Vm.HasCurrentNode);

        await ctx.Vm.SaveNodeAsync(null, "盒子", "10.0.0.1", "12333", "/tunnel", TestData.NodeUuid);
        var node = Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Equal(node.Id, ctx.Vm.Config.CurrentNodeId);
        Assert.True(ctx.Vm.HasCurrentNode);
        Assert.Equal("盒子", ctx.Vm.CurrentNodeName);

        await ctx.Vm.SaveNodeAsync(node.Id, "盒子2", "10.151.30.1", "12334", "/new", "11111111-1111-4111-8111-111111111111");
        var edited = Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Equal(node.Id, edited.Id);
        Assert.Equal("盒子2", edited.Name);
        Assert.Equal("10.151.30.1", edited.Host);
        Assert.Equal(12334, edited.Port);
        Assert.Equal("/new", edited.Path);
        Assert.Equal("11111111-1111-4111-8111-111111111111", edited.Uuid);
        Assert.Equal(WebVpnConstants.PortalHost, edited.Portal);

        await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveNodeAsync(null, "x", "bad host!", "1234", "/t", TestData.NodeUuid));
        var portEx = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveNodeAsync(null, "x", "10.0.0.1", "abc", "/t", TestData.NodeUuid));
        Assert.Equal("WS 端口无效（1–65535）", portEx.Message);
        var uuidEx = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveNodeAsync(null, "x", "10.0.0.1", "1234", "/t", "not-a-uuid"));
        Assert.Equal("VLESS UUID 格式无效", uuidEx.Message);
        var hostEx = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveNodeAsync(null, "x", "", "1234", "/t", TestData.NodeUuid));
        Assert.Equal("请填写内网主机（IP 或域名）", hostEx.Message);
        Assert.Single(ctx.Vm.Config.Nodes);

        await ctx.Vm.DuplicateNodeAsync(node.Id);
        Assert.Equal(2, ctx.Vm.Config.Nodes.Count);
        var copy = ctx.Vm.Config.Nodes.Single(n => n.Id != node.Id);
        Assert.Equal("盒子2 副本", copy.Name);
        Assert.NotEqual(node.Id, copy.Id);
        Assert.Equal(node.Id, ctx.Vm.Config.CurrentNodeId);

        await ctx.Vm.SetCurrentNodeAsync(copy.Id);
        Assert.Equal(copy.Id, ctx.Vm.Config.CurrentNodeId);
        Assert.Equal("盒子2 副本", ctx.Vm.CurrentNodeName);

        var link = ctx.Vm.BuildDeviceShareLink(node.Id);
        Assert.Equal(WebVpnShareCodec.BuildDeviceLink(ctx.Vm.Config.Nodes.Single(n => n.Id == node.Id)), link);
        Assert.StartsWith("webvpn2vpn://device?v=1&", link);

        await ctx.Vm.DeleteNodeAsync(copy.Id);
        var remaining = Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Equal(node.Id, remaining.Id);
        Assert.Equal(node.Id, ctx.Vm.Config.CurrentNodeId);

        var persisted = await ctx.ConfigStore.LoadAsync();
        Assert.Equal(node.Id, persisted.CurrentNodeId);
        Assert.Single(persisted.Nodes);

        await ctx.Vm.DeleteNodeAsync(node.Id);
        Assert.Empty(ctx.Vm.Config.Nodes);
        Assert.Equal("", ctx.Vm.Config.CurrentNodeId);
        Assert.False(ctx.Vm.HasCurrentNode);
    }

    [Fact]
    public async Task Nodes_Import_DedupUpdatesName_SetsCurrentIfMissing_AndPersists()
    {
        await using var ctx = new DesktopTestContext(new AppConfig());
        await ctx.Vm.InitializeAsync();
        var link = WebVpnShareCodec.BuildDeviceLink(TestData.Node("ignored", "盒子"));
        var first = await ctx.Vm.ImportNodesAsync(link);
        Assert.Equal(1, first.AddedCount);
        Assert.Equal(0, first.UpdatedCount);
        Assert.True(first.CurrentNodeChanged);
        Assert.Equal(ctx.Vm.Config.Nodes[0].Id, ctx.Vm.Config.CurrentNodeId);
        Assert.Contains("新增 1 个节点", ctx.Vm.Notice!.Text);
        Assert.Contains("更新 0 个节点", ctx.Vm.Notice.Text);

        var renamed = WebVpnShareCodec.BuildDeviceLink(TestData.Node("ignored", "盒子改名"));
        var second = await ctx.Vm.ImportNodesAsync(renamed);
        Assert.Equal(0, second.AddedCount);
        Assert.Equal(1, second.UpdatedCount);
        Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Equal("盒子改名", ctx.Vm.Config.Nodes[0].Name);
        Assert.Equal(ctx.Vm.Config.Nodes[0].Id, ctx.Vm.Config.CurrentNodeId);
        Assert.Contains("更新 1 个节点", ctx.Vm.Notice!.Text);

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.ImportNodesAsync("webvpn2vpn://device?v=1&name=x&portal=other.edu&host=10.0.0.1&port=1234&path=%2Ft&uuid=" + TestData.NodeUuid));
        Assert.Equal("本客户端仅支持湖科大 WebVPN 门户（webvpn.hnust.edu.cn）", ex.Message);
        Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Equal("盒子改名", ctx.Vm.Config.Nodes[0].Name);

        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.Equal("盒子改名", saved.Nodes.Single().Name);
    }

    [Fact]
    public async Task Groups_Crud_Members_Share_ImportReuse_AndDeleteKeepsNodes()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig(withRule: false));
        await ctx.Vm.InitializeAsync();

        await ctx.Vm.SaveGroupAsync(null, "盒子分组");
        var group = Assert.Single(ctx.Vm.Config.Groups);
        Assert.Empty(group.NodeIds);

        var emptyShare = await Assert.ThrowsAsync<WebVpnValidationException>(() => Task.FromResult(ctx.Vm.BuildGroupShareLink(group.Id)));
        Assert.Equal("空分组无法分享", emptyShare.Message);

        var dup = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SaveGroupAsync(null, "盒子分组"));
        Assert.Contains("分组名称已存在", dup.Message);

        await ctx.Vm.SaveGroupMembersAsync(group.Id, new[] { TestData.NodeId });
        Assert.Equal(new[] { TestData.NodeId }, Assert.Single(ctx.Vm.Config.Groups).NodeIds.ToArray());
        var link = ctx.Vm.BuildGroupShareLink(group.Id);
        Assert.Equal(WebVpnShareCodec.BuildGroupLink("盒子分组", new[] { TestData.Node() }), link);

        await ctx.Vm.SaveGroupAsync(group.Id, "新组名");
        Assert.Equal("新组名", Assert.Single(ctx.Vm.Config.Groups).Name);
        Assert.Contains("name=%E6%96%B0%E7%BB%84%E5%90%8D", ctx.Vm.BuildGroupShareLink(group.Id));

        var node2 = TestData.CloneWith(TestData.Node("ignored", "实验室"), host: "192.168.42.1", port: 12345, path: "/lab", uuid: "11111111-1111-4111-8111-111111111111");
        var updatedNode1 = TestData.Node("ignored", "盒子更新");
        var link2 = WebVpnShareCodec.BuildGroupLink("新组名", new[] { updatedNode1, node2 });
        var merge = await ctx.Vm.ImportGroupAsync(link2);
        Assert.Equal("新组名", merge.GroupName);
        Assert.False(merge.GroupCreated);
        Assert.Equal(1, merge.AddedCount);
        Assert.Equal(1, merge.UpdatedCount);
        Assert.Equal(2, ctx.Vm.Config.Nodes.Count);
        Assert.Equal("盒子更新", ctx.Vm.Config.Nodes.Single(n => n.Id == TestData.NodeId).Name);
        group = Assert.Single(ctx.Vm.Config.Groups);
        Assert.Equal(2, group.NodeIds.Count);
        Assert.Equal(TestData.NodeId, ctx.Vm.Config.CurrentNodeId);
        var notice = ctx.Vm.Notice!.Text;
        Assert.Contains("已合并到分组", notice);
        Assert.Contains("新组名", notice);

        const string groupJson = "[{\"name\":\"实验室\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"192.168.42.1\",\"port\":12345,\"path\":\"/lab\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]";
        var created = await ctx.Vm.ImportGroupAsync(groupJson);
        Assert.True(created.GroupCreated);
        Assert.Equal(WebVpnConstants.SharedGroupName, created.GroupName);
        Assert.Equal(0, created.AddedCount);
        Assert.Equal(1, created.UpdatedCount);
        Assert.Equal(2, ctx.Vm.Config.Groups.Count);
        Assert.Equal(2, ctx.Vm.Config.Nodes.Count);

        var deleteEx = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.ImportGroupAsync(
            WebVpnShareCodec.BuildDeviceLink(TestData.Node())));
        Assert.Contains("分组", deleteEx.Message);

        await ctx.Vm.DeleteGroupAsync(group.Id);
        Assert.Single(ctx.Vm.Config.Groups);
        Assert.Equal(2, ctx.Vm.Config.Nodes.Count);
        Assert.Contains("节点仍保留", ctx.Vm.Notice!.Text);

        var remainingGroup = Assert.Single(ctx.Vm.Config.Groups);
        var labNode = ctx.Vm.Config.Nodes.Single(n => n.Host == "192.168.42.1");
        await ctx.Vm.DeleteNodeAsync(labNode.Id);
        Assert.Empty(Assert.Single(ctx.Vm.Config.Groups).NodeIds);
        Assert.Single(ctx.Vm.Config.Nodes);
        _ = remainingGroup;
    }

    [Fact]
    public async Task Rules_ValidateConflicts_LocalProxyConflicts_AndPersist()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig(withRule: false));
        await ctx.Vm.InitializeAsync();

        var portEx = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveRuleAsync(null, "", "127.0.0.1", "2222", "192.168.42.1", "abc", "tcp"));
        Assert.Equal("远程端口无效（1–65535）", portEx.Message);
        var protoEx = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveRuleAsync(null, "", "127.0.0.1", "2222", "192.168.42.1", "22", "icmp"));
        Assert.Equal("协议无效（仅支持 tcp 或 udp）", protoEx.Message);
        var hostEx = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveRuleAsync(null, "x", "10.0.0.1", "2222", "192.168.42.1", "22", "tcp"));
        Assert.Equal("监听地址仅允许 127.0.0.1 或 0.0.0.0", hostEx.Message);
        Assert.Empty(ctx.Vm.Config.PortRules);

        await ctx.Vm.SaveRuleAsync(null, "", "127.0.0.1", "2222", "192.168.42.1", "22", "tcp");
        var ruleA = Assert.Single(ctx.Vm.Config.PortRules);
        Assert.Equal("2222", ruleA.Name);
        Assert.True(ruleA.Enabled);
        Assert.Equal(WebVpnConstants.ProtocolTcp, ruleA.Protocol);

        var conflict = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            ctx.Vm.SaveRuleAsync(null, "第二条", "0.0.0.0", "2222", "192.168.42.2", "80", "udp"));
        Assert.Contains("端口冲突", conflict.Message);
        Assert.Single(ctx.Vm.Config.PortRules);

        await ctx.Vm.SaveRuleAsync(null, "规则B", "127.0.0.1", "2223", "192.168.42.2", "80", "udp");
        var ruleB = ctx.Vm.Config.PortRules.Single(r => r.ListenPort == 2223);

        await ctx.Vm.SetRuleEnabledAsync(ruleA.Id, false);
        Assert.False(ctx.Vm.Config.PortRules.Single(r => r.Id == ruleA.Id).Enabled);
        await ctx.Vm.SaveRuleAsync(null, "规则C", "127.0.0.1", "2222", "192.168.42.3", "90", "tcp");
        var ruleC = ctx.Vm.Config.PortRules.Single(r => r.Name == "规则C");
        Assert.Equal(2222, ruleC.ListenPort);
        var enableConflict = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetRuleEnabledAsync(ruleA.Id, true));
        Assert.Contains("端口冲突", enableConflict.Message);
        Assert.False(ctx.Vm.Config.PortRules.Single(r => r.Id == ruleA.Id).Enabled);

        await ctx.Vm.SetLocalProxyPortAsync("2223");
        Assert.Equal(2223, ctx.Vm.Config.Settings.LocalProxy.Port);
        var proxyConflict = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLocalProxyEnabledAsync(true));
        Assert.Contains("本地代理端口 2223", proxyConflict.Message);
        Assert.False(ctx.Vm.Config.Settings.LocalProxy.Enabled);

        await ctx.Vm.DeleteRuleAsync(ruleB.Id);
        await ctx.Vm.DeleteRuleAsync(ruleC.Id);
        Assert.Single(ctx.Vm.Config.PortRules);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.Single(saved.PortRules);
        Assert.Equal(ruleA.Id, saved.PortRules[0].Id);
        Assert.False(saved.PortRules[0].Enabled);
    }

    [Fact]
    public async Task GroupMembers_Save_FiltersUnknownAndDeduplicates()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig(withRule: false));
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.SaveGroupAsync(null, "组");
        var groupId = ctx.Vm.Config.Groups[0].Id;
        await ctx.Vm.SaveGroupMembersAsync(groupId, new[] { TestData.NodeId, TestData.NodeId, "missing" });
        Assert.Equal(new[] { TestData.NodeId }, ctx.Vm.Config.Groups[0].NodeIds.ToArray());
    }
}
