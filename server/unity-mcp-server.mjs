#!/usr/bin/env node
// Unity MCP server: MCP over stdio for agents + an HTTP studio for humans.
// Zero dependencies on purpose: `node unity-mcp-server.mjs` just works.
import http from 'node:http'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { UnityBridge } from './bridge.mjs'
import { Backends } from './backends.mjs'
import { CATEGORIES, CORE_TOOLS, LOCAL_TOOLS, decorate, decorateCore } from './catalog.mjs'
import { WorkflowError, evaluateCondition, interpolate, runGraph, validateGraph } from './workflow.mjs'
import { startStdioMcp } from './mcp.mjs'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const PKG_ROOT = path.resolve(__dirname, '..')
const UI_DIR = path.join(PKG_ROOT, 'ui')
const WF_DIR = path.join(PKG_ROOT, 'workflows')
const SNAPSHOT_FILE = path.join(__dirname, '.tools-snapshot.json')
const BACKENDS_FILE = path.join(PKG_ROOT, 'backends.json')

/* ---------------- args ---------------- */

const argv = process.argv.slice(2)
function flag(name, fallback = null) {
  const i = argv.indexOf(name)
  if (i < 0) return fallback
  return argv[i + 1] ?? true
}
function has(name) {
  return argv.includes(name)
}

const HTTP_PORT = Number(flag('--http-port', process.env.UNITY_MCP_HTTP_PORT || 17800))
const UNITY_PORT = flag('--unity-port', process.env.UNITY_MCP_UNITY_PORT)
const STRICT_PORT = has('--strict-port')
const UNITY_HOST = flag('--host', process.env.UNITY_MCP_HOST || '127.0.0.1')
const UNITY_TOKEN = flag('--token', process.env.UNITY_MCP_TOKEN || null)
const PROJECT = flag('--project', process.env.UNITY_MCP_PROJECT || null)
const FORCE_STDIO = has('--stdio')
const NO_UI = has('--no-ui') || has('--headless')
const OPEN_BROWSER = has('--open')

/* ---------------- logging ---------------- */

function log(...args) {
  const line = `[unity-mcp] ${args.join(' ')}`
  // never write to stdout in stdio mode - it corrupts the JSON-RPC stream
  console.error(line)
}

/* ---------------- bridge ---------------- */

const bridge = new UnityBridge({
  port: UNITY_PORT ? Number(UNITY_PORT) : null,
  projectRoot: PROJECT,
  strict: STRICT_PORT,
  host: UNITY_HOST,
  token: UNITY_TOKEN,
})

/* ---------------- backend gateway ---------------- */
// Unity is the built-in backend; anything in backends.json (Blender, Tripo, ...)
// joins the same workflow engine and the same MCP tool list.
const backends = new Backends({ log, imageDir: path.join(PKG_ROOT, '.gateway-images') })
backends.setUnity(bridge, loadUnityTools)
backends.loadConfig(BACKENDS_FILE)

/* ---------------- tool schema cache ---------------- */
// A client (DSH, Claude Desktop) may start before the Unity editor is open. Keep the last
// known schemas on disk so tools stay visible, and refresh whenever the bridge answers.

function readToolSnapshot() {
  try {
    const data = JSON.parse(fs.readFileSync(SNAPSHOT_FILE, 'utf8'))
    return Array.isArray(data.tools) ? data.tools : []
  } catch {
    return []
  }
}

function writeToolSnapshot(tools) {
  try {
    fs.writeFileSync(SNAPSHOT_FILE, JSON.stringify({ savedAt: new Date().toISOString(), tools }, null, 2), 'utf8')
  } catch (e) {
    log('could not write tool snapshot: ' + e.message)
  }
}

async function loadUnityTools() {
  const tools = await bridge.listTools()
  if (tools.length) writeToolSnapshot(tools)
  return tools
}

/** Unity tools + every external backend, with backend tags. */
async function loadAllTools() {
  const tools = await backends.tools()
  const unityOnly = tools.filter((t) => !t.backend || t.backend === 'unity')
  if (unityOnly.length) writeToolSnapshot(unityOnly)
  return tools
}

