// Verifies UTF-8 round trip through the studio API with real Chinese identifiers.
const B = 'http://127.0.0.1:17800'
const call = async (tool, args) => {
  const res = await fetch(B + '/api/call', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ tool, args }),
  })
  return res.json()
}

const created = await call('unity_create', { name: '测试方块', primitive: 'cube', position: [2, 1, 0] })
console.log('create  ->', JSON.stringify(created))

const painted = await call('unity_set_material', { path: '测试方块', property: 'color', value: '#2ee6a8' })
console.log('paint   ->', JSON.stringify(painted))

const found = await call('unity_find', { name: '测试*' })
console.log('find    ->', JSON.stringify(found.result?.objects?.map((o) => o.path)))

const hier = await call('unity_hierarchy', { depth: 1, components: false })
console.log('names   ->', JSON.stringify(hier.result?.objects?.map((o) => o.name)))

const prop = await call('unity_get_property', { path: '测试方块', component: 'Transform', property: 'localPosition' })
console.log('prop    ->', JSON.stringify(prop.result))

const del = await call('unity_delete', { path: '测试方块' })
console.log('delete  ->', JSON.stringify(del))
