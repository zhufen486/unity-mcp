// Bridge client: talks HTTP to the Unity editor bridge running inside the editor process.
import fs from 'node:fs'
import path from 'node:path'

export const DEFAULT_PORT = 17653
export const PORT_SCAN_RANGE = 48

export class BridgeError extends Error {
  constructor(message, { offline = false, toolName = null } = {}) {
    super(message)
    this.name = 'BridgeError'
    this.offline = offline
    this.toolName = toolName
  }
}

export class UnityBridge {
  constructor({ host = '127.0.0.1', port = null, projectRoot = null, timeoutMs = 120000, strict = false, token = null } = {}) {
    this.host = host
    this.port = port
    this.projectRoot = projectRoot
    this.timeoutMs = timeoutMs
    this.strict = strict
    this.token = token
    this.pinnedPort = port
    this.info = null
    this.tools = []
    this.lastSeen = 0
  }

  headers(extra = {}) {
    return this.token ? { ...extra, 'x-mcp-token': this.token } : extra
  }

  get baseUrl() {
    return this.port ? `http://${this.host}:${this.port}` : null
  }

  /** Locate a live bridge: explicit port -> project Temp file -> port scan. */
  async discover() {
    if (this.strict) {
      // pinned mode: only ever talk to the requested editor instance, so a second
      // open project never hijacks the connection.
      const p = this.port ?? this.pinnedPort
      if (!p) return null
      const data = await this.pingPort(p)
      if (!data) return null
      this.port = p
      this.info = data
      this.lastSeen = Date.now()
      return p
    }
    if (this.port && (await this.ping())) return this.port

    const candidates = []
    if (this.projectRoot) {
      const hint = path.join(this.projectRoot, 'Temp', 'UnityMcpBridge.json')
      try {
        const data = JSON.parse(fs.readFileSync(hint, 'utf8'))
        if (data?.port) candidates.push(Number(data.port))
      } catch {}
    }

    for (let i = 0; i < PORT_SCAN_RANGE; i++) {
      const p = DEFAULT_PORT + i
      if (!candidates.includes(p)) candidates.push(p)
    }

    // scan in small parallel batches
    for (let i = 0; i < candidates.length; i += 12) {
      const batch = candidates.slice(i, i + 12)
      const hits = await Promise.all(batch.map(async (p) => ({ port: p, data: await this.pingPort(p) })))
      const hit = hits.find((h) => h.data)
      if (hit) {
        this.port = hit.port
        this.info = hit.data
        this.lastSeen = Date.now()
        return hit.port
      }
    }

    this.port = null
    return null
  }

  /** Probe one specific port without touching this.port (safe under parallel scans). */
  async pingPort(port) {
    if (!port) return null
    try {
      const res = await fetch(`http://${this.host}:${port}/ping`, { signal: AbortSignal.timeout(1500), headers: this.headers() })
      if (!res.ok) return null
      const data = await res.json()
      return data?.ok ? data : null
    } catch {
      return null
    }
  }

  async ping() {
    if (!this.port) return false
    const data = await this.pingPort(this.port)
    if (!data) return false
    this.info = data
    this.lastSeen = Date.now()
    return true
  }

  async ensure() {
    if (this.port && Date.now() - this.lastSeen < 4000) return
    if (await this.ping()) return
    const found = await this.discover()
    if (!found) {
      throw new BridgeError(
        'Unity editor bridge is not reachable. Open the Unity project, then start it from Tools > Unity MCP > Bridge Window (or it auto-starts with the editor).',
        { offline: true },
      )
    }
  }

  async listTools() {
    await this.ensure()
    const res = await fetch(`${this.baseUrl}/tools`, { signal: AbortSignal.timeout(15000), headers: this.headers() })
    const data = await res.json()
    this.tools = data.tools ?? []
    return this.tools
  }

  async call(tool, args = {}) {
    await this.ensure()
    const started = Date.now()
    let res
    try {
      res = await fetch(`${this.baseUrl}/call`, {
        method: 'POST',
        headers: this.headers({ 'content-type': 'application/json' }),
        body: JSON.stringify({ tool, args }),
        signal: AbortSignal.timeout(this.timeoutMs),
      })
    } catch (e) {
      this.lastSeen = 0
      throw new BridgeError(`bridge request failed for ${tool}: ${e.message}`, { offline: true, toolName: tool })
    }

    let data
    try {
      data = await res.json()
    } catch (e) {
      throw new BridgeError(`bridge returned non-JSON for ${tool} (HTTP ${res.status})`, { toolName: tool })
    }

    this.lastSeen = Date.now()
    if (!data.ok) {
      throw new BridgeError(data.error || `tool ${tool} failed`, { toolName: tool })
    }
    return { ...data.result, _ms: data.ms ?? Date.now() - started }
  }

  status() {
    return {
      online: Boolean(this.port && Date.now() - this.lastSeen < 15000),
      port: this.port,
      host: this.host,
      info: this.info,
      toolCount: this.tools.length,
    }
  }
}