/* ---------------- SSE hub ---------------- */

const sseClients = new Set()

function broadcast(event) {
  const payload = `data: ${JSON.stringify(event)}\n\n`
  for (const res of sseClients) {
    try {
      res.write(payload)
    } catch {
      sseClients.delete(res)
    }
  }
}

/* ---------------- tool execution ---------------- */

function toolDefs() {
  return [...CORE_TOOLS.map(decorateCore)]
}

async function callTool(name, args, ctx = {}) {
  if (name === 'core.delay') {
    const ms = Math.min(Number(args?.ms) || 0, 60000)
    await new Promise((r) => setTimeout(r, ms))
    return { waited: ms }
  }
  if (name === 'core.log') {
    const message = String(args?.message ?? '')
    broadcast({ type: 'log', level: 'info', message })
    return { message }
  }
  if (name === 'core.setvar') {
    const key = String(args?.name ?? '')
    if (ctx.vars) ctx.vars[key] = args?.value
    return { name: key, value: args?.value }
  }
  if (name === 'core.assert') {
    const ok = evaluateCondition(args?.condition, {})
    if (!ok) throw new WorkflowError(args?.message || `断言失败: ${args?.condition}`)
    return { ok: true }
  }
  // everything else (unity_* and <backend>__*) goes through the gateway
  return backends.call(name, args || {})
}

/* ---------------- local MCP tools (DAG engine) ---------------- */

async function callLocalTool(name, args) {
  if (name === 'unity_list_workflows') {
    return { count: listWorkflows().length, workflows: listWorkflows() }
  }
  if (name === 'unity_run_workflow') {
    let graph = args?.graph
    if (!graph && args?.file) {
      const full = path.join(WF_DIR, safeWfName(args.file))
      if (!fs.existsSync(full)) {
        throw new Error(`workflow not found: ${args.file}. Available: ${listWorkflows().map((w) => w.file).join(', ') || '(none)'}`)
      }
      graph = JSON.parse(fs.readFileSync(full, 'utf8'))
    }
    if (!graph) throw new Error('provide either "file" or "graph"')
    const result = await runGraphRequested(graph)
    if (!result.ok) {
      const first = result.errors?.[0]
      throw new Error(
        `workflow failed at ${first?.id ?? 'a node'} (${first?.tool ?? '?'}): ${first?.error ?? 'unknown'}` +
          (result.executed ? ` — ${result.executed} node(s) succeeded first` : ''),
      )
    }
    return result
  }
  throw new Error('unknown local tool: ' + name)
}

/* ---------------- run control ---------------- */

let currentRun = null

async function runGraphRequested(graph) {
  const issues = validateGraph(graph)
  if (issues.length) throw new WorkflowError(issues.join('；'))

  if (currentRun) {
    currentRun.abort()
    broadcast({ type: 'log', level: 'warning', message: '上一个运行被新的运行中断' })
  }
  const controller = new AbortController()
  currentRun = controller

  try {
    return await runGraph(graph, {
      signal: controller.signal,
      emit: (e) => broadcast(e),
      callTool: (name, args, ctx) => callTool(name, args, ctx),
    })
  } finally {
    if (currentRun === controller) currentRun = null
  }
}

/* ---------------- http helpers ---------------- */

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.ico': 'image/x-icon',
  '.woff2': 'font/woff2',
}

function sendJson(res, status, data) {
  const body = JSON.stringify(data)
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': Buffer.byteLength(body),
    'cache-control': 'no-store',
  })
  res.end(body)
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = []
    let size = 0
    req.on('data', (c) => {
      size += c.length
      if (size > 8 * 1024 * 1024) {
        reject(new Error('payload too large'))
        req.destroy()
        return
      }
      chunks.push(c)
    })
    req.on('end', () => {
      const text = Buffer.concat(chunks).toString('utf8')
      if (!text) return resolve({})
      try {
        resolve(JSON.parse(text))
      } catch (e) {
        reject(new Error('invalid JSON body: ' + e.message))
      }
    })
    req.on('error', reject)
  })
}

