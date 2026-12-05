/* Unity MCP workflow studio - vanilla JS, no build step. */
'use strict'

const $ = (s, r = document) => r.querySelector(s)
const $$ = (s, r = document) => Array.from(r.querySelectorAll(s))

const NODE_W = 214

const state = {
  tools: [],
  toolMap: new Map(),
  nodes: [],
  edges: [],
  seq: 0,
  edgeSeq: 0,
  selectedNodeId: null,
  selectedEdgeId: null,
  view: { x: 40, y: 30, k: 1 },
  running: false,
  online: false,
  outputs: {},
  draft: null,
  drag: null,
  pan: null,
  dirty: false,
}

/* ---------------- helpers ---------------- */

const esc = (s) =>
  String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]))

function toast(message, kind = '') {
  const t = $('#toast')
  t.textContent = message
  t.className = 'toast show ' + kind
  clearTimeout(toast._timer)
  toast._timer = setTimeout(() => t.classList.remove('show'), 2600)
}

function coerceInput(text) {
  const s = String(text ?? '').trim()
  if (s === '') return ''
  if (s === 'true') return true
  if (s === 'false') return false
  if (/^-?\d+(\.\d+)?$/.test(s)) return Number(s)
  if (s.startsWith('[') || s.startsWith('{')) {
    try {
      return JSON.parse(s)
    } catch {
      return s
    }
  }
  return s
}

function fmt(v, limit = 60) {
  if (v === undefined || v === null || v === '') return ''
  if (typeof v === 'object') {
    const s = JSON.stringify(v)
    return s.length > limit ? s.slice(0, limit) + '…' : s
  }
  return String(v)
}

/* ---------------- tool library ---------------- */

async function loadTools() {
  try {
    const res = await fetch('/api/tools')
    const data = await res.json()
    state.tools = data.tools || []
    state.toolMap = new Map(state.tools.map((t) => [t.name, t]))
    renderLibrary()
    if (data.offline) {
      toast('Unity 桥未连接，节点可以摆但运行会失败', 'err')
    }
  } catch (e) {
    toast('工具列表加载失败: ' + e.message, 'err')
  }
}

function renderLibrary() {
  const q = $('#toolSearch').value.trim().toLowerCase()
  const groups = new Map()
  for (const t of state.tools) {
    if (q && !(t.name.toLowerCase().includes(q) || (t.cn || '').includes(q))) continue
    const key = t.catCn || '其他'
    if (!groups.has(key)) groups.set(key, { color: t.color, items: [] })
    groups.get(key).items.push(t)
  }
  const list = $('#toolList')
  if (!groups.size) {
    list.innerHTML = '<div style="padding:14px;color:#5f6d83;font-size:11.5px">没有匹配的工具</div>'
    return
  }
  const html = []
  for (const [cat, group] of groups) {
    html.push(`<div class="lib-cat" style="--c:${group.color}">${esc(cat)}</div>`)
    for (const t of group.items) {
      html.push(
        `<button class="tool-item" data-tool="${esc(t.name)}" style="--c:${t.color}">
           <span class="tool-cn">${esc(t.cn || t.name)}</span>
           <span class="tool-en">${esc(t.name)}</span>
         </button>`,
      )
    }
  }
  list.innerHTML = html.join('')
}

/* ---------------- graph model ---------------- */

function newId() {
  state.seq += 1
  return 'n' + state.seq
}

function addNode(toolName, at) {
  const tool = state.toolMap.get(toolName)
  if (!tool) return
  const pos = at || screenToWorld(window.innerWidth / 2, window.innerHeight / 2 - 60)
  // nudge repeats so dropping several nodes in a row does not stack them exactly
  const jitter = state.nodes.length % 5
  const node = {
    id: newId(),
    tool: toolName,
    label: tool.cn || toolName,
    args: {},
    x: Math.round(pos.x - NODE_W / 2 + jitter * 20),
    y: Math.round(pos.y - 40 + jitter * 16),
    when: '',
    disabled: false,
    continueOnError: false,
    status: 'idle',
    output: null,
    error: null,
    ms: null,
  }
  // sensible defaults from the schema
  const props = tool.inputSchema?.properties || {}
  for (const [k, v] of Object.entries(props)) {
    if (v.default !== undefined) node.args[k] = v.default
  }
  state.nodes.push(node)
  state.selectedNodeId = node.id
  state.selectedEdgeId = null
  state.dirty = true
  renderAll()
  return node
}

function nodeById(id) {
  return state.nodes.find((n) => n.id === id)
}

function removeNode(id) {
  state.nodes = state.nodes.filter((n) => n.id !== id)
  state.edges = state.edges.filter((e) => e.from !== id && e.to !== id)
  if (state.selectedNodeId === id) state.selectedNodeId = null
  state.dirty = true
  renderAll()
}

function connect(fromId, toId) {
  if (fromId === toId) return
  if (state.edges.some((e) => e.from === fromId && e.to === toId)) return
  state.edges.push({ id: 'e' + ++state.edgeSeq, from: fromId, to: toId })
  state.dirty = true
  renderAll()
}

/* ---------------- view ---------------- */

function applyView() {
  const { x, y, k } = state.view
  $('#world').style.transform = `translate(${x}px, ${y}px) scale(${k})`
  const wrap = $('#canvasWrap')
  wrap.style.backgroundSize = `${22 * k}px ${22 * k}px`
  wrap.style.backgroundPosition = `${x}px ${y}px`
  $('#zoomLabel').textContent = Math.round(k * 100) + '%'
}

