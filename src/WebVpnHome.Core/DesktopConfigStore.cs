using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebVpnHome.Core;

/// <summary>
/// Reads/writes/exports/imports config.json v1 under the per-user config directory.
/// Writes are atomic (temp file + rename). Export contains only non-sensitive structure data and
/// clears corePath. Import validates the whole document (version, structure, enums, ranges,
/// references, port conflicts including the enabled local proxy), ignores corePath and replaces the
/// config only when everything is valid. Never stores or exports passwords, credential values,
/// tickets or logs.
/// </summary>
public sealed class DesktopConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string ConfigDirectory { get; }

    public string ConfigFilePath { get; }

    /// <param name="configDirectory">Optional override directory (tests); defaults to the per-user config directory.</param>
    public DesktopConfigStore(string? configDirectory = null)
    {
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? GetDefaultConfigDirectory()
            : configDirectory.Trim();
        ConfigFilePath = Path.Combine(ConfigDirectory, "config.json");
    }

    /// <summary>Per-platform user config directory (Windows %APPDATA%\WebVpnHome, macOS Application Support, Linux XDG).</summary>
    public static string GetDefaultConfigDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = Environment.GetEnvironmentVariable("APPDATA") ?? "";
            }

            return Path.Combine(appData, "WebVpnHome");
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "WebVpnHome");
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            return Path.Combine(xdg, "webvpn2vpn");
        }

        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userHome, ".config", "webvpn2vpn");
    }

    /// <summary>Loads config.json; returns a default config when the file does not exist.</summary>
    public async Task<AppConfig> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(ConfigFilePath))
        {
            return new AppConfig();
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(ConfigFilePath, Encoding.UTF8, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new WebVpnConfigException("读取配置文件失败");
        }

        return ParseConfig(json, ignoreCorePath: false);
    }

    /// <summary>Validates and atomically writes config.json.</summary>
    public async Task SaveAsync(AppConfig config, CancellationToken ct = default)
    {
        var json = SerializeConfig(config, forExport: false);
        await WriteAtomicAsync(json, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Exports the config as JSON (same structure as config.json) for backup/sharing. Contains no
    /// secrets and clears corePath (machine-specific path).
    /// </summary>
    public string Export(AppConfig config) => SerializeConfig(config, forExport: true);

    /// <summary>Loads the current config and returns its export JSON.</summary>
    public async Task<string> ExportCurrentAsync(CancellationToken ct = default)
    {
        var current = await LoadAsync(ct).ConfigureAwait(false);
        return Export(current);
    }

    /// <summary>
    /// Parses and validates an imported config JSON without touching disk. corePath is ignored and
    /// reset to empty. Throws <see cref="WebVpnConfigException"/> with a Chinese error on any problem.
    /// </summary>
    public static AppConfig ParseImport(string? json) => ParseConfig(json ?? "", ignoreCorePath: true);

    /// <summary>
    /// Validates and imports config JSON, atomically replacing config.json. On any validation error
    /// the previous file is left untouched.
    /// </summary>
    public async Task<AppConfig> ImportAsync(string? json, CancellationToken ct = default)
    {
        var config = ParseConfig(json ?? "", ignoreCorePath: true);
        var serialized = JsonSerializer.Serialize(config, JsonOptions);
        await WriteAtomicAsync(serialized, ct).ConfigureAwait(false);
        return config;
    }

    /// <summary>Restores only settings to defaults; nodes, groups and port rules are untouched.</summary>
    public async Task<AppConfig> ResetSettingsAsync(CancellationToken ct = default)
    {
        var current = File.Exists(ConfigFilePath) ? await LoadAsync(ct).ConfigureAwait(false) : new AppConfig();
        current.Settings = new DesktopSettings();
        await SaveAsync(current, ct).ConfigureAwait(false);
        return current;
    }

    /// <summary>
    /// Clears config.json (and any stale temp files). Secure-store credentials and logs are handled by
    /// the caller / higher layer.
    /// </summary>
    public Task ClearAllDataAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                File.Delete(ConfigFilePath);
            }

            if (Directory.Exists(ConfigDirectory))
            {
                foreach (var temp in Directory.EnumerateFiles(ConfigDirectory, "config.json.tmp-*"))
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (IOException)
                    {
                        // Best-effort cleanup of stale temp files.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new WebVpnConfigException("清除配置数据失败");
        }

        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------------------------------------
    // Internal helpers
    // ---------------------------------------------------------------------------------------------

    private static AppConfig ParseConfig(string? json, bool ignoreCorePath)
    {
        var text = json ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new WebVpnConfigException("配置文件内容为空");
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            ValidateStructure(doc.RootElement);
        }
        catch (JsonException)
        {
            throw new WebVpnConfigException("配置文件不是有效的 JSON");
        }

        AppConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<AppConfig>(text, JsonOptions);
        }
        catch (JsonException)
        {
            throw new WebVpnConfigException("配置文件结构无效：字段类型不正确");
        }

        if (config is null)
        {
            throw new WebVpnConfigException("配置文件结构无效");
        }

        try
        {
            return WebVpnConfigValidator.NormalizeConfig(config, ignoreCorePath);
        }
        catch (WebVpnValidationException ex)
        {
            throw new WebVpnConfigException(ex.Message);
        }
    }

    private static void ValidateStructure(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new WebVpnConfigException("配置文件结构无效：根节点必须是对象");
        }

        if (!root.TryGetProperty("version", out var versionEl)
            || versionEl.ValueKind != JsonValueKind.Number
            || !versionEl.TryGetInt32(out var version))
        {
            throw new WebVpnConfigException("配置文件缺少有效的 version 字段（必须为 1）");
        }

        if (version != AppConfig.CurrentVersion)
        {
            throw new WebVpnConfigException("不支持的配置版本（仅支持 version=1）");
        }

        if (root.TryGetProperty("currentNodeId", out var currentEl)
            && currentEl.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            throw new WebVpnConfigException("配置文件结构无效：currentNodeId 必须为字符串");
        }

        foreach (var listName in new[] { "nodes", "groups", "portRules" })
        {
            if (!root.TryGetProperty(listName, out var listEl) || listEl.ValueKind != JsonValueKind.Array)
            {
                throw new WebVpnConfigException($"配置文件结构无效：缺少 {listName} 列表");
            }
        }

        if (!root.TryGetProperty("settings", out var settingsEl) || settingsEl.ValueKind != JsonValueKind.Object)
        {
            throw new WebVpnConfigException("配置文件结构无效：缺少 settings 对象");
        }

        if (!settingsEl.TryGetProperty("localProxy", out var localProxyEl) || localProxyEl.ValueKind != JsonValueKind.Object)
        {
            throw new WebVpnConfigException("配置文件结构无效：缺少 settings.localProxy 对象");
        }
    }

    private static string SerializeConfig(AppConfig? config, bool forExport)
    {
        AppConfig normalized;
        try
        {
            normalized = WebVpnConfigValidator.NormalizeConfig(config, ignoreCorePath: forExport);
        }
        catch (WebVpnValidationException ex)
        {
            throw new WebVpnConfigException(ex.Message);
        }

        return JsonSerializer.Serialize(normalized, JsonOptions);
    }

    private async Task WriteAtomicAsync(string json, CancellationToken ct)
    {
        var tmpPath = Path.Combine(ConfigDirectory, $"config.json.tmp-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var bytes = Utf8NoBom.GetBytes(json);
            await using (var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tmpPath, ConfigFilePath, overwrite: true);
            tmpPath = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new WebVpnConfigException("保存配置文件失败");
        }
        finally
        {
            if (tmpPath.Length > 0 && File.Exists(tmpPath))
            {
                try
                {
                    File.Delete(tmpPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                    // Best-effort cleanup.
                }
            }
        }
    }
}
