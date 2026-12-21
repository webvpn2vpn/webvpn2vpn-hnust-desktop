namespace WebVpnHome.Desktop.Tests;

public sealed class ImportMergeServiceTests
{
    private const string DeviceLink = "webvpn2vpn://device?v=1&name=%E7%9B%92%E5%AD%90&portal=webvpn.hnust.edu.cn&host=10.0.0.1&port=12333&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";

    private const string NonFixedPortalLink = "webvpn2vpn://device?v=1&name=x&portal=other.example.edu&host=10.0.0.1&port=12333&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";

    [Fact]
    public void ImportNodesFromText_AddsThenDedupUpdatesNameKeepingId_AndSetsCurrentWhenMissing()
    {
        var config = new AppConfig();
        var first = ImportMergeService.ImportNodesFromText(config, DeviceLink);
        Assert.Equal(1, first.AddedCount);
        Assert.Equal(0, first.UpdatedCount);
        Assert.True(first.CurrentNodeChanged);
        Assert.Single(config.Nodes);
        Assert.Equal(config.Nodes[0].Id, config.CurrentNodeId);
        Assert.Equal("盒子", config.Nodes[0].Name);
        var originalId = config.Nodes[0].Id;

        var renamed = TestData.Node(originalId, "改名盒子");
        var link2 = WebVpnShareCodec.BuildDeviceLink(renamed);
        var second = ImportMergeService.ImportNodesFromText(config, link2);
        Assert.Equal(0, second.AddedCount);
        Assert.Equal(1, second.UpdatedCount);
        Assert.False(second.CurrentNodeChanged);
        Assert.Single(config.Nodes);
        Assert.Equal(originalId, config.Nodes[0].Id);
        Assert.Equal("改名盒子", config.Nodes[0].Name);
        Assert.Equal(originalId, config.CurrentNodeId);
    }

    [Fact]
    public void ImportNodesFromText_AcceptsSingleDeviceJson_AndGroupLinkAsNodesOnly()
    {
        var config = new AppConfig();
        var json = "{\"name\":\"盒子\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"10.0.0.1\",\"port\":12333,\"path\":\"/tunnel\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}";
        var single = ImportMergeService.ImportNodesFromText(config, json);
        Assert.Equal(1, single.AddedCount);
        Assert.Single(config.Nodes);

        var second = TestData.CloneWith(TestData.Node("x", "实验室"), host: "192.168.42.1", port: 12345, path: "/lab", uuid: "11111111-1111-4111-8111-111111111111");
        var groupLink = WebVpnShareCodec.BuildGroupLink("盒子分组", new[] { TestData.Node(TestData.NodeId, "盒子"), second });
        var result = ImportMergeService.ImportNodesFromText(config, groupLink);
        Assert.Equal(1, result.AddedCount);
        Assert.Equal(1, result.UpdatedCount);
        Assert.Equal(2, config.Nodes.Count);
        Assert.Empty(config.Groups);
    }

    [Fact]
    public void ImportNodesFromText_ParsesMissingNameAsHost_AndPortalEmptyAsFixed()
    {
        var config = new AppConfig();
        var json = "{\"portal\":\"\",\"host\":\"10.0.0.9\",\"port\":8080,\"path\":\"/ws\",\"uuid\":\"22222222-2222-4222-8222-222222222222\"}";
        var result = ImportMergeService.ImportNodesFromText(config, json);
        Assert.Equal(1, result.AddedCount);
        Assert.Equal("10.0.0.9", config.Nodes[0].Name);
        Assert.Equal(WebVpnConstants.PortalHost, config.Nodes[0].Portal);
    }

    [Fact]
    public void ImportNodesFromText_RejectsNonFixedPortal_WithExactChineseMessage_AndLeavesConfigUntouched()
    {
        var config = new AppConfig { Nodes = new List<NodeItem> { TestData.Node() }, CurrentNodeId = TestData.NodeId };
        var before = config.Nodes.Count;

        var ex = Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportNodesFromText(config, NonFixedPortalLink));
        Assert.Equal("本客户端仅支持湖科大 WebVPN 门户（webvpn.hnust.edu.cn）", ex.Message);
        Assert.Equal(before, config.Nodes.Count);