function shotsDir() {
  if (bridge.info?.shotDir) return bridge.info.shotDir
  const project = bridge.info?.project || PROJECT
  if (!project) return null
  return path.join(project, 'Library', 'UnityMcpShots')
}

/* ---------------- workflows on disk ---------------- */

function ensureWfDir() {
  if (!fs.existsSync(WF_DIR)) fs.mkdirSync(WF_DIR, { recursive: true })
}

function safeWfName(name) {
  const base = path.basename(String(name || '')).replace(/[^\w\u4e00-\u9fa5. -]/g, '').trim()
  if (!base) throw new Error('invalid workflow name')
  return base.endsWith('.json') ? base : base + '.json'
}

function listWorkflows() {
  ensureWfDir()
  return fs
    .readdirSync(WF_DIR)
    .filter((f) => f.endsWith('.json'))
    .map((f) => {
      const full = path.join(WF_DIR, f)
      const stat = fs.statSync(full)
      let nodeCount = 0
      let name = f.replace(/\.json$/, '')
      try {
        const data = JSON.parse(fs.readFileSync(full, 'utf8'))
        nodeCount = data.nodes?.length || 0
        name = data.name || name
      } catch {}
      return { file: f, name, nodeCount, updatedAt: stat.mtimeMs }
    })
    .sort((a, b) => b.updatedAt - a.updatedAt)
}

