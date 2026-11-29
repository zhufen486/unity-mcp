# 安装与接入

从零到「agent 能操作你的 Unity 编辑器」，大约 5 分钟。

- [前置要求](#前置要求)
- [一、Unity 端](#一unity-端)
- [二、Node 端](#二node-端)
- [三、接到 MCP 客户端](#三接到-mcp-客户端)
- [四、局域网 / 跨机器](#四局域网--跨机器)
- [五、卸载](#五卸载)
- [六、装不上时](#六装不上时)

## 前置要求

| | 版本 | 说明 |
|---|---|---|
| Unity | 2019.4 及以上 | 开发验证在 Unity 6（6000.0.84f1）；内置渲染管线与 URP 都测过 |
| Node | 18 及以上 | 服务器零依赖，不需要 `npm install` |
| 系统 | Windows / macOS / Linux | Unity 端用 `TcpListener`，全平台一致 |

不需要装任何 Unity 包，不需要改 `manifest.json`（要用 uGUI / Timeline 工具时项目里得有对应包，见[能力边界](USAGE.md#能力边界)）。

## 一、Unity 端

在 Unity 里跑一个本地 HTTP 桥，把编辑器操作暴露成工具。两种装法，任选。

### 方式 A：拷贝文件夹（最快）

1. 找到仓库里的 `unity/Editor` 文件夹
2. 整个复制到你的 Unity 项目：`Assets/UnityMcpBridge/Editor`
3. 回到 Unity，等它编译完

`Assets/UnityMcpBridge/Editor/` 下的文件：

```
UnityMcpBridge.cs    监听、路由、主线程调度
UnityMcpTools.cs     27 个工具的实现
UnityMcpContent.cs   动画 / UI / Timeline
UnityMcpScript.cs    C# 编译执行
UnityMcpUtil.cs      对象与类型解析
UnityMcpJson.cs      JSON 读写
UnityMcpWindow.cs    编辑器内的状态面板
UnityMcp.Editor.asmdef
```

### 方式 B：UPM 本地包

`Window > Package Manager` → 左上角 `+` → `Add package from disk...` → 选 `unity/package.json`。

适合你想跟着仓库更新、或者不想让包出现在 `Assets/` 里的情况。

### 验证

菜单栏出现 `Tools > Unity MCP > Bridge Window`。打开它，应该看到：

```
● running on 127.0.0.1:17653
  Unity      6000.0.84f1
  Project    D:/your/project
  Tools      27
```

看到绿点和端口就成了。点 `Ping self` 会往 Console 打一条 `unity_status` 的返回。

没起来的话：Console 里搜 `[UnityMcp]`，通常会告诉你端口被占还是编译出错。

### 设置

Bridge Window 里可改：

| 项 | 默认 | 说明 |
|---|---|---|
| Preferred port | 17653 | 被占用会自动往后找（最多 40 个） |
| Start with editor | 开 | 关掉后需要手动点 Start |
| Bind address | 127.0.0.1 | 改 `0.0.0.0` 才允许局域网访问 |
| Token | 空 | 非空时 `/call`、`/tools` 要求 `x-mcp-token` 头 |

改完点 `Apply network settings`，桥会重启。

## 二、Node 端

```bash
node server/unity-mcp-server.mjs
```

它会同时做两件事：

- 说 MCP 协议（stdio）—— 给 AI 客户端用
- 起网页工作室（`http://127.0.0.1:17800`）—— 给你自己用

打开浏览器看到「已连接 127.0.0.1:17653」就通了。

### 参数

| 参数 | 作用 |
|---|---|
| `--stdio` | 强制启用 stdio（stdin 是管道时自动启用） |
| `--no-ui` / `--headless` | 不启网页，只跑 MCP |
| `--http-port 17800` | 网页端口，占用会自动往后找 |
| `--unity-port 17653` | 指定桥端口 |
| `--strict-port` | 配合上一项钉死实例，不回退扫描（多项目同时开时用） |
| `--project <路径>` | 指定 Unity 项目根，读 `Temp/UnityMcpBridge.json` 快速定位 |
| `--host <ip>` | 连远程桥 |
| `--token <token>` | 桥设了 token 时用 |
| `--open` | 启动后自动开浏览器 |

也可以写成脚本：

```json
{
  "scripts": {
    "studio": "node server/unity-mcp-server.mjs --open",
    "mcp": "node server/unity-mcp-server.mjs --stdio --no-ui",
    "test": "node server/test-mcp.mjs"
  }
}
```

## 三、接到 MCP 客户端

统一原则：客户端用 stdio 拉起 server，参数带 `--stdio --no-ui`（网页由你自己按需开）。

把下面的 `/绝对/路径/unity-mcp` 换成你 clone 的位置。**Windows 用正斜杠**，或双反斜杠。

### Claude Desktop

配置文件位置：

- Windows：`%APPDATA%\Claude\claude_desktop_config.json`
- macOS：`~/Library/Application Support/Claude/claude_desktop_config.json`

```json
{
  "mcpServers": {
    "unity": {
      "command": "node",
      "args": ["/绝对/路径/unity-mcp/server/unity-mcp-server.mjs", "--stdio", "--no-ui"]
    }
  }
}
```

存盘，完全退出 Claude（不是关窗口），再打开。对话里问「用 unity_status 看看现在打开了什么场景」验证。

### Cursor

`Settings > MCP` → `Add new MCP server`：

```json
{
  "mcpServers": {
    "unity": {
      "command": "node",
      "args": ["/绝对/路径/unity-mcp/server/unity-mcp-server.mjs", "--stdio", "--no-ui"]
    }
  }
}
```

### Cline / Continue / 其他

只要支持 stdio MCP，配置形状一样：`command` = `node`，`args` = server 脚本路径 + `--stdio --no-ui`。

### DSH

仓库带了配置型 bundle（`dsh-bundle/`），装好后工具名是 `mcp__unity__*`：

```bash
# 1. 准备 patch（仓库里是 .example，因为绝对路径因人而异）
cp dsh-bundle/cordis.patch.yml.example dsh-bundle/cordis.patch.yml
# 2. 把里面的 <REPO> 换成你的实际路径
# 3. 装进当前 profile
```

然后在 DSH 里让插件管理器安装这个包目录（`plugin_manager install_bundle`，target 指向 `dsh-bundle` 的绝对路径），或者按 DSH 文档的手动方式加入 profile。

装完新开一个会话，工具列表里会出现 29 个 `mcp__unity__*`（27 个编辑器工具 + 2 个工作流工具）。

### 验证连接

```bash
node server/test-mcp.mjs
```

它会走完整的 MCP 流程（initialize → tools/list → tools/call → 错误处理），输出 `14/14 passed`。

## 四、局域网 / 跨机器

默认只听 `127.0.0.1`，别人连不上。要跨机器：

1. **Unity 端**：Bridge Window → Bind address 改 `0.0.0.0` → 填一个 Token（比如 32 位随机串）→ Apply
2. **服务器端**：

```bash
node server/unity-mcp-server.mjs --host 192.168.1.20 --unity-port 17653 --token 你的token
```

`/ping` 不需要 token（健康检查用），`/call` 和 `/tools` 会校验 `x-mcp-token`，缺了返回 401。

> 桥等于把整台编辑器的操作权交出去。只在受信网络里开，token 别设成 `123456`。

## 五、卸载

**Unity 端**：删掉 `Assets/UnityMcpBridge/`（或 Package Manager 里移除包）。菜单项和窗口一起消失。

**Node 端**：没有全局安装，删目录即可。

**DSH**：`plugin_manager remove_bundle @local/unity-mcp`，或 Settings > Plugins 里移除。

**残留**：编辑器偏好里还留着端口 / bind / token（`EditorPrefs` 的 `UnityMcp.*`），想清干净可以在 Unity 里执行：

```csharp
EditorPrefs.DeleteKey("UnityMcp.Port");
EditorPrefs.DeleteKey("UnityMcp.Bind");
EditorPrefs.DeleteKey("UnityMcp.Token");
```

## 六、装不上时

| 现象 | 原因与处理 |
|---|---|
| 没有 `Tools > Unity MCP` 菜单 | 脚本没编译过。Console 搜 `error CS`，最常见是项目里已有同名类或 asmdef 冲突 |
| 窗口显示 `stopped` | 点 Start；若提示 no free port，改 Preferred port |
| 窗口显示 `invalid bind address` | Bind address 填了域名。只能填 IP，如 `127.0.0.1` / `0.0.0.0` |
| 网页连不上但窗口是 running | 端口被别的程序占了，看服务器启动日志里的实际端口 |
| `unity main thread did not respond` | 编辑器弹了模态框（比如升级提示、Deprecated packages）。点掉对话框即恢复 |
| 客户端里看不到工具 | 客户端没重启；或 server 路径写错（用绝对路径，别用 `~`） |
| 工具调用报 `bridge is not reachable` | Unity 没开或桥没起。开 Unity，窗口里点 Start |

更多运行时问题见[使用手册的排错章节](USAGE.md#排错)。
