namespace WebVpnHome.Core.Tests;

public class ShareCodecTests
{
    public const string CanonicalDeviceLink =
        "webvpn2vpn://device?v=1&name=%E7%9B%92%E5%AD%90&portal=webvpn.hnust.edu.cn&host=10.0.0.1&port=12333&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";

    public const string CanonicalGroupDevicesBase64 =
        "W3sibmFtZSI6IuebkuWtkCIsInBvcnRhbCI6IndlYnZwbi5obnVzdC5lZHUuY24iLCJob3N0IjoiMTAuMC4wLjEiLCJwb3J0IjoxMjMzMywicGF0aCI6Ii90dW5uZWwiLCJ1dWlkIjoiMTExMTExMTEtMTExMS00MTExLTgxMTEtMTExMTExMTExMTExIn0seyJuYW1lIjoi5a6e6aqM5a6kIiwicG9ydGFsIjoid2VidnBuLmhudXN0LmVkdS5jbiIsImhvc3QiOiIxOTIuMTY4LjQyLjEiLCJwb3J0IjoxMjM0NSwicGF0aCI6Ii9sYWIiLCJ1dWlkIjoiMjIyMjIyMjItMjIyMi00MjIyLTgyMjItMjIyMjIyMjIyMjIyIn1d";

    public const string CanonicalGroupLink =
        "webvpn2vpn://group?v=1&name=%E7%9B%92%E5%AD%90%E5%88%86%E7%BB%84&devices=" + CanonicalGroupDevicesBase64;

    public static NodeItem CanonicalNode() => new()
    {
        Id = "node-1",
        Name = "盒子",
        Portal = WebVpnConstants.PortalHost,
        Host = "10.0.0.1",
        Port = 12333,
        Path = "/tunnel",
        Uuid = "11111111-1111-4111-8111-111111111111"
    };

    public static NodeItem CanonicalLabNode() => new()
    {
        Id = "node-2",
        Name = "实验室",
        Portal = WebVpnConstants.PortalHost,
        Host = "192.168.42.1",
        Port = 12345,
        Path = "/lab",
        Uuid = "22222222-2222-4222-8222-222222222222"
    };

    [Fact]
    public void Sr01R2_Canonical_DeviceLink_IsBuiltCharacterForCharacter()
    {
        var link = WebVpnShareCodec.BuildDeviceLink(CanonicalNode());
        Assert.Equal(CanonicalDeviceLink, link);
        // Explicit character-by-character check (length + each position).
        Assert.Equal(CanonicalDeviceLink.Length, link.Length);
        for (var i = 0; i < CanonicalDeviceLink.Length; i++)
        {
            Assert.True(CanonicalDeviceLink[i] == link[i], $"mismatch at position {i}");
        }
    }

    [Fact]
    public void Sr01R2_Canonical_DeviceLink_ParsesToExpectedFields()
    {
        var node = WebVpnShareCodec.ParseDeviceLink(CanonicalDeviceLink);
        Assert.Equal("盒子", node.Name);
        Assert.Equal(WebVpnConstants.PortalHost, node.Portal);
        Assert.Equal("10.0.0.1", node.Host);
        Assert.Equal(12333, node.Port);
        Assert.Equal("/tunnel", node.Path);
        Assert.Equal("11111111-1111-4111-8111-111111111111", node.Uuid);
        Assert.True(Guid.TryParse(node.Id, out _));
        Assert.Equal(CanonicalDeviceLink, WebVpnShareCodec.BuildDeviceLink(node));

        var payload = WebVpnShareCodec.ParseSharePayload(CanonicalDeviceLink);
        var devicePayload = Assert.IsType<DeviceSharePayload>(payload);
        Assert.Equal("盒子", devicePayload.Device.Name);
    }

    [Fact]
    public void Sr01R2_Canonical_GroupLink_IsBuiltCharacterForCharacter()
    {
        var link = WebVpnShareCodec.BuildGroupLink("盒子分组", new[] { CanonicalNode(), CanonicalLabNode() });
        Assert.Equal(CanonicalGroupLink, link);
        for (var i = 0; i < CanonicalGroupLink.Length; i++)
        {
            Assert.True(CanonicalGroupLink[i] == link[i], $"mismatch at position {i}");
        }
    }

