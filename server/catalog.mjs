// Tool catalog: UI metadata (Chinese labels, categories, widget hints) merged onto the
// schemas the Unity bridge reports. One source of truth for both the MCP server and the studio UI.

export const CATEGORIES = {
  editor: { cn: '编辑器', color: '#a78bfa' },
  object: { cn: '对象', color: '#6ee7ff' },
  component: { cn: '组件与属性', color: '#ffb454' },
  asset: { cn: '资产与场景', color: '#3ddc97' },
  runtime: { cn: '运行与调试', color: '#ff6b6b' },
  debug: { cn: '检查', color: '#8ea0b8' },
  code: { cn: '代码', color: '#d4a5ff' },
  content: { cn: '动画与 UI', color: '#ff9ecd' },
  core: { cn: '流程控制', color: '#e8dd8a' },
  // external backends get their own category, named after the backend
  blender: { cn: 'Blender', color: '#e87d0d' },
  tripo: { cn: 'Tripo', color: '#4a9eff' },
  meshy: { cn: 'Meshy', color: '#a66bff' },
}

const T = (cn, cat, extra = {}) => ({ cn, cat, ...extra })

export const TOOL_META = {
  unity_status: T('读取编辑器状态', 'editor', { fields: {} }),
  unity_console: T('读取控制台日志', 'debug', {
    fields: {
      limit: { cn: '条数', widget: 'number', placeholder: '50' },
      level: { cn: '级别', widget: 'select', options: ['all', 'log', 'warning', 'error'] },
      clear: { cn: '读完清空', widget: 'bool' },
    },
  }),
  unity_hierarchy: T('读取场景层级', 'debug', {
    fields: {
      depth: { cn: '深度', widget: 'number', placeholder: '6' },
      components: { cn: '包含组件', widget: 'bool' },
      root: { cn: '根节点', widget: 'path' },
    },
  }),
  unity_find: T('查找对象', 'object', {
    fields: {
      name: { cn: '名称匹配', widget: 'text', placeholder: 'Cube*' },
      component: { cn: '含组件', widget: 'text', placeholder: 'Camera' },
      limit: { cn: '上限', widget: 'number', placeholder: '50' },
    },
  }),
  unity_create: T('创建对象', 'object', {
    accent: { outputs: ['path'] },
    fields: {
      name: { cn: '名称', widget: 'text', placeholder: 'Cube' },
      primitive: { cn: '基元', widget: 'select', options: ['empty', 'cube', 'sphere', 'capsule', 'cylinder', 'plane', 'quad'], hint: 'empty 是空对象' },
      parent: { cn: '父节点', widget: 'path', hint: '父对象的名字或路径，可留空' },
      position: { cn: '位置', widget: 'vector3', hint: '世界坐标' },
      rotation: { cn: '旋转', widget: 'vector3', hint: '欧拉角' },
      scale: { cn: '缩放', widget: 'vector3' },
    },
  }),
  unity_delete: T('删除对象 / 组件', 'object', {
    fields: {
      path: { cn: '对象路径', widget: 'path' },
      component: { cn: '仅删组件', widget: 'text', placeholder: 'Rigidbody' },
    },
  }),
  unity_set_transform: T('设置变换', 'object', {
    fields: {
      path: { cn: '对象路径', widget: 'path' },
      position: { cn: '世界位置', widget: 'vector3' },
      localPosition: { cn: '本地位置', widget: 'vector3' },
      rotation: { cn: '世界旋转', widget: 'vector3' },
      localEulerAngles: { cn: '本地旋转', widget: 'vector3' },
      scale: { cn: '缩放', widget: 'vector3' },
      active: { cn: '激活', widget: 'bool' },
    },
  }),
  unity_set_property: T('设置属性', 'component', {
    fields: {
      path: { cn: '对象路径', widget: 'path' },
      component: { cn: '组件', widget: 'text', placeholder: 'MeshRenderer', hint: '组件类型名，会模糊匹配' },
      property: { cn: '属性名', widget: 'text', placeholder: 'color / m_Size / field of view', hint: '写错时返回的报错里会列出可用属性名' },
      value: { cn: '值', widget: 'any', placeholder: '#ff5a1f 或 [1,1,1]', hint: '按属性类型自动转换：数字、字符串、布尔、向量、颜色、资产路径' },
    },
  }),
  unity_get_property: T('读取属性', 'component', {
    fields: {
      path: { cn: '对象路径', widget: 'path' },
      component: { cn: '组件', widget: 'text' },
      property: { cn: '属性名', widget: 'text' },
    },
  }),
  unity_add_component: T('添加组件', 'component', {
    fields: {
      path: { cn: '对象路径', widget: 'path' },
      component: { cn: '组件类型', widget: 'text', placeholder: 'Rigidbody' },
    },
  }),
  unity_set_material: T('设置材质', 'component', {
    fields: {
      path: { cn: '对象路径', widget: 'path', hint: '从该对象 Renderer 上取材质' },
      material: { cn: '材质资产', widget: 'text', placeholder: 'Assets/Materials/A.mat', hint: '填了就忽略上面的对象路径，直接改资产' },
      property: { cn: 'Shader 属性', widget: 'text', placeholder: 'color 或 _BaseColor', hint: '写 color / tint 也会自动对到 shader 里的颜色属性' },
      value: { cn: '值', widget: 'any', placeholder: '#ff5a1f 或 [1,0.3,0.1,1]', hint: '十六进制、逗号分隔、JSON 数组或单个数字' },
      type: {
        cn: '值类型',
        widget: 'select',
        options: [
          { value: '', label: '自动判断' },
          { value: 'color', label: '颜色' },
          { value: 'float', label: '浮点' },
          { value: 'vector', label: '向量' },
          { value: 'int', label: '整数' },
        ],
      },
      mode: {
        cn: '影响范围',
        widget: 'select',
        options: [
          { value: 'instance', label: '仅此对象（自动复制材质）' },
          { value: 'shared', label: '共享材质（影响所有使用者）' },
        ],
        hint: '默认只给这个对象一份材质副本，其他物体不受影响',
      },
    },
  }),
  unity_asset_search: T('搜索资产', 'asset', {
    fields: {
      filter: { cn: '名称过滤', widget: 'text', placeholder: '*.mat' },
      type: { cn: '类型', widget: 'text', placeholder: 'Material' },
      folder: { cn: '目录', widget: 'text', placeholder: 'Assets' },
      limit: { cn: '上限', widget: 'number' },
    },
  }),
  unity_asset_info: T('资产详情', 'asset', {
    fields: { path: { cn: '资产路径', widget: 'text', placeholder: 'Assets/Materials/A.mat' } },
  }),
  unity_scene: T('场景操作', 'asset', {
    fields: {
      action: { cn: '动作', widget: 'select', options: ['info', 'new', 'open', 'save', 'save_as'] },
      path: { cn: '场景路径', widget: 'text', placeholder: 'Assets/Scenes/Main.unity' },
    },
  }),
  unity_playmode: T('播放模式', 'runtime', {
    fields: { action: { cn: '动作', widget: 'select', options: ['play', 'stop', 'pause', 'unpause', 'step'] } },
  }),
  unity_menu: T('执行菜单', 'runtime', {
    fields: { path: { cn: '菜单路径', widget: 'text', placeholder: 'GameObject/3D Object/Cube' } },
  }),
  unity_refresh: T('刷新资产库', 'asset', { fields: {} }),
  unity_screenshot: T('截图', 'runtime', {
    accent: { preview: 'path' },
    fields: {
      view: { cn: '视角', widget: 'select', options: ['game', 'scene'], hint: 'game 用场景里的相机，scene 用场景视图相机' },
      width: { cn: '宽', widget: 'number', placeholder: '960' },
      height: { cn: '高', widget: 'number', placeholder: '540' },
    },
  }),
  unity_selection: T('编辑器选中', 'editor', {
    fields: {
      action: { cn: '动作', widget: 'select', options: ['get', 'set'] },
      paths: { cn: '对象路径列表', widget: 'json' },
    },
  }),
  unity_invoke: T('反射调用', 'runtime', {
    fields: {
      type: { cn: '类型全名', widget: 'text', placeholder: 'UnityEditor.EditorApplication' },
      method: { cn: '方法名', widget: 'text' },
      args: { cn: '参数', widget: 'json' },
    },
  }),
  unity_prefab: T('预制体', 'asset', {
    fields: {
      action: { cn: '动作', widget: 'select', options: ['instantiate', 'save'] },
      path: { cn: '预制体路径', widget: 'text', placeholder: 'Assets/Prefabs/A.prefab' },
      target: { cn: '目标对象', widget: 'path' },
      parent: { cn: '父节点', widget: 'path' },
    },
  }),

  unity_run_csharp: T('执行 C# 代码', 'code', {
    accent: { preview: 'returned' },
    fields: {
      code: {
        cn: '代码',
        widget: 'textarea',
        placeholder: 'var go = new GameObject("Hi");\nreturn go.name;',
        hint: '方法体，return 的值会原样返回；编译错误带行号回来',
      },
      source: { cn: '完整源码', widget: 'textarea', hint: '要写整个文件时用它，代替上面的代码' },
      type: { cn: '入口类型', widget: 'text', placeholder: 'My.Ns.Thing' },
      method: { cn: '入口方法', widget: 'text', placeholder: 'Run' },
      usings: { cn: 'using 列表', widget: 'text', hint: '分号分隔，留空用默认' },
      references: { cn: '额外引用', widget: 'json' },
    },
  }),

  unity_create_script: T('生成脚本文件', 'code', {
    fields: {
      path: { cn: '文件路径', widget: 'text', placeholder: 'Assets/Scripts/Spinner.cs' },
      className: { cn: '类名', widget: 'text' },
      body: { cn: '类体', widget: 'textarea', hint: '不写 code 时按 MonoBehaviour 模板生成' },
      namespace: { cn: '命名空间', widget: 'text' },
      baseType: { cn: '基类', widget: 'text', placeholder: 'MonoBehaviour' },
      code: { cn: '完整内容', widget: 'textarea', hint: '给了它就忽略上面的模板参数' },
      overwrite: { cn: '覆盖已有', widget: 'bool' },
      compile: { cn: '立即编译', widget: 'bool' },
    },
  }),

  unity_animation: T('动画', 'content', {
    fields: {
      action: { cn: '动作', widget: 'select', options: ['create_clip', 'add_curve', 'attach', 'play', 'stop'] },
      clip: { cn: '动画文件', widget: 'text', placeholder: 'Assets/Anim/Spin.anim' },
      path: { cn: '对象路径', widget: 'path', hint: 'attach / play / stop 用' },
      targetPath: { cn: '曲线目标', widget: 'text', hint: 'clip 内相对路径，根节点留空' },
      property: { cn: '曲线属性', widget: 'text', placeholder: 'localPosition.y' },
      keys: { cn: '关键帧', widget: 'json', placeholder: '[[0,0],[1,360]]' },
      frameRate: { cn: '帧率', widget: 'number', placeholder: '60' },
      loop: { cn: '循环', widget: 'bool' },
      name: { cn: '片段名', widget: 'text' },
      autoPlay: { cn: '自动播放', widget: 'bool' },
    },
  }),

  unity_ui: T('界面 UI', 'content', {
    fields: {
      action: { cn: '动作', widget: 'select', options: ['canvas', 'text', 'image', 'button'] },
      parent: { cn: '父节点', widget: 'path', hint: '留空则用场景里第一个 Canvas' },
      name: { cn: '名称', widget: 'text' },
      text: { cn: '文本', widget: 'text' },
      label: { cn: '按钮文字', widget: 'text' },
      fontSize: { cn: '字号', widget: 'number' },
      color: { cn: '颜色', widget: 'text', placeholder: '#6ee7ff' },
      size: { cn: '尺寸', widget: 'text', placeholder: '[220,64]' },
      position: { cn: '位置', widget: 'text', placeholder: '[0,-160]' },
      alignment: { cn: '对齐', widget: 'number', hint: 'TextAnchor，4 = 居中' },
      sprite: { cn: '图片资产', widget: 'text', placeholder: 'Assets/UI/panel.png' },
    },
  }),

  unity_timeline: T('时间线', 'content', {
    fields: {
      action: { cn: '动作', widget: 'select', options: ['create', 'add_track', 'bind', 'play', 'pause', 'stop'] },
      path: { cn: '时间线资产', widget: 'text', placeholder: 'Assets/Anim/Cutscene.playable' },
      target: { cn: '绑定对象', widget: 'path' },
      kind: { cn: '轨道类型', widget: 'select', options: ['animation', 'audio', 'activation', 'group'] },
      name: { cn: '轨道名', widget: 'text' },
      overwrite: { cn: '覆盖已有', widget: 'bool' },
    },
  }),

  unity_runtime: T('运行时状态', 'debug', {
    fields: { includeInactive: { cn: '统计未激活对象', widget: 'bool' } },
  }),
}