function screenToWorld(cx, cy) {
  const r = $('#canvasWrap').getBoundingClientRect()
  return { x: (cx - r.left - state.view.x) / state.view.k, y: (cy - r.top - state.view.y) / state.view.k }
}

function zoomAt(cx, cy, factor) {
  const before = screenToWorld(cx, cy)
  const k = Math.min(2.2, Math.max(0.28, state.view.k * factor))
  state.view.k = k
  const r = $('#canvasWrap').getBoundingClientRect()
  state.view.x = cx - r.left - before.x * k
  state.view.y = cy - r.top - before.y * k
  applyView()
}

/* ---------------- rendering ---------------- */

function renderAll() {
  renderNodes()
  renderWires()
  renderInspector()
  $('#emptyHint').hidden = state.nodes.length > 0
  $('#btnStop').disabled = !state.running
}

function summaryOf(node) {
  const tool = state.toolMap.get(node.tool)
  const fields = tool?.fields || {}
  for (const [k, v] of Object.entries(node.args || {})) {
    if (v === '' || v === undefined || v === null) continue
    if (Array.isArray(v) && !v.length) continue
    const label = fields[k]?.cn || k
    return `${label} ${fmt(v, 28)}`
  }
  return tool?.catCn || ''
}

function renderNodes() {
  const host = $('#nodes')
  const html = state.nodes.map((n) => {
    const tool = state.toolMap.get(n.tool)
    const color = tool?.color || '#8ea0b8'
    const cls = ['node']
    if (state.selectedNodeId === n.id) cls.push('selected')
    if (n.status === 'running') cls.push('running')
    if (n.status === 'ok') cls.push('ok')
    if (n.status === 'failed') cls.push('failed')
    if (n.status === 'skipped') cls.push('skipped')
    if (n.disabled) cls.push('disabled')
    const err = n.status === 'failed' && n.error ? `<div class="node-error">${esc(n.error)}</div>` : ''
    return `<div class="${cls.join(' ')}" data-id="${n.id}" style="--c:${color}; left:${n.x}px; top:${n.y}px">
        <span class="node-badge"></span>
        <div class="node-top">
          <span class="node-title">${esc(n.label || n.tool)}</span>
          <span class="node-id" title="节点 ID，可在 {{}} 里引用">${esc(n.id)}</span>
        </div>
        <div class="node-tool">${esc(n.tool)}${n.status === 'ok' && n.ms != null ? ' · ' + n.ms + 'ms' : ''}</div>
        <div class="node-summary">${esc(summaryOf(n))}</div>
        ${err}
        <span class="port in" data-port="in" data-id="${n.id}" title="输入"></span>
        <span class="port out" data-port="out" data-id="${n.id}" title="拖到另一个节点建立连接"></span>
      </div>`
  })
  host.innerHTML = html.join('')
  for (const n of state.nodes) {
    const dom = host.querySelector(`.node[data-id="${n.id}"]`)
    n._h = dom ? dom.offsetHeight : 74
  }
}

function portPoint(node, which) {
  const h = node._h || 74
  return which === 'out' ? { x: node.x + NODE_W, y: node.y + h / 2 } : { x: node.x, y: node.y + h / 2 }
}

function curve(a, b) {
  const dx = Math.max(38, Math.abs(b.x - a.x) * 0.45)
  return `M ${a.x} ${a.y} C ${a.x + dx} ${a.y}, ${b.x - dx} ${b.y}, ${b.x} ${b.y}`
}

function renderWires() {
  const layer = $('#wireLayer')
  const parts = []
  for (const e of state.edges) {
    const a = nodeById(e.from)
    const b = nodeById(e.to)
    if (!a || !b) continue
    const cls = ['wire']
    if (state.selectedEdgeId === e.id) cls.push('selected')
    if (state.running && (a.status === 'ok' || a.status === 'running')) cls.push('flowing')
    parts.push(
      `<path class="${cls.join(' ')}" data-edge="${e.id}" d="${curve(portPoint(a, 'out'), portPoint(b, 'in'))}" marker-end="url(#arrow)"></path>`,
    )
  }
  layer.innerHTML = parts.join('')
}

/* ---------------- inspector ---------------- */

