#!/usr/bin/env node
// Generates asset-pipeline.json. Kept as source so the embedded Blender/Python and
// Unity/C# snippets stay readable — regenerating rewrites the workflow file.
//
//   node workflows/build-pipeline.mjs
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))

/** Blender: normalise the imported model so Unity gets something predictable. */
const prepareCode = `import bpy
obj = bpy.context.object
bpy.ops.object.select_all(action='DESELECT')
obj.select_set(True)
bpy.context.view_layer.objects.active = obj
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
obj.location = (0, 0, 0)
faces = len(obj.data.polygons)
print('incoming faces:', faces, 'dimensions:', tuple(round(v, 2) for v in obj.dimensions))
if faces > 20000:
    m = obj.modifiers.new('McpDecimate', 'DECIMATE')
    m.ratio = 0.35
    bpy.ops.object.modifier_apply(modifier=m.name)
    print('decimated to', len(obj.data.polygons), 'faces')
bpy.ops.object.origin_set(type='ORIGIN_GEOMETRY', center='BOUNDS')
print('ready:', obj.name, tuple(round(v, 3) for v in obj.dimensions))
`

/** Blender: export the selected object as FBX straight into the Unity project. */
const exportCode = `import bpy, os
target = r'{{vars.unityModelsDir}}/{{vars.assetName}}.fbx'
os.makedirs(os.path.dirname(target), exist_ok=True)
obj = bpy.context.object
bpy.ops.object.select_all(action='DESELECT')
obj.select_set(True)
bpy.context.view_layer.objects.active = obj
bpy.ops.export_scene.fbx(
    filepath=target,
    use_selection=True,
    apply_unit_scale=True,
    apply_scale_options='FBX_SCALE_ALL',
    bake_space_transform=True,
    object_apply_transform=True,
    path_mode='COPY',
    embed_textures=True,
)
print('exported', target, os.path.getsize(target), 'bytes')
`

/** Unity: import the FBX, fix its material import, drop one instance in the scene. */
const unityImportCode = `var assetPath = "Assets/Models/{{vars.assetName}}.fbx";
AssetDatabase.Refresh();

var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
if (importer != null)
{
    // Unity 6 removed ModelImporter.importMaterials; materialImportMode replaces it
    importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
    importer.globalScale = 1f;
    importer.SaveAndReimport();
}

var asset = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
if (asset == null) return "import failed, asset missing: " + assetPath;

var existing = GameObject.Find("{{vars.assetName}}");
if (existing != null) Object.DestroyImmediate(existing);

var inst = (GameObject)PrefabUtility.InstantiatePrefab(asset);
inst.name = "{{vars.assetName}}";
inst.transform.position = new Vector3(0f, 0f, 0f);
UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(inst.scene);
return "instantiated " + inst.name + " (" + AssetDatabase.GetAssetPath(asset) + ")";
`

const graph = {
  name: 'Tripo → Blender → Unity 资产管线',
  vars: {
    unityModelsDir: 'D:/school_study/dph_1/UnityMcpDemo/Assets/Models',
    assetName: 'TreasureChest',
    prompt: 'weathered wooden treasure chest with iron bands, game ready, stylised low poly',
  },
  nodes: [
    {
      id: 'gen',
      tool: 'blender__generate_3d',
      label: '1. Tripo 生成',
      x: 40,
      y: 40,
      args: {
        prompt: '{{vars.prompt}}',
        name: '{{vars.assetName}}',
        provider: 'tripo',
        wait_seconds: 45,
        user_prompt: '{{vars.prompt}}',
      },
    },
    {
      id: 'wait',
      tool: 'core.delay',
      label: '等生成完成',
      x: 40,
      y: 180,
      when: '{{gen.job}} != null',
      args: { ms: 45000 },
    },
    {
      id: 'resume',
      tool: 'blender__generate_3d',
      label: '2. 续等（job）',
      x: 40,
      y: 300,
      when: '{{gen.job}} != null',
      args: {
        job: '{{gen.job}}',
        name: '{{vars.assetName}}',
        wait_seconds: 45,
        user_prompt: '{{vars.prompt}}',
      },
    },
    {
      id: 'prep',
      tool: 'blender__execute_blender_code',
      label: '3. 整理：应用变换 / 居中 / 减面',
      x: 340,
      y: 40,
      args: { code: prepareCode, user_prompt: '把生成的模型整理成 Game Ready' },
    },
    {
      id: 'look',
      tool: 'blender__look',
      label: '4. Blender 看一眼',
      x: 340,
      y: 180,
      args: { mode: 'angles', shading: 'material', max_size: 768, user_prompt: '看一眼模型对不对' },
    },
    {
      id: 'export',
      tool: 'blender__execute_blender_code',
      label: '5. 导出 FBX 到 Unity 项目',
      x: 340,
      y: 320,
      args: { code: exportCode, user_prompt: '导出成 FBX 给 Unity 用' },
    },
    {
      id: 'refresh',
      tool: 'unity_refresh',
      label: '6. Unity 刷新资产库',
      x: 640,
      y: 40,
      args: {},
    },
    {
      id: 'import',
      tool: 'unity_run_csharp',
      label: '7. 导入并实例化',
      x: 640,
      y: 160,
      args: { code: unityImportCode },
    },
    {
      id: 'place',
      tool: 'unity_set_transform',
      label: '8. 摆到台面上',
      x: 640,
      y: 320,
      args: { path: '{{vars.assetName}}', position: [0, 0.9, 0], scale: [1, 1, 1] },
    },
    {
      id: 'shot',
      tool: 'unity_screenshot',
      label: '9. 截图验证',
      x: 940,
      y: 160,
      args: { view: 'game', width: 960, height: 540 },
    },
  ],
  edges: [
    { id: 'e1', from: 'gen', to: 'wait' },
    { id: 'e2', from: 'wait', to: 'resume' },
    { id: 'e3', from: 'resume', to: 'prep' },
    { id: 'e4', from: 'prep', to: 'look' },
    { id: 'e5', from: 'look', to: 'export' },
    { id: 'e6', from: 'export', to: 'refresh' },
    { id: 'e7', from: 'refresh', to: 'import' },
    { id: 'e8', from: 'import', to: 'place' },
    { id: 'e9', from: 'place', to: 'shot' },
  ],
}

const out = path.join(here, 'asset-pipeline.json')
fs.writeFileSync(out, JSON.stringify(graph, null, 2), 'utf8')
console.log(`wrote ${path.basename(out)} (${graph.nodes.length} nodes, ${graph.edges.length} edges)`)