// Nodes executed by the workflow engine itself (no Unity round trip).
export const CORE_TOOLS = [
  {
    name: 'core.delay',
    description: 'Wait for N milliseconds before continuing.',
    cn: '等待',
    cat: 'core',
    inputSchema: {
      type: 'object',
      properties: { ms: { type: 'integer', description: 'milliseconds', default: 500 } },
    },
    fields: { ms: { cn: '毫秒', widget: 'number', placeholder: '500' } },
  },
  {
    name: 'core.log',
    description: 'Write a message into the run log (supports {{placeholders}}).',
    cn: '打印日志',
    cat: 'core',
    inputSchema: {
      type: 'object',
      properties: { message: { type: 'string', description: 'text to log' } },
      required: ['message'],
    },
    fields: { message: { cn: '内容', widget: 'textarea', placeholder: '已创建 {{node.output.path}}' } },
  },
  {
    name: 'core.setvar',
    description: 'Store a value in the run variable bag, readable as {{vars.name}}.',
    cn: '设置变量',
    cat: 'core',
    inputSchema: {
      type: 'object',
      properties: { name: { type: 'string' }, value: {} },
      required: ['name'],
    },
    fields: { name: { cn: '变量名', widget: 'text' }, value: { cn: '值', widget: 'any' } },
  },
  {
    name: 'core.assert',
    description: 'Fail the workflow when the condition is falsy.',
    cn: '断言',
    cat: 'core',
    inputSchema: {
      type: 'object',
      properties: {
        condition: { type: 'string', description: 'expression, e.g. {{node.ok}} == true' },
        message: { type: 'string' },
      },
      required: ['condition'],
    },
    fields: {
      condition: { cn: '条件', widget: 'text', placeholder: '{{node.count}} > 0' },
      message: { cn: '失败信息', widget: 'text' },
    },
  },
]

