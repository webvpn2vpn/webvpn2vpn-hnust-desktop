using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebVpnHome.Core;

/// <summary>Parsed share payload: either a single device or a group of devices.</summary>
public abstract record SharePayload;

public sealed record DeviceSharePayload(NodeItem Device) : SharePayload;

public sealed record GroupSharePayload(string Name, IReadOnlyList<NodeItem> Devices) : SharePayload;

/// <summary>
/// SR-01@r2 share link codec (single device and group) plus compact JSON paste import.
/// Desktop client is HNUST-only: building always outputs the fixed portal; parsing only accepts an
/// empty portal or the fixed portal and normalizes it to webvpn.hnust.edu.cn.
/// </summary>
public static class WebVpnShareCodec
{
    private const string HexUpper = "0123456789ABCDEF";
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ---------------------------------------------------------------------------------------------
    // Encoding primitives
    // ---------------------------------------------------------------------------------------------

    private static bool IsUnreserved(int b) =>
        (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9')
        || b == '-' || b == '_' || b == '.' || b == '~';

    /// <summary>UTF-8 percent encoding keeping only A-Z a-z 0-9 - _ . ~; spaces become %20.</summary>
    public static string PercentEncode(string? value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? "");
        var sb = new StringBuilder(bytes.Length);
        foreach (var raw in bytes)
        {
            int b = raw;
            if (IsUnreserved(b))
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%');
                sb.Append(HexUpper[b >> 4]);
                sb.Append(HexUpper[b & 0x0F]);
            }
        }