function fieldWidget(tool, key, schemaProp, value) {
  const meta = tool?.fields?.[key] || {}
  const widget = meta.widget || 'text'
  const label = meta.cn || schemaProp?.title || key
  const ph = meta.placeholder || ''
  const id = `f-${key}`

  let control = ''
  if (widget === 'bool') {
    control = `<div class="switch ${value ? 'on' : ''}" data-bool="${esc(key)}" role="switch" aria-checked="${!!value}" tabindex="0"></div>`
  } else if (widget === 'select') {
    const opts = (meta.options || schemaProp?.enum || []).map((o) => (o && typeof o === 'object' ? o : { value: o, label: o }))
    control = `<select class="select" data-key="${esc(key)}">${opts
      .map((o) => `<option value="${esc(o.value)}" ${String(value ?? '') === String(o.value) ? 'selected' : ''}>${esc(o.label)}</option>`)
      .join('')}</select>`
  } else if (widget === 'number') {
    control = `<input class="input" data-key="${esc(key)}" type="number" step="any" value="${esc(value ?? '')}" placeholder="${esc(ph)}">`
  } else if (widget === 'textarea') {
    control = `<textarea class="textarea" data-key="${esc(key)}" placeholder="${esc(ph)}">${esc(value ?? '')}</textarea>`
  } else if (widget === 'vector3') {
    const v = Array.isArray(value) ? value : []
    control = `<div class="vec3">
      ${['x', 'y', 'z']
        .map(
          (axis, i) =>
            `<input class="input" data-vec="${esc(key)}" data-axis="${i}" type="number" step="any" placeholder="${axis}" value="${esc(v[i] ?? '')}">`,
        )
        .join('')}
    </div>`
  } else if (widget === 'json') {
    control = `<textarea class="textarea" data-key="${esc(key)}" placeholder="JSON">${esc(
      value === undefined ? '' : typeof value === 'string' ? value : JSON.stringify(value),
    )}</textarea>`
  } else {
    const shown = typeof value === 'object' ? JSON.stringify(value) : value ?? ''
    control = `<input class="input" data-key="${esc(key)}" value="${esc(shown)}" placeholder="${esc(ph)}">`
  }

  const hint = meta.hint || (meta.cn ? '' : schemaProp?.description)

  return `<div class="field" id="${id}">
      <label class="field-label">${esc(label)} <span class="field-key">${esc(key)}</span></label>
      ${control}
      ${hint ? `<div class="field-hint">${esc(hint)}</div>` : ''}
    </div>`
}

function renderInspector() {
  const node = nodeById(state.selectedNodeId)
  $('#inspEmpty').hidden = !!node
  const body = $('#inspBody')
  body.hidden = !node
  if (!node) return

  const tool = state.toolMap.get(node.tool)
  const props = tool?.inputSchema?.properties || {}
  const required = new Set(tool?.inputSchema?.required || [])

  const fieldsHtml = Object.entries(props)
    .map(([key, prop]) => fieldWidget(tool, key, prop, node.args[key]))
    .join('')

  const outJson = node.output ? JSON.stringify(node.output, null, 2) : ''

  body.innerHTML = `
    <div class="insp-head" style="--c:${tool?.color || '#8ea0b8'}">
      <span class="insp-band"></span>
      <div class="insp-head-text">
        <h3 class="insp-title">${esc(node.label || node.tool)}</h3>
        <div class="insp-tool">${esc(node.tool)}</div>
      </div>
    </div>
    <div class="field">
      <label class="field-label">节点 ID <span class="field-key">用于 {{}} 引用</span></label>
      <input class="input" data-meta="id" value="${esc(node.id)}">
    </div>
    <div class="field">
      <label class="field-label">显示名</label>
      <input class="input" data-meta="label" value="${esc(node.label || '')}">
    </div>
    <div class="insp-section">参数</div>
    ${fieldsHtml || '<p class="field-hint">这个工具没有参数。</p>'}
    <div class="insp-section">执行控制</div>
    <div class="field">
      <label class="field-label">条件 <span class="field-key">when</span></label>
      <input class="input" data-meta="when" placeholder="例如 {{n1.ok}} == true" value="${esc(node.when || '')}">
      <div class="field-hint">不成立时跳过这个节点（下游继续）。留空表示总是执行。</div>
    </div>
    <div class="field bool-row">
      <div class="switch ${node.disabled ? 'on' : ''}" data-meta-bool="disabled" role="switch" tabindex="0"></div>
      <span class="field-label" style="margin:0">禁用节点</span>
    </div>
    <div class="field bool-row">
      <div class="switch ${node.continueOnError ? 'on' : ''}" data-meta-bool="continueOnError" role="switch" tabindex="0"></div>
      <span class="field-label" style="margin:0">失败后继续</span>
    </div>
    <div class="insp-actions">
      <button class="btn ghost" id="btnTryNode">试运行本节点</button>
      <button class="btn danger" id="btnDeleteNode">删除</button>
    </div>
    ${outJson ? `<div class="insp-section">上次输出</div><div class="output-box">${esc(outJson)}</div>` : ''}
  `

  $('#btnTryNode').onclick = () => tryNode(node)
  $('#btnDeleteNode').onclick = () => removeNode(node.id)
}

/* ---------------- inspector events (delegated) ---------------- */

$('#inspBody').addEventListener('input', (e) => {
  const node = nodeById(state.selectedNodeId)
  if (!node) return
  const t = e.target
  if (t.dataset.meta === 'id') {
    const v = t.value.trim().replace(/[^\w-]/g, '')
    if (!v) return
    const old = node.id
    node.id = v
    state.edges.forEach((edge) => {
      if (edge.from === old) edge.from = v
      if (edge.to === old) edge.to = v
    })
    state.selectedNodeId = v
    state.dirty = true
    renderWires()
    renderNodes()
    return
  }
  if (t.dataset.meta === 'label') {
    node.label = t.value
    state.dirty = true
    renderNodes()
    return
  }
  if (t.dataset.meta === 'when') {
    node.when = t.value
    state.dirty = true
    return
  }
  if (t.dataset.vec) {
    const arr = Array.isArray(node.args[t.dataset.vec]) ? [...node.args[t.dataset.vec]] : [0, 0, 0]
    const axis = Number(t.dataset.axis)
    arr[axis] = coerceInput(t.value)
    node.args[t.dataset.vec] = arr
    state.dirty = true
    renderNodes()
    return
  }
  if (t.dataset.key) {
    const key = t.dataset.key
    const tool = state.toolMap.get(node.tool)
    const widget = tool?.fields?.[key]?.widget
    if (t.tagName === 'SELECT') node.args[key] = t.value
    else if (widget === 'number') node.args[key] = t.value === '' ? '' : Number(t.value)
    else if (widget === 'json') {
      try {
        node.args[key] = t.value.trim() ? JSON.parse(t.value) : ''
      } catch {
        node.args[key] = t.value
      }
    } else node.args[key] = coerceInput(t.value)
    state.dirty = true
    renderNodes()
  }
})

