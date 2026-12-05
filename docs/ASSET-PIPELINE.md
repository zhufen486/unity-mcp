# Tripo + Blender + Unity 资产管线

一句话：**文字 → 模型 → 修整 → 进 Unity 能用**，一张节点图跑完。

这套编排补的是生态里缺的一环。调研过的四个项目各管一段，没有谁把它们串起来：

| 项目 | 能力 | 缺什么 |
|---|---|---|
| [mcp-for-blender](https://github.com/ahujasid/mcp-for-blender)（35.6k★） | Blender 12 个工具，**内置 Tripo/Meshy/Rodin** | 只到 Blender 为止 |
| [unity-mcp](https://github.com/CoplayDev/unity-mcp)（15.7k★） | Unity 50 个工具 | 不管资产从哪来 |
| [trident-mcp](https://github.com/mordor-forge/trident-mcp) | Tripo 全功能（P1/P2 低模、重拓扑、Smart UV、骨骼） | 只产出文件 |
| Meshy DCC Core | 商业一条龙 | 闭源 |

本仓库的 unity-mcp 本来就有 **DAG 工作流引擎 + 可视化画布**，正好是那层编排。所以做法不是再造一个 MCP，而是把引擎升级成**网关**：

```
┌──────────────────────────────────────┐
│  工作流引擎 / 可视化工作室             │
│  ┌──────────┬───────────┬──────────┐ │
│  │ unity__* │ blender__*│ tripo__* │ │
│  └────┬─────┴─────┬─────┴────┬─────┘ │
└───────┼───────────┼──────────┼───────┘
        ▼           ▼          ▼
   Unity 桥      mcp-for-   trident-mcp
   17653        blender     (可选)
                (stdio)
                   │
                   ▼
              Blender + Tripo API
```

## 前置条件

| 需要 | 用途 | 检查 |
|---|---|---|
| Blender 3.0+ | 承接生成的模型、减面、导出 FBX | `blender --version` |
| `uv` / `uvx` | 拉起 mcp-for-blender | `uvx --version` |
| Tripo API Key | 文生 3D | [获取地址](https://developers.tripo3d.ai/en/keys) |
| Unity 项目 | 落地 | 装了本仓库的 `unity/` 包 |

### 装 Blender MCP

```bash
uvx mcp-for-blender setup     # 自动配客户端 + 装 addon
```

装完打开 Blender → `Edit > Preferences > Add-ons` → 启用 **Interface: MCP for Blender** → 3D 视图按 `N` → **MCP for Blender** 面板 → 勾上 **Tripo** 并填 key → **Start MCP Server**。

面板里那个端口（默认 9876）就是网关连的地方。

> **国内网络必读**：Tripo 国际站域名 `openapi.tripo3d.ai` 在境内连不上，表现为 `Tripo request failed. Check the internet connection`。必须在 addon 偏好里把 **Tripo Domain** 改成 `.com`（`openapi.tripo3d.com` 可直连）。
>
> 注意 addon 的取值优先级：**preferences 的 `tripo_domain` 优先，Scene 上的 `blendermcp_tripo_domain` 只是兜底**。只改 Scene 不生效。
>
> 还要确认账户有额度：`https://openapi.tripo3d.com/v2/openapi/user/balance` 带 `Authorization: Bearer <key>` 应返回 `{"code":0,"data":{"balance":N}}`。`balance: 0` 时生成会报 `Insufficient balance`，去 [developers.tripo3d.com](https://developers.tripo3d.com/zh) 充值或领额度。

### 配 backends.json

```bash
cp backends.example.json backends.json
```

默认就启用了 blender。`tripo` 那条是可选的独立服务器（要 P1/P2 低模、重拓扑时才用）：

```json
{
  "backends": {
    "blender": { "command": "uvx", "args": ["mcp-for-blender"], "enabled": true }
  }
}
```

重启服务器后，日志里应该出现：

```
[unity-mcp] external backends configured: blender
[unity-mcp] backend blender ready (12 tools)
```

工具立刻以 `blender__*` 出现在工作室左栏和 MCP 客户端里。

## 工作流

`workflows/asset-pipeline.json`，10 个节点：

| # | 节点 | 工具 | 做什么 |
|---|---|---|---|
| 1 | Tripo 生成 | `blender__generate_3d` | 文字描述 → 模型导入 Blender（`provider: tripo`） |
| 2 | 等生成完成 | `core.delay` | 只在返回了 `job` 时执行（生成超过 45 秒） |
| 3 | 续等（job） | `blender__generate_3d` | 带 `job` 句柄继续等，不重复计费 |
| 4 | 整理 | `blender__execute_blender_code` | 应用变换、原点居中、超过 2 万面自动减面 |
| 5 | 看一眼 | `blender__look` | 四视图渲染（material 着色），人/模型都能确认 |
| 6 | 导出 FBX | `blender__execute_blender_code` | 直接写进 Unity 的 `Assets/Models/`，内嵌贴图 |
| 7 | 刷新资产库 | `unity_refresh` | 让 Unity 看见新文件 |
| 8 | 导入并实例化 | `unity_run_csharp` | 设 `ModelImporter`（材质导入、缩放），实例化到场景 |
| 9 | 摆位 | `unity_set_transform` | 放到台面上 |
| 10 | 截图验证 | `unity_screenshot` | 回一张图，闭环 |

三个变量在最上面，改这里就换资产：

```json
"vars": {
  "unityModelsDir": "D:/your/project/Assets/Models",
  "assetName": "TreasureChest",
  "prompt": "weathered wooden treasure chest with iron bands, game ready, stylised low poly"
}
```

改完用 `node workflows/build-pipeline.mjs` 重新生成（Blender Python 和 Unity C# 片段写在脚本里，比手动编辑 JSON 里的转义字符清楚）。

## 怎么跑

**工作室**（推荐，能看每一步）：
1. `node server/unity-mcp-server.mjs --open`
2. 左栏「打开」→ 选 `asset-pipeline.json`
3. 点运行 —— 节点会一个个亮起来，第 4 步能在底部「输出」页签看到 Blender 的 print，第 10 步自动切到截图

**MCP 客户端**：
> 跑一下 asset-pipeline 这个工作流

→ `unity_run_workflow {file:"asset-pipeline.json"}`

**HTTP**：
```bash
curl -X POST http://127.0.0.1:17800/api/run \
  -H 'content-type: application/json' \
  -d '{"graph":{"name":"x","nodes":[{"id":"g","tool":"blender__generate_3d","args":{"prompt":"a candle","provider":"tripo"}}],"edges":[]}}'
```

## 自己拼其他管线

网关对任何 MCP server 通用。想在管线里加一环，往 `backends.json` 加一条就行，比如低模专用的 Tripo：

```json
"tripo": {
  "command": "trident-mcp",
  "args": [],
  "enabled": true
}
```

然后节点里写 `tripo__retopology`、`tripo__smart_uv` 之类，和 Unity 节点自由连线。

节点参数里可以引用上游输出：`{{gen.job}}`、`{{prep.faces}}`，也能 `{{vars.assetName}}`。

## 边界与已知问题

**已验证**：
- 网关启动 Blender 后端并列出 12 个工具（`MCP for Blender 1.30.0`）
- 工具调用转发到 Blender，Blender 未开时错误原样带回（`Could not connect to Blender at localhost:9876`）
- 工作流引擎对 `blender__*` / `unity_*` 混合节点做拓扑执行（路由层已测，节点语义未端到端跑）

**未端到端验证**：本机没有装 Blender、也没有 Tripo key，所以「生成→导出→导入→截图」这条链没有实际跑通过。节点参数是按 `mcp-for-blender` 的 schema 写的，但第一次真跑可能要微调：

| 风险点 | 如果出问题 |
|---|---|
| `generate_3d` 返回结构 | 生成完成后看「输出」页签里的实际 JSON，按需改 `resume` 节点的 `job` 路径 |
| FBX 路径含空格 | `unityModelsDir` 用正斜杠；路径里有空格时改 `exportCode` 里的引号 |
| 材质丢失 | 第 8 步已设 `importMaterials = true`；FBX 内嵌贴图，通常够用 |
| 模型尺寸过大 | 第 4 步的 `transform_apply` + 第 9 步的 `scale` 负责统一；也可以在 Unity 侧改 `globalScale` |

**授权提醒**：`blender__execute_blender_code` 会在你的 Blender 里跑任意 Python。工作流里的代码是本仓库写好的，别把来路不明的脚本塞进去。
