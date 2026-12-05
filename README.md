# Unity MCP

![Unity](https://img.shields.io/badge/Unity-2019.4%2B-black)
![Node](https://img.shields.io/badge/Node-18%2B-3c873a)
![Dependencies](https://img.shields.io/badge/dependencies-none-blue)
![License](https://img.shields.io/badge/license-MIT-lightgrey)

把 Unity 编辑器交给 AI 和流程图操作。一个小型桥接器 + 一个 MCP 服务器 + 一个可视工作流工作室。

- **Unity 端**：`unity/` 是一个 UPM 包，在编辑器里起一个本地 HTTP 桥（默认 `127.0.0.1:17653`），把编辑器操作暴露成 27 个工具。
- **MCP 端**：`server/unity-mcp-server.mjs`，零依赖 Node 脚本，走 stdio 说 MCP 协议，任何 MCP 客户端（Claude Desktop / Cursor / Cline / DSH）都能直接调用 Unity。
- **可视化**：同一个服务器附带的网页工作流工作室（`127.0.0.1:17800`），拖节点连线、填参数、一键跑，节点会实时变绿/变红，截图节点直接把相机画面贴回来。同一批工作流 agent 也能用 `unity_run_workflow` 跑。

## 文档

| 文档 | 内容 |
|---|---|
| **[INSTALL.md](INSTALL.md)** | 安装与接入：Unity 端两种装法、Node 端参数、Claude/Cursor/Cline/DSH 四种客户端配置、局域网、卸载、装不上时 |
| **[USAGE.md](USAGE.md)** | 使用手册：10 个任务配方、工具速查表、工作流语法、工作室操作、能力边界、排错 |
| **[docs/ASSET-PIPELINE.md](docs/ASSET-PIPELINE.md)** | Tripo + Blender + Unity 资产管线：文本生成模型、Blender 修整导出、Unity 导入摆位截图，一张节点图跑完 |

想直接跑起来 → [快速开始](#快速开始)。想先看能干什么 → [USAGE.md 的任务配方](USAGE.md#任务配方)。

## 不只是一个 Unity MCP

工作流引擎同时是一个 **MCP 网关**：`backends.json` 里声明的任何 MCP server（Blender、Tripo、Meshy……）都会和 Unity 工具一起出现在节点库里，工具名用 `<backend>__<tool>` 区分。

```json
{ "backends": { "blender": { "command": "uvx", "args": ["mcp-for-blender"] } } }
```

于是可以在一张图里串起不同工具链——「Tripo 生成 → Blender 减面导出 → Unity 导入截图」就是 [`workflows/asset-pipeline.json`](docs/ASSET-PIPELINE.md) 在做的事。


```
┌──────────────┐   stdio JSON-RPC   ┌────────────────────┐   HTTP    ┌─────────────────┐
│ MCP 客户端    │ ─────────────────► │ unity-mcp-server   │ ────────► │ Unity 编辑器     │
│ (Claude 等)   │                    │  · 工具转发         │           │  UnityMcpBridge │
└──────────────┘                    │  · 工作流 DAG 引擎  │ ◄──────── │  27 个工具       │
┌──────────────┐      HTTP/SSE      │  · 静态站点         │   结果    │  主线程调度       │
│ 浏览器工作台  │ ◄────────────────► │                    │           └─────────────────┘
└──────────────┘                    └────────────────────┘
```

## 快速开始

### 1. 装进 Unity 项目

两种方式，任选：

**A. 拷贝（最快）**

把 `unity/Editor` 整个文件夹复制到你的 Unity 项目 `Assets/` 下，重命名成 `Assets/UnityMcpBridge/Editor`。Unity 重新编译后，菜单栏出现 `Tools > Unity MCP > Bridge Window`。

**B. UPM 本地包**

`Window > Package Manager > + > Add package from disk...`，选中 `unity/package.json`。

打开 `Tools > Unity MCP > Bridge Window`，确认状态是 `running on 127.0.0.1:17653`。默认随编辑器自动启动，端口可在窗口里改。

### 2. 启动服务器

```bash
node server/unity-mcp-server.mjs          # 同时开 MCP(stdio) 和网页工作台
node server/unity-mcp-server.mjs --stdio  # 只跑 MCP
node server/unity-mcp-server.mjs --no-ui  # 只跑 MCP（同 --headless）
```

打开 <http://127.0.0.1:17800>。左上角显示 `已连接 127.0.0.1:17653` 就通了。

常用参数：

| 参数 | 作用 |
| --- | --- |
| `--http-port 17800` | 网页端口 |
| `--unity-port 17653` | 直接指定桥端口（默认自动扫 17653–17700） |
| `--strict-port` | 配合 `--unity-port` 钉死一个编辑器实例，不再回退扫描（多项目同时开时用） |
| `--project <路径>` | 指定 Unity 项目根目录，读 `Temp/UnityMcpBridge.json` 快速定位 |
| `--open` | 启动后自动打开浏览器 |

### 3. 接到 MCP 客户端

服务器自己会打印可直接粘贴的配置，也可以在工作台右侧「接入 → 复制 MCP 配置」拿到。

Claude Desktop（`claude_desktop_config.json`）：

```json
{
  "mcpServers": {
    "unity": {
      "command": "node",
      "args": ["D:/path/to/unity-mcp/server/unity-mcp-server.mjs", "--stdio"]
    }
  }
}
```

接好之后问它「用 unity_status 看看现在打开了什么场景」就能验证。

### 接到 DSH

本机已经装好了配置型 bundle `@local/unity-mcp`（profile `desktop`），它只是把上面的 stdio 配置交给 DSH 的 `@deepseek-ai/dsh-mcp-client`，`serverName` 是 `unity`，所以 agent 侧的工具名长这样：`mcp__unity__unity_status`、`mcp__unity__unity_create`、`mcp__unity__unity_run_workflow`。

- **开/关**：Settings > Plugins 里找「Unity 编辑器」那条；或改 profile 的 `dsh.profile.bundles` 列表。
- **换目录**：bundle 的 `cordis.patch.yml` 里 `args[0]` 和 `cwd` 是绝对路径，仓库搬家后改成新路径，再 `plugin_manager install_bundle` 重装一次即可（同一个包名会覆盖，不会装出两份）。
- **卸载**：`plugin_manager remove_bundle @local/unity-mcp`。
- **验证**：新会话里直接调 `mcp__unity__unity_status`，或 `mcp__unity__unity_run_workflow {file:"构建一个场景.json"}`。

DSH 拉起的 server 是独立进程，和你手动开的 studio 互不影响：两者连的是同一个 Unity 桥（桥支持多客户端）。想看可视化节点图就用 `npm run studio` 单独开一个；如果 17800 已被占用，DSH 那个会自动跳过网页部分，只保留 MCP。

编辑器没开也不会让 DSH 启动失败：工具列表来自上一次的 schema 缓存（`server/.tools-snapshot.json`），调用会明确提示「bridge 不可达」，Unity 打开后下一次调用自动恢复。


## 工作流工作室

![工作流工作室](docs/studio.png)

- 左侧点工具 → 画布落一个节点；从节点右侧圆点拖到另一个节点左侧圆点建立连接。
- 选中节点后在右侧改参数；参数值写 `{{cube.path}}` 就能拿到上游节点的输出。
- 顶部「运行」按拓扑顺序执行；节点边框变绿=成功、变红=失败并显示错误、半透明=被跳过。
- 底部三个页签轮流看：运行日志、每个节点的 JSON 输出、Unity 截图预览。
- 示例里「构建一个场景」是并行两条分支汇聚到截图，可以直接跑一遍看效果。

快捷键：`Delete` 删选中、`Ctrl+S` 保存、`Ctrl+Enter` 运行、空格+拖拽平移、滚轮缩放。

工作流存成 JSON 放在 `workflows/`，也能「导出」带走；`?autorun=1` 打开即自动跑一次（做演示/截图用）。同一批文件 agent 侧用 `unity_run_workflow {file:"构建一个场景.json"}` 或内联 `graph` 也能跑，不用打开浏览器。

### 数据传递

| 写法 | 含义 |
| --- | --- |
| `{{cube.path}}` | 节点 `cube` 输出里的 `path` 字段 |
| `{{node.cube.path}}` | 同上，显式写法 |
| `{{prev.ok}}` | 直接上游节点的输出合并后的 `ok` |
| `{{vars.target}}` | `core.setvar` 写进运行变量的值 |

整个字符串就是一个占位符时，返回原始类型（对象/数组/数字），不会被转成字符串。

### 执行控制

每个节点有三项：

- **条件**（when）：不成立就跳过该节点，下游继续。支持 `{{a.b}} == true`、`>`、`<`、`>=` 这类比较，其余按真假值判断。
- **失败后继续**：默认一旦失败就中止整个运行。
- **禁用节点**：保留在图上但不执行。

`core.*` 是流程节点，不经过 Unity：`core.delay`（等待）、`core.log`（写日志）、`core.setvar`（设变量）、`core.assert`（条件不满足则失败）。

## 工具清单

| 工具 | 作用 |
| --- | --- |
| `unity_status` | 编辑器状态：版本、项目、播放模式、编译中、当前场景、选中 |
| `unity_console` | 读控制台环形缓冲（log/warning/error + 堆栈） |
| `unity_hierarchy` | 场景对象树，带路径、激活状态、组件名 |
| `unity_find` | 按名字 glob + 组件类型查对象 |
| `unity_create` | 建空对象或基元（cube/sphere/plane/…），可指定父节点、位置、旋转、缩放 |
| `unity_delete` | 删对象，或只删某个组件 |
| `unity_set_transform` | 世界/本地位置、旋转、缩放、激活 |
| `unity_set_property` | 写任意序列化属性或字段（内置组件的 `field of view`、脚本的 `m_Xxx` 都认） |
| `unity_get_property` | 读属性，附类型信息 |
| `unity_add_component` | 按类型名加组件（短名/全名/模糊匹配） |
| `unity_set_material` | 改材质 shader 属性：颜色、浮点、向量 |
| `unity_asset_search` | 按名字/类型/目录搜资产 |
| `unity_asset_info` | 资产类型、GUID、依赖、标签 |
| `unity_scene` | new / open / save / save_as / info |
| `unity_playmode` | play / stop / pause / unpause / step |
| `unity_menu` | 执行任意菜单项，如 `GameObject/3D Object/Cube` |
| `unity_refresh` | 刷新资产库、触发编译 |
| `unity_screenshot` | 相机渲染成 PNG（game 或 scene 视角），返回路径 |
| `unity_selection` | 读取/设置编辑器选中 |
| `unity_invoke` | 反射调用任意公开静态方法（兜底口子） |
| `unity_prefab` | 实例化预制体 / 把对象存成预制体 |
| `unity_run_csharp` | 用 Unity 自带的 Roslyn 编译并执行一段 C#（编译错误带行号回来），可访问项目里的自定义类型 |
| `unity_create_script` | 把代码写成 `.cs` 文件（MonoBehaviour 模板或整份内容），可选立即编译 |
| `unity_animation` | 建 `.anim`、加位置/旋转/缩放曲线、挂 `Animation` 组件、播放 |
| `unity_ui` | 建 Canvas（含 EventSystem）、文字、图片、带标签的按钮 |
| `unity_timeline` | 建 `.playable`、加轨道、绑定 `PlayableDirector`、播放控制 |
| `unity_runtime` | 读 play 模式的 fps / 时间 / 帧数 / 已加载场景与对象数 |
| `unity_run_workflow` | （服务器本地）一次跑完一张节点图，node 或 file 二选一 |
| `unity_list_workflows` | （服务器本地）列出 `workflows/` 里可执行的工作流 |

属性名不用背：写错时错误信息会把该组件的可用属性列出来（最多 40 个），AI 能自己纠回来。数组和列表用 `m_Materials[0]`、`m_Materials.size` 这种写法，会转成 `m_Materials.Array.data[0]`。

## 能力边界

已经覆盖：场景/对象/组件/材质、C# 编译执行、脚本生成、动画片段、uGUI 界面、Timeline 资产与播放、play mode 下的运行时操作、局域网 + token。

还刻意不做：

- **建模**：只有 cube/sphere/plane 等基元，没有建模或雕刻能力。
- **Timeline 内容编辑**：能建轨道、绑 `PlayableDirector`、播放/暂停，但还不能往轨道里塞 clip。
- **任意深度的 SerializedProperty**：支持数组下标和 `.size`，不支持 `List<T>` 里某个对象的字段级路径。
- **`unity_run_csharp` 的产物不进项目**：它编译到内存（毫秒级、不触发重载），关掉编辑器就没了；需要持久化成 `MonoBehaviour` 就用 `unity_create_script`，那会触发一次 Unity 重编译。

## 实现要点

- **线程模型**：TCP 监听在工作线程。普通工具整体派发回主线程执行；`unity_run_csharp` 这类耗时的编译放在工作线程，只有编译产物的调用回到主线程——所以编译不会冻结编辑器。
- **play mode 安全**：Undo 和 MarkSceneDirty 在播放中会抛异常，统一走 `EditUtil` 包装（播放时降级为普通对象操作）。运行时改对象、建对象、截图都能用。
- **零依赖**：Unity 侧手写 JSON 解析/序列化，不依赖 Newtonsoft；uGUI 和 Timeline 通过反射访问，项目没装这些包也不会编译失败；Node 侧只用标准库。
- **域重载安全**：静态构造里直接起监听，重载前彻底关闭 socket（先关 socket 再 Stop），端口失败会继续往后试。
- **截图落盘**：写到 `<项目>/Library/UnityMcpShots/`，网页通过 `/api/shot` 读回（路径限制在该目录内）。
- **工作流不 eval**：条件表达式是手写解析器，占位符只做字符串替换，存下来的 JSON 不能执行任意代码。

## 局域网 / 远程

桥默认只听 `127.0.0.1`。要跨机器用：

1. Unity 里 `Tools > Unity MCP > Bridge Window` → Network → Bind address 改 `0.0.0.0`，填一个 Token，点 Apply（会重启桥）。
2. 客户端侧：
   ```bash
   node server/unity-mcp-server.mjs --host 192.168.1.20 --unity-port 17653 --token 你的token
   ```
   `/ping` 不需要 token（健康检查），`/call` 和 `/tools` 需要 `x-mcp-token` 头，缺了返回 401。

只在受信网络里这么做；编辑器桥等于把整台编辑器的操作权交出去。

## HTTP 接口

工作台和外部脚本共用这一套（只监听 127.0.0.1）：

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/api/state` | 桥状态、分类、已保存工作流 |
| GET | `/api/tools` | 工具 schema + 中文元数据 |
| POST | `/api/call` | `{tool, args}` 直接调一个工具 |
| POST | `/api/run` | `{graph}` 跑工作流，返回汇总 |
| POST | `/api/stop` | 中止当前运行 |
| POST | `/api/discover` | 重新探测 Unity 桥 |
| GET/POST/DELETE | `/api/workflows` | 列出 / 读取 / 保存 / 删除工作流 |
| GET | `/api/shot?path=` | 取截图 PNG |
| GET | `/api/events` | SSE：节点开始/结束、日志、桥状态 |

`node server/test-mcp.mjs` 会用标准 MCP 客户端流程跑一遍 initialize → tools/list → tools/call，确认协议没问题。

## 排查

| 现象 | 处理 |
| --- | --- |
| 工作台显示「未找到 Unity」 | 确认编辑器开着、`Tools > Unity MCP > Bridge Window` 是 running；点左上角连接徽标重新探测 |
| 端口被占 | 桥窗口改首选端口，服务器加 `--unity-port` |
| 工具报 `no camera in the active scene` | 先 `unity_create` 建 `MainCamera`，再 `unity_add_component` 加 `Camera` |
| 报 `property/field not found` | 错误信息里已列出可用属性名，按名字重试 |
| 截图全黑 | 场景里没有相机或相机没朝向物体；`unity_screenshot` 的 `view` 改 `scene` 可截场景视角 |
| 中文在 Windows 终端乱码 | 只是终端编码问题，浏览器与 JSON 内容是 UTF-8 |

## 目录

```
unity-mcp/
├─ unity/                    UPM 包（拖进 Assets 也行）
│  ├─ package.json
│  └─ Editor/
│     ├─ UnityMcpBridge.cs   监听、路由、主线程调度、日志缓冲
│     ├─ UnityMcpTools.cs    27 个工具的实现与 schema
│     ├─ UnityMcpUtil.cs     对象/类型/值解析
│     ├─ UnityMcpJson.cs     JSON 读写
│     ├─ UnityMcpWindow.cs   编辑器内的状态面板
│     └─ UnityMcp.Editor.asmdef
├─ server/
│  ├─ unity-mcp-server.mjs   入口：HTTP + SSE + stdio
│  ├─ mcp.mjs                MCP 协议（含离线 schema 缓存）
│  ├─ workflow.mjs           DAG 执行与插值
│  ├─ bridge.mjs             Unity 桥客户端 + 端口发现
│  ├─ catalog.mjs            工具中文元数据 + 本地工作流工具
│  ├─ test-mcp.mjs           协议自测（14 项）
│  ├─ test-offline.mjs       编辑器未开时的降级自测
│  └─ test-utf8.mjs          中文往返自测
├─ dsh-bundle/               DSH 配置型 bundle（已装进 profile）
│  ├─ package.json
│  ├─ cordis.patch.yml       插入 dsh-mcp-client（stdio → server）
│  ├─ locale/en.json|zh.json 插件列表里的标题与描述
│  ├─ icon.svg
│  └─ docs/DETAIL.md         插件详情页
├─ ui/                       工作流工作室（原生 JS）
├─ workflows/                已保存的工作流
└─ docs/
```

## 扩展

加一个工具只要在 `UnityMcpTools.cs` 的 `Build()` 里 `Add(...)` 一行，填名字、描述、JSON schema、handler；Unity 编译后服务器会自动发现（`/tools` 直接来自桥）。要给它在左侧工具库配中文名和分类，在 `server/catalog.mjs` 的 `TOOL_META` 加一条即可。
