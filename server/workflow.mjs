// Workflow engine: topological execution of a node graph, with {{placeholder}} data passing.
// No eval(): conditions are parsed by hand so a saved graph can never run arbitrary JS.

export class WorkflowError extends Error {}

let runSeq = 0

export function newRunId() {
  runSeq += 1
  return `run-${Date.now().toString(36)}-${runSeq}`
}

/* ---------------- interpolation ---------------- */

function resolvePath(expr, ctx) {
  const parts = expr.trim().split('.')
  let cur = ctx
  for (const raw of parts) {
    if (cur == null) return undefined
    if (/^\d+$/.test(raw)) {
      cur = cur[Number(raw)]
      continue
    }
    // tolerate "node:abc" style ids too
    const key = raw.replace(/^\[|\]$/g, '')
    if (Object.prototype.hasOwnProperty.call(cur, key)) cur = cur[key]
    else if (Object.prototype.hasOwnProperty.call(cur, raw)) cur = cur[raw]
    else return undefined
  }
  return cur
}

export function interpolate(value, ctx) {
  if (typeof value === 'string') {
    const whole = value.match(/^\s*\{\{([\s\S]+?)\}\}\s*$/)
    if (whole) {
      const v = resolvePath(whole[1], ctx)
      return v === undefined ? null : v
    }
    return value.replace(/\{\{([\s\S]+?)\}\}/g, (_, expr) => {
      const v = resolvePath(expr, ctx)
      if (v === undefined || v === null) return ''
      if (typeof v === 'object') return JSON.stringify(v)
      return String(v)
    })
  }
  if (Array.isArray(value)) return value.map((v) => interpolate(v, ctx))
  if (value && typeof value === 'object') {
    const out = {}
    for (const k of Object.keys(value)) out[k] = interpolate(value[k], ctx)
    return out
  }
  return value
}

/* ---------------- conditions ---------------- */

const CMP = /^\s*(.+?)\s*(===|!==|==|!=|>=|<=|>|<)\s*(.+?)\s*$/

function toComparable(v) {
  if (typeof v === 'string') {
    const s = v.trim()
    if (s === 'true') return true
    if (s === 'false') return false
    if (s === 'null') return null
    if (s === 'undefined') return undefined
    if (s !== '' && !Number.isNaN(Number(s))) return Number(s)
    return s
  }
  return v
}

export function evaluateCondition(expr, ctx) {
  if (expr == null) return true
  const text = typeof expr === 'string' ? expr.trim() : expr
  if (text === '' || text === true) return true
  if (text === false) return false

  const resolved = typeof text === 'string' ? interpolate(text, ctx) : text
  if (typeof resolved !== 'string') return Boolean(resolved)

  const m = resolved.match(CMP)
  if (m) {
    const left = toComparable(m[1])
    const right = toComparable(m[3])
    switch (m[2]) {
      case '===':
      case '==':
        return String(left) === String(right) || left === right
      case '!==':
      case '!=':
        return !(String(left) === String(right) || left === right)
      case '>':
        return Number(left) > Number(right)
      case '<':
        return Number(left) < Number(right)
      case '>=':
        return Number(left) >= Number(right)
      case '<=':
        return Number(left) <= Number(right)
    }
  }

  const t = resolved.trim().toLowerCase()
  if (['false', '0', 'no', 'off', '', 'null', 'undefined'].includes(t)) return false
  return true
}

/* ---------------- graph plumbing ---------------- */

export function topoOrder(nodes, edges) {
  const ids = new Map(nodes.map((n) => [n.id, n]))
  const indeg = new Map(nodes.map((n) => [n.id, 0]))
  const adj = new Map(nodes.map((n) => [n.id, []]))

  for (const e of edges) {
    if (!ids.has(e.from) || !ids.has(e.to)) continue
    adj.get(e.from).push(e.to)
    indeg.set(e.to, (indeg.get(e.to) || 0) + 1)
  }

  const queue = nodes.filter((n) => (indeg.get(n.id) || 0) === 0).map((n) => n.id)
  const order = []
  while (queue.length) {
    const id = queue.shift()
    order.push(id)
    for (const next of adj.get(id) || []) {
      indeg.set(next, indeg.get(next) - 1)
      if (indeg.get(next) === 0) queue.push(next)
    }
  }

  if (order.length !== nodes.length) {
    const stuck = nodes.filter((n) => !order.includes(n.id)).map((n) => n.label || n.tool)
    throw new WorkflowError(`图里有环，无法执行。卡住的节点: ${stuck.join(', ')}`)
  }
  return order
}

function parentsOf(id, edges) {
  return edges.filter((e) => e.to === id).map((e) => e.from)
}

/* ---------------- runner ---------------- */