    [Fact]
    public void Sr01R2_Canonical_GroupDevicesJson_IsCompactWithFixedKeyOrder()
    {
        var json = WebVpnShareCodec.Base64UrlDecode(CanonicalGroupDevicesBase64);
        var expected =
            "[{\"name\":\"盒子\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"10.0.0.1\",\"port\":12333,\"path\":\"/tunnel\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}," +
            "{\"name\":\"实验室\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"192.168.42.1\",\"port\":12345,\"path\":\"/lab\",\"uuid\":\"22222222-2222-4222-8222-222222222222\"}]";
        Assert.Equal(expected, json);
        Assert.DoesNotContain(" ", json);
        Assert.Contains("\"port\":12333", json);
    }

    [Fact]
    public void Sr01R2_Canonical_GroupLink_ParsesNameAndDeviceOrder()
    {
        var group = WebVpnShareCodec.ParseGroupLink(CanonicalGroupLink);
        Assert.Equal("盒子分组", group.Name);
        Assert.Equal(2, group.Devices.Count);
        Assert.Equal("盒子", group.Devices[0].Name);
        Assert.Equal("10.0.0.1", group.Devices[0].Host);
        Assert.Equal(12333, group.Devices[0].Port);
        Assert.Equal("/tunnel", group.Devices[0].Path);
        Assert.Equal("11111111-1111-4111-8111-111111111111", group.Devices[0].Uuid);
        Assert.Equal("实验室", group.Devices[1].Name);
        Assert.Equal("192.168.42.1", group.Devices[1].Host);

        var payload = WebVpnShareCodec.ParseSharePayload(CanonicalGroupLink);
        var groupPayload = Assert.IsType<GroupSharePayload>(payload);
        Assert.Equal("盒子分组", groupPayload.Name);
        Assert.Equal(2, groupPayload.Devices.Count);
        Assert.Equal(CanonicalGroupLink, WebVpnShareCodec.BuildGroupLink(groupPayload.Name, groupPayload.Devices));
    }

    [Fact]
    public void DeviceLink_RoundTrips_Utf8SpacesAndSpecialCharacters()
    {
        var node = CanonicalNode();
        node.Name = "我的 盒子 & A/B+测试";
        var link = WebVpnShareCodec.BuildDeviceLink(node);
        Assert.Contains("name=%E6%88%91%E7%9A%84%20%E7%9B%92%E5%AD%90%20%26%20A%2FB%2B%E6%B5%8B%E8%AF%95", link);
        Assert.DoesNotContain("+", link.Substring(link.IndexOf("name=", StringComparison.Ordinal), 20));

        var parsed = WebVpnShareCodec.ParseDeviceLink(link);
        Assert.Equal(node.Name, parsed.Name);
        Assert.Equal(node.Host, parsed.Host);
        Assert.Equal(node.Port, parsed.Port);
        Assert.Equal(node.Path, parsed.Path);
        Assert.Equal(node.Uuid, parsed.Uuid);
        Assert.Equal(link, WebVpnShareCodec.BuildDeviceLink(parsed));
    }

    [Fact]
    public void DeviceLink_Parser_AcceptsPlusAsSpace_AndDefaultsPortalAndName()
    {
        var noPortal = "webvpn2vpn://device?v=1&name=A+B&host=10.0.0.2&port=12333&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";
        var parsed = WebVpnShareCodec.ParseDeviceLink(noPortal);
        Assert.Equal("A B", parsed.Name);
        Assert.Equal(WebVpnConstants.PortalHost, parsed.Portal);

        var noName = "webvpn2vpn://device?v=1&host=10.0.0.2&port=12333&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";
        Assert.Equal("10.0.0.2", WebVpnShareCodec.ParseDeviceLink(noName).Name);

        var emptyPortal = "webvpn2vpn://device?v=1&name=x&portal=&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnShareCodec.ParseDeviceLink(emptyPortal).Portal);
    }

    [Fact]
    public void PercentEncoding_KeepsUnreservedAndEncodesUtf8()
    {
        Assert.Equal("AZaz09-_.~", WebVpnShareCodec.PercentEncode("AZaz09-_.~"));
        Assert.Equal("a%20b", WebVpnShareCodec.PercentEncode("a b"));
        Assert.Equal("%E7%9B%92%E5%AD%90", WebVpnShareCodec.PercentEncode("盒子"));
        Assert.Equal("%2Ftunnel%3Fa%3D1%26b%3D2", WebVpnShareCodec.PercentEncode("/tunnel?a=1&b=2"));
        Assert.DoesNotContain("+", WebVpnShareCodec.PercentEncode("a b"));
    }

