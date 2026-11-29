// Verifies the "editor not open yet" path: a client that starts before Unity
// must still see the tool list (served from the cached schema snapshot).
import { spawn } from 'node:child_process'

const SERVER = new URL('./unity-mcp-server.mjs', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1')
const child = spawn(
  process.execPath,
  [SERVER, '--stdio', '--no-ui', '--unity-port', '1', '--strict-port'],
  { stdio: ['pipe', 'pipe', 'pipe'] },
)

let buf = ''
const pending = new Map()
child.stdout.setEncoding('utf8')
child.stdout.on('data', (c) => {
  buf += c
  let i
  while ((i = buf.indexOf('\n')) >= 0) {
    const line = buf.slice(0, i).trim()
    buf = buf.slice(i + 1)
    if (!line) continue
    try {
      const msg = JSON.parse(line)
      if (msg.id != null && pending.has(msg.id)) {
        pending.get(msg.id)(msg)
        pending.delete(msg.id)
      }
    } catch {}
  }
})
child.stderr.on('data', (d) => console.log('[server]', String(d).trim()))
console.log('[spawn]', process.execPath, [SERVER, '--stdio', '--no-ui', '--unity-port', '1', '--strict-port'].join(' '))

let seq = 0
const rpc = (method, params) =>
  new Promise((resolve, reject) => {
    const id = ++seq
    const t = setTimeout(() => reject(new Error('timeout ' + method)), 20000)
    pending.set(id, (m) => {
      clearTimeout(t)
      resolve(m)
    })
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n')
  })

const results = []
const check = (n, ok, d = '') => {
  results.push(ok)
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${n}${d ? '  -> ' + d : ''}`)
}

try {
  await rpc('initialize', { protocolVersion: '2024-11-05', capabilities: {}, clientInfo: { name: 'offline', version: '1' } })
  const list = await rpc('tools/list', {})
  const tools = list.result?.tools || []
  check('tools visible while unity is offline', tools.length >= 20, `${tools.length} tools`)
  const sample = tools.find((t) => t.name === 'unity_status')
  check('cached schema has description note', /offline/i.test(sample?.description || ''), (sample?.description || '').slice(-60))
  const hasLocal = tools.some((t) => t.name === 'unity_run_workflow')
  check('local tools still listed', hasLocal)

  const call = await rpc('tools/call', { name: 'unity_status', arguments: {} })
  check('calling a unity tool reports a clear failure', call.result?.isError === true, (call.result?.content?.[0]?.text || '').slice(0, 80))
} catch (e) {
  check('harness', false, e.message)
} finally {
  child.kill()
}
const failed = results.filter((r) => !r).length
console.log(`\n${results.length - failed}/${results.length} passed`)
process.exit(failed ? 1 : 0)
