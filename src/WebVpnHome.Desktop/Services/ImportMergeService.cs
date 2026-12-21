using WebVpnHome.Core;

namespace WebVpnHome.Desktop.Services;

/// <summary>Outcome of importing a single device into a config (in-memory; caller persists).</summary>
public sealed record DeviceImportResult(
    NodeItem Node,
    int AddedCount,
    int UpdatedCount,
    bool CurrentNodeChanged);

/// <summary>Outcome of importing a group payload into a config (in-memory; caller persists).</summary>
public sealed record GroupImportResult(
    string GroupName,
    bool GroupCreated,
    int AddedCount,
    int UpdatedCount,
    bool CurrentNodeChanged);

/// <summary>
/// Pure merge/dedupe logic for SR-11/SR-12 imports on top of <see cref="WebVpnShareCodec"/>:
/// nodes dedupe by (portal,host,port,path,uuid) updating the name and keeping the local id; groups reuse
/// an existing group with the same name and only add member references; an empty currentNodeId is set
/// to the first imported node. All validation happens before any mutation so failed imports leave the
/// config unchanged.
/// </summary>
public static class ImportMergeService
{
    public static DeviceImportResult ImportDevice(AppConfig config, NodeItem incoming)
    {
        if (config is null)
        {
            throw new WebVpnValidationException("配置不能为空");
        }

        var normalizedIncoming = WebVpnConfigValidator.NormalizeNode(incoming, generateId: true);
        var (nodes, added, updated) = WebVpnShareCodec.MergeNodes(config.Nodes, new[] { normalizedIncoming });
        var importedNode = FindMerged(nodes, normalizedIncoming)
            ?? throw new WebVpnValidationException("导入节点失败");

        var currentChanged = false;
        var currentNodeId = (config.CurrentNodeId ?? "").Trim();
        if (currentNodeId.Length == 0 || nodes.All(n => !string.Equals(n.Id, currentNodeId, StringComparison.Ordinal)))
        {
            config.CurrentNodeId = importedNode.Id;
            currentChanged = true;
        }

        config.Nodes = nodes;
        return new DeviceImportResult(importedNode.Clone(), added, updated, currentChanged);
    }

    public static GroupImportResult ImportGroup(AppConfig config, GroupSharePayload payload)
    {
        if (config is null)
        {
            throw new WebVpnValidationException("配置不能为空");
        }

        if (payload is null)
        {
            throw new WebVpnValidationException("分组分享内容不能为空");
        }

        var groupName = WebVpnConfigValidator.NormalizeGroupName(payload.Name);
        if (payload.Devices is null || payload.Devices.Count == 0)
        {
            throw new WebVpnValidationException("分享分组中没有设备");
        }

        // Validate every device before mutating anything: one invalid device rejects the whole batch.
        var normalizedDevices = new List<NodeItem>();
        foreach (var device in payload.Devices)
        {
            normalizedDevices.Add(WebVpnConfigValidator.NormalizeNode(device, generateId: true));
        }

        var existingNodes = (config.Nodes ?? new List<NodeItem>()).Select(n => n.Clone()).ToList();
        var (nodes, added, updated) = WebVpnShareCodec.MergeNodes(existingNodes, normalizedDevices);

        var importedIds = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in normalizedDevices)
        {
            var merged = FindMerged(nodes, device);
            if (merged is not null && seenIds.Add(merged.Id))
            {
                importedIds.Add(merged.Id);
            }
        }

        var groups = (config.Groups ?? new List<NodeGroup>()).Select(g => g.Clone()).ToList();
        var group = groups.FirstOrDefault(g => string.Equals((g.Name ?? "").Trim(), groupName, StringComparison.Ordinal));
        var groupCreated = false;
        if (group is null)
        {
            group = new NodeGroup
            {
                Id = Guid.NewGuid().ToString(),
                Name = groupName,
                NodeIds = new List<string>()
            };
            groups.Add(group);
            groupCreated = true;
        }

