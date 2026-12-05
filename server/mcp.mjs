// Minimal MCP server over stdio (newline-delimited JSON-RPC 2.0). No dependencies.
import { decorate } from './catalog.mjs'

const SUPPORTED_VERSIONS = ['2025-06-18', '2025-03-26', '2024-11-05', '2024-10-07']
const SERVER_INFO = { name: 'unity-mcp', version: '1.1.0' }

export function createMcpHandlers({
  bridge,
  log = () => {},
  localTools = [],
  callLocal = null,
  loadTools = null,
  fallbackTools = null,
  callToolImpl = null,
}) {
  let toolsCache = null
  let toolsCacheAt = 0
  let servedFromCache = false

  async function tools() {
    // 30s TTL: long enough to avoid hammering backends, short enough that an
    // editor opened after startup shows up without restarting the client
    if (toolsCache && Date.now() - toolsCacheAt < 30000) return toolsCache
    let list = []
    try {
      const raw = loadTools ? await loadTools() : await bridge.listTools()
      list = raw.map(decorate)
      servedFromCache = false
    } catch (e) {
      // Unity closed or still warming up: keep the tools visible from the last known schema
      // so a client that started before the editor still sees them.
      const cached = fallbackTools ? fallbackTools() : []
      if (!cached.length) throw e
      list = cached.map(decorate)
      servedFromCache = true
      log(`bridge unavailable (${e.message}); serving ${cached.length} cached tool schemas`)
    }
    toolsCache = [...list, ...localTools]
    toolsCacheAt = Date.now()
    return toolsCache
  }

  async function resources() {
    return [
      { uri: 'unity://status', name: 'Unity editor status', mimeType: 'application/json' },
      { uri: 'unity://hierarchy', name: 'Active scene hierarchy', mimeType: 'application/json' },
      { uri: 'unity://console', name: 'Recent editor console', mimeType: 'application/json' },
    ]
  }

  async function readResource(uri) {
    if (uri === 'unity://hierarchy') return bridge.call('unity_hierarchy', { depth: 4 })
    if (uri === 'unity://console') return bridge.call('unity_console', { limit: 50 })
    return bridge.call('unity_status', {})
  }

  const localNames = new Set(localTools.map((t) => t.name))

  async function callTool(name, args) {
    if (localNames.has(name)) {
      if (!callLocal) throw new Error(`local tool not wired: ${name}`)
      return callLocal(name, args || {})
    }
    if (name.startsWith('core.')) {
      throw new Error(`core.* nodes only run inside a workflow, not as MCP tools: ${name}`)
    }
    // unity tools and `<backend>__tool` names all route through the gateway
    if (callToolImpl) return callToolImpl(name, args || {})
    return bridge.call(name, args || {})
  }

  return {
    async initialize(params) {
      const requested = params?.protocolVersion
      const protocolVersion = SUPPORTED_VERSIONS.includes(requested) ? requested : SUPPORTED_VERSIONS[0]
      return {
        protocolVersion,
        capabilities: {
          tools: { listChanged: false },
          resources: { listChanged: false, subscribe: false },
        },
        serverInfo: SERVER_INFO,
        instructions:
          'Unity editor control tools (namespaced mcp__unity__unity_*). Start with unity_status to confirm the bridge is alive. ' +
          'Object paths look like "Parent/Child". Build scenes with unity_create + unity_add_component + unity_set_property / unity_set_material, ' +
          'then unity_screenshot to see the result. For multi-step jobs, unity_run_workflow executes a saved node graph in one call.',
      }
    },

    async 'tools/list'() {
      if (!toolsCache) toolsCache = await tools()
      return {
        tools: toolsCache.map((t) => ({
          name: t.name,
          description: t.description + (servedFromCache ? ' (Unity editor offline right now: schemas are cached; calls will fail until it reconnects)' : ''),
          inputSchema: t.inputSchema || { type: 'object', properties: {} },
        })),
      }
    },

    async 'tools/call'(params) {
      const name = params?.name
      const args = params?.arguments || {}
      if (!name) throw new Error('missing tool name')
      try {
        const result = await callTool(name, args)
        return {
          content: [{ type: 'text', text: JSON.stringify(result, null, 2) }],
          structuredContent: result,
          isError: false,
        }
      } catch (e) {
        return {
          content: [{ type: 'text', text: `tool ${name} failed: ${e.message}` }],
          isError: true,
        }
      }
    },

    async 'resources/list'() {
      return { resources: await resources() }
    },

    async 'resources/read'(params) {
      const uri = params?.uri
      try {
        const data = await readResource(uri)
        return {
          contents: [{ uri, mimeType: 'application/json', text: JSON.stringify(data, null, 2) }],
        }
      } catch (e) {
        return { contents: [{ uri, mimeType: 'application/json', text: JSON.stringify({ error: e.message }) }] }
      }
    },

    async ping() {
      return {}
    },
  }
}

export function startStdioMcp(options) {
  const handlers = createMcpHandlers(options)
  const log = options.log || (() => {})
  let buffer = ''

  const write = (msg) => {
    try {
      process.stdout.write(JSON.stringify(msg) + '\n')
    } catch (e) {
      log('stdio write failed: ' + e.message)
    }
  }

  const reply = (id, result, error) => {
    if (id === undefined || id === null) return
    if (error) write({ jsonrpc: '2.0', id, error: { code: -32000, message: error.message || String(error) } })
    else write({ jsonrpc: '2.0', id, result })
  }

  async function dispatch(msg) {
    if (!msg || typeof msg !== 'object') return
    if (msg.id === undefined && msg.method) return // notification
    const { id, method, params } = msg
    const fn = handlers[method]
    if (!fn) {
      if (method && method.startsWith('notifications/')) return
      reply(id, null, new Error(`method not found: ${method}`))
      return
    }
    try {
      reply(id, await fn(params))
    } catch (e) {
      log(`mcp ${method} failed: ${e.message}`)
      reply(id, null, e)
    }
  }

  process.stdin.setEncoding('utf8')
  process.stdin.on('data', (chunk) => {
    buffer += chunk
    let idx
    while ((idx = buffer.indexOf('\n')) >= 0) {
      const line = buffer.slice(0, idx).trim()
      buffer = buffer.slice(idx + 1)
      if (!line) continue
      let msg
      try {
        msg = JSON.parse(line)
      } catch {
        continue
      }
      if (Array.isArray(msg)) for (const m of msg) void dispatch(m)
      else void dispatch(msg)
    }
  })

  process.stdin.on('end', () => {
    if (!process.env.UNITY_MCP_STUDIO) process.exit(0)
  })

  log('stdio MCP transport ready')
  return { stop: () => process.stdin.pause() }
}