$('#inspBody').addEventListener('click', (e) => {
  const node = nodeById(state.selectedNodeId)
  if (!node) return
  const sw = e.target.closest('.switch')
  if (!sw) return
  if (sw.dataset.bool) {
    const key = sw.dataset.bool
    node.args[key] = !node.args[key]
    state.dirty = true
    renderInspector()
    renderNodes()
  } else if (sw.dataset.metaBool) {
    node[sw.dataset.metaBool] = !node[sw.dataset.metaBool]
    state.dirty = true
    renderInspector()
    renderNodes()
  }
})

/* ---------------- canvas interaction ---------------- */

const canvasWrap = $('#canvasWrap')

canvasWrap.addEventListener('pointerdown', (e) => {
  const port = e.target.closest('.port')
  const nodeEl = e.target.closest('.node')

  if (port && port.dataset.port === 'out') {
    e.preventDefault()
    state.draft = { from: port.dataset.id }
    canvasWrap.classList.add('linking')
    return
  }

  if (nodeEl) {
    const node = nodeById(nodeEl.dataset.id)
    if (!node) return
    state.selectedNodeId = node.id
    state.selectedEdgeId = null
    renderInspector()
    renderNodes()
    const p = screenToWorld(e.clientX, e.clientY)
    state.drag = { id: node.id, dx: p.x - node.x, dy: p.y - node.y, moved: false }
    nodeEl.setPointerCapture?.(e.pointerId)
    return
  }

  // empty canvas: pan with middle/right button or space
  if (e.button === 1 || e.button === 2 || spaceDown) {
    state.pan = { x: e.clientX - state.view.x, y: e.clientY - state.view.y }
    canvasWrap.classList.add('panning')
    return
  }

  state.selectedNodeId = null
  state.selectedEdgeId = null
  renderInspector()
  renderNodes()
  renderWires()
})

canvasWrap.addEventListener('pointermove', (e) => {
  if (state.drag) {
    const node = nodeById(state.drag.id)
    if (!node) return
    const p = screenToWorld(e.clientX, e.clientY)
    node.x = Math.round(p.x - state.drag.dx)
    node.y = Math.round(p.y - state.drag.dy)
    state.drag.moved = true
    const dom = $(`.node[data-id="${node.id}"]`)
    if (dom) {
      dom.style.left = node.x + 'px'
      dom.style.top = node.y + 'px'
    }
    renderWires()
    return
  }

  if (state.pan) {
    state.view.x = e.clientX - state.pan.x
    state.view.y = e.clientY - state.pan.y
    applyView()
    return
  }

  if (state.draft) {
    const from = nodeById(state.draft.from)
    if (!from) return
    const p = screenToWorld(e.clientX, e.clientY)
    const a = portPoint(from, 'out')
    $('#wireDraft').setAttribute('d', curve(a, p))
  }
})

canvasWrap.addEventListener('pointerup', (e) => {
  if (state.draft) {
    const target = document.elementFromPoint(e.clientX, e.clientY)?.closest('.node')
    if (target && target.dataset.id !== state.draft.from) connect(state.draft.from, target.dataset.id)
    state.draft = null
    $('#wireDraft').setAttribute('d', '')
    canvasWrap.classList.remove('linking')
  }
  state.drag = null
  state.pan = null
  canvasWrap.classList.remove('panning')
})

canvasWrap.addEventListener('contextmenu', (e) => e.preventDefault())

// releasing outside the canvas must still end a drag / link
window.addEventListener('pointerup', () => {
  if (state.draft) {
    state.draft = null
    $('#wireDraft').setAttribute('d', '')
    canvasWrap.classList.remove('linking')
  }
  state.drag = null
  state.pan = null
  canvasWrap.classList.remove('panning')
})

canvasWrap.addEventListener('wheel', (e) => {
  e.preventDefault()
  zoomAt(e.clientX, e.clientY, e.deltaY < 0 ? 1.12 : 0.89)
}, { passive: false })

$('#wireLayer').addEventListener('click', (e) => {
  const wire = e.target.closest('.wire')
  if (!wire) return
  state.selectedEdgeId = wire.dataset.edge
  state.selectedNodeId = null
  renderInspector()
  renderNodes()
  renderWires()
})

let spaceDown = false
document.addEventListener('keydown', (e) => {
  const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName || '')
  if (e.code === 'Space' && !typing) {
    spaceDown = true
    canvasWrap.style.cursor = 'grab'
  }
  if (typing) return

  if (e.key === 'Delete' || e.key === 'Backspace') {
    if (state.selectedNodeId) {
      e.preventDefault()
      removeNode(state.selectedNodeId)
    } else if (state.selectedEdgeId) {
      e.preventDefault()
      state.edges = state.edges.filter((x) => x.id !== state.selectedEdgeId)
      state.selectedEdgeId = null
      state.dirty = true
      renderAll()
    }
  }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
    e.preventDefault()
    saveWorkflow()
  }
  if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
    e.preventDefault()
    runWorkflow()
  }
  if (e.key === 'Escape') {
    state.selectedNodeId = null
    state.selectedEdgeId = null
    renderAll()
  }
})