        var json = "{\"name\":\"x\",\"portal\":\"bad.example.edu\",\"host\":\"10.0.0.1\",\"port\":1234,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}";
        var ex2 = Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportNodesFromText(config, json));
        Assert.Equal("本客户端仅支持湖科大 WebVPN 门户（webvpn.hnust.edu.cn）", ex2.Message);
        Assert.Single(config.Nodes);
        Assert.Equal(TestData.NodeId, config.CurrentNodeId);
    }

    [Theory]
    [InlineData("vmess://eyJhZGQiOiJleGFtcGxlLmNvbSJ9")]
    [InlineData("vless://11111111-1111-4111-8111-111111111111@example.com:443?security=tls")]
    [InlineData("https://example.com/subscription.txt")]
    [InlineData("http://example.com/sub")]
    [InlineData("webvpn2vpn://import?v=1&data=abc")]
    [InlineData("")]
    [InlineData("not a link")]
    public void ImportNodesFromText_RejectsGenericLinksAndLegacyLinks_WithChineseError(string text)
    {
        var config = new AppConfig();
        var ex = Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportNodesFromText(config, text));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.Empty(config.Nodes);
    }

    [Fact]
    public void ImportGroup_CreatesGroup_MergesDuplicateNode_ReusesGroupByName_SetsCurrent()
    {
        var config = new AppConfig();
        var nodeA = TestData.Node("ignored", "盒子");
        var nodeB = TestData.CloneWith(TestData.Node("ignored", "实验室"), host: "192.168.42.1", port: 12345, path: "/lab", uuid: "11111111-1111-4111-8111-111111111111");
        var link1 = WebVpnShareCodec.BuildGroupLink("盒子分组", new[] { nodeA, nodeB });
        var result1 = ImportMergeService.ImportGroupFromText(config, link1);
        Assert.Equal("盒子分组", result1.GroupName);
        Assert.True(result1.GroupCreated);
        Assert.Equal(2, result1.AddedCount);
        Assert.Equal(0, result1.UpdatedCount);
        Assert.True(result1.CurrentNodeChanged);
        var group = Assert.Single(config.Groups);
        Assert.Equal(2, group.NodeIds.Count);
        Assert.Equal(2, config.Nodes.Count);
        Assert.Equal(2, config.Nodes.Select(n => n.Id).Distinct().Count());
        Assert.Equal(2, config.Nodes.Count(n => n.Portal == WebVpnConstants.PortalHost));
        Assert.Equal(group.NodeIds[0], config.CurrentNodeId);

        var nodeBRenamed = TestData.CloneWith(nodeB, name: "实验室新名");
        var nodeC = TestData.CloneWith(TestData.Node("ignored", "新盒子"), host: "172.16.0.5", port: 12399, path: "/new", uuid: "33333333-3333-4333-8333-333333333333");
        var link2 = WebVpnShareCodec.BuildGroupLink("盒子分组", new[] { nodeBRenamed, nodeC });
        var result2 = ImportMergeService.ImportGroupFromText(config, link2);
        Assert.False(result2.GroupCreated);
        Assert.Equal(1, result2.AddedCount);
        Assert.Equal(1, result2.UpdatedCount);
        Assert.False(result2.CurrentNodeChanged);
        group = Assert.Single(config.Groups);
        Assert.Equal(3, group.NodeIds.Count);
        Assert.Equal(3, group.NodeIds.Distinct().Count());
        Assert.Equal(3, config.Nodes.Count);
        Assert.Equal("实验室新名", config.Nodes.Single(n => n.Host == "192.168.42.1").Name);
        Assert.Equal(config.CurrentNodeId, group.NodeIds[0]);
    }

    [Fact]
    public void ImportGroup_EmptyGroupName_FallsBackToSharedGroupName()
    {
        var config = new AppConfig();
        var node = TestData.Node();
        var payload = new GroupSharePayload("", new[] { node });
        // Core BuildGroupLink falls back to 分享分组 for empty names; ParseGroupJson does the same.
        var json = "[{\"name\":\"盒子\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"10.0.0.1\",\"port\":12333,\"path\":\"/tunnel\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]";
        var result = ImportMergeService.ImportGroupFromText(config, json);
        Assert.Equal(WebVpnConstants.SharedGroupName, result.GroupName);
        Assert.Equal(WebVpnConstants.SharedGroupName, Assert.Single(config.Groups).Name);
        _ = payload;
    }

    [Fact]
    public void ImportGroup_InvalidDeviceInBatch_RejectsWholeBatch_AndLeavesConfigUntouched()
    {
        var config = new AppConfig { Nodes = new List<NodeItem> { TestData.Node() }, CurrentNodeId = TestData.NodeId };
        var badJson = "[{\"name\":\"ok\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"10.0.0.1\",\"port\":1234,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}," +
                      "{\"name\":\"bad\",\"portal\":\"other.edu\",\"host\":\"10.0.0.2\",\"port\":1234,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]";
        var ex = Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportGroupFromText(config, badJson));
        Assert.Contains("湖科大 WebVPN 门户", ex.Message);
        Assert.Single(config.Nodes);
        Assert.Empty(config.Groups);

        var payload = new GroupSharePayload("新组", new[]
        {
            TestData.Node("a", "ok"),
            TestData.CloneWith(TestData.Node("b", "bad"), portal: "other.edu")
        });
        var ex2 = Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportGroup(config, payload));
        Assert.Contains("湖科大 WebVPN 门户", ex2.Message);
        Assert.Single(config.Nodes);
        Assert.Empty(config.Groups);

        var invalidLink = "webvpn2vpn://group?v=1&name=x&devices=not-base64!";
        Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportGroupFromText(config, invalidLink));
        Assert.Single(config.Nodes);
        Assert.Empty(config.Groups);
    }

    [Fact]
    public void ImportGroup_RejectsDevicePayload()
    {
        var config = new AppConfig();
        var ex = Assert.Throws<WebVpnValidationException>(() => ImportMergeService.ImportGroupFromText(config, DeviceLink));
        Assert.Contains("分组", ex.Message);
        Assert.Empty(config.Nodes);
        Assert.Empty(config.Groups);
    }

    [Fact]
    public void GroupShareLink_EmptyGroup_IsRejectedByCoreAndService()
    {
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.BuildGroupLink("空组", Array.Empty<NodeItem>()));
        Assert.Contains("无法分享", ex.Message);
    }

    [Fact]
    public void ResolveGroupNodes_PreservesOrder_AndSkipsMissingIds()
    {
        var config = new AppConfig
        {
            Nodes = new List<NodeItem> { TestData.Node("n1", "A"), TestData.Node("n2", "B") },
            Groups = new List<NodeGroup> { new() { Id = "g", Name = "G", NodeIds = new List<string> { "n2", "missing", "n1" } } }
        };
        var nodes = ImportMergeService.ResolveGroupNodes(config, config.Groups[0]);
        Assert.Equal(new[] { "n2", "n1" }, nodes.Select(n => n.Id).ToArray());
    }
}
