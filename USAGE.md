# 使用手册

装好之后怎么用。分三部分：怎么跟 AI 说、工具本身怎么调、工作流怎么排。

- [三个入口](#三个入口)
- [任务配方](#任务配方)
- [工具速查](#工具速查)
- [工作流语法](#工作流语法)
- [工作室操作](#工作室操作)
- [能力边界](#能力边界)
- [排错](#排错)

## 三个入口

同一套工具，三个用法：

| 入口 | 谁用 | 怎么进 |
|---|---|---|
| **MCP** | AI 客户端（Claude / Cursor / DSH） | 客户端里出现 `mcp__unity__*` 或直接的工具名 |
| **工作流工作室** | 你自己 | `node server/unity-mcp-server.mjs` → <http://127.0.0.1:17800> |
| **HTTP API** | 脚本 / CI | `POST /api/call`、`POST /api/run` |

工作室和 MCP 服务器可以同时开：它们连的是同一个 Unity 桥（桥支持多客户端）。

## 任务配方

下面每一段都能直接当 prompt 发给 AI，或照着在工作室里连节点。

### 看一眼现在是什么情况

> 用 unity_status 和 unity_hierarchy 看一下编辑器状态和场景结构，列出所有没有挂 Renderer 的空对象。

```
unity_status → unity_hierarchy (depth 3) → 筛选
```

### 在原点放一个红色方块并截图

> 建一个 1 米立方体叫 DemoCube，放在原点，材质改成 #ff5a1f，然后截一张 960x540 的图给我。

```
unity_create {name:"DemoCube", primitive:"cube", position:[0,0,0]}
unity_set_material {path:"DemoCube", property:"color", value:"#ff5a1f"}
unity_screenshot {view:"game", width:960, height:540}
```

`unity_set_material` 默认只给这个物体复制一份材质，其他物体不受影响。要改共享材质加 `mode:"shared"`。

### 批量调整一组物体

> 把所有名字以 Wall_ 开头的物体高度设为 3，并且关掉阴影投射。

单一规则用 `unity_find` + 循环；规则复杂就直接写 C#：

```csharp
// unity_run_csharp
var walls = GameObject.FindObjectsOfType<Transform>()
    .Where(t => t.name.StartsWith("Wall_")).ToList();
foreach (var t in walls) {
    t.localScale = new Vector3(t.localScale.x, 3f, t.localScale.z);
    var r = t.GetComponent<Renderer>();
    if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
}
return walls.Count + " walls adjusted";
```

50 个物体以内，逐个调工具也行；再多就用 `unity_run_csharp`，一次编译全部改完。

### 搭一个场景并保存

> 建一个地面、四个墙围成房间、一个相机在房间上方俯视，然后保存成 Assets/Scenes/Room.unity。

可以直接跑内置工作流：

```
unity_run_workflow {file:"构建一个场景.json"}
```

或者内联图：

```
unity_run_workflow {graph:{
  nodes:[{id:"floor",tool:"unity_create",args:{name:"Floor",primitive:"plane",scale:[10,1,10]}},
         {id:"cam",tool:"unity_create",args:{name:"MainCamera",primitive:"empty",position:[0,8,-8]}},
         {id:"shot",tool:"unity_screenshot",args:{width:960,height:540}}],
  edges:[{from:"floor",to:"cam"},{from:"cam",to:"shot"}]
}}
```

### 写一段真逻辑

> 写个脚本让方块绕着 Y 轴转，速度可调，挂在 DemoCube 上。

```
unity_create_script {path:"Assets/Scripts/Spinner.cs", className:"Spinner",
  body:"    public float speed = 90f;\n    void Update() { transform.Rotate(0, speed * Time.deltaTime, 0); }"}
unity_refresh
unity_add_component {path:"DemoCube", component:"Spinner"}
```

`unity_create_script` 写文件，`unity_refresh` 触发编译，编译完 `unity_add_component` 才找得到这个类型。

一次性、不需要存盘的逻辑用 `unity_run_csharp`（编译到内存，不触发编辑器重载）。

### 做界面

> 建一个 Canvas，加一行标题「暂停」和一个「继续」按钮。

```
unity_ui {action:"canvas", name:"PauseUI"}
unity_ui {action:"text", parent:"PauseUI", name:"Title", text:"暂停", fontSize:48, position:[0,160]}
unity_ui {action:"button", parent:"PauseUI", name:"Resume", label:"继续", size:[260,72], position:[0,-40]}
```

Canvas 会自动带 EventSystem。

### 做动画

> 让这个方块 1 秒转一圈，循环播放。

```
unity_animation {action:"create_clip", clip:"Assets/Anim/Spin.anim", loop:true}
unity_animation {action:"add_curve", clip:"Assets/Anim/Spin.anim", property:"rotation.y",
                 keys:[[0,0],[1,360]]}
unity_animation {action:"attach", path:"DemoCube", clip:"Assets/Anim/Spin.anim"}
```

`property` 支持 `localPosition.x`、`localScale`、`rotation.z` 这类写法，会自动转成 Unity 的 `m_LocalPosition.x` / `localEulerAnglesRaw.z`。

### 玩具模式下的操作

> 进入播放模式，把相机拉近，看运行时状态，然后退出。

```
unity_playmode {action:"play"}
unity_set_transform {path:"MainCamera", position:[0,2,-4]}
unity_runtime {}                        // fps / 时间 / 帧数 / 场景列表
unity_screenshot {width:960, height:540}
unity_playmode {action:"stop"}
```

播放模式下 `unity_create`、`unity_set_transform`、`unity_set_property`、`unity_set_material` 都能用（内部对 Undo 做了降级）。

### 排查「为什么这个东西不显示」

> 场景里有个叫 Enemy 的物体看不见，查一下原因。

让 AI 依次查：

```
unity_find {name:"Enemy"}                         // 是否存在、在哪个父级
unity_get_property {path:"Enemy", component:"Transform", property:"localScale"}   // 缩放是不是 0
unity_get_property {path:"Enemy", component:"MeshRenderer", property:"m_Enabled"}  // 渲染器关了？
unity_get_property {path:"Enemy", component:"MeshRenderer", property:"m_Materials"} // 材质丢了？
unity_hierarchy {depth:2}                          // 在不在相机视野里
unity_screenshot {view:"game"}
```

最后一步最关键：截图能同时验证「物体在不在」「相机看没看到」「材质在不在」。

### 导出预制体和资产

```
unity_prefab {action:"save", path:"Assets/Prefabs/Demo.prefab", target:"DemoCube"}
unity_asset_search {filter:"*.mat", type:"Material"}
unity_asset_info {path:"Assets/Materials/Skin.mat"}
```

## 工具速查

### 读

| 工具 | 关键参数 | 返回 |
|---|---|---|
| `unity_status` | — | 版本、项目、播放状态、编译中、当前场景、选中 |
| `unity_console` | `limit` `level` `clear` | 环形缓冲里的日志 + 堆栈 |
| `unity_hierarchy` | `depth` `components` `root` | 场景对象树 |
| `unity_find` | `name`（glob）`component` `limit` | 匹配的对象列表 |
| `unity_get_property` | `path` `component` `property` | 值 + 类型；数组返回 `{size, items}` |
| `unity_asset_search` | `filter` `type` `folder` | 资产列表 |
| `unity_asset_info` | `path` | 类型、GUID、依赖、标签 |
| `unity_runtime` | `includeInactive` | fps、时间、帧数、场景与对象数 |

### 写

| 工具 | 关键参数 |
|---|---|
| `unity_create` | `name` `primitive` `parent` `position` `rotation` `scale` |
| `unity_delete` | `path`，或 `path`+`component` 只删组件 |
| `unity_set_transform` | `position` `localPosition` `rotation` `localEulerAngles` `scale` `active` |
| `unity_set_property` | `path` `component` `property` `value` |
| `unity_add_component` | `path` `component` |
| `unity_set_material` | `path` 或 `material`，`property` `value` `type` `mode` |
| `unity_prefab` | `action` `path` `target` `parent` |

### 场景与运行

| 工具 | 说明 |
|---|---|
| `unity_scene` | `action`: new / open / save / save_as / info |
| `unity_playmode` | `action`: play / stop / pause / unpause / step |
| `unity_menu` | 执行任意菜单项，如 `GameObject/3D Object/Cube` |
| `unity_refresh` | 刷新资产库，触发编译 |
| `unity_screenshot` | `view`(game/scene) `width` `height` `inline` |
| `unity_selection` | `action`: get / set |

### 内容制作

| 工具 | action |
|---|---|
| `unity_animation` | create_clip / add_curve / attach / play / stop |
| `unity_ui` | canvas / text / image / button |
| `unity_timeline` | create / add_track / bind / play / pause / stop |

### 扩展

| 工具 | 用途 |
|---|---|
| `unity_run_csharp` | 编译并执行一段 C#（`code` 方法体，或 `source` 整份文件） |
| `unity_create_script` | 写 `.cs` 资产（MonoBehaviour 模板或整份内容） |
| `unity_invoke` | 反射调用任意公开静态方法 |
| `unity_run_workflow` | 一次跑完一张节点图（`file` 或 `graph`） |
| `unity_list_workflows` | 列出 `workflows/` 里可跑的工作流 |

### 属性名怎么写

写错会报错，**报错里会列出该组件最多 40 个可用属性**——照着改就行。

| 你要改 | 写成 |
|---|---|
| 内置组件的 Inspector 名 | `field of view`、`near clip plane` |
| 脚本里的字段 | `speed`、`m_Speed` 都行 |
| 数组元素 | `m_Materials[0]` |
| 数组长度 | `m_Materials.size` |
| 嵌套对象 | `m_LocalPosition.x` |

## 工作流语法

一张图 = `{ name, nodes[], edges[], vars{} }`。

节点：`{ id, tool, args, label, when, disabled, continueOnError, x, y }`

### 数据传递

| 写法 | 含义 |
|---|---|
| `{{cube.path}}` | 节点 `cube` 输出里的 `path` |
| `{{node.cube.path}}` | 同上，显式写法 |
| `{{prev.ok}}` | 直接上游输出的合并 |
| `{{vars.target}}` | `core.setvar` 写入的变量 |

整个字符串就是一个占位符时返回**原始类型**（对象/数组/数字），不会被转成字符串。

```json
{"id":"paint","tool":"unity_set_material",
 "args":{"path":"{{cube.path}}","property":"color","value":"#ff5a1f"}}
```

### 条件执行

节点加 `when`，不成立就跳过（下游继续）：

```json
{"when":"{{find.count}} > 0"}
```

支持 `==`、`!=`、`>`、`<`、`>=`、`<=`；其余按真假值判断（`false`/`0`/`空`/`null` 为假）。

### 失败控制

- 默认：一个节点失败，整条流程中止
- 节点加 `"continueOnError": true`：失败也继续
- 节点加 `"disabled": true`：保留在图上但不执行

### 流程节点

不经过 Unity，由服务器执行：

| 节点 | 参数 | 作用 |
|---|---|---|
| `core.delay` | `ms` | 等待 |
| `core.log` | `message` | 写进运行日志 |
| `core.setvar` | `name` `value` | 存变量，后续用 `{{vars.x}}` 取 |
| `core.assert` | `condition` `message` | 条件不成立则整条失败 |

### 执行顺序

按连线的拓扑序执行，检测到环会直接报错并列出卡住的节点。没有连线的节点也会执行（按画布顺序）。

## 工作室操作

### 画布

| 操作 | 效果 |
|---|---|
| 左栏点工具 | 在画布中央落一个节点 |
| 拖节点 | 移动 |
| 从右侧圆点拖到另一节点 | 建立依赖 |
| 点连线 + `Delete` | 删连接 |
| 滚轮 | 缩放（以光标为锚） |
| 空格 + 拖拽 / 中键拖拽 | 平移 |
| `Delete` | 删除选中节点 |
| `Esc` | 取消选中 |

### 检查器（右栏）

选中节点后可改：显示名、节点 ID（改 ID 会同步更新引用它的 `{{}}`）、所有参数、条件、禁用、失败后继续。

「试运行本节点」只跑这一个节点，用当前参数直接调 Unity——调参数时很有用，不用跑整条流程。

### 运行

点「运行」后：

- 节点边框变琥珀色 + 扫描线 = 正在执行
- 变绿 = 成功（显示耗时）
- 变红 = 失败（节点上直接显示错误信息）
- 半透明 = 被跳过

底部三个页签：运行日志、每个节点的 JSON 输出、截图预览（截图节点会自动切过去）。

### 保存

工作流存成 JSON 放在 `workflows/`，也能「导出」带走。「示例」按钮里有三个内置例子。

`?autorun=1` 打开即自动跑一次，做演示或截图用。

## 能力边界

**能做**：场景/对象/组件/材质、C# 编译执行、脚本生成、动画片段、uGUI、Timeline 资产与播放、play mode 操作、局域网 + token。

**刻意不做**：

- **建模**：只有 cube/sphere/plane 等基元，没有建模或雕刻
- **Timeline 内容编辑**：能建轨道、绑 `PlayableDirector`、播放，但不能往轨道里塞 clip
- **任意深度的 SerializedProperty**：支持数组下标和 `.size`，不支持 `List<T>` 里对象的字段级路径
- **`unity_run_csharp` 的产物不进项目**：编译到内存，关编辑器就没了；要持久化用 `unity_create_script`
- **不跨进程/不联机**：桥只驱动本机编辑器（除非你显式开 bind + token）

**依赖项目里的包**：`unity_ui` 需要 `com.unity.ugui`，`unity_timeline` 需要 `com.unity.timeline`。没装时这两个工具会报错并说明缺什么，其他工具不受影响（它们用反射访问，编译期不需要这些包）。

## 排错

| 现象 | 处理 |
|---|---|
| `bridge is not reachable` | Unity 没开，或桥没起。开 Unity，`Tools > Unity MCP > Bridge Window` 看是否 running |
| `unity main thread did not respond` | 编辑器弹了模态框。点掉对话框即恢复（升级提示、Deprecated packages 之类） |
| `property/field not found` | 报错里已列出可用属性名，照着改 |
| `no camera in the active scene` | 先 `unity_create` 建相机对象，再 `unity_add_component {component:"Camera"}` |
| `compile failed` | 报错带行号，按提示改；`unity_run_csharp` 的 usings 默认有 UnityEngine/UnityEditor |
| 截图全黑 | 场景里没相机，或相机没朝向物体；`view:"scene"` 可改截场景视角 |
| 中文乱码 | 终端编码问题，JSON 与浏览器里都是 UTF-8 |
| 工具列表为空 | 客户端启动时 Unity 没开。现在有 schema 缓存，正常应能看到工具（描述里标注「离线」）；调用会失败，开 Unity 后自动恢复 |
| 端口冲突 | 桥会自动往后找；服务器会扫 17653–17700。也可以用 `--strict-port` 钉死 |
