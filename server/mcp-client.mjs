// Generic stdio MCP client: spawn any MCP server and talk JSON-RPC to it.
// Used to make third-party servers (Blender, Tripo, anything) available as
// workflow backends next to our own Unity bridge.
import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'

export class McpClientError extends Error {
  constructor(message, { offline = false, toolName = null } = {}) {
    super(message)
    this.name = 'McpClientError'
    this.offline = offline
    this.toolName = toolName
  }
}

export class McpClient {
  constructor({ name, command, args = [], env = {}, cwd = null, timeoutMs = 180000, startupTimeoutMs = 60000, imageDir = null }) {
    this.name = name
    this.command = command
    this.args = args
    this.env = env
    this.cwd = cwd
    this.timeoutMs = timeoutMs
    this.startupTimeoutMs = startupTimeoutMs
    this.imageDir = imageDir
    this.proc = null
    this.nextId = 0
    this.pending = new Map()
    this.buffer = ''
    this.tools = []
    this.info = null
    this.state = 'idle' // idle | starting | ready | failed | stopped
    this.lastError = null
  }

  get status() {
    return {
      name: this.name,
      command: this.command,
      state: this.state,
      toolCount: this.tools.length,
      info: this.info,
      error: this.lastError,
    }
  }

  async start() {
    if (this.state === 'ready') return
    if (this.state === 'starting') throw new McpClientError(`backend ${this.name} is already starting`)
    this.state = 'starting'
    this.lastError = null

    try {
      this.proc = spawn(this.command, this.args, {
        cwd: this.cwd || process.cwd(),
        env: { ...process.env, ...this.env },
        stdio: ['pipe', 'pipe', 'pipe'],
        shell: process.platform === 'win32',
      })
    } catch (e) {
      this.state = 'failed'
      this.lastError = e.message
      throw new McpClientError(`could not spawn ${this.command}: ${e.message}`, { offline: true })
    }

    this.proc.on('error', (e) => {
      this.lastError = e.message
      this.state = 'failed'
      this.rejectAll(new McpClientError(`backend ${this.name} process error: ${e.message}`, { offline: true }))
    })

    this.proc.on('exit', (code, signal) => {
      this.state = 'stopped'
      this.rejectAll(
        new McpClientError(`backend ${this.name} exited (code ${code}, signal ${signal})`, { offline: true }),
      )
    })

    this.proc.stdin.setDefaultEncoding('utf8')
    this.proc.stdout.setEncoding('utf8')
    this.proc.stdout.on('data', (chunk) => this.onData(chunk))
    this.proc.stderr.setEncoding('utf8')
    this.proc.stderr.on('data', (chunk) => {
      const line = String(chunk).trim()
      if (line) this.lastError = line.slice(0, 400)
    })

    const init = await this.request(
      'initialize',
      {
        protocolVersion: '2024-11-05',
        capabilities: {},
        clientInfo: { name: 'unity-mcp-gateway', version: '1.0.0' },
      },
      this.startupTimeoutMs,
    )

    this.info = init?.serverInfo || null
    this.notify('notifications/initialized')

    const listed = await this.request('tools/list', {}, this.startupTimeoutMs)
    this.tools = listed?.tools || []
    this.state = 'ready'
    return this.tools
  }

  onData(chunk) {
    this.buffer += chunk
    let idx
    while ((idx = this.buffer.indexOf('\n')) >= 0) {
      const line = this.buffer.slice(0, idx).trim()
      this.buffer = this.buffer.slice(idx + 1)
      if (!line) continue
      let msg
      try {
        msg = JSON.parse(line)
      } catch {
        continue
      }
      if (msg.id != null && this.pending.has(msg.id)) {
        const { resolve, reject, timer } = this.pending.get(msg.id)
        this.pending.delete(msg.id)
        clearTimeout(timer)
        if (msg.error) reject(new McpClientError(`${msg.error.message || 'backend error'} (${this.name})`))
        else resolve(msg.result)
      }
    }
  }

  request(method, params, timeoutMs = this.timeoutMs) {
    if (!this.proc || this.state === 'failed' || this.state === 'stopped') {
      return Promise.reject(new McpClientError(`backend ${this.name} is not running`, { offline: true }))
    }
    const id = ++this.nextId
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id)
        reject(new McpClientError(`backend ${this.name} timed out on ${method} (${timeoutMs}ms)`))
      }, timeoutMs)
      this.pending.set(id, { resolve, reject, timer })
      try {
        this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n')
      } catch (e) {
        clearTimeout(timer)
        this.pending.delete(id)
        reject(new McpClientError(`backend ${this.name} write failed: ${e.message}`, { offline: true }))
      }
    })
  }

  notify(method, params) {
    if (!this.proc) return
    try {
      this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', method, params }) + '\n')
    } catch {}
  }

  rejectAll(err) {
    for (const [, { reject, timer }] of this.pending) {
      clearTimeout(timer)
      reject(err)
    }
    this.pending.clear()
  }

  async callTool(name, args = {}) {
    if (this.state !== 'ready') {
      await this.start()
    }
    const result = await this.request('tools/call', { name, arguments: args || {} })
    const text = (result?.content || [])
      .filter((c) => c.type === 'text')
      .map((c) => c.text)
      .join('\n')

    if (result?.isError) {
      throw new McpClientError(text || `tool ${name} failed on ${this.name}`, { toolName: name })
    }

    let payload
    if (result?.structuredContent) payload = result.structuredContent
    else if (text) {
      try {
        payload = JSON.parse(text)
      } catch {
        payload = { ok: true, text }
      }
    } else payload = { ok: true }

    // binary content (screenshots, renders) is dropped by design in MCP text-only
    // clients; persist it so the studio and downstream nodes can use it
    const images = (result?.content || []).filter((c) => c.type === 'image' && c.data)
    if (images.length && this.imageDir) {
      try {
        fs.mkdirSync(this.imageDir, { recursive: true })
        const saved = []
        for (let i = 0; i < images.length; i++) {
          const mime = images[i].mimeType || 'image/png'
          const ext = (mime.split('/')[1] || 'png').replace(/[^a-z0-9]/gi, '')
          const file = `${this.name}-${Date.now()}-${i}.${ext}`
          fs.writeFileSync(path.join(this.imageDir, file), Buffer.from(images[i].data, 'base64'))
          saved.push(file)
        }
        if (typeof payload === 'object' && payload !== null) payload.images = saved
      } catch (e) {
        this.lastError = `could not save backend image: ${e.message}`
      }
    }

    return payload
  }

  async refreshTools() {
    if (this.state !== 'ready') await this.start()
    const listed = await this.request('tools/list', {}, this.startupTimeoutMs)
    this.tools = listed?.tools || []
    return this.tools
  }

  stop() {
    this.state = 'stopped'
    this.rejectAll(new McpClientError(`backend ${this.name} stopped`, { offline: true }))
    if (this.proc) {
      try {
        this.proc.stdin.end()
      } catch {}
      try {
        this.proc.kill()
      } catch {}
      this.proc = null
    }
  }
}