        return sb.ToString();
    }

    private static int HexValue(char c)
    {
        if (c is >= '0' and <= '9')
        {
            return c - '0';
        }

        if (c is >= 'a' and <= 'f')
        {
            return c - 'a' + 10;
        }

        if (c is >= 'A' and <= 'F')
        {
            return c - 'A' + 10;
        }

        return -1;
    }

    /// <summary>
    /// UTF-8 percent decoding. A literal '+' is accepted as a space (SR-01@r2 parser compatibility).
    /// Malformed escapes raise a Chinese validation error.
    /// </summary>
    public static string PercentDecode(string? value)
    {
        value ??= "";
        using var bytes = new MemoryStream();
        var plain = new StringBuilder();

        void FlushPlain()
        {
            if (plain.Length == 0)
            {
                return;
            }

            var chunk = Encoding.UTF8.GetBytes(plain.ToString());
            bytes.Write(chunk, 0, chunk.Length);
            plain.Clear();
        }

        var i = 0;
        while (i < value.Length)
        {
            var c = value[i];
            if (c == '+')
            {
                FlushPlain();
                bytes.WriteByte((byte)' ');
                i++;
            }
            else if (c == '%')
            {
                if (i + 2 >= value.Length)
                {
                    throw new WebVpnValidationException("分享链接编码无效");
                }

                var hi = HexValue(value[i + 1]);
                var lo = HexValue(value[i + 2]);
                if (hi < 0 || lo < 0)
                {
                    throw new WebVpnValidationException("分享链接编码无效");
                }

                FlushPlain();
                bytes.WriteByte((byte)((hi << 4) | lo));
                i += 3;
            }
            else
            {
                plain.Append(c);
                i++;
            }
        }

        FlushPlain();
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>Base64url (RFC 4648 §5) without padding, UTF-8 input.</summary>
    public static string Base64UrlEncode(string? text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? "");
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Base64url decode; tolerates missing padding and standard base64 characters.</summary>
    public static string Base64UrlDecode(string? text)
    {
        var s = (text ?? "").Trim().TrimEnd('=');
        if (s.Length == 0)
        {
            throw new WebVpnValidationException("分组链接编码无效");
        }

        var standard = s.Replace('-', '+').Replace('_', '/');
        var mod = standard.Length % 4;
        if (mod == 1)
        {
            throw new WebVpnValidationException("分组链接编码无效");
        }

        if (mod > 0)
        {
            standard = standard.PadRight(standard.Length + (4 - mod), '=');
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(standard);
        }
        catch (FormatException)
        {
            throw new WebVpnValidationException("分组链接编码无效");
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new WebVpnValidationException("分组链接编码无效");
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Compact JSON serialization (fixed key order: name,portal,host,port,path,uuid)
    // ---------------------------------------------------------------------------------------------

    private static void AppendJsonString(StringBuilder sb, string name, string value)
    {
        sb.Append('"').Append(name).Append("\":");
        sb.Append('"');
        sb.Append(JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString());
        sb.Append('"');
    }

    private static string DeviceToJson(NodeItem node)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        AppendJsonString(sb, "name", node.Name);
        sb.Append(',');
        AppendJsonString(sb, "portal", node.Portal);
        sb.Append(',');
        AppendJsonString(sb, "host", node.Host);
        sb.Append(',');
        sb.Append("\"port\":").Append(node.Port.ToString(CultureInfo.InvariantCulture));
        sb.Append(',');
        AppendJsonString(sb, "path", node.Path);
        sb.Append(',');
        AppendJsonString(sb, "uuid", node.Uuid);
        sb.Append('}');
        return sb.ToString();
    }

    // ---------------------------------------------------------------------------------------------
    // Build links
    // ---------------------------------------------------------------------------------------------

    /// <summary>Builds the canonical SR-01@r2 single-device link (always fixed portal).</summary>
    public static string BuildDeviceLink(NodeItem? node)
    {
        var norm = WebVpnConfigValidator.NormalizeNode(node, generateId: true);
        var sb = new StringBuilder();
        sb.Append(WebVpnConstants.Scheme).Append("://").Append(WebVpnConstants.HostDevice).Append("?v=1");
        sb.Append("&name=").Append(PercentEncode(norm.Name));
        sb.Append("&portal=").Append(PercentEncode(norm.Portal));
        sb.Append("&host=").Append(PercentEncode(norm.Host));
        sb.Append("&port=").Append(norm.Port.ToString(CultureInfo.InvariantCulture));
        sb.Append("&path=").Append(PercentEncode(norm.Path));
        sb.Append("&uuid=").Append(PercentEncode(norm.Uuid));
        return sb.ToString();
    }

    /// <summary>Builds the canonical SR-01@r2 group link. Empty group name falls back to 分享分组.</summary>
    public static string BuildGroupLink(string? name, IEnumerable<NodeItem>? devices)
    {
        var list = devices?.ToList() ?? new List<NodeItem>();
        if (list.Count == 0)
        {
            throw new WebVpnValidationException("分组内没有设备，无法分享");
        }

        var normalized = list.Select(d => WebVpnConfigValidator.NormalizeNode(d, generateId: true)).ToList();
        var groupName = (name ?? "").Trim();
        if (groupName.Length == 0)
        {
            groupName = WebVpnConstants.SharedGroupName;
        }

        groupName = WebVpnConfigValidator.NormalizeGroupName(groupName);

        var json = new StringBuilder();
        json.Append('[');
        for (var i = 0; i < normalized.Count; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            json.Append(DeviceToJson(normalized[i]));
        }

        json.Append(']');
        var encoded = Base64UrlEncode(json.ToString());
        return $"{WebVpnConstants.Scheme}://{WebVpnConstants.HostGroup}?v=1&name={PercentEncode(groupName)}&devices={encoded}";
    }

    // ---------------------------------------------------------------------------------------------
    // Parsing helpers
    // ---------------------------------------------------------------------------------------------

    private static (string Authority, string Remainder) SplitLink(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接");
        }

        var schemeIdx = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx <= 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接");
        }

        var scheme = trimmed.Substring(0, schemeIdx).ToLowerInvariant();
        if (!string.Equals(scheme, WebVpnConstants.Scheme, StringComparison.Ordinal))
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接（仅支持 webvpn2vpn://device 或 group）");
        }

        var rest = trimmed.Substring(schemeIdx + 3);
        var authority = rest.Split('?', '#')[0].ToLowerInvariant();
        if (authority == "import")
        {
            throw new WebVpnValidationException("旧版分享链接已失效，请重新获取");
        }

        return (authority, rest);
    }

    private static Dictionary<string, string> ParseQuery(string rest)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var queryIdx = rest.IndexOf('?');
        if (queryIdx < 0)
        {
            return map;
        }

        var query = rest.Substring(queryIdx + 1);
        var hashIdx = query.IndexOf('#');
        if (hashIdx >= 0)
        {
            query = query.Substring(0, hashIdx);
        }

        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0)
            {
                continue;
            }

            var eq = part.IndexOf('=');
            string key;
            string value;
            if (eq < 0)
            {
                key = PercentDecode(part);
                value = "";
            }
            else
            {
                key = PercentDecode(part.Substring(0, eq));
                value = PercentDecode(part.Substring(eq + 1));
            }

            map[key] = value;
        }

        return map;
    }

    private static void RequireVersion(IReadOnlyDictionary<string, string> map)
    {
        if (!map.TryGetValue("v", out var version))
        {
            throw new WebVpnValidationException("分享链接缺少版本参数");
        }

        if (!string.Equals(version, "1", StringComparison.Ordinal))
        {
            throw new WebVpnValidationException($"不支持的分享链接版本：{version}");
        }
    }

    private static NodeItem DeviceFromQuery(IReadOnlyDictionary<string, string> map)
    {
        RequireVersion(map);

        var host = map.TryGetValue("host", out var h) ? h.Trim() : "";
        if (host.Length == 0)
        {
            throw new WebVpnValidationException("分享链接缺少 host");
        }

        var portRaw = map.TryGetValue("port", out var p) ? p.Trim() : "";
        if (portRaw.Length == 0)
        {
            throw new WebVpnValidationException("分享链接缺少 port");
        }

        if (!int.TryParse(portRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            throw new WebVpnValidationException("WS 端口无效（1–65535）");
        }

        var path = map.TryGetValue("path", out var pa) ? pa.Trim() : "";
        if (path.Length == 0)
        {
            throw new WebVpnValidationException("分享链接缺少 path");
        }

        var uuid = map.TryGetValue("uuid", out var u) ? u.Trim() : "";
        if (uuid.Length == 0)
        {
            throw new WebVpnValidationException("分享链接缺少 uuid");
        }

        var portal = map.TryGetValue("portal", out var pt) ? pt : "";
        var name = map.TryGetValue("name", out var nm) ? nm : "";
        var node = new NodeItem
        {
            Id = "",
            Name = name,
            Portal = portal,
            Host = host,
            Port = port,
            Path = path,
            Uuid = uuid
        };
        return WebVpnConfigValidator.NormalizeNode(node, generateId: true);
    }

    private static string RequireStringField(JsonElement obj, string name, string context, string missingMessage, bool allowEmpty)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            throw new WebVpnValidationException(missingMessage);
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new WebVpnValidationException($"{context}中的设备字段 {name} 必须为字符串");
        }

        var value = el.GetString() ?? "";
        if (!allowEmpty && value.Trim().Length == 0)
        {
            throw new WebVpnValidationException(missingMessage);
        }

        return value;
    }

    private static NodeItem DeviceFromJsonElement(JsonElement element, string context)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new WebVpnValidationException($"{context}中的设备格式无效");
        }

        var host = RequireStringField(element, "host", context, $"{context}中的设备缺少 host", allowEmpty: false);
        var path = RequireStringField(element, "path", context, $"{context}中的设备缺少 path", allowEmpty: false);
        var uuid = RequireStringField(element, "uuid", context, $"{context}中的设备缺少 uuid", allowEmpty: false);

        if (!element.TryGetProperty("port", out var portEl) || portEl.ValueKind == JsonValueKind.Null)
        {
            throw new WebVpnValidationException($"{context}中的设备缺少 port");
        }

        if (portEl.ValueKind != JsonValueKind.Number || !portEl.TryGetInt32(out var port))
        {
            throw new WebVpnValidationException($"{context}中的设备端口无效");
        }

        var portal = "";
        if (element.TryGetProperty("portal", out var portalEl) && portalEl.ValueKind != JsonValueKind.Null)
        {
            if (portalEl.ValueKind != JsonValueKind.String)
            {
                throw new WebVpnValidationException($"{context}中的设备字段 portal 必须为字符串");
            }

            portal = portalEl.GetString() ?? "";
        }

        var name = "";
        if (element.TryGetProperty("name", out var nameEl) && nameEl.ValueKind != JsonValueKind.Null)
        {
            if (nameEl.ValueKind != JsonValueKind.String)
            {
                throw new WebVpnValidationException($"{context}中的设备字段 name 必须为字符串");
            }

            name = nameEl.GetString() ?? "";
        }

        var node = new NodeItem
        {
            Id = "",
            Name = name,
            Portal = portal,
            Host = host,
            Port = port,
            Path = path,
            Uuid = uuid
        };
        return WebVpnConfigValidator.NormalizeNode(node, generateId: true);
    }

    // ---------------------------------------------------------------------------------------------
    // Parse links / JSON
    // ---------------------------------------------------------------------------------------------

    /// <summary>Parses a webvpn2vpn://device link. Only the fixed portal is accepted.</summary>
    public static NodeItem ParseDeviceLink(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接");
        }

        var (authority, rest) = SplitLink(trimmed);
        if (authority == WebVpnConstants.HostGroup)
        {
            throw new WebVpnValidationException("不是有效的设备分享链接");
        }

        if (authority != WebVpnConstants.HostDevice)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接");
        }

        return DeviceFromQuery(ParseQuery(rest));
    }

    /// <summary>Parses a webvpn2vpn://group link.</summary>
    public static GroupSharePayload ParseGroupLink(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接");
        }

        var (authority, rest) = SplitLink(trimmed);
        if (authority != WebVpnConstants.HostGroup)
        {
            throw new WebVpnValidationException("不是有效的分组分享链接");
        }

        var map = ParseQuery(rest);
        RequireVersion(map);
        var rawDevices = map.TryGetValue("devices", out var dv) ? dv : "";
        if (rawDevices.Trim().Length == 0)
        {
            throw new WebVpnValidationException("分组链接缺少 devices 参数");
        }

        var json = Base64UrlDecode(rawDevices);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new WebVpnValidationException("分组链接内容无效");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new WebVpnValidationException("分组链接内容无效");
            }

            if (root.GetArrayLength() == 0)
            {
                throw new WebVpnValidationException("分组链接中没有设备");
            }

            var devices = new List<NodeItem>();
            foreach (var element in root.EnumerateArray())
            {
                devices.Add(DeviceFromJsonElement(element, "分组链接"));
            }

            var groupName = map.TryGetValue("name", out var nm) ? nm.Trim() : "";
            if (groupName.Length == 0)
            {
                groupName = WebVpnConstants.SharedGroupName;
            }

            groupName = WebVpnConfigValidator.NormalizeGroupName(groupName);
            return new GroupSharePayload(groupName, devices);
        }
    }

    /// <summary>Parses a compact single-device JSON object (same fields as the group array element).</summary>
    public static NodeItem ParseDeviceJson(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享内容");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享内容");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new WebVpnValidationException("分享内容格式无效（设备应为 JSON 对象）");
            }

            return DeviceFromJsonElement(root, "分享内容");
        }
    }

    /// <summary>Parses a compact JSON array of devices (group import). Empty group name falls back to 分享分组.</summary>
    public static GroupSharePayload ParseGroupJson(string? text, string? groupName = null)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享内容");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享内容");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new WebVpnValidationException("分享内容格式无效（分组应为 JSON 数组）");
            }

            if (root.GetArrayLength() == 0)
            {
                throw new WebVpnValidationException("分享分组中没有设备");
            }

            var devices = new List<NodeItem>();
            foreach (var element in root.EnumerateArray())
            {
                devices.Add(DeviceFromJsonElement(element, "分享内容"));
            }

            var name = (groupName ?? "").Trim();
            if (name.Length == 0)
            {
                name = WebVpnConstants.SharedGroupName;
            }

            name = WebVpnConfigValidator.NormalizeGroupName(name);
            return new GroupSharePayload(name, devices);
        }
    }

    /// <summary>
    /// Parses any supported share text: webvpn2vpn://device|group links or compact device/group JSON.
    /// Generic proxy links (vmess://, vless://, http(s)://) and legacy webvpn2vpn://import are rejected.
    /// </summary>
    public static SharePayload ParseSharePayload(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new WebVpnValidationException("不是有效的 WebVPN 分享链接");
        }

        if (trimmed.StartsWith('['))
        {
            return ParseGroupJson(trimmed);
        }

        if (trimmed.StartsWith('{'))
        {
            return new DeviceSharePayload(ParseDeviceJson(trimmed));
        }

        var (authority, _) = SplitLink(trimmed);
        return authority switch
        {
            WebVpnConstants.HostDevice => new DeviceSharePayload(ParseDeviceLink(trimmed)),
            WebVpnConstants.HostGroup => ParseGroupLink(trimmed),
            _ => throw new WebVpnValidationException("不是有效的 WebVPN 分享链接")
        };
    }

    // ---------------------------------------------------------------------------------------------
    // De-duplication key: (portal, host, port, path, uuid)
    // ---------------------------------------------------------------------------------------------

    /// <summary>De-duplication key tuple (portal, host, port, path, uuid).</summary>
    public static string DedupKey(NodeItem? node)
    {
        if (node is null)
        {
            throw new WebVpnValidationException("节点不能为空");
        }

        var portal = WebVpnConfigValidator.NormalizePortal(node.Portal);
        return string.Join(
            "\u001f",
            portal,
            (node.Host ?? "").Trim(),
            node.Port.ToString(CultureInfo.InvariantCulture),
            (node.Path ?? "").Trim(),
            (node.Uuid ?? "").Trim());
    }

    public static bool IsSameServer(NodeItem? a, NodeItem? b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        return string.Equals(DedupKey(a), DedupKey(b), StringComparison.Ordinal);
    }

    /// <summary>
    /// Merges imported nodes into an existing list: same-server nodes (portal,host,port,path,uuid)
    /// update only the name and keep their local id; new nodes are appended with generated ids.
    /// </summary>
    public static (List<NodeItem> Nodes, int Added, int Updated) MergeNodes(
        IReadOnlyList<NodeItem>? existing,
        IEnumerable<NodeItem>? incoming)
    {
        var result = new List<NodeItem>();
        if (existing is not null)
        {
            foreach (var item in existing)
            {
                result.Add(WebVpnConfigValidator.NormalizeNode(item, generateId: false));
            }
        }

        var added = 0;
        var updated = 0;
        foreach (var raw in incoming ?? Enumerable.Empty<NodeItem>())
        {
            var item = WebVpnConfigValidator.NormalizeNode(raw, generateId: true);
            var index = result.FindIndex(existingItem => IsSameServer(existingItem, item));
            if (index >= 0)
            {
                var prev = result[index];
                result[index] = new NodeItem
                {
                    Id = prev.Id,
                    Name = item.Name,
                    Portal = prev.Portal,
                    Host = prev.Host,
                    Port = prev.Port,
                    Path = prev.Path,
                    Uuid = prev.Uuid
                };
                updated++;
            }
            else
            {
                result.Add(item);
                added++;
            }
        }

        return (result, added, updated);
    }
}
