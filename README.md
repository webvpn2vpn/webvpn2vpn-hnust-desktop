> **WebVPN2VPN · 湖科大桌面客户端**
> 项目主页：https://github.com/webvpn2vpn/webvpn2vpn-manifest

# WebVPN2VPN Desktop

「WebVPN2VPN」桌面端：面向湖南科技大学（HNUST）的 WebVPN 桌面客户端，提供 WebVPN 登录与自动续签、节点设备与节点组管理分享、端口转发以及可选的仅本机本地代理。

- 技术栈：.NET 10（`net10.0`）+ Avalonia 11.3.24（MVVM 风格 ViewModel），内核为单 `sing-box` 子进程（锁定 1.13.14，VLESS over WebSocket + TLS）。
- 固定门户：`webvpn.hnust.edu.cn`，界面与模型均不提供修改门户域名；分享链接保留并校验 `portal` 字段，非该门户中文拒绝。
- 许可：GPL-3.0（见 `LICENSE`）。

## 工程结构

| 路径 | 内容 |
| --- | --- |
| `src/WebVpnHome.Core` | 模型/校验、配置读写导入导出、WebVPN 登录与凭据中间值、分享编解码、sing-box 配置生成 |
| `src/WebVpnHome.CoreRunner` | sing-box 子进程托管、日志轮转脱敏、会话探测/自动续签、`ForwardingCoordinator`、代理环境检测 |
| `src/WebVpnHome.Desktop` | Avalonia 壳与五页界面、设置分页、托盘、单实例、OS 安全存储实现、ViewModel 与对话服务 |
| `tests/WebVpnHome.Core.Tests` / `tests/WebVpnHome.CoreRunner.Tests` / `tests/WebVpnHome.Desktop.Tests` | 单元测试（共 262 项） |
| `scripts/fetch-core.ps1`、`core-manifest.json` | 按 RID 下载/校验锁定版本的 sing-box（二进制不入库） |

## 构建前置

- .NET SDK 10.0.405 安装在 `D:\dotnet10`（非默认路径）。执行前设置：

```powershell
$env:DOTNET_ROOT = 'D:\dotnet10'
$env:PATH = "D:\dotnet10;$env:PATH"
$env:NUGET_PACKAGES = 'D:\nuget\packages'
```

- NuGet 包恢复首次需要网络（Avalonia 11.3.24、QRCoder 1.10.0、System.Security.Cryptography.ProtectedData 10.0.0、xUnit 2.9.2 等）；需要代理时设置 `HTTP_PROXY` / `HTTPS_PROXY`（如 `http://127.0.0.1:10808`）。
- sing-box 内核不随仓库提交；发布前用 `scripts/fetch-core.ps1` 按 `core-manifest.json` 校验 SHA-256 后放入发布目录的 `core/`。

## 构建与测试

在 `desktop/` 仓库根目录执行：

```powershell
dotnet test WebVpnHome.sln
dotnet build WebVpnHome.sln -c Release
```

- 单测：Core 132 项 + CoreRunner 64 项 + Desktop 66 项，共 262 项；全部离线/注入模拟，不访问真实校园服务。
- Release 构建零警告、零错误（`TreatWarningsAsErrors`）。

## 发布与运行

```powershell
# 1. 自包含发布（四个 RID 均可尝试；macOS/Linux 仅交叉发布，未运行验证）
dotnet publish src/WebVpnHome.Desktop -c Release -r win-x64 --self-contained true -o D:\tmp\webvpn-publish\win-x64

# 2. 下载并校验锁定版本 sing-box 到发布目录的 core/ 子目录
pwsh scripts/fetch-core.ps1 -Rid win-x64 -OutputDir D:\tmp\webvpn-publish\win-x64\core

# 3. 运行（也可直接运行发布目录中的 WebVpnHome.Desktop.exe）
D:\tmp\webvpn-publish\win-x64\WebVpnHome.Desktop.exe
```

- 发布产物归档在仓库根目录外层的 `artifacts/desktop/`：`WebVPNHome_Desktop_0.1.0_{win-x64,linux-x64,osx-x64,osx-arm64}.zip` 与 `SHA256SUMS.txt`（不入库）。每个 zip 根目录为自包含应用，`core/` 内含对应 RID 的 `sing-box(.exe)` 与 `core-manifest.json`。
- 默认内核路径为 `<应用目录>/core/sing-box`（Windows 为 `sing-box.exe`）。仅当随包内核缺失时，开发环境可用环境变量 `WEBVPNHOME_SINGBOX` 指向外部内核作为兜底；该变量不是常规用法。
- 开发运行：`dotnet run --project src/WebVpnHome.Desktop -c Release`（需自行准备内核或设置上述环境变量）。