        foreach (var id in importedIds)
        {
            if (!group.NodeIds.Contains(id, StringComparer.Ordinal))
            {
                group.NodeIds.Add(id);
            }
        }

        var currentChanged = false;
        var currentNodeId = (config.CurrentNodeId ?? "").Trim();
        if (currentNodeId.Length == 0 || nodes.All(n => !string.Equals(n.Id, currentNodeId, StringComparison.Ordinal)))
        {
            var firstId = importedIds.FirstOrDefault() ?? nodes.FirstOrDefault()?.Id ?? "";
            if (firstId.Length > 0)
            {
                config.CurrentNodeId = firstId;
                currentChanged = true;
            }
        }

        config.Nodes = nodes;
        config.Groups = groups;
        return new GroupImportResult(groupName, groupCreated, added, updated, currentChanged);
    }

    /// <summary>
    /// Parses pasted text (link or compact JSON) and merges the contained device(s) into the config.
    /// Group payloads are accepted as a list of nodes without creating a group (used by the nodes page).
    /// </summary>
    public static DeviceImportResult ImportNodesFromText(AppConfig config, string text)
    {
        var payload = WebVpnShareCodec.ParseSharePayload(text);
        switch (payload)
        {
            case DeviceSharePayload device:
                return ImportDevice(config, device.Device);
            case GroupSharePayload group:
            {
                if (group.Devices.Count == 0)
                {
                    throw new WebVpnValidationException("分享分组中没有设备");
                }

                var normalized = group.Devices.Select(d => WebVpnConfigValidator.NormalizeNode(d, generateId: true)).ToList();
                var existing = (config.Nodes ?? new List<NodeItem>()).Select(n => n.Clone()).ToList();
                var (nodes, added, updated) = WebVpnShareCodec.MergeNodes(existing, normalized);
                var firstMerged = FindMerged(nodes, normalized[0]) ?? nodes[0];
                var currentChanged = false;
                var currentNodeId = (config.CurrentNodeId ?? "").Trim();
                if (currentNodeId.Length == 0 || nodes.All(n => !string.Equals(n.Id, currentNodeId, StringComparison.Ordinal)))
                {
                    config.CurrentNodeId = firstMerged.Id;
                    currentChanged = true;
                }

                config.Nodes = nodes;
                return new DeviceImportResult(firstMerged.Clone(), added, updated, currentChanged);
            }
            default:
                throw new WebVpnValidationException("不是有效的 WebVPN 分享内容");
        }
    }

    /// <summary>Parses a group link/JSON array and merges it into the config. Non-group payloads are rejected.</summary>
    public static GroupImportResult ImportGroupFromText(AppConfig config, string text)
    {
        var payload = WebVpnShareCodec.ParseSharePayload(text);
        if (payload is not GroupSharePayload group)
        {
            throw new WebVpnValidationException("这不是分组分享内容，请使用节点设备页导入单台设备");
        }

        return ImportGroup(config, group);
    }

    /// <summary>Resolves a group's member nodes in group order, skipping missing references.</summary>
    public static List<NodeItem> ResolveGroupNodes(AppConfig config, NodeGroup group)
    {
        var byId = (config.Nodes ?? new List<NodeItem>())
            .Where(n => n is not null)
            .GroupBy(n => n.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var result = new List<NodeItem>();
        foreach (var id in group.NodeIds ?? new List<string>())
        {
            if (byId.TryGetValue(id, out var node))
            {
                result.Add(node);
            }
        }

        return result;
    }

    private static NodeItem? FindMerged(IReadOnlyList<NodeItem> merged, NodeItem incoming)
    {
        var key = WebVpnShareCodec.DedupKey(incoming);
        return merged.FirstOrDefault(n => string.Equals(WebVpnShareCodec.DedupKey(n), key, StringComparison.Ordinal));
    }
}