/* ---------------- server ---------------- */

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, `http://127.0.0.1:${HTTP_PORT}`)
  const route = url.pathname

  try {
    if (route === '/api/events') {
      res.writeHead(200, {
        'content-type': 'text/event-stream',
        'cache-control': 'no-cache',
        connection: 'keep-alive',
        'x-accel-buffering': 'no',
      })
      res.write(`data: ${JSON.stringify({ type: 'hello', bridge: bridge.status() })}\n\n`)
      sseClients.add(res)
      const ping = setInterval(() => {
        try {
          res.write(': ping\n\n')
        } catch {}
      }, 20000)
      req.on('close', () => {
        clearInterval(ping)
        sseClients.delete(res)
      })
      return
    }

    if (route === '/api/state') {
      let workflows = []
      try {
        workflows = listWorkflows()
      } catch {}
      const online = await bridge.ping()
      if (online && !bridge.tools.length) {
        try {
          await bridge.listTools()
        } catch {}
      }
      return sendJson(res, 200, {
        ok: true,
        bridge: bridge.status(),
        online,
        backends: backends.status(),
        categories: CATEGORIES,
        workflows,
        httpPort: HTTP_PORT,
        mcpCommand: { command: 'node', args: [path.join(__dirname, 'unity-mcp-server.mjs'), '--stdio'] },
      })
    }

    if (route === '/api/tools') {
      try {
        const all = await backends.tools()
        return sendJson(res, 200, { ok: true, tools: [...all.map(decorate), ...toolDefs()] })
      } catch (e) {
        return sendJson(res, 200, { ok: false, error: e.message, tools: toolDefs(), offline: true })
      }
    }

    if (route === '/api/backends/start' && req.method === 'POST') {
      const body = await readBody(req)
      const name = body?.name
      try {
        if (name) await backends.ensureBackend(name)
        else await backends.warmUp()
        return sendJson(res, 200, { ok: true, backends: backends.status() })
      } catch (e) {
        return sendJson(res, 200, { ok: false, error: e.message, backends: backends.status() })
      }
    }

    if (route === '/api/call' && req.method === 'POST') {
      const body = await readBody(req)
      if (!body?.tool) return sendJson(res, 400, { ok: false, error: 'missing tool' })
      try {
        const result = await callTool(body.tool, body.args || {}, {})
        return sendJson(res, 200, { ok: true, tool: body.tool, result })
      } catch (e) {
        return sendJson(res, 200, { ok: false, tool: body.tool, error: e.message })
      }
    }

    if (route === '/api/run' && req.method === 'POST') {
      const body = await readBody(req)
      try {
        const result = await runGraphRequested(body.graph || body)
        return sendJson(res, 200, { ok: true, ...result })
      } catch (e) {
        return sendJson(res, 200, { ok: false, error: e.message })
      }
    }

    if (route === '/api/stop' && req.method === 'POST') {
      if (currentRun) currentRun.abort()
      return sendJson(res, 200, { ok: true, stopped: Boolean(currentRun) })
    }

    if (route === '/api/discover' && req.method === 'POST') {
      const port = await bridge.discover()
      if (port) {
        bridge.tools = []
        try {
          await bridge.listTools()
        } catch {}
      }
      backends.invalidate()
      return sendJson(res, 200, { ok: Boolean(port), bridge: bridge.status(), backends: backends.status() })
    }

    if (route === '/api/workflows') {
      if (req.method === 'GET') {
        const file = url.searchParams.get('file')
        if (!file) return sendJson(res, 200, { ok: true, workflows: listWorkflows() })
        const full = path.join(WF_DIR, safeWfName(file))
        if (!fs.existsSync(full)) return sendJson(res, 404, { ok: false, error: 'workflow not found' })
        return sendJson(res, 200, { ok: true, graph: JSON.parse(fs.readFileSync(full, 'utf8')), file: path.basename(full) })
      }
      if (req.method === 'POST' || req.method === 'PUT') {
        const body = await readBody(req)
        const file = safeWfName(body.file || body.name || 'workflow')
        ensureWfDir()
        const full = path.join(WF_DIR, file)
        const graph = body.graph || body
        graph.name = graph.name || file.replace(/\.json$/, '')
        fs.writeFileSync(full, JSON.stringify(graph, null, 2), 'utf8')
        return sendJson(res, 200, { ok: true, file, name: graph.name })
      }
      if (req.method === 'DELETE') {
        const file = safeWfName(url.searchParams.get('file'))
        const full = path.join(WF_DIR, file)
        if (fs.existsSync(full)) fs.unlinkSync(full)
        return sendJson(res, 200, { ok: true })
      }
    }

    if (route === '/api/image') {
      const name = url.searchParams.get('name')
      if (!name) return sendJson(res, 400, { ok: false, error: 'missing name' })
      const dir = path.join(PKG_ROOT, '.gateway-images')
      const full = path.join(dir, path.basename(name))
      if (!full.startsWith(dir) || !fs.existsSync(full)) return sendJson(res, 404, { ok: false, error: 'not found' })
      const data = fs.readFileSync(full)
      res.writeHead(200, { 'content-type': 'image/png', 'content-length': data.length, 'cache-control': 'no-store' })
      return res.end(data)
    }

    if (route === '/api/shot') {
      const p = url.searchParams.get('path')
      if (!p) return sendJson(res, 400, { ok: false, error: 'missing path' })
      const resolved = path.resolve(p)
      const dir = shotsDir()
      const allowed = dir && resolved.startsWith(path.resolve(dir))
      if (!allowed || !fs.existsSync(resolved)) {
        return sendJson(res, 404, { ok: false, error: 'screenshot not found' })
      }
      const data = fs.readFileSync(resolved)
      res.writeHead(200, { 'content-type': 'image/png', 'content-length': data.length, 'cache-control': 'no-store' })
      return res.end(data)
    }

    if (route === '/api/config') {
      return sendJson(res, 200, {
        ok: true,
        mcpServers: {
          unity: { command: 'node', args: [path.join(__dirname, 'unity-mcp-server.mjs'), '--stdio'] },
        },
        note: '把这个片段放进客户端的 mcpServers 配置；服务器会自动发现编辑器端口。',
      })
    }

    // static studio files
    const rel = route === '/' ? 'index.html' : route.replace(/^\/+/, '')
    const file = path.join(UI_DIR, rel)
    if (!file.startsWith(UI_DIR) || !fs.existsSync(file) || fs.statSync(file).isDirectory()) {
      if (route.startsWith('/api/')) return sendJson(res, 404, { ok: false, error: 'no route ' + route })
      res.writeHead(404, { 'content-type': 'text/plain; charset=utf-8' })
      return res.end('not found')
    }
    const ext = path.extname(file).toLowerCase()
    const body = fs.readFileSync(file)
    res.writeHead(200, { 'content-type': MIME[ext] || 'application/octet-stream', 'cache-control': 'no-cache' })
    return res.end(body)
  } catch (e) {
    log('request failed:', e.message)
    if (!res.headersSent) sendJson(res, 500, { ok: false, error: e.message })
    else res.end()
  }
})