document.addEventListener('keyup', (e) => {
  if (e.code === 'Space') {
    spaceDown = false
    canvasWrap.style.cursor = ''
  }
})

/* ---------------- library clicks ---------------- */

$('#toolList').addEventListener('click', (e) => {
  const item = e.target.closest('.tool-item')
  if (!item) return
  addNode(item.dataset.tool)
  toast('已添加 ' + (state.toolMap.get(item.dataset.tool)?.cn || item.dataset.tool))
})

$('#toolSearch').addEventListener('input', renderLibrary)

/* ---------------- run ---------------- */

function serialize() {
  return {
    name: $('#wfName').value.trim() || '未命名工作流',
    nodes: state.nodes.map((n) => ({
      id: n.id,
      tool: n.tool,
      label: n.label,
      args: n.args,
      when: n.when || '',
      disabled: !!n.disabled,
      continueOnError: !!n.continueOnError,
      x: n.x,
      y: n.y,
    })),
    edges: state.edges.map((e) => ({ id: e.id, from: e.from, to: e.to })),
    vars: {},
  }
}

function resetRunState() {
  state.outputs = {}
  for (const n of state.nodes) {
    n.status = 'idle'
    n.output = null
    n.error = null
    n.ms = null
  }
  $('#logList').innerHTML = ''
  $('#outputPre').textContent = '运行中…'
}

async function runWorkflow() {
  if (state.running) return
  if (!state.nodes.length) {
    toast('画布是空的，先加一个节点', 'err')
    return
  }
  resetRunState()
  renderAll()
  setRunning(true)
  logLine('info', `开始运行「${$('#wfName').value || '未命名'}」，共 ${state.nodes.length} 个节点`)

  try {
    const res = await fetch('/api/run', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ graph: serialize() }),
    })
    const data = await res.json()
    if (!data.ok) {
      logLine('error', data.error || '运行失败')
      toast(data.error || '运行失败', 'err')
    } else {
      logLine(data.failed ? 'warn' : 'ok', `完成：成功 ${data.executed} · 失败 ${data.failed} · 跳过 ${data.skipped} · ${data.ms}ms`)
    }
  } catch (e) {
    logLine('error', '请求失败: ' + e.message)
    toast('请求失败: ' + e.message, 'err')
  } finally {
    setRunning(false)
  }
}

function setRunning(v) {
  state.running = v
  $('#btnRun').disabled = v
  $('#btnStop').disabled = !v
  $('#dockStatus').textContent = v ? '运行中…' : ''
  renderWires()
}

async function stopWorkflow() {
  try {
    await fetch('/api/stop', { method: 'POST' })
    toast('已请求停止')
  } catch {}
}

async function tryNode(node) {
  const tool = state.toolMap.get(node.tool)
  logLine('info', `试运行 ${node.id} · ${node.tool}`)
  try {
    const res = await fetch('/api/call', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ tool: node.tool, args: node.args }),
    })
    const data = await res.json()
    if (!data.ok) throw new Error(data.error || '失败')
    node.output = data.result
    node.status = 'ok'
    node.error = null
    logLine('ok', `${node.tool} 返回: ${fmt(data.result, 160)}`)
    state.outputs[node.id] = data.result
    showOutput()
    maybeShowShot(data.result)
    renderAll()
  } catch (e) {
    node.status = 'failed'
    node.error = e.message
    logLine('error', `${node.tool} 失败: ${e.message}`)
    renderAll()
  }
}

/* ---------------- SSE ---------------- */

function connectEvents() {
  const es = new EventSource('/api/events')
  es.onmessage = (ev) => {
    let data
    try {
      data = JSON.parse(ev.data)
    } catch {
      return
    }
    handleEvent(data)
  }
  es.onerror = () => {
    $('#dockStatus').textContent = '事件流断开，重连中…'
  }
}

function handleEvent(ev) {
  switch (ev.type) {
    case 'hello':
      if (ev.bridge) setBridge(ev.bridge)
      break
    case 'run-start':
      logLine('info', `▶ ${ev.name} · ${ev.nodeCount} 个节点`)
      break
    case 'node-start': {
      const n = nodeById(ev.id)
      if (n) n.status = 'running'
      renderNodes()
      renderWires()
      break
    }
    case 'node-end': {
      const n = nodeById(ev.id)
      if (n) {
        n.status = ev.status === 'success' ? 'ok' : ev.status === 'error' ? 'failed' : 'skipped'
        n.ms = ev.ms
        n.output = ev.output ?? null
        n.error = ev.error || null
        if (n.output) state.outputs[n.id] = n.output
        if (n.status === 'ok') maybeShowShot(n.output)
      }
      const tag = ev.status === 'success' ? 'ok' : ev.status === 'error' ? 'error' : 'warn'
      const text =
        ev.status === 'skipped'
          ? `跳过 ${ev.label || ev.id}${ev.reason ? ' · ' + ev.reason : ''}`
          : ev.status === 'error'
            ? `失败 ${ev.label || ev.id} · ${ev.error}`
            : `完成 ${ev.label || ev.id} · ${ev.ms}ms · ${fmt(ev.output, 120)}`
      logLine(tag, text)
      renderNodes()
      renderWires()
      renderInspector()
      break
    }
    case 'run-end': {
      setRunning(false)
      const lines = []
      for (const [id, out] of Object.entries(ev.outputs || {})) {
        lines.push(`── ${id} ──\n${JSON.stringify(out, null, 2)}`)
      }
      $('#outputPre').textContent = lines.join('\n\n') || '（没有输出）'
      showOutput()
      break
    }
    case 'log':
      logLine(ev.level === 'error' ? 'error' : ev.level === 'warning' ? 'warn' : 'info', ev.message)
      break
    case 'bridge':
      setBridge({ online: ev.online })
      break
  }
}