export function decorate(tool) {
  // tools coming from an external MCP backend: keep their own name/description,
  // tag them with the backend so the studio can group them
  if (tool.backend && tool.backend !== 'unity') {
    const cat = tool.backend
    const known = CATEGORIES[cat]
    return {
      ...tool,
      cn: tool.rawName || tool.name,
      cat,
      color: known?.color || '#8ea0b8',
      catCn: known?.cn || cat,
      fields: {},
      accent: {},
    }
  }

  const meta = TOOL_META[tool.name] || {}
  const cat = meta.cat || 'debug'
  return {
    ...tool,
    cn: meta.cn || tool.name,
    cat,
    color: CATEGORIES[cat]?.color || '#8ea0b8',
    catCn: CATEGORIES[cat]?.cn || '其他',
    fields: meta.fields || {},
    accent: meta.accent || {},
  }
}

// Tools the MCP server implements itself (they drive the DAG engine, not a single Unity call).
// They are exposed to MCP clients only, never to the studio canvas.
export const LOCAL_TOOLS = [
  {
    name: 'unity_run_workflow',
    description:
      'Run a node graph against the Unity editor in one call. Pass either a saved workflow file name or an inline graph. ' +
      'Nodes run in dependency order; a node reads upstream output with {{nodeId.field}} placeholders. ' +
      'Returns per-node outputs plus errors. Use this instead of many separate calls when a job has several dependent steps.',
    inputSchema: {
      type: 'object',
      properties: {
        file: {
          type: 'string',
          description: 'saved workflow file name (see unity_list_workflows), e.g. "构建一个场景.json"',
        },
        graph: {
          type: 'object',
          description: 'inline graph: {name, nodes:[{id,tool,args,when?}], edges:[{from,to}]}',
        },
      },
    },
  },
  {
    name: 'unity_list_workflows',
    description: 'List workflow files that unity_run_workflow can execute.',
    inputSchema: { type: 'object', properties: {} },
  },
]

export function decorateCore(tool) {
  return {
    ...tool,
    color: CATEGORIES.core.color,
    catCn: CATEGORIES.core.cn,
  }
}
