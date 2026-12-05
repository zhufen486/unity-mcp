// Backend registry: our own Unity bridge plus any external MCP servers
// declared in backends.json. Tool names are namespaced as `<backend>__<tool>`.
import fs from 'node:fs'
import path from 'node:path'
import { McpClient } from './mcp-client.mjs'

export const BACKEND_COLORS = {
  blender: '#e87d0d',
  tripo: '#4a9eff',
  meshy: '#a66bff',
  unity: '#6ee7ff',
}

export class Backends {
  constructor({ log = () => {}, imageDir = null } = {}) {
    this.log = log
    this.imageDir = imageDir
    this.clients = new Map() // name -> McpClient
    this.unity = null // { listTools, call }
    this.cache = null // merged tool list cache
    this.cacheAt = 0
  }

  setUnity(bridge, loadTools) {
    this.unity = { bridge, loadTools }
  }

  /** Read backends.json and prepare clients. Backends start lazily on first use. */
  loadConfig(configPath) {
    if (!fs.existsSync(configPath)) return []
    let raw
    try {
      raw = JSON.parse(fs.readFileSync(configPath, 'utf8'))
    } catch (e) {
      this.log(`backends.json is not valid JSON: ${e.message}`)
      return []
    }
    const entries = raw.backends || {}
    const names = []
    for (const [name, cfg] of Object.entries(entries)) {
      if (cfg && cfg.enabled === false) continue
      if (!cfg || !cfg.command) continue
      const client = new McpClient({
        name,
        command: cfg.command,
        args: cfg.args || [],
        env: cfg.env || {},
        cwd: cfg.cwd || null,
        timeoutMs: cfg.timeoutMs || 180000,
        startupTimeoutMs: cfg.startupTimeoutMs || 60000,
        imageDir: this.imageDir,
      })
      this.clients.set(name, client)
      names.push(name)
    }
    this.cache = null
    return names
  }

  backendNames() {
    return [...this.clients.keys()]
  }

  /** Drop the merged tool cache (call after a backend starts, stops or is rediscovered). */
  invalidate() {
    this.cache = null
    this.cacheAt = 0
  }

  /** Ensure a backend process is up and its tool list is fresh. */
  async ensureBackend(name) {
    const client = this.clients.get(name)
    if (!client) throw new Error(`unknown backend: ${name}`)
    if (client.state !== 'ready') {
      this.log(`starting backend ${name} (${client.command} ${client.args.join(' ')})`)
      await client.start()
      this.cache = null
      this.log(`backend ${name} ready with ${client.tools.length} tools`)
    }
    return client
  }

  /** Try to start every configured backend; failures are recorded, not thrown. */
  async warmUp() {
    const results = []
    for (const [name, client] of this.clients) {
      try {
        await client.start()
        this.cache = null
        results.push({ name, ok: true, tools: client.tools.length })
      } catch (e) {
        results.push({ name, ok: false, error: e.message })
      }
    }
    return results
  }

  /**
   * Merged tool list: Unity tools keep their names, external ones get a prefix.
   * Each entry carries `backend` so the studio can group and colour them.
   */
  async tools(force = false) {
    // short TTL so a Unity editor that opens later shows up without a restart
    if (!force && this.cache && Date.now() - (this.cacheAt || 0) < 8000) return this.cache
    const out = []

    if (this.unity) {
      try {
        const unityTools = this.unity.loadTools ? await this.unity.loadTools() : await this.unity.bridge.listTools()
        for (const t of unityTools) out.push({ ...t, backend: 'unity' })
      } catch (e) {
        this.log(`unity tools unavailable: ${e.message}`)
      }
    }

    for (const [name, client] of this.clients) {
      try {
        if (client.state !== 'ready') await client.start()
        for (const t of client.tools) {
          out.push({
            name: `${name}__${t.name}`,
            rawName: t.name,
            description: t.description,
            inputSchema: t.inputSchema || { type: 'object', properties: {} },
            backend: name,
          })
        }
      } catch (e) {
        this.log(`backend ${name} tools unavailable: ${e.message}`)
      }
    }

    this.cache = out
    this.cacheAt = Date.now()
    return out
  }

  /** Route `<backend>__<tool>` to the right client; bare names go to Unity. */
  async call(fullName, args = {}) {
    const sep = fullName.indexOf('__')
    if (sep > 0) {
      const backend = fullName.slice(0, sep)
      const tool = fullName.slice(sep + 2)
      const client = this.clients.get(backend)
      if (!client) throw new Error(`unknown backend "${backend}" in tool ${fullName}. Configured: ${[...this.clients.keys()].join(', ') || '(none)'}`)
      if (client.state !== 'ready') await this.ensureBackend(backend)
      const started = Date.now()
      const result = await client.callTool(tool, args)
      return { ...(typeof result === 'object' ? result : { value: result }), _ms: Date.now() - started, _backend: backend }
    }
    if (!this.unity) throw new Error('no Unity bridge configured')
    return this.unity.bridge.call(fullName, args)
  }

  status() {
    return {
      unity: this.unity ? this.unity.bridge.status() : null,
      backends: [...this.clients.values()].map((c) => c.status),
    }
  }

  stopAll() {
    for (const c of this.clients.values()) c.stop()
  }
}
