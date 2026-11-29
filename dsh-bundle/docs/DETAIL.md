![Agent calls Unity tools through an MCP server](preview.svg)

# Unity MCP

把本机的 Unity 编辑器挂到 agent 的工具列表里。安装后会出现 23 个 `mcp__unity__*` 工具，agent 可以搭场景、改组件和材质、截图验证，也能一次跑完一张已经排好的工作流。

## 前置条件

1. **Unity 编辑器开着**，并且装了同目录仓库里的 `unity/` 包（`Tools > Unity MCP > Bridge Window` 显示 `running on 127.0.0.1:17653`）。桥默认随编辑器自启。
2. 系统 PATH 里有 `node`（18 以上）。如果找不到，把 `cordis.patch.yml` 里的 `command: node` 改成 node 的绝对路径。

编辑器没开也不会让 DSH 启动失败：工具列表照样可见（来自上一次的 schema 缓存），调用时会明确提示桥不可达，编辑器打开后下一次调用自动恢复。

## 提供的工具

编辑器操作（21 个，名字都以 `unity_` 开头）：

- 读取：`unity_status`、`unity_console`、`unity_hierarchy`、`unity_find`、`unity_get_property`、`unity_asset_search`、`unity_asset_info`、`unity_selection`
- 修改：`unity_create`、`unity_delete`、`unity_set_transform`、`unity_set_property`、`unity_set_material`、`unity_add_component`、`unity_prefab`
- 场景与运行：`unity_scene`、`unity_playmode`、`unity_menu`、`unity_refresh`、`unity_screenshot`、`unity_invoke`

流程工具（2 个，由服务器自己执行）：

- `unity_list_workflows`：列出 `workflows/` 里已保存的工作流。
- `unity_run_workflow`：传 `file`（已保存的工作流名）或 `graph`（内联 `{nodes, edges}`），按依赖顺序一次跑完。节点之间用 `{{节点ID.字段}}` 传值。

## 典型用法

- 「看一眼现在场景里有什么」→ `unity_status` + `unity_hierarchy`
- 「在原点放一个红色方块，加个相机，截图给我」→ `unity_create` → `unity_set_material` → `unity_add_component(Camera)` → `unity_screenshot`
- 「跑一下『构建一个场景』这个工作流」→ `unity_run_workflow {file:"构建一个场景.json"}`

`unity_screenshot` 返回 PNG 的绝对路径，图片存在项目的 `Library/UnityMcpShots/` 下。要让 agent 直接看到画面，把路径交给能读图的工具，或打开工作流工作室（`node server/unity-mcp-server.mjs`，<http://127.0.0.1:17800>）在「截图」页签里看。

## 端口与多项目

桥端口默认 17653，被占用时编辑器会往后找，服务器会扫 17653–17700 并读项目的 `Temp/UnityMcpBridge.json` 自动定位。同时开多个 Unity 项目时，在 `args` 里加 `--unity-port <端口> --strict-port` 钉住某一个，避免连到别的项目。

## 已知限制

- 只驱动**本机**编辑器，桥只监听 `127.0.0.1`。
- 属性名对不上时工具会报错并列出该组件的可用属性；内置组件的属性路径是 `field of view` 这种带空格的写法，工具会自动匹配显示名。
- 编辑器在编译或弹模态框时，调用会等到主线程空闲；超时由 `toolCallTimeoutMs`（默认 3 分钟）控制。
- `core.*` 流程节点只能在工作流里用，不作为 MCP 工具暴露。