/* ---------------- boot ---------------- */

async function main() {
  ensureWfDir()

  const found = await bridge.discover()
  if (found) {
    log(`unity bridge found on port ${found}`)
    try {
      const tools = await loadUnityTools()
      log(`${tools.length} unity tools available`)
    } catch (e) {
      log('tool listing failed:', e.message)
    }
  } else {
    const cached = readToolSnapshot().length
    log(
      cached
        ? `no unity bridge yet - serving ${cached} cached tool schemas until the editor opens`
        : 'no unity bridge yet - start the Unity editor, the studio will reconnect automatically',
    )
  }

  const ext = backends.backendNames()
  if (ext.length) {
    log(`external backends configured: ${ext.join(', ')}`)
    backends
      .warmUp()
      .then((results) => {
        for (const r of results) {
          if (r.ok) log(`backend ${r.name} ready (${r.tools} tools)`)
          else log(`backend ${r.name} unavailable: ${r.error}`)
        }
      })
      .catch(() => {})
  }

  if (!NO_UI) {
    process.env.UNITY_MCP_STUDIO = '1'
    let uiPort = HTTP_PORT
    let portAttempts = 0

    const bind = (p) => {
      server.listen(p, '127.0.0.1', () => {
        uiPort = p
        log(`workflow studio: http://127.0.0.1:${p}`)
        if (OPEN_BROWSER) {
          import('node:child_process').then(({ exec }) => {
            const cmd = process.platform === 'win32' ? `start "" "http://127.0.0.1:${p}"` : `open "http://127.0.0.1:${p}"`
            exec(cmd)
          })
        }
      })
    }

    server.on('error', (e) => {
      if (e.code === 'EADDRINUSE') {
        if (portAttempts++ < 10) {
          const next = HTTP_PORT + portAttempts
          log(`port ${HTTP_PORT + portAttempts - 1} is busy, trying ${next}`)
          try {
            server.close()
          } catch {}
          bind(next)
          return
        }
        log('no free port for the studio; continuing without the web UI (MCP works normally)')
        delete process.env.UNITY_MCP_STUDIO
        return
      }
      log('studio http error: ' + e.message)
    })

    bind(HTTP_PORT)
  }

  const useStdio = FORCE_STDIO || !process.stdin.isTTY
  if (useStdio) {
    startStdioMcp({
      bridge,
      log,
      localTools: LOCAL_TOOLS,
      callLocal: callLocalTool,
      callToolImpl: (n, a) => backends.call(n, a),
      loadTools: loadAllTools,
      fallbackTools: readToolSnapshot,
    })
  } else {
    log('stdin is a terminal, so MCP stdio transport is idle. Start with --stdio when a client spawns the server.')
  }

  // keep the bridge warm so /api/state stays honest
  setInterval(() => {
    bridge.ping().then((ok) => {
      if (!ok && bridge.tools.length) {
        broadcast({ type: 'bridge', online: false })
      }
    }).catch(() => {})
  }, 10000).unref?.()
}

main().catch((e) => {
  log('fatal:', e.stack || e.message)
  process.exit(1)
})

for (const sig of ['SIGINT', 'SIGTERM']) {
  process.on(sig, () => {
    try {
      backends.stopAll()
    } catch {}
    process.exit(0)
  })
}