/* ---------------- dock ---------------- */

function logLine(level, message) {
  const list = $('#logList')
  const row = document.createElement('li')
  const time = new Date().toLocaleTimeString('zh-CN', { hour12: false })
  const label = { info: 'info', ok: 'done', warn: 'warn', error: 'error' }[level] || 'info'
  row.className = 'log-row ' + (level === 'error' ? 'err' : level === 'warn' ? 'warn' : level === 'ok' ? 'ok' : '')
  row.innerHTML = `<span class="log-time">${time}</span><span class="log-level">${label}</span><span class="log-msg">${esc(message)}</span>`
  list.appendChild(row)
  list.scrollTop = list.scrollHeight
  while (list.children.length > 400) list.removeChild(list.firstChild)
}

function showOutput() {
  $$('.tab').forEach((t) => t.classList.toggle('active', t.dataset.tab === 'output'))
  $$('.pane').forEach((p) => p.classList.toggle('active', p.id === 'pane-output'))
}

const shotCache = new Set()
function maybeShowShot(output) {
  // Unity returns a file path; external backends (Blender) return saved image names
  let src = null
  let meta = ''
  const p = output?.path
  const imgs = output?.images
  if (p && typeof p === 'string' && p.toLowerCase().endsWith('.png')) {
    src = '/api/shot?path=' + encodeURIComponent(p)
    meta = `${output.camera || ''} · ${output.width}×${output.height} · ${(output.bytes / 1024).toFixed(0)}KB`
  } else if (Array.isArray(imgs) && imgs.length) {
    src = '/api/image?name=' + encodeURIComponent(imgs[0])
    meta = `${output._backend || 'backend'} · ${imgs.length} image(s)`
  }
  if (!src || shotCache.has(src)) return
  shotCache.add(src)
  const wrap = $('#shotWrap')
  const img = new Image()
  img.className = 'shot-img'
  img.alt = '后端截图'
  img.src = src
  img.onload = () => {
    wrap.innerHTML = ''
    wrap.appendChild(img)
    const m = document.createElement('div')
    m.className = 'shot-meta'
    m.textContent = meta
    wrap.appendChild(m)
    $$('.tab').forEach((t) => t.classList.toggle('active', t.dataset.tab === 'shot'))
    $$('.pane').forEach((p2) => p2.classList.toggle('active', p2.id === 'pane-shot'))
  }
  img.onerror = () => shotCache.delete(src)
}

$$('.tab').forEach((tab) => {
  tab.onclick = () => {
    $$('.tab').forEach((t) => t.classList.toggle('active', t === tab))
    $$('.pane').forEach((p) => p.classList.toggle('active', p.id === 'pane-' + tab.dataset.tab))
  }
})

/* ---------------- bridge state ---------------- */

function setBridge(status) {
  state.online = !!status.online
  const pill = $('#connPill')
  pill.classList.toggle('online', state.online)
  pill.classList.toggle('offline', !state.online)
  $('#connText').textContent = state.online
    ? `已连接 127.0.0.1:${status.port ?? '?'}`
    : status.port
      ? `未响应 :${status.port}`
      : '未找到 Unity'
}

async function pollState() {
  try {
    const res = await fetch('/api/state')
    const data = await res.json()
    setBridge({ ...data.bridge, online: data.online })
    if (!state.tools.length) loadTools()
  } catch {
    setBridge({ online: false })
  }
}

$('#connPill').onclick = async () => {
  toast('正在探测 Unity 桥…')
  try {
    const res = await fetch('/api/discover', { method: 'POST' })
    const data = await res.json()
    setBridge({ ...data.bridge, online: data.ok })
    await loadTools()
    toast(data.ok ? '已连接 127.0.0.1:' + data.bridge.port : '仍然找不到 Unity，确认编辑器已打开项目', data.ok ? '' : 'err')
  } catch (e) {
    toast('探测失败: ' + e.message, 'err')
  }
}

/* ---------------- save / load / examples ---------------- */

function loadGraph(graph) {
  state.nodes = (graph.nodes || []).map((n) => ({
    ...n,
    args: n.args || {},
    status: 'idle',
    output: null,
    error: null,
    ms: null,
    _h: 74,
  }))
  state.edges = (graph.edges || []).map((e) => ({ ...e, id: e.id || 'e' + ++state.edgeSeq }))
  state.seq = state.nodes.reduce((max, n) => Math.max(max, Number(String(n.id).replace(/\D/g, '')) || 0), state.seq)
  state.edgeSeq = Math.max(state.edgeSeq, state.edges.length)
  state.selectedNodeId = null
  state.selectedEdgeId = null
  $('#wfName').value = graph.name || '未命名工作流'
  state.dirty = false
  renderAll()
  requestAnimationFrame(fitView)
}