## 使用说明

### 主窗口

- 左侧固定五项导航：`WebVPN 登录` / `节点设备` / `节点组` / `端口转发` / `设置`，当前页高亮。
- 顶部常驻状态区跨页可见：登录状态、当前节点、核心运行状态（未运行/启动中/运行中/失败）、`启动转发/停止转发` 按钮、最近错误摘要（错误文本会剥离 ANSI 控制符并隐藏堆栈）。
- 标题「WebVPN 回家」，默认 1180×760、最小 960×640；主题跟随系统/浅色/深色；语言简体中文（默认）/English。
- 单实例：用户级互斥 + 命名管道；再次启动会激活已有窗口后退出，避免并发写配置或争抢端口。
- 托盘：应用图标复用「亮灯房子」主题（`Assets/app.ico`、`app-256.png`）；菜单为 显示主窗口 / 启动或停止转发 / 退出；左键单击托盘图标恢复主窗口。
- 关闭主窗口行为默认最小化到托盘（`closeBehavior=tray`），设为直接退出时关闭窗口会停止核心、删除运行期配置并退出；托盘「退出」同样停止核心、清理运行期配置并释放资源。

### WebVPN 登录

- 门户 `webvpn.hnust.edu.cn` 固定只读展示（无域名输入框）；输入学号与密码（掩码），均可预填上次成功学号/已有安全存储凭据的用户名。
- 「自动续签（仅安全保存不可逆凭据中间值，不保存密码）」默认不勾选。勾选后登录成功时仅将 `{portal, username, credential="__RSA__…", publicKeyFingerprint, savedAt}` 存入系统安全存储；密码仅本次登录在内存使用，不写入配置、日志或导出数据。
  - Windows：`ProtectedData`（DPAPI，当前用户）加密后写入 `%APPDATA%\WebVpnHome\secrets\credential.dat`。
  - macOS：调用系统 `security` 写入 Keychain；Linux：调用 `secret-tool`（libsecret）。
  - 平台安全存储不可用或失败时提示「此系统无法安全保存登录凭据」，不会回退明文。
- 取消勾选会立即删除安全存储条目并关闭「启动时自动运行」；退出登录停止核心、清内存会话、删除运行期配置与安全存储条目；未勾选登录时也会删除旧条目。
- 状态显示 未登录 / 登录中（仅一处进度）/ 已登录（学号、门户、最近自动续签时间）/ 已过期 / 失败 / 已暂停。掉线由运行期探测驱动：判定过期且存在有效安全存储条目时自动续签（核心自动重启，监听端口保持），连续失败暂停后显示错误与「重试登录」按钮；凭据失效（公钥指纹变化）或服务端拒绝时会删除安全存储条目、取消自动续签勾选并提示重新输入密码，网络异常不会删除凭据。

### 节点设备

- 列表显示名称、`host:port`、路径与 UUID 摘要及「当前节点」标记；空列表给出新增/粘贴导入引导。
- 新增/编辑：门户固定只读，字段为 名称（可空，空时用内网主机）、内网主机、WS 端口、WS 路径、VLESS UUID；字段校验使用 Core 的中文错误提示。支持复制（生成新 id 副本）、删除（二次确认；删除当前节点后自动选列表下一台或置空，并从分组中移除引用）、设为当前、分享。
- 分享：生成 SR-01@r2 单设备链接 `webvpn2vpn://device?...`（固定门户、参数顺序与百分号编码与 Core 完全一致），弹窗展示离线生成的二维码（QRCoder，无网络/CDN）与只读链接，支持复制链接。
- 粘贴导入：接受 `webvpn2vpn://device?...` 链接、单设备 JSON 或分组分享内容（仅导入节点，不创建分组）；按 `(portal,host,port,path,uuid)` 去重，存在则更新名称并保留本地 id，否则新增；提示新增/更新数量；无当前节点时设当前；非固定门户、通用代理链接（`vmess://`、`vless://`、`http(s)://` 等）及非法内容中文拒绝且不落库。

### 节点组