    [Fact]
    public void PercentDecoding_HandlesUtf8SpacesPlusAndMalformedInput()
    {
        const string original = "盒子 实验室 &/+=?%";
        Assert.Equal(original, WebVpnShareCodec.PercentDecode(WebVpnShareCodec.PercentEncode(original)));
        Assert.Equal("a b", WebVpnShareCodec.PercentDecode("a+b"));
        Assert.Equal("盒子 租", WebVpnShareCodec.PercentDecode("%E7%9B%92%E5%AD%90+%E7%A7%9F"));
        Assert.Equal("", WebVpnShareCodec.PercentDecode(""));

        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.PercentDecode("%ZZ"));
        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.PercentDecode("%E"));
    }

    [Fact]
    public void Base64Url_EmitsUnpaddedCanonicalText_AndDecodesVariants()
    {
        var encoded = WebVpnShareCodec.Base64UrlEncode("hello 世界");
        Assert.DoesNotContain("=", encoded);
        Assert.Equal("hello 世界", WebVpnShareCodec.Base64UrlDecode(encoded));
        Assert.Equal("hello 世界", WebVpnShareCodec.Base64UrlDecode(encoded + "=="));
        Assert.Equal("hello 世界", WebVpnShareCodec.Base64UrlDecode(encoded.Replace('-', '+').Replace('_', '/')));

        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.Base64UrlDecode(""));
        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.Base64UrlDecode("***"));
        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.Base64UrlDecode("A"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a link")]
    [InlineData("vmess://eyJhZGQiOiIxMC4wLjAuMSJ9")]
    [InlineData("vless://11111111-1111-4111-8111-111111111111@10.0.0.1:443?encryption=none")]
    [InlineData("https://example.com/sub")]
    [InlineData("webvpn2vpn://import?d=abc")]
    [InlineData("webvpn2vpn://import")]
    [InlineData("webvpn2vpn://other?v=1&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=2&name=x&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?name=x&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=1&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=1&path=%2Ftunnel")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=0&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=70000&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=abc&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=not-a-uuid")]
    [InlineData("webvpn2vpn://device?v=1&name=x&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111&x=%ZZ")]
    [InlineData("webvpn2vpn://group?v=1&name=x&devices=W10")]
    public void DeviceLinkParser_RejectsBadInputs_WithChineseErrors(string input)
    {
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseDeviceLink(input));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.Matches("[\u4e00-\u9fff]", ex.Message);
    }

    [Fact]
    public void Parser_RejectsGroupLinkAsDevice_AndDeviceLinkAsGroup()
    {
        var ex1 = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseDeviceLink(CanonicalGroupLink));
        Assert.Contains("设备", ex1.Message);
        var ex2 = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseGroupLink(CanonicalDeviceLink));
        Assert.Contains("分组", ex2.Message);
    }

    [Fact]
    public void Parser_RejectsMalformedGroupLinks()
    {
        var bad = new[]
        {
            "",
            "webvpn2vpn://group?v=1&name=x",
            "webvpn2vpn://group?v=1&name=x&devices=",
            "webvpn2vpn://group?v=1&name=x&devices=***",
            "webvpn2vpn://group?v=1&name=x&devices=" + WebVpnShareCodec.Base64UrlEncode("{}"),
            "webvpn2vpn://group?v=1&name=x&devices=" + WebVpnShareCodec.Base64UrlEncode("[]"),
            "webvpn2vpn://group?v=1&name=x&devices=" + WebVpnShareCodec.Base64UrlEncode("[1]"),
            "webvpn2vpn://group?v=1&name=x&devices=" + WebVpnShareCodec.Base64UrlEncode("[{\"name\":\"a\"}]"),
            "webvpn2vpn://group?v=1&name=x&devices=" + WebVpnShareCodec.Base64UrlEncode("[{\"name\":\"a\",\"host\":\"10.0.0.1\",\"port\":\"1\",\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]"),
            "webvpn2vpn://group?v=1&name=x&devices=" + WebVpnShareCodec.Base64UrlEncode("[{\"name\":\"a\",\"host\":\"10.0.0.1\",\"port\":0,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]"),
            "webvpn2vpn://group?v=2&name=x&devices=W10"
        };
        foreach (var input in bad)
        {
            var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseGroupLink(input));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }
    }

    [Fact]
    public void GroupLink_DefaultsEmptyGroupName_AndRejectsInvalidGroupName()
    {
        var link = WebVpnShareCodec.BuildGroupLink("  ", new[] { CanonicalNode() });
        Assert.StartsWith("webvpn2vpn://group?v=1&name=%E5%88%86%E4%BA%AB%E5%88%86%E7%BB%84&devices=", link);
        Assert.Equal("分享分组", WebVpnShareCodec.ParseGroupLink(link).Name);

        var noName = "webvpn2vpn://group?v=1&devices=" + WebVpnShareCodec.Base64UrlEncode(
            "[{\"name\":\"盒子\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"10.0.0.1\",\"port\":12333,\"path\":\"/tunnel\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]");
        Assert.Equal("分享分组", WebVpnShareCodec.ParseGroupLink(noName).Name);

        var longName = new string('名', 65);
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.BuildGroupLink(longName, new[] { CanonicalNode() }));
        Assert.Contains("64", ex.Message);

        var empty = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.BuildGroupLink("g", Array.Empty<NodeItem>()));
        Assert.Contains("没有设备", empty.Message);
    }

    [Fact]
    public void GroupLink_BuilderRejectsNonFixedPortal()
    {
        var node = CanonicalNode();
        node.Portal = "evil.example.com";
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.BuildGroupLink("组", new[] { node }));
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, ex.Message);
    }

    [Fact]
    public void FixedPortal_NormalizesEmptyFixedAndCaseOrSchemeVariants()
    {
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnConfigValidator.NormalizePortal(""));
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnConfigValidator.NormalizePortal("  "));
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnConfigValidator.NormalizePortal("webvpn.hnust.edu.cn"));
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnConfigValidator.NormalizePortal("HTTPS://WebVPN.HNUST.EDU.CN/"));
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnConfigValidator.NormalizePortal("http://webvpn.hnust.edu.cn///"));
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnConfigValidator.NormalizePortal(" WEBVPN.HNUST.EDU.CN "));

        var badNode = CanonicalNode();
        badNode.Portal = "other.example.com";
        var buildEx = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.BuildDeviceLink(badNode));
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, buildEx.Message);

        var emptyPortalNode = CanonicalNode();
        emptyPortalNode.Portal = "";
        Assert.Contains("portal=webvpn.hnust.edu.cn", WebVpnShareCodec.BuildDeviceLink(emptyPortalNode));
    }

    [Theory]
    [InlineData("webvpn2vpn://device?v=1&name=x&portal=evil.example.com&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&portal=webvpn.hnust.edu.cn.evil.com&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    [InlineData("webvpn2vpn://device?v=1&name=x&portal=other.edu.cn&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111")]
    public void DeviceLinkParser_RejectsNonFixedPortal_WithExactChineseMessage(string input)
    {
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseDeviceLink(input));
        Assert.Equal("本客户端仅支持湖科大 WebVPN 门户（webvpn.hnust.edu.cn）", ex.Message);
    }

    [Fact]
    public void DeviceLinkParser_NormalizesEmptyAndFixedPortalVariants()
    {
        var upper = "webvpn2vpn://device?v=1&name=x&portal=HTTPS%3A%2F%2FWEBVPN.HNUST.EDU.CN%2F&host=10.0.0.1&port=1&path=%2Ftunnel&uuid=11111111-1111-4111-8111-111111111111";
        Assert.Equal(WebVpnConstants.PortalHost, WebVpnShareCodec.ParseDeviceLink(upper).Portal);
    }

    [Fact]
    public void GroupLinkParser_RejectsNonFixedPortal_AndAnyInvalidDeviceRejectsWholeBatch()
    {
        var json = "[{\"name\":\"ok\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"10.0.0.1\",\"port\":1,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}," +
                   "{\"name\":\"bad\",\"portal\":\"evil.example.com\",\"host\":\"10.0.0.2\",\"port\":2,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]";
        var link = "webvpn2vpn://group?v=1&name=g&devices=" + WebVpnShareCodec.Base64UrlEncode(json);
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseGroupLink(link));
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, ex.Message);

        var json2 = "[{\"name\":\"ok\",\"portal\":\"\",\"host\":\"10.0.0.1\",\"port\":1,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}," +
                    "{\"name\":\"bad\",\"portal\":\"\",\"host\":\"10.0.0.2\",\"port\":0,\"path\":\"/t\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}]";
        var link2 = "webvpn2vpn://group?v=1&name=g&devices=" + WebVpnShareCodec.Base64UrlEncode(json2);
        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseGroupLink(link2));
    }

    [Fact]
    public void JsonImport_ParsesDeviceObjectAndGroupArray_AndValidatesPortal()
    {
        var deviceJson = "{\"name\":\"盒子\",\"portal\":\"\",\"host\":\"10.0.0.1\",\"port\":12333,\"path\":\"/tunnel\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}";
        var device = Assert.IsType<DeviceSharePayload>(WebVpnShareCodec.ParseSharePayload(deviceJson)).Device;
        Assert.Equal(WebVpnConstants.PortalHost, device.Portal);
        Assert.Equal("盒子", device.Name);
        Assert.True(Guid.TryParse(device.Id, out _));

        var groupJson = "[" + deviceJson + "]";
        var group = Assert.IsType<GroupSharePayload>(WebVpnShareCodec.ParseSharePayload(groupJson));
        Assert.Equal("分享分组", group.Name);
        Assert.Single(group.Devices);

        var explicitName = WebVpnShareCodec.ParseGroupJson(groupJson, "我的组");
        Assert.Equal("我的组", explicitName.Name);

        var badPortal = "{\"name\":\"盒子\",\"portal\":\"other.example.com\",\"host\":\"10.0.0.1\",\"port\":12333,\"path\":\"/tunnel\",\"uuid\":\"11111111-1111-4111-8111-111111111111\"}";
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseSharePayload(badPortal));
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, ex.Message);

        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseSharePayload("{not json"));
        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseSharePayload("[]"));
        Assert.Throws<WebVpnValidationException>(() => WebVpnShareCodec.ParseSharePayload("\"text\""));
    }

    [Fact]
    public void DedupKey_UsesPortalHostPortPathUuid_AndMergeUpdatesNameKeepsId()
    {
        var a = CanonicalNode();
        var b = CanonicalNode();
        b.Id = "other-id";
        b.Name = "新名字";
        b.Portal = "HTTPS://WEBVPN.HNUST.EDU.CN/";
        Assert.Equal(WebVpnShareCodec.DedupKey(a), WebVpnShareCodec.DedupKey(b));
        Assert.True(WebVpnShareCodec.IsSameServer(a, b));

        var different = new[]
        {
            CanonicalNode(),
            CanonicalNode(),
            CanonicalNode(),
            CanonicalNode()
        };
        different[0].Host = "10.0.0.2";
        different[1].Port = 12334;
        different[2].Path = "/other";
        different[3].Uuid = "22222222-2222-4222-8222-222222222222";
        foreach (var item in different)
        {
            Assert.NotEqual(WebVpnShareCodec.DedupKey(a), WebVpnShareCodec.DedupKey(item));
        }

        var existing = new List<NodeItem> { a };
        var incoming = new List<NodeItem> { b, CanonicalLabNode() };
        var (nodes, added, updated) = WebVpnShareCodec.MergeNodes(existing, incoming);
        Assert.Equal(2, nodes.Count);
        Assert.Equal(1, added);
        Assert.Equal(1, updated);
        Assert.Equal("node-1", nodes[0].Id);
        Assert.Equal("新名字", nodes[0].Name);
        Assert.Equal("实验室", nodes[1].Name);
    }

    [Fact]
    public void HostToken_MatchesKnownWengineVector()
    {
        Assert.Equal("77726476706e69737468656265737421a1a70fcc69602601", WebVpnHostToken.Compute("10.0.0.1"));
        Assert.Equal("77726476706e69737468656265737421a1a70fcc69602601", WebVpnConfigBuilder.HostToken("10.0.0.1"));
        Assert.Equal("77726476706e69737468656265737421", WebVpnHostToken.Compute("10.0.0.1").Substring(0, 32));
    }

    [Fact]
    public void HostToken_HandlesMultiBlockHosts_Deterministically()
    {
        var host = "intranet-server-01.campus.example.edu.cn";
        var token = WebVpnHostToken.Compute(host);
        Assert.Equal(token, WebVpnConfigBuilder.HostToken(host));
        Assert.StartsWith("77726476706e69737468656265737421", token);
        // 16-byte key + ciphertext of same UTF-8 length, hex encoded.
        Assert.Equal(32 + host.Length * 2, token.Length);
        Assert.Matches("^[0-9a-f]+$", token);
    }
}