async function saveWorkflow() {
  const name = ($('#wfName').value || 'workflow').trim()
  try {
    const res = await fetch('/api/workflows', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ file: name + '.json', graph: serialize() }),
    })
    const data = await res.json()
    if (!data.ok) throw new Error(data.error || '保存失败')
    toast('已保存到 workflows/' + data.file)
    state.dirty = false
  } catch (e) {
    toast('保存失败: ' + e.message, 'err')
  }
}

async function openPicker() {
  const modal = $('#modal')
  $('#modalTitle').textContent = '打开工作流'
  const res = await fetch('/api/workflows')
  const data = await res.json()
  const list = data.workflows || []
  $('#modalContent').innerHTML = list.length
    ? `<div class="wf-pick">${list
        .map(
          (w) =>
            `<button data-file="${esc(w.file)}"><span class="wf-pick-name">${esc(w.name)}</span><span class="wf-pick-meta">${w.nodeCount} 节点</span></button>`,
        )
        .join('')}</div>`
    : '<p>还没有保存过的工作流。</p>'
  $('#modalContent').onclick = async (e) => {
    const btn = e.target.closest('button[data-file]')
    if (!btn) return
    const r = await fetch('/api/workflows?file=' + encodeURIComponent(btn.dataset.file))
    const d = await r.json()
    if (d.ok) {
      loadGraph(d.graph)
      modal.close()
      toast('已载入 ' + d.file)
    }
  }
  modal.showModal()
}

const EXAMPLES = {
  '构建一个场景': {
    name: '构建一个场景',
    nodes: [
      { id: 'cube', tool: 'unity_create', label: '方块', x: 40, y: 60, args: { name: 'Cube', primitive: 'cube', position: [0, 1, 0] } },
      { id: 'paint', tool: 'unity_set_material', label: '上色', x: 330, y: 60, args: { path: '{{cube.path}}', property: 'color', value: '#ff5a1f' } },
      { id: 'cam', tool: 'unity_create', label: '相机', x: 40, y: 200, args: { name: 'MainCamera', primitive: 'empty', position: [0, 3, -7] } },
      { id: 'camComp', tool: 'unity_add_component', label: '加相机组件', x: 330, y: 200, args: { path: '{{cam.path}}', component: 'Camera' } },
      { id: 'look', tool: 'unity_set_transform', label: '摆角度', x: 610, y: 200, args: { path: 'MainCamera', rotation: [18, 0, 0] } },
      { id: 'shot', tool: 'unity_screenshot', label: '截图验证', x: 890, y: 130, args: { view: 'game', width: 960, height: 540 } },
    ],
    edges: [
      { from: 'cube', to: 'paint' },
      { from: 'cam', to: 'camComp' },
      { from: 'camComp', to: 'look' },
      { from: 'paint', to: 'shot' },
      { from: 'look', to: 'shot' },
    ],
  },
  '巡检当前场景': {
    name: '巡检当前场景',
    nodes: [
      { id: 'status', tool: 'unity_status', label: '编辑器状态', x: 40, y: 40, args: {} },
      { id: 'tree', tool: 'unity_hierarchy', label: '场景层级', x: 40, y: 168, args: { depth: 4, components: true } },
      { id: 'say', tool: 'core.log', label: '汇报', x: 340, y: 168, args: { message: '场景 {{tree.scene}} 共 {{tree.count}} 个根节点' } },
      { id: 'logs', tool: 'unity_console', label: '看报错', x: 340, y: 296, args: { limit: 20, level: 'error' } },
    ],
    edges: [
      { from: 'status', to: 'tree' },
      { from: 'tree', to: 'say' },
      { from: 'say', to: 'logs' },
    ],
  },
  '流程控制演示': {
    name: '流程控制演示',
    nodes: [
      { id: 'wait', tool: 'core.delay', label: '等 0.4 秒', x: 40, y: 40, args: { ms: 400 } },
      { id: 'var', tool: 'core.setvar', label: '写变量', x: 40, y: 168, args: { name: 'target', value: 'DemoCube' } },
      { id: 'check', tool: 'core.assert', label: '断言条件', x: 340, y: 168, args: { condition: '{{wait.waited}} >= 0', message: '等待失败' } },
      { id: 'mk', tool: 'unity_create', label: '创建对象', x: 340, y: 296, args: { name: 'DemoCube', primitive: 'sphere' } },
      { id: 'told', tool: 'core.log', label: '汇报', x: 640, y: 296, args: { message: '已经创建 {{mk.path}}' } },
    ],
    edges: [
      { from: 'wait', to: 'var' },
      { from: 'var', to: 'check' },
      { from: 'check', to: 'mk' },
      { from: 'mk', to: 'told' },
    ],
  },
}

function openExamples() {
  const modal = $('#modal')
  $('#modalTitle').textContent = '载入示例'
  $('#modalContent').innerHTML = `<p>示例会替换当前画布。它们默认使用当前打开的 Unity 场景。</p>
    <div class="wf-pick">${Object.keys(EXAMPLES)
      .map((k) => `<button data-ex="${esc(k)}"><span class="wf-pick-name">${esc(k)}</span></button>`)
      .join('')}</div>`
  $('#modalContent').onclick = (e) => {
    const btn = e.target.closest('button[data-ex]')
    if (!btn) return
    const ex = JSON.parse(JSON.stringify(EXAMPLES[btn.dataset.ex]))
    loadGraph(ex)
    modal.close()
    toast('已载入示例：' + btn.dataset.ex)
  }
  modal.showModal()
}