- 分组仅用于整理与整组分享，不影响连接使用的当前节点；不提供订阅、定时拉取或自动更新。
- 列表显示组名、节点数、成员摘要；支持新建、改名（非空、≤64 字符、去空白后不重名）、删除（确认文案明确「只删除分组与成员关系，不删除节点」）、编辑成员（在现有节点中勾选，空组可保存但不可分享）。
- 整组分享：生成 `webvpn2vpn://group?...`（固定键顺序紧凑 JSON 的 base64url 无填充，逐字符与 Core 一致），离线二维码 + 复制链接；空组提示「空分组无法分享」。
- 粘贴导入：接受分组链接或设备 JSON 数组；空组名兜底「分享分组」；逐台校验（含固定门户），任一台非法整批拒绝；按组名复用并并入节点，节点按五元组去重更新/新增，加入全局节点列表；提示组名与新增/更新数量；无当前节点时把第一台设为当前。

### 端口转发

- 规则字段：名称（空时用本地端口）、启用开关、本地监听地址（仅 `127.0.0.1` / `0.0.0.0`，选后者时提示「局域网可访问」）、本地端口、远端主机、远端端口、协议 `tcp`/`udp`。校验（端口范围、主机格式、已启用规则冲突矩阵、与启用的本地代理端口冲突）复用 Core 中文错误。
- 页面与顶部状态区均可启动/停止；启动前检查内核路径存在与可执行。未选择当前节点、未登录、无启用规则且本地代理未开启、代理环境禁用且无规则、缺少内核等情况给出中文引导/错误。
- 规则增删改/启停、当前节点切换、节点增删改、本地代理开关/端口变化、配置导入/重置在核心运行中时自动调用 `ForwardingCoordinator.ApplyConfigAsync` 重启核心；失败时停止核心并显示原因。
- 运行状态、当前节点、最近错误跨页可见；错误与日志摘要展示前剥离 ANSI 控制符。

### 设置（分页）

- **常规**：语言（简体中文/English）、主题（跟随系统/浅色/深色）、开机自启（Windows 当前用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 值 `WebVpnHome`；macOS LaunchAgent；Linux XDG autostart）、关闭主窗口行为（最小化到托盘/直接退出）、启动时自动运行（仅当安全存储存在自动续签凭据时可用，否则禁用并提示「需登录并勾选自动续签后才能自动运行」；开启时启动后使用存储的中间值自动登录并启动转发，失败保持未运行并显示原因）。
- **核心**：显示当前生效的 sing-box 路径（默认随包路径 `<应用目录>/core/sing-box(.exe)`）与「默认/自定义」标记；可保存自定义路径（校验存在/可执行，中文错误）并提供「恢复默认」；日志级别 `warn`（默认）/`info`/`debug`（下次启动或重启转发生效）；显示日志目录与「打开日志目录」（Windows `explorer.exe`、macOS `open`、Linux `xdg-open`）。
- **网络**：仅可选本地代理（次要功能）：开关默认关闭、监听地址固定 `127.0.0.1`、端口默认 `10808`（1–65535，可改并校验与规则冲突）；开启时运行配置追加本地 `mixed`（SOCKS5+HTTP）入站并路由到当前节点；不修改系统代理、不创建 TUN、不接管 DNS/路由，也无延迟测试入口。
  - 应用启动、进入设置、切换到网络分页及每次尝试开启前调用 `ProxyEnvironmentDetector` 检测：代理环境变量 `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY`（不区分大小写）非空、Windows 系统代理已启用、或本地代理端口被占用/不可绑定。任一命中时自动关闭本地代理（写回配置并禁用开关与端口编辑），显示「检测到系统已有代理环境，已禁用本地代理，仅保留端口映射」，运行期配置不生成 `mixed`；环境解除后可通过重新进入设置或「重新检测」恢复后手动开启。
- **数据**：导出配置（文件保存对话框，写入 Core `Export` 的 JSON：节点/分组/规则/设置，不含秘密、凭据、票据、日志且 `corePath` 为空）；导入配置（选择 JSON 文件，Core `ImportAsync` 整体校验并原子替换，非法整份拒绝且保留原配置，`corePath` 忽略回落随包内核；成功后刷新界面并在运行中时重启核心）；重置设置（仅恢复设置默认值，不动节点/分组/规则/自动续签凭据）；清空全部数据（二次确认，停止核心/清会话/删运行期文件与配置/删除安全存储条目/取消自动续签/关闭开机自启/清 UI 状态，保留日志）。
- **关于**：应用名与版本 `v0.1.0`、包信息 `WebVPNHome.Desktop · net10.0 · GPL-3.0`、GPL-3.0 许可、Avalonia 11.3.24 / .NET 10、sing-box 锁定清单版本与当前可执行文件版本/路径（读取 `core-manifest.json` 并执行 `sing-box version`，缺失时中文提示）；无更新检查或外部链接。