/**
 * Execute a graph.
 * @param {object} graph {name, nodes:[{id,tool,args,label,when,disabled}], edges:[{from,to}], vars}
 * @param {object} opts  {callTool(tool,args), emit(event), signal}
 */
export async function runGraph(graph, opts) {
  const nodes = Array.isArray(graph?.nodes) ? graph.nodes : []
  const edges = Array.isArray(graph?.edges) ? graph.edges : []
  if (!nodes.length) throw new WorkflowError('画布是空的，先从左边的工具库拖一个节点进来。')

  const runId = newRunId()
  const startedAt = Date.now()
  const emit = opts.emit || (() => {})
  const callTool = opts.callTool
  const outputs = Object.create(null)
  const vars = { ...(graph.vars || {}) }
  const state = new Map(nodes.map((n) => [n.id, 'pending']))
  const byId = new Map(nodes.map((n) => [n.id, n]))

  const order = topoOrder(nodes, edges)
  emit({ type: 'run-start', runId, name: graph.name || '未命名工作流', nodeCount: nodes.length })

  let failed = 0
  let skipped = 0
  let executed = 0
  const errors = []

  for (const id of order) {
    if (opts.signal?.aborted) {
      emit({ type: 'log', level: 'warning', message: '运行已取消' })
      break
    }
    const node = byId.get(id)
    const parents = parentsOf(id, edges)

    if (node.disabled) {
      state.set(id, 'skipped')
      skipped++
      emit({ type: 'node-end', id, status: 'skipped', reason: '节点已禁用', ms: 0 })
      continue
    }

    // upstream merged context; node outputs are also exposed at the top level so
    // {{cube.path}} and {{node.cube.path}} both resolve.
    const upstream = {}
    for (const p of parents) {
      if (outputs[p] && typeof outputs[p] === 'object') Object.assign(upstream, outputs[p])
    }
    const ctx = Object.assign(Object.create(null), outputs, {
      node: outputs,
      prev: upstream,
      input: upstream,
      vars,
      run: { id: runId, index: order.indexOf(id) },
    })

    let whenOk = true
    try {
      whenOk = evaluateCondition(node.when, ctx)
    } catch {
      whenOk = true
    }
    if (!whenOk) {
      state.set(id, 'skipped')
      skipped++
      emit({ type: 'node-end', id, status: 'skipped', reason: '条件不成立: ' + node.when, ms: 0 })
      continue
    }

    const label = node.label || node.tool
    emit({ type: 'node-start', id, tool: node.tool, label })

    const t0 = Date.now()
    try {
      const args = interpolate(node.args || {}, ctx)
      const output = await callTool(node.tool, args, { node, runId, vars, outputs })
      if (output && output.ok === false && output.error) throw new Error(output.error)
      const ms = Date.now() - t0
      outputs[id] = output
      state.set(id, 'success')
      executed++
      emit({ type: 'node-end', id, status: 'success', ms, output: trim(output), label })
    } catch (e) {
      const ms = Date.now() - t0
      state.set(id, 'error')
      failed++
      errors.push({ id, tool: node.tool, label, error: e?.message || String(e) })
      emit({
        type: 'node-end',
        id,
        status: 'error',
        ms,
        error: e?.message || String(e),
        label,
      })
      if (!node.continueOnError) {
        emit({ type: 'log', level: 'error', message: `节点「${label}」失败，运行中止` })
        break
      }
    }
  }

  const ms = Date.now() - startedAt
  const ok = failed === 0
  emit({ type: 'run-end', runId, ok, ms, executed, failed, skipped, errors, outputs: summarize(outputs) })
  return { runId, ok, ms, executed, failed, skipped, errors, outputs }
}

function trim(value, limit = 12000) {
  try {
    const text = JSON.stringify(value)
    if (text.length <= limit) return value
    return { _truncated: true, _chars: text.length, preview: text.slice(0, limit) }
  } catch {
    return String(value)
  }
}

function summarize(outputs) {
  const out = {}
  for (const k of Object.keys(outputs)) out[k] = trim(outputs[k], 2000)
  return out
}

/* ---------------- validation ---------------- */

export function validateGraph(graph) {
  const issues = []
  if (!graph || typeof graph !== 'object') issues.push('工作流数据为空')
  const nodes = graph?.nodes || []
  if (!nodes.length) issues.push('没有节点')
  const ids = new Set()
  for (const n of nodes) {
    if (!n.id) issues.push('存在没有 id 的节点')
    if (ids.has(n.id)) issues.push(`节点 id 重复: ${n.id}`)
    ids.add(n.id)
    if (!n.tool) issues.push(`节点 ${n.id} 缺少 tool`)
  }
  for (const e of graph?.edges || []) {
    if (!ids.has(e.from) || !ids.has(e.to)) issues.push(`连线指向不存在的节点: ${e.from} -> ${e.to}`)
  }
  return issues
}
