// MCP protocol smoke test: spawns the server over stdio and speaks JSON-RPC to it.
import { spawn } from 'node:child_process'

const SERVER = new URL('./unity-mcp-server.mjs', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1')
const child = spawn('node', [SERVER, '--stdio', '--no-ui'], { stdio: ['pipe', 'pipe', 'pipe'] })

let buf = ''
const pending = new Map()
const events = []

child.stdout.setEncoding('utf8')
child.stdout.on('data', (chunk) => {
  buf += chunk
  let i
  while ((i = buf.indexOf('\n')) >= 0) {
    const line = buf.slice(0, i).trim()
    buf = buf.slice(i + 1)
    if (!line) continue
    let msg
    try {
      msg = JSON.parse(line)
    } catch {
      events.push(['bad-json', line.slice(0, 120)])
      continue
    }
    if (msg.id != null && pending.has(msg.id)) {
      pending.get(msg.id)(msg)
      pending.delete(msg.id)
    } else {
      events.push(['notification', msg])
    }
  }
})
child.stderr.setEncoding('utf8')
child.stderr.on('data', (d) => events.push(['stderr', d.trim()]))

let seq = 0
function rpc(method, params) {
  const id = ++seq
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(`timeout on ${method}`)), 30000)
    pending.set(id, (msg) => {
      clearTimeout(timer)
      resolve(msg)
    })
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n')
  })
}

const results = []
const check = (name, ok, detail = '') => {
  results.push({ name, ok, detail })
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`)
}

try {
  const init = await rpc('initialize', {
    protocolVersion: '2024-11-05',
    capabilities: {},
    clientInfo: { name: 'smoke', version: '1.0' },
  })
  check('initialize', Boolean(init.result?.protocolVersion), `protocolVersion=${init.result?.protocolVersion}`)
  check('serverInfo', init.result?.serverInfo?.name === 'unity-mcp', JSON.stringify(init.result?.serverInfo))
  check('tools capability', Boolean(init.result?.capabilities?.tools))

  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n')

  const list = await rpc('tools/list', {})
  const tools = list.result?.tools || []
  check('tools/list', tools.length >= 20, `${tools.length} tools`)
  check('schema shape', tools.every((t) => t.name && t.inputSchema?.type === 'object'), 'every tool has an object schema')

  const status = await rpc('tools/call', { name: 'unity_status', arguments: {} })
  const text = status.result?.content?.[0]?.text || ''
  check('tools/call unity_status', !status.result?.isError, text.slice(0, 90).replace(/\n/g, ' '))

  const create = await rpc('tools/call', {
    name: 'unity_create',
    arguments: { name: 'McpSmokeCube', primitive: 'cube', position: [1, 1, 1] },
  })
  check('tools/call unity_create', !create.result?.isError, (create.result?.content?.[0]?.text || '').slice(0, 80).replace(/\n/g, ' '))

  const bad = await rpc('tools/call', { name: 'unity_nope', arguments: {} })
  check('unknown tool reports isError', bad.result?.isError === true, (bad.result?.content?.[0]?.text || '').slice(0, 70))

  const res = await rpc('resources/list', {})
  check('resources/list', (res.result?.resources || []).length === 3, (res.result?.resources || []).map((r) => r.uri).join(', '))

  const hasLocal = (list.result?.tools || []).some((t) => t.name === 'unity_run_workflow')
  check('local workflow tool exposed', hasLocal, 'unity_run_workflow')

  const wfList = await rpc('tools/call', { name: 'unity_list_workflows', arguments: {} })
  check('tools/call unity_list_workflows', !wfList.result?.isError, (wfList.result?.content?.[0]?.text || '').slice(0, 80).replace(/\n/g, ' '))

  const wfRun = await rpc('tools/call', {
    name: 'unity_run_workflow',
    arguments: {
      graph: {
        name: 'mcp-inline',
        nodes: [
          { id: 'mk', tool: 'unity_create', args: { name: 'WfCube', primitive: 'cube', position: [0, 2, 0] } },
          { id: 'paint', tool: 'unity_set_material', args: { path: '{{mk.path}}', property: 'color', value: '#6ee7ff' } },
        ],
        edges: [{ from: 'mk', to: 'paint' }],
      },
    },
  })
  check('tools/call unity_run_workflow', !wfRun.result?.isError, (wfRun.result?.content?.[0]?.text || '').slice(0, 90).replace(/\n/g, ' '))
  await rpc('tools/call', { name: 'unity_delete', arguments: { path: 'WfCube' } })

  const ping = await rpc('ping', {})
  check('ping', ping.result !== undefined, JSON.stringify(ping.result))

  const missing = await rpc('nonexistent/method', {})
  check('unknown method returns error', Boolean(missing.error), missing.error?.message)

  // clean up the object we created
  await rpc('tools/call', { name: 'unity_delete', arguments: { path: 'McpSmokeCube' } })
} catch (e) {
  check('harness', false, e.message)
} finally {
  child.stdin.end()
  child.kill()
}

const failed = results.filter((r) => !r.ok)
console.log(`\n${results.length - failed.length}/${results.length} passed`)
process.exit(failed.length ? 1 : 0)