## 本地数据位置

| 平台 | 数据目录 | 说明 |
| --- | --- | --- |
| Windows | `%APPDATA%\WebVpnHome\` | 配置文件 `config.json`、`ui-state.json`（最近学号/设置分页）、`logs\core*.log`、`runtime\runtime-config.json`、`secrets\credential.dat` |
| macOS | `~/Library/Application Support/WebVpnHome/` | 同上 |
| Linux | `$XDG_CONFIG_HOME/webvpn2vpn/`（缺省 `~/.config/webvpn2vpn/`） | 同上 |

- `config.json`（`version: 1`）只存非敏感数据：节点、分组、端口规则与设置；原子写（临时文件 + rename）。不包含密码、凭据中间值、票据或 `autoRenew` 字段（安全存储存在有效条目即视为启用自动续签）。
- `runtime/runtime-config.json` 含会话票据，放在用户私有目录（Windows 当前用户 ACL；POSIX 目录 0700/文件 0600），停止转发、退出登录、退出应用时删除。
- 核心日志位于 `logs/`，脱敏后按大小轮转（默认 3 个文件、单文件约 5 MB），不包含密码、凭据中间值或票据；清空全部数据时保留日志。
- 安全存储条目（Windows DPAPI 当前用户）位于 `secrets/credential.dat`；macOS/Linux 使用系统 Keychain/libsecret，不落应用目录文件。

## 安全边界

- 不保存明文密码：密码只在登录调用期间存在于内存；自动续签仅使用系统安全存储中的 `__RSA__…` 中间值与公钥指纹。
- 日志、错误提示、界面状态与配置/导出文件不出现密码、凭据中间值、票据明文或异常堆栈；运行配置正文不进入异常消息。
- 应用仅请求固定门户登录/CAS 相关地址与 `https://webvpn.hnust.edu.cn/user/info` 探测地址；节点与分享格式不内置其他部署参数；无遥测、无自动更新、无外链推广。

## 已知限制与验证范围

- v0.1.0 仅支持 VLESS over WebSocket + TLS 出站；不支持 VMess/Trojan/Hysteria2/Shadowsocks/HTTP 出站、订阅、系统代理、TUN、DNS 接管、分应用与延迟测试。
- Windows 已验证（本机普通用户、发布产物）：启动无崩溃、五页导航与空状态、粘贴导入节点、分享二维码弹窗、新建分组、新增端口规则、未登录/缺少内核错误提示、设置五个分页、英文与深色主题渲染、单实例（第二实例退出且首实例存活）、关闭到托盘、关闭直接退出、发布包内置 `core\sing-box.exe` 且关于页读取版本 `1.13.14`；单测覆盖 DPAPI 安全存储（文件不含明文）、导入合并/去重/组复用、代理环境自动禁用（注入 detector）、规则/分组/节点 CRUD、登录/退出/凭据失效与网络异常区分、自动运行、导出/导入/重置/清空、Windows `HKCU\Run` 开机自启、单实例互斥。另在界面截图验证中观察到本机存在代理环境变量时网络设置自动禁用本地代理并显示提示。
- 未验证：真实校园账号登录成功与错误分支、真实 `/cas/jwt/publicKey` 中间值跨时间/跨进程复用续签及服务端拒绝、真实 WebVPN 门户下端口转发端到端连通（含 UDP 经 VLESS+WS）、真实内核启动后的界面交互（需真实登录态）、托盘菜单项实际点击与重启后开机自启实测（相关逻辑有单测与注册表读写测试，托盘图标创建/窗口启动无异常已观察）。
- macOS / Linux：仅完成 `osx-x64`、`osx-arm64`、`linux-x64` 自包含交叉发布与内核归档，**未运行验证**；macOS Keychain 与 Linux `secret-tool` 路径未在对应平台执行，Linux 缺少 `secret-tool` 时按「此系统无法安全保存登录凭据」处理。
- 英文（en-US）覆盖五页导航、页面标题与副标题、主要按钮、状态标签、设置项标签与说明、确认/编辑对话框与关键提示；来自 Core 的字段校验/导入错误、部分 ViewModel 运行提示（如规则冲突、导入数量、配置导入/重置/清空结果）以及网络/内核错误保持中文回退显示。
- 代理环境检测限制：Windows 系统代理检测读取 `HKCU\...\Internet Settings` 的 `ProxyEnable/ProxyServer`；macOS/Linux 系统代理探测未实现（返回未启用），环境变量与端口占用检测仍生效；端口占用仅检测 `127.0.0.1` 的 TCP 绑定。