function exportWorkflow() {
  const blob = new Blob([JSON.stringify(serialize(), null, 2)], { type: 'application/json' })
  const a = document.createElement('a')
  a.href = URL.createObjectURL(blob)
  a.download = ($('#wfName').value || 'workflow') + '.json'
  a.click()
  URL.revokeObjectURL(a.href)
}

/* ---------------- layout helpers ---------------- */

function fitView() {
  if (!state.nodes.length) {
    state.view = { x: 40, y: 30, k: 1 }
    applyView()
    return
  }
  const minX = Math.min(...state.nodes.map((n) => n.x))
  const minY = Math.min(...state.nodes.map((n) => n.y))
  const maxX = Math.max(...state.nodes.map((n) => n.x + NODE_W))
  const maxY = Math.max(...state.nodes.map((n) => n.y + (n._h || 74)))
  const wrap = $('#canvasWrap')
  const pad = 56
  const k = Math.min(1.15, Math.max(0.3, Math.min((wrap.clientWidth - pad * 2) / (maxX - minX), (wrap.clientHeight - pad * 2) / (maxY - minY))))
  state.view.k = k
  state.view.x = (wrap.clientWidth - (maxX - minX) * k) / 2 - minX * k
  state.view.y = (wrap.clientHeight - (maxY - minY) * k) / 2 - minY * k
  applyView()
}

function autoLayout() {
  if (!state.nodes.length) return
  const indeg = new Map(state.nodes.map((n) => [n.id, 0]))
  for (const e of state.edges) if (indeg.has(e.to)) indeg.set(e.to, indeg.get(e.to) + 1)
  const levels = new Map()
  const queue = state.nodes.filter((n) => (indeg.get(n.id) || 0) === 0)
  queue.forEach((n) => levels.set(n.id, 0))
  let guard = 0
  while (queue.length && guard++ < 2000) {
    const n = queue.shift()
    const lvl = levels.get(n.id) || 0
    for (const e of state.edges.filter((x) => x.from === n.id)) {
      const next = nodeById(e.to)
      if (!next) continue
      levels.set(next.id, Math.max(levels.get(next.id) ?? 0, lvl + 1))
      indeg.set(next.id, (indeg.get(next.id) || 0) - 1)
      if ((indeg.get(next.id) || 0) <= 0) queue.push(next)
    }
  }
  const rows = new Map()
  for (const n of state.nodes) {
    const lvl = levels.get(n.id) ?? 0
    const count = rows.get(lvl) || 0
    rows.set(lvl, count + 1)
    n.x = 40 + lvl * 300
    n.y = 40 + count * 130
  }
  renderAll()
  fitView()
  toast('已自动排列')
}

/* ---------------- wire up ---------------- */

$('#btnRun').onclick = runWorkflow
$('#btnStop').onclick = stopWorkflow
$('#btnMcpConfig').onclick = async () => {
  try {
    const res = await fetch('/api/config')
    const data = await res.json()
    const text = JSON.stringify({ mcpServers: data.mcpServers }, null, 2)
    await navigator.clipboard.writeText(text)
    toast('已复制 mcpServers 配置，粘到客户端的 MCP 设置里')
  } catch (e) {
    toast('复制失败: ' + e.message, 'err')
  }
}
$('#btnSave').onclick = saveWorkflow
$('#btnLoad').onclick = openPicker
$('#btnExport').onclick = exportWorkflow
$('#btnExamples').onclick = openExamples
$('#btnExampleInline').onclick = () => {
  loadGraph(JSON.parse(JSON.stringify(EXAMPLES['构建一个场景'])))
  toast('已载入示例')
}
$('#btnZoomIn').onclick = () => zoomAt(window.innerWidth / 2, window.innerHeight / 2, 1.15)
$('#btnZoomOut').onclick = () => zoomAt(window.innerWidth / 2, window.innerHeight / 2, 0.87)
$('#btnFit').onclick = fitView
$('#btnAuto').onclick = autoLayout
$('#btnClear').onclick = () => {
  if (!state.nodes.length) return
  if (!confirm('清空画布上的所有节点？')) return
  state.nodes = []
  state.edges = []
  state.selectedNodeId = null
  state.selectedEdgeId = null
  renderAll()
}

window.addEventListener('beforeunload', (e) => {
  if (state.dirty && state.nodes.length) {
    e.preventDefault()
    e.returnValue = ''
  }
})

/* ---------------- boot ---------------- */

async function boot() {
  applyView()
  await loadTools()
  await pollState()
  connectEvents()
  setInterval(pollState, 9000)

  // start with the demo graph so the canvas is not empty on first visit
  if (!state.nodes.length) {
    loadGraph(JSON.parse(JSON.stringify(EXAMPLES['构建一个场景'])))
  }

  // ?autorun=1 runs the default graph once the studio settles (demo / screenshots)
  const params = new URLSearchParams(location.search)
  if (params.has('autorun')) {
    setTimeout(() => runWorkflow(), 1400)
  }
}

boot()
