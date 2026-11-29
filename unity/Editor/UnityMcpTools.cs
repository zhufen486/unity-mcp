// Unity MCP Bridge - tool registry + implementations. ASCII only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    public class ToolDef
    {
        public string Name;
        public string Description;
        public JVal Schema;
        public Func<JVal, object> Handler;
        /// <summary>Runs on the bridge's worker thread; the handler does its own RunOnMain for Unity work.</summary>
        public bool OffMainThread;
    }

    public static class McpTools
    {
        static List<ToolDef> _all;

        public static List<ToolDef> All { get { if (_all == null) Build(); return _all; } }

        static JVal Sch(string json) { return JVal.Parse(json); }

        static void Add(string name, string desc, string schema, Func<JVal, object> handler, bool offMain = false)
        {
            _all.Add(new ToolDef { Name = name, Description = desc, Schema = Sch(schema), Handler = handler, OffMainThread = offMain });
        }

        public static ToolDef Find(string name)
        {
            return All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        public static object Run(string name, JVal args)
        {
            var def = Find(name);
            if (def == null) throw new Exception("unknown tool: " + name + ". Call unity_status to verify the bridge is alive, then list tools from the server.");
            if (args == null) args = JVal.NewObj();
            return def.Handler(args);
        }

        static void Build()
        {
            _all = new List<ToolDef>();

            Add("unity_status", "Report editor state: Unity version, project, play mode, compile state, active scene, selection, bridge port.",
                "{\"type\":\"object\",\"properties\":{}}", A_Status);

            Add("unity_console", "Read the editor console ring buffer (log/warning/error) with stack traces.",
                "{\"type\":\"object\",\"properties\":{\"limit\":{\"type\":\"integer\",\"description\":\"max entries, default 50\"},\"level\":{\"type\":\"string\",\"enum\":[\"all\",\"log\",\"warning\",\"error\"],\"description\":\"filter by level\"},\"clear\":{\"type\":\"boolean\",\"description\":\"clear buffer after reading\"}}}",
                A_Console);

            Add("unity_hierarchy", "Dump the active scene object tree with paths, active flags and component type names.",
                "{\"type\":\"object\",\"properties\":{\"depth\":{\"type\":\"integer\",\"description\":\"max recursion depth, default 6\"},\"components\":{\"type\":\"boolean\",\"description\":\"include component type names, default true\"},\"root\":{\"type\":\"string\",\"description\":\"optional root path to start from\"}}}",
                A_Hierarchy);

            Add("unity_find", "Find game objects by name glob and/or component type name.",
                "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\",\"description\":\"name glob, supports * and ?\"},\"component\":{\"type\":\"string\",\"description\":\"component type name filter, e.g. Camera\"},\"limit\":{\"type\":\"integer\",\"description\":\"default 50\"}},\"required\":[\"name\"]}",
                A_Find);

            Add("unity_create", "Create a GameObject (empty or primitive) in the active scene, optionally parented and positioned.",
                "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"primitive\":{\"type\":\"string\",\"enum\":[\"empty\",\"cube\",\"sphere\",\"capsule\",\"cylinder\",\"plane\",\"quad\"],\"description\":\"default empty\"},\"parent\":{\"type\":\"string\",\"description\":\"parent path or name\"},\"position\":{\"description\":\"[x,y,z] or {x,y,z}\"},\"rotation\":{\"description\":\"euler [x,y,z]\"},\"scale\":{\"description\":\"[x,y,z]\"}},\"required\":[\"name\"]}",
                A_Create);

            Add("unity_delete", "Delete a GameObject (and its children) from the active scene.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"component\":{\"type\":\"string\",\"description\":\"if set, remove only this component instead of the object\"}},\"required\":[\"path\"]}",
                A_Delete);

            Add("unity_set_transform", "Set position/rotation/scale/active state of a GameObject.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"position\":{\"description\":\"world [x,y,z]\"},\"localPosition\":{\"description\":\"local [x,y,z]\"},\"rotation\":{\"description\":\"world euler [x,y,z]\"},\"localEulerAngles\":{\"description\":\"local euler [x,y,z]\"},\"scale\":{\"description\":\"local scale [x,y,z]\"},\"active\":{\"type\":\"boolean\"}},\"required\":[\"path\"]}",
                A_SetTransform);

            Add("unity_set_property", "Set any serialized property or component field. Auto-resolves 'color' -> m_Color style names.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"GameObject path\"},\"component\":{\"type\":\"string\",\"description\":\"component type name, e.g. Camera or MeshRenderer\"},\"property\":{\"type\":\"string\",\"description\":\"serialized property path, e.g. m_Size, fieldName, color\"},\"value\":{\"description\":\"number, string, bool, [x,y,z], {r,g,b,a}, asset path or object path\"}},\"required\":[\"path\",\"component\",\"property\",\"value\"]}",
                A_SetProperty);

            Add("unity_get_property", "Read a serialized property or component field value.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"component\":{\"type\":\"string\"},\"property\":{\"type\":\"string\"}},\"required\":[\"path\",\"component\",\"property\"]}",
                A_GetProperty);

            Add("unity_add_component", "Add a component by type name (short or full name, fuzzy matched).",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"component\":{\"type\":\"string\"}},\"required\":[\"path\",\"component\"]}",
                A_AddComponent);

            Add("unity_set_material", "Set a shader property (color/float/vector) on the material of an object, or on a material asset. By default the renderer gets its own copy so other objects sharing the material are untouched.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"GameObject path (material is taken from its Renderer)\"},\"material\":{\"type\":\"string\",\"description\":\"optional material asset path or builtin name like Default-Material, overrides path\"},\"property\":{\"type\":\"string\",\"description\":\"shader property, e.g. color or _BaseColor\"},\"value\":{\"description\":\"number, #hex, [r,g,b,a] or [x,y,z]\"},\"type\":{\"type\":\"string\",\"enum\":[\"color\",\"float\",\"vector\",\"int\"],\"description\":\"force the value kind\"},\"mode\":{\"type\":\"string\",\"enum\":[\"instance\",\"shared\"],\"description\":\"instance (default) copies the material for this object only; shared edits the material asset itself and affects every user of it\"}}}",
                A_SetMaterial);

            Add("unity_asset_search", "Search project assets by name filter and/or type.",
                "{\"type\":\"object\",\"properties\":{\"filter\":{\"type\":\"string\",\"description\":\"name filter, e.g. Player or *.mat\"},\"type\":{\"type\":\"string\",\"description\":\"asset type filter, e.g. Material\"},\"folder\":{\"type\":\"string\",\"description\":\"search folder, default Assets\"},\"limit\":{\"type\":\"integer\",\"description\":\"default 50\"}}}",
                A_AssetSearch);

            Add("unity_asset_info", "Inspect one asset: type, size, guid, dependencies.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}},\"required\":[\"path\"]}",
                A_AssetInfo);

            Add("unity_scene", "Scene operations: new, open, save, save_as, info.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"new\",\"open\",\"save\",\"save_as\",\"info\"]},\"path\":{\"type\":\"string\",\"description\":\"scene asset path, e.g. Assets/Scenes/Main.unity\"}},\"required\":[\"action\"]}",
                A_Scene);

            Add("unity_playmode", "Enter/exit/pause play mode.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"play\",\"stop\",\"pause\",\"unpause\",\"step\"]}},\"required\":[\"action\"]}",
                A_PlayMode);

            Add("unity_menu", "Execute an editor menu item by path, e.g. 'GameObject/3D Object/Cube'.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}},\"required\":[\"path\"]}",
                A_Menu);

            Add("unity_refresh", "Refresh the asset database and trigger a script compile if needed.",
                "{\"type\":\"object\",\"properties\":{}}", A_Refresh);

            Add("unity_screenshot", "Render the game camera or scene view camera to a PNG and return its path.",
                "{\"type\":\"object\",\"properties\":{\"view\":{\"type\":\"string\",\"enum\":[\"game\",\"scene\"],\"description\":\"default game\"},\"width\":{\"type\":\"integer\",\"description\":\"default 960\"},\"height\":{\"type\":\"integer\",\"description\":\"default 540\"},\"inline\":{\"type\":\"boolean\",\"description\":\"also return base64 PNG\"}},\"required\":[]}",
                A_Screenshot);

            Add("unity_selection", "Get or set the editor selection.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"get\",\"set\"]},\"paths\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}}}",
                A_Selection);

            Add("unity_invoke", "Invoke a public static C# method by type+method name with JSON args (escape hatch for anything not covered).",
                "{\"type\":\"object\",\"properties\":{\"type\":{\"type\":\"string\",\"description\":\"full type name, e.g. UnityEngine.Debug\"},\"method\":{\"type\":\"string\"},\"args\":{\"type\":\"array\",\"description\":\"positional args, coerced to parameter types\"}},\"required\":[\"type\",\"method\"]}",
                A_Invoke);

            Add("unity_run_csharp", "Compile and run a C# snippet against the live editor with Unity's own Roslyn compiler. Use `code` for a method body (auto-wrapped, return a value to see it) or `source` for a complete file. Compile errors come back with line numbers so you can fix and retry. This is how you do anything the other tools do not cover: custom logic, batch edits, project-specific types.",
                "{\"type\":\"object\",\"properties\":{\"code\":{\"type\":\"string\",\"description\":\"method body; returns whatever you `return`. Usings available: System, System.Linq, UnityEngine, UnityEditor, UnityEngine.SceneManagement\"},\"source\":{\"type\":\"string\",\"description\":\"complete C# file instead of `code`\"},\"type\":{\"type\":\"string\",\"description\":\"entry type for `source` mode, e.g. My.Ns.Thing\"},\"method\":{\"type\":\"string\",\"description\":\"entry method, default Run\"},\"usings\":{\"type\":\"string\",\"description\":\"semicolon-separated usings to override the defaults\"},\"references\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"extra DLL paths to reference\"}},\"required\":[]}",
                A_RunCSharp, true);

            Add("unity_create_script", "Write a .cs file into the project (MonoBehaviour by default), optionally compiling it right away.",
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"Assets/Scripts/Spinner.cs\"},\"code\":{\"type\":\"string\",\"description\":\"full file content; omit to generate a template\"},\"className\":{\"type\":\"string\"},\"body\":{\"type\":\"string\",\"description\":\"class body when generating a template\"},\"namespace\":{\"type\":\"string\"},\"baseType\":{\"type\":\"string\",\"description\":\"default MonoBehaviour\"},\"overwrite\":{\"type\":\"boolean\",\"description\":\"default true\"},\"compile\":{\"type\":\"boolean\",\"description\":\"refresh the asset database now, default false\"}},\"required\":[\"path\"]}",
                A_CreateScript);

            Add("unity_animation", "Author Animator-free animation clips: create a .anim asset, add float curves (position/scale/rotation), attach an Animation component to an object, and play it in play mode.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"create_clip\",\"add_curve\",\"attach\",\"play\",\"stop\"]},\"clip\":{\"type\":\"string\",\"description\":\"Assets/Anim/Spin.anim\"},\"path\":{\"type\":\"string\",\"description\":\"GameObject path for attach/play/stop\"},\"targetPath\":{\"type\":\"string\",\"description\":\"relative path of the animated child inside the clip, empty for the root\"},\"property\":{\"type\":\"string\",\"description\":\"localPosition.x / localScale / rotation.y / m_LocalPosition.z\"},\"keys\":{\"type\":\"array\",\"description\":\"[[time,value],...]\"},\"frameRate\":{\"type\":\"integer\"},\"loop\":{\"type\":\"boolean\"},\"name\":{\"type\":\"string\"},\"autoPlay\":{\"type\":\"boolean\"}}}",
                A_Animation);

            Add("unity_ui", "Build uGUI screens: create a Canvas (with EventSystem), text labels, images, and buttons with labels.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"canvas\",\"text\",\"image\",\"button\"]},\"parent\":{\"type\":\"string\",\"description\":\"parent object path, defaults to the first Canvas\"},\"name\":{\"type\":\"string\"},\"text\":{\"type\":\"string\"},\"label\":{\"type\":\"string\",\"description\":\"button label\"},\"fontSize\":{\"type\":\"integer\"},\"color\":{\"description\":\"#hex or [r,g,b,a]\"},\"size\":{\"description\":\"[width,height]\"},\"position\":{\"description\":\"anchoredPosition [x,y]\"},\"alignment\":{\"type\":\"integer\",\"description\":\"TextAnchor, 4 = middle center\"},\"sprite\":{\"type\":\"string\",\"description\":\"sprite asset path for image/button\"}}}",
                A_UI);

            Add("unity_timeline", "Create Timeline assets, add tracks, bind a PlayableDirector on an object, and control playback in play mode.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"create\",\"add_track\",\"bind\",\"play\",\"pause\",\"stop\"]},\"path\":{\"type\":\"string\",\"description\":\"Assets/Anim/Cutscene.playable\"},\"target\":{\"type\":\"string\",\"description\":\"GameObject path for bind/play\"},\"kind\":{\"type\":\"string\",\"enum\":[\"animation\",\"audio\",\"activation\",\"group\"]},\"name\":{\"type\":\"string\",\"description\":\"track name\"},\"overwrite\":{\"type\":\"boolean\"}}}",
                A_Timeline);

            Add("unity_runtime", "Read play-mode runtime state: fps, time, frame count, loaded scenes, object counts.",
                "{\"type\":\"object\",\"properties\":{\"includeInactive\":{\"type\":\"boolean\",\"description\":\"count inactive objects too, default true\"}}}",
                A_Runtime);

            Add("unity_prefab", "Instantiate a prefab into the scene or save a GameObject as a prefab.",
                "{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\",\"enum\":[\"instantiate\",\"save\"]},\"path\":{\"type\":\"string\",\"description\":\"prefab asset path\"},\"target\":{\"type\":\"string\",\"description\":\"for save: GameObject path\"},\"parent\":{\"type\":\"string\"}},\"required\":[\"action\",\"path\"]}",
                A_Prefab);
        }

        // ---------------- handlers ----------------

        static object A_Status(JVal a)
        {
            var scene = SceneManager.GetActiveScene();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "unityVersion", Application.unityVersion },
                { "platform", Application.platform.ToString() },
                { "project", ObjectUtil.ProjectRoot },
                { "product", Application.productName },
                { "isPlaying", EditorApplication.isPlaying },
                { "isPaused", EditorApplication.isPaused },
                { "isCompiling", EditorApplication.isCompiling },
                { "isUpdating", EditorApplication.isUpdating },
                { "scene", scene.name },
                { "scenePath", scene.path },
                { "sceneDirty", scene.isDirty },
                { "rootCount", scene.rootCount },
                { "selection", Selection.gameObjects.Select(g => ObjectUtil.PathOf(g.transform)).ToArray() },
                { "bridgePort", UnityMcpBridge.Port },
                { "shotDir", ObjectUtil.ShotsDir }
            };
        }

        static object A_Console(JVal a)
        {
            int limit = a.Int("limit", 50);
            string level = (a.Str("level", "all") ?? "all").ToLowerInvariant();
            var entries = LogBuffer.Snapshot(limit, level);
            if (a.Bool("clear")) LogBuffer.Clear();
            return new Dictionary<string, object> { { "count", entries.Count }, { "entries", entries } };
        }

        static object A_Hierarchy(JVal a)
        {
            int depth = a.Int("depth", 6);
            bool withComponents = a.Bool("components", true);
            var scene = SceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            var rootFilter = a.Str("root");
            var list = new List<object>();
            foreach (var r in roots)
            {
                if (r == null) continue;
                if (!string.IsNullOrEmpty(rootFilter))
                {
                    var target = ObjectUtil.FindGo(rootFilter);
                    if (target == null) continue;
                    if (r != target && !ObjectUtil.PathOf(r.transform).StartsWith(ObjectUtil.PathOf(target.transform))) continue;
                }
                list.Add(Node(r.transform, 0, depth, withComponents));
            }
            return new Dictionary<string, object>
            {
                { "scene", scene.name },
                { "scenePath", scene.path },
                { "count", list.Count },
                { "objects", list }
            };
        }

        static object Node(Transform t, int level, int maxDepth, bool withComponents)
        {
            var d = new Dictionary<string, object>
            {
                { "name", t.name },
                { "path", ObjectUtil.PathOf(t) },
                { "active", t.gameObject.activeSelf },
                { "tag", SafeTag(t.gameObject) },
                { "layer", LayerMask.LayerToName(t.gameObject.layer) },
                { "childCount", t.childCount }
            };
            if (withComponents)
                d["components"] = t.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).ToArray();
            if (level < maxDepth && t.childCount > 0)
            {
                var kids = new List<object>();
                for (int i = 0; i < t.childCount; i++) kids.Add(Node(t.GetChild(i), level + 1, maxDepth, withComponents));
                d["children"] = kids;
            }
            return d;
        }

        static string SafeTag(GameObject go)
        {
            try { return go.tag; } catch { return "Untagged"; }
        }

        static object A_Find(JVal a)
        {
            string pattern = a.Str("name", "*");
            string compName = a.Str("component");
            int limit = a.Int("limit", 50);
            var results = new List<object>();
            Type compType = string.IsNullOrEmpty(compName) ? null : ObjectUtil.ResolveType(compName);

            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (!GlobMatch(t.name, pattern)) continue;
                    if (compType != null && t.GetComponent(compType) == null) continue;
                    results.Add(new Dictionary<string, object>
                    {
                        { "name", t.name },
                        { "path", ObjectUtil.PathOf(t) },
                        { "active", t.gameObject.activeInHierarchy },
                        { "components", t.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).ToArray() }
                    });
                    if (results.Count >= limit) break;
                }
                if (results.Count >= limit) break;
            }
            return new Dictionary<string, object> { { "count", results.Count }, { "objects", results } };
        }

        static bool GlobMatch(string text, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern == "*") return true;
            var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(text ?? "", regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        static object A_Create(JVal a)
        {
            string name = a.Str("name", "GameObject");
            string prim = (a.Str("primitive", "empty") ?? "empty").ToLowerInvariant();
            GameObject go;
            if (prim == "empty") go = new GameObject(name);
            else
            {
                PrimitiveType pt;
                if (!Enum.TryParse(prim, true, out pt)) throw new Exception("unknown primitive: " + prim);
                go = GameObject.CreatePrimitive(pt);
                go.name = name;
            }
            EditUtil.RegisterCreated(go, "MCP Create " + name);

            var parentRef = a.Str("parent");
            if (!string.IsNullOrEmpty(parentRef))
            {
                var parent = ObjectUtil.FindGo(parentRef);
                if (parent == null) throw new Exception("parent not found: " + parentRef);
                go.transform.SetParent(parent.transform, false);
            }
            if (a.Has("position")) go.transform.position = ObjectUtil.ToVector3(a["position"], Vector3.zero);
            if (a.Has("rotation")) go.transform.rotation = Quaternion.Euler(ObjectUtil.ToVector3(a["rotation"], Vector3.zero));
            if (a.Has("scale")) go.transform.localScale = ObjectUtil.ToVector3(a["scale"], Vector3.one);
            if (a.Has("active")) go.SetActive(a.Bool("active", true));

            EditUtil.MarkDirty(go.scene);
            return new Dictionary<string, object>
            {
                { "created", ObjectUtil.PathOf(go.transform) },
                { "path", ObjectUtil.PathOf(go.transform) },
                { "instanceId", go.GetInstanceID() },
                { "components", go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).ToArray() }
            };
        }

        static object A_Delete(JVal a)
        {
            var go = ObjectUtil.FindGo(a.Str("path"));
            if (go == null) throw new Exception("object not found: " + a.Str("path"));
            var compName = a.Str("component");
            if (!string.IsNullOrEmpty(compName))
            {
                var t = ObjectUtil.ResolveType(compName);
                if (t == null) throw new Exception("unknown component type: " + compName);
                var comp = go.GetComponent(t);
                if (comp == null) throw new Exception("component not on object: " + compName);
                EditUtil.Destroy(comp);
                EditUtil.MarkDirty(go.scene);
                return new Dictionary<string, object> { { "removed", compName }, { "from", ObjectUtil.PathOf(go.transform) } };
            }
            var path = ObjectUtil.PathOf(go.transform);
            EditUtil.Destroy(go);
            EditUtil.MarkDirty(SceneManager.GetActiveScene());
            return new Dictionary<string, object> { { "deleted", path } };
        }

        static object A_SetTransform(JVal a)
        {
            var go = ObjectUtil.FindGo(a.Str("path"));
            if (go == null) throw new Exception("object not found: " + a.Str("path"));
            EditUtil.Record(go.transform, "MCP Transform");
            if (a.Has("position")) go.transform.position = ObjectUtil.ToVector3(a["position"], go.transform.position);
            if (a.Has("localPosition")) go.transform.localPosition = ObjectUtil.ToVector3(a["localPosition"], go.transform.localPosition);
            if (a.Has("rotation")) go.transform.rotation = Quaternion.Euler(ObjectUtil.ToVector3(a["rotation"], Vector3.zero));
            if (a.Has("localEulerAngles")) go.transform.localEulerAngles = ObjectUtil.ToVector3(a["localEulerAngles"], Vector3.zero);
            if (a.Has("scale")) go.transform.localScale = ObjectUtil.ToVector3(a["scale"], Vector3.one);
            if (a.Has("active")) go.SetActive(a.Bool("active", true));
            EditUtil.MarkDirty(go.scene);
            return new Dictionary<string, object>
            {
                { "path", ObjectUtil.PathOf(go.transform) },
                { "position", go.transform.position },
                { "rotation", go.transform.eulerAngles },
                { "scale", go.transform.localScale }
            };
        }

        static Component ResolveTarget(JVal a, out GameObject go)
        {
            go = ObjectUtil.FindGo(a.Str("path"));
            if (go == null) throw new Exception("object not found: " + a.Str("path"));
            var compName = a.Str("component", "Transform");
            var comp = ObjectUtil.FindComponent(go, compName);
            if (comp == null) throw new Exception("component '" + compName + "' not found on " + ObjectUtil.PathOf(go.transform) + ". Available: " + string.Join(", ", go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).ToArray()));
            return comp;
        }

        static object A_GetProperty(JVal a)
        {
            GameObject go;
            var comp = ResolveTarget(a, out go);
            var propName = a.Str("property");
            var so = new SerializedObject(comp);
            var prop = FindPropertySmart(so, propName);
            if (prop == null)
            {
                var field = comp.GetType().GetField(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null) return new Dictionary<string, object> { { "property", propName }, { "value", field.GetValue(comp) }, { "source", "field" } };
                throw new Exception("property not found: " + propName + " on " + comp.GetType().Name + "." + AvailableHint(comp));
            }
            return new Dictionary<string, object> { { "property", prop.propertyPath }, { "type", prop.propertyType.ToString() }, { "value", ReadProp(prop) }, { "source", "serialized" } };
        }

        static object ReadProp(SerializedProperty p)
        {
            if (p.isArray)
            {
                var items = new List<object>();
                int n = p.arraySize;
                for (int i = 0; i < n && i < 60; i++) items.Add(ReadProp(p.GetArrayElementAtIndex(i)));
                return new Dictionary<string, object> { { "size", n }, { "items", items } };
            }
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer: return p.intValue;
                case SerializedPropertyType.Boolean: return p.boolValue;
                case SerializedPropertyType.Float: return p.floatValue;
                case SerializedPropertyType.String: return p.stringValue;
                case SerializedPropertyType.Color: return p.colorValue;
                case SerializedPropertyType.Vector2: return p.vector2Value;
                case SerializedPropertyType.Vector3: return p.vector3Value;
                case SerializedPropertyType.Vector4: return p.vector4Value;
                case SerializedPropertyType.Quaternion: return p.quaternionValue;
                case SerializedPropertyType.Rect: return p.rectValue;
                case SerializedPropertyType.Enum: return p.enumNames != null && p.enumValueIndex >= 0 && p.enumValueIndex < p.enumNames.Length ? (object)p.enumNames[p.enumValueIndex] : p.enumValueIndex;
                case SerializedPropertyType.ObjectReference: return p.objectReferenceValue;
                default: return p.propertyType.ToString();
            }
        }

        static string Capitalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        // Serialized paths are inconsistent: user scripts use m_FieldName, built-in components use
        // human paths like "field of view", arrays need .Array.data[n]. Try every form.
        static SerializedProperty FindPropertySmart(SerializedObject so, string name)
        {
            if (so == null || string.IsNullOrEmpty(name)) return null;
            var direct = so.FindProperty(name);
            if (direct != null) return direct;
            direct = so.FindProperty("m_" + Capitalize(name));
            if (direct != null) return direct;

            // m_Materials[0] -> m_Materials.Array.data[0]
            var indexed = System.Text.RegularExpressions.Regex.Replace(name, @"\[(\d+)\]", ".Array.data[$1]");
            if (indexed != name)
            {
                var p2 = so.FindProperty(indexed);
                if (p2 != null) return p2;
                var p3 = so.FindProperty("m_" + Capitalize(indexed));
                if (p3 != null) return p3;
            }

            // m_Materials.size -> m_Materials.Array.size
            if (name.EndsWith(".size", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".length", StringComparison.OrdinalIgnoreCase))
            {
                var cut = name.LastIndexOf('.');
                var p4 = so.FindProperty(name.Substring(0, cut) + ".Array.size");
                if (p4 != null) return p4;
            }

            string norm = Normalize(name);
            SerializedProperty nameHit = null;
            SerializedProperty displayHit = null;
            var it = so.GetIterator();
            bool enterChildren = true;
            while (it.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (nameHit == null && Normalize(it.name) == norm) nameHit = it.Copy();
                if (displayHit == null && Normalize(it.displayName) == norm) displayHit = it.Copy();
                if (nameHit != null && displayHit != null) break;
            }
            return nameHit ?? displayHit;
        }

        class PropInfo
        {
            public string Path;
            public string Display;
            public SerializedPropertyType Type;
        }

        static List<PropInfo> ListProperties(Component comp)
        {
            var list = new List<PropInfo>();
            var so = new SerializedObject(comp);
            var it = so.GetIterator();
            bool enterChildren = true;
            while (it.NextVisible(enterChildren))
            {
                enterChildren = false;
                list.Add(new PropInfo { Path = it.propertyPath, Display = it.displayName, Type = it.propertyType });
            }
            return list;
        }

        static string AvailableHint(Component comp)
        {
            var list = ListProperties(comp);
            var names = list.Take(40).Select(p => p.Path + " (" + p.Display + ")").ToArray();
            string extra = comp is Renderer ? " For material colors use unity_set_material." : "";
            return " Available properties on " + comp.GetType().Name + ": " + string.Join(", ", names) + (list.Count > 40 ? ", ..." : "") + extra;
        }

        static object A_SetTransformShortcut(Transform tr, string prop, JVal value)
        {
            switch (Normalize(prop))
            {
                case "position": tr.position = ObjectUtil.ToVector3(value, tr.position); break;
                case "localposition": tr.localPosition = ObjectUtil.ToVector3(value, tr.localPosition); break;
                case "scale":
                case "localscale": tr.localScale = ObjectUtil.ToVector3(value, tr.localScale); break;
                case "rotation": tr.rotation = Quaternion.Euler(ObjectUtil.ToVector3(value, tr.eulerAngles)); break;
                case "eulerangles":
                case "localeulerangles": tr.localEulerAngles = ObjectUtil.ToVector3(value, tr.localEulerAngles); break;
                default: return null;
            }
            return new Dictionary<string, object>
            {
                { "property", prop },
                { "position", tr.position },
                { "rotation", tr.eulerAngles },
                { "scale", tr.localScale },
                { "source", "transform-api" }
            };
        }

        static object A_SetProperty(JVal a)
        {
            GameObject go;
            var comp = ResolveTarget(a, out go);
            var propName = a.Str("property");
            var value = a["value"];
            EditUtil.Record(comp, "MCP Set " + propName);

            var tr = comp as Transform;
            if (tr != null)
            {
                var shortcut = A_SetTransformShortcut(tr, propName, value);
                if (shortcut != null)
                {
                    EditUtil.MarkDirty(go.scene);
                    return shortcut;
                }
            }

            var so = new SerializedObject(comp);
            var prop = FindPropertySmart(so, propName);
            var notes = new List<string>();

            if (prop != null)
            {
                string note;
                object before = ReadProp(prop);
                if (!ObjectUtil.SetSerializedProperty(so, prop.propertyPath, value, out note))
                    throw new Exception("could not write property '" + prop.propertyPath + "': " + (note ?? "unsupported"));
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(comp);
                EditUtil.MarkDirty(go.scene);
                if (!string.IsNullOrEmpty(note)) notes.Add(note);
                return new Dictionary<string, object>
                {
                    { "path", ObjectUtil.PathOf(go.transform) },
                    { "component", comp.GetType().Name },
                    { "property", prop.propertyPath },
                    { "before", before },
                    { "after", ReadProp(prop) },
                    { "source", "serialized" },
                    { "notes", notes }
                };
            }

            // reflection fallback
            var type = comp.GetType();
            var field = type.GetField(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                var oldVal = field.GetValue(comp);
                field.SetValue(comp, ObjectUtil.Coerce(field.FieldType, value));
                EditorUtility.SetDirty(comp);
                EditUtil.MarkDirty(go.scene);
                return new Dictionary<string, object> { { "property", propName }, { "before", oldVal }, { "after", field.GetValue(comp) }, { "source", "field" } };
            }
            var property = type.GetProperty(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null && property.CanWrite)
            {
                var oldVal = property.GetValue(comp, null);
                property.SetValue(comp, ObjectUtil.Coerce(property.PropertyType, value), null);
                EditUtil.MarkDirty(go.scene);
                return new Dictionary<string, object> { { "property", propName }, { "before", oldVal }, { "after", property.GetValue(comp, null) }, { "source", "property" } };
            }
            throw new Exception("property/field not found: " + propName + " on " + type.Name + "." + AvailableHint(comp));
        }

        static Material ResolveMaterial(string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            var mat = AssetDatabase.LoadAssetAtPath<Material>(reference);
            if (mat != null) return mat;
            // built-in extras: "Default-Material", "Default-Material.mat", "Resources/unity_builtin_extra"
            var name = Path.GetFileName(reference.Trim());
            if (string.IsNullOrEmpty(name)) name = reference.Trim();
            if (!name.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) name += ".mat";
            try { return AssetDatabase.GetBuiltinExtraResource<Material>(name); } catch { }
            return null;
        }

        static object A_SetMaterial(JVal a)
        {
            var value = a["value"];
            var propName = a.Str("property", "color");
            var mode = (a.Str("mode", "instance") ?? "instance").ToLowerInvariant();
            string path = a.Str("path");
            var materialAsset = ObjectUtil.NormPath(a.Str("material"));

            Material mat = null;
            string owner = null;
            GameObject go = null;
            Renderer renderer = null;
            bool materialized = false;
            var notes = new List<string>();

            if (!string.IsNullOrEmpty(materialAsset))
            {
                mat = ResolveMaterial(materialAsset);
                owner = materialAsset;
                if (mat == null)
                    throw new Exception("material not found: " + materialAsset + " (pass an asset path, or a builtin such as Default-Material)");
            }
            else
            {
                go = ObjectUtil.FindGo(path);
                if (go == null) throw new Exception("object not found: " + path);
                renderer = go.GetComponent<Renderer>();
                if (renderer == null) throw new Exception("no Renderer on " + path + " (looked on the object itself)");
                mat = renderer.sharedMaterial;
                owner = ObjectUtil.PathOf(go.transform) + " -> " + (mat != null ? mat.name : "null");
                if (mat == null) throw new Exception(path + " has no material assigned");
            }

            // Editing the shared material repaints every object that uses it. Unless the caller
            // explicitly asks for shared editing, give this renderer its own copy first.
            if (renderer != null && mode != "shared")
            {
                var existingPath = AssetDatabase.GetAssetPath(mat);
                if (!string.IsNullOrEmpty(existingPath))
                {
                    var copy = new Material(mat);
                    copy.name = mat.name + " (" + go.name + ")";
                    EditUtil.RegisterCreated(copy, "MCP Material Instance");
                    renderer.sharedMaterial = copy;
                    mat = copy;
                    materialized = true;
                    notes.Add("copied the shared material so only this object changes");
                    EditUtil.MarkDirty(go.scene);
                }
            }

            EditUtil.Record(mat, "MCP Material " + propName);
            object before = null;
            string shaderProp = propName;
            if (!mat.HasProperty(shaderProp))
            {
                // accept "color" / "mainColor" style aliases
                var alias = Normalize(propName);
                shaderProp = null;
                int count = mat.shader.GetPropertyCount();
                for (int i = 0; i < count; i++)
                {
                    var pn = mat.shader.GetPropertyName(i);
                    if (Normalize(pn) == alias) { shaderProp = pn; break; }
                }
                if (shaderProp == null)
                {
                    var names = new List<string>();
                    int n = mat.shader.GetPropertyCount();
                    for (int i = 0; i < n && names.Count < 24; i++) names.Add(mat.shader.GetPropertyName(i));
                    throw new Exception("shader property '" + propName + "' not found on " + mat.shader.name + ". Shader properties: " + string.Join(", ", names.ToArray()));
                }
            }

            var explicitType = (a.Str("type") ?? "").ToLowerInvariant();
            bool asVector = value != null && value.Kind == JKind.Arr && value.Arr.Count >= 2 && value.Arr.Count <= 3;
            bool asColor = value != null && (value.Kind == JKind.Str && (value.S.StartsWith("#") || value.S.Contains(",")) || (value.Kind == JKind.Arr && value.Arr.Count >= 3 && value.Arr.Count <= 4) || value.Kind == JKind.Obj);
            if (asVector && !asColor) asColor = false;

            try { before = mat.GetColor(shaderProp); } catch { try { before = mat.GetFloat(shaderProp); } catch { } }

            if (explicitType == "float" || (!asColor && !asVector && value != null && value.Kind == JKind.Num))
            {
                mat.SetFloat(shaderProp, (float)value.AsDouble());
                notes.Add("set float");
            }
            else if (explicitType == "int")
            {
                mat.SetInt(shaderProp, value.AsInt());
            }
            else if (explicitType == "vector" || asVector)
            {
                mat.SetVector(shaderProp, new Vector4(
                    (float)value.Arr[0].AsDouble(),
                    (float)value.Arr[1].AsDouble(),
                    value.Arr.Count > 2 ? (float)value.Arr[2].AsDouble() : 0f,
                    value.Arr.Count > 3 ? (float)value.Arr[3].AsDouble() : 0f));
                notes.Add("set vector");
            }
            else
            {
                mat.SetColor(shaderProp, ObjectUtil.ToColor(value, Color.white));
                notes.Add("set color");
            }

            EditorUtility.SetDirty(mat);
            var result = new Dictionary<string, object>
            {
                { "material", mat.name },
                { "owner", owner },
                { "property", shaderProp },
                { "mode", mode },
                { "materialized", materialized },
                { "before", before },
                { "notes", notes }
            };
            // only real project assets can be saved back; builtin/material-instance copies cannot
            var assetPathOfMat = AssetDatabase.GetAssetPath(mat);
            if (!string.IsNullOrEmpty(assetPathOfMat) && assetPathOfMat.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                AssetDatabase.SaveAssets();
            return result;
        }

        static object A_AddComponent(JVal a)
        {
            var go = ObjectUtil.FindGo(a.Str("path"));
            if (go == null) throw new Exception("object not found: " + a.Str("path"));
            var compName = a.Str("component");
            var type = ObjectUtil.ResolveType(compName);
            if (type == null) throw new Exception("unknown component type: " + compName);
            if (go.GetComponent(type) != null) return new Dictionary<string, object> { { "exists", true }, { "component", type.Name }, { "path", ObjectUtil.PathOf(go.transform) } };
            var comp = EditUtil.AddComponent(go, type);
            EditUtil.MarkDirty(go.scene);
            return new Dictionary<string, object>
            {
                { "added", type.Name },
                { "path", ObjectUtil.PathOf(go.transform) },
                { "components", go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).ToArray() }
            };
        }

        static object A_AssetSearch(JVal a)
        {
            string filter = a.Str("filter", "");
            string type = a.Str("type", "");
            string folder = a.Str("folder", "Assets");
            int limit = a.Int("limit", 50);

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(filter)) parts.Add(filter);
            if (!string.IsNullOrEmpty(type)) parts.Add("t:" + type);
            string query = string.Join(" ", parts.ToArray());
            var guids = string.IsNullOrEmpty(query) ? AssetDatabase.FindAssets("", new[] { folder }) : AssetDatabase.FindAssets(query, new[] { folder });
            var list = new List<object>();
            foreach (var g in guids.Take(limit))
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                list.Add(new Dictionary<string, object> { { "path", path }, { "name", Path.GetFileName(path) }, { "type", AssetDatabase.GetMainAssetTypeAtPath(path) != null ? AssetDatabase.GetMainAssetTypeAtPath(path).Name : "unknown" } });
            }
            return new Dictionary<string, object> { { "count", list.Count }, { "total", guids.Length }, { "assets", list } };
        }

        static object A_AssetInfo(JVal a)
        {
            var path = ObjectUtil.NormPath(a.Str("path"));
            var type = AssetDatabase.GetMainAssetTypeAtPath(path);
            if (type == null) throw new Exception("asset not found: " + path);
            var deps = AssetDatabase.GetDependencies(path, false);
            return new Dictionary<string, object>
            {
                { "path", path },
                { "type", type.Name },
                { "guid", AssetDatabase.AssetPathToGUID(path) },
                { "dependencies", deps },
                { "labels", AssetDatabase.GetLabels(AssetDatabase.LoadMainAssetAtPath(path)) }
            };
        }

        static object A_Scene(JVal a)
        {
            var action = (a.Str("action", "info") ?? "info").ToLowerInvariant();
            var path = a.Str("path");
            switch (action)
            {
                case "info":
                    return A_Status(JVal.NewObj());
                case "new":
                    var ns = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                    return new Dictionary<string, object> { { "created", ns.name }, { "path", ns.path } };
                case "open":
                    if (string.IsNullOrEmpty(path)) throw new Exception("path required for open");
                    if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo() == false) throw new Exception("open cancelled: unsaved changes");
                    var os = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    return new Dictionary<string, object> { { "opened", os.name }, { "path", os.path } };
                case "save":
                    var saveOk = EditorSceneManager.SaveOpenScenes();
                    return new Dictionary<string, object> { { "saved", saveOk }, { "path", SceneManager.GetActiveScene().path } };
                case "save_as":
                    if (string.IsNullOrEmpty(path)) throw new Exception("path required for save_as");
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    var ok = EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), path);
                    AssetDatabase.Refresh();
                    return new Dictionary<string, object> { { "saved", ok }, { "path", path } };
                default:
                    throw new Exception("unknown scene action: " + action);
            }
        }

        static object A_PlayMode(JVal a)
        {
            var action = (a.Str("action", "play") ?? "play").ToLowerInvariant();
            switch (action)
            {
                case "play": EditorApplication.isPlaying = true; break;
                case "stop": EditorApplication.isPlaying = false; break;
                case "pause": EditorApplication.isPaused = true; break;
                case "unpause": EditorApplication.isPaused = false; break;
                case "step": EditorApplication.Step(); break;
                default: throw new Exception("unknown playmode action: " + action);
            }
            return new Dictionary<string, object> { { "action", action }, { "isPlaying", EditorApplication.isPlaying }, { "isPaused", EditorApplication.isPaused } };
        }

        static object A_Menu(JVal a)
        {
            var path = a.Str("path");
            if (string.IsNullOrEmpty(path)) throw new Exception("path required");
            bool ok = EditorApplication.ExecuteMenuItem(path);
            if (!ok) throw new Exception("menu item not found or disabled: " + path);
            return new Dictionary<string, object> { { "executed", path } };
        }

        static object A_Refresh(JVal a)
        {
            AssetDatabase.Refresh();
            return new Dictionary<string, object> { { "refreshed", true }, { "compiling", EditorApplication.isCompiling } };
        }

        static object A_Screenshot(JVal a)
        {
            string view = (a.Str("view", "game") ?? "game").ToLowerInvariant();
            int w = Mathf.Clamp(a.Int("width", 960), 16, 3840);
            int h = Mathf.Clamp(a.Int("height", 540), 16, 2160);

            Camera cam = null;
            if (view == "scene")
            {
                if (SceneView.lastActiveSceneView != null) cam = SceneView.lastActiveSceneView.camera;
            }
            else
            {
                cam = Camera.main;
                if (cam == null)
                {
                    var cams = Camera.allCameras;
                    if (cams.Length > 0) cam = cams[0];
                }
            }

            if (cam == null)
            {
                throw new Exception(view == "scene"
                    ? "no scene view camera: open a Scene view window in the editor first"
                    : "no camera in the active scene. Create one with unity_create {name:'MainCamera', primitive:'empty', position:[0,3,-7]} then unity_add_component {component:'Camera'}.");
            }

            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 1;
            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            Texture2D tex = null;
            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
            }

            var bytes = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);

            var file = Path.Combine(ObjectUtil.ShotsDir, "shot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
            File.WriteAllBytes(file, bytes);

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "view", view },
                { "camera", cam.name },
                { "path", file },
                { "bytes", bytes.Length },
                { "width", w },
                { "height", h }
            };
            if (a.Bool("inline")) result["base64"] = Convert.ToBase64String(bytes);
            return result;
        }

        static object A_Selection(JVal a)
        {
            var action = (a.Str("action", "get") ?? "get").ToLowerInvariant();
            if (action == "set")
            {
                var list = new List<GameObject>();
                var arr = a["paths"];
                if (arr != null && arr.Kind == JKind.Arr)
                {
                    foreach (var p in arr.Arr)
                    {
                        var go = ObjectUtil.FindGo(p.AsString());
                        if (go != null) list.Add(go);
                    }
                }
                Selection.objects = list.Cast<Object>().ToArray();
            }
            return new Dictionary<string, object>
            {
                { "selection", Selection.gameObjects.Select(g => ObjectUtil.PathOf(g.transform)).ToArray() },
                { "activeObject", Selection.activeGameObject != null ? ObjectUtil.PathOf(Selection.activeGameObject.transform) : null }
            };
        }

        static object A_Invoke(JVal a)
        {
            var typeName = a.Str("type");
            var methodName = a.Str("method");
            if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(methodName)) throw new Exception("type and method required");

            Type t = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                t = types.FirstOrDefault(x => string.Equals(x.FullName, typeName, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Name, typeName, StringComparison.OrdinalIgnoreCase));
                if (t != null) break;
            }
            if (t == null) throw new Exception("type not found: " + typeName);

            var methods = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(m => string.Equals(m.Name, methodName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (methods.Length == 0) throw new Exception("static method not found: " + typeName + "." + methodName);

            var argsVal = a["args"];
            var argList = new List<JVal>();
            if (argsVal != null && argsVal.Kind == JKind.Arr) argList.AddRange(argsVal.Arr);

            var method = methods.FirstOrDefault(m => m.GetParameters().Length == argList.Count) ?? methods[0];
            var ps = method.GetParameters();
            var clrArgs = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
                clrArgs[i] = i < argList.Count ? ObjectUtil.Coerce(ps[i].ParameterType, argList[i]) : (ps[i].HasDefaultValue ? ps[i].DefaultValue : null);

            var ret = method.Invoke(null, clrArgs);
            return new Dictionary<string, object>
            {
                { "type", t.FullName },
                { "method", method.Name },
                { "returned", ret },
                { "returnType", ret != null ? ret.GetType().Name : "void" }
            };
        }

        static object A_RunCSharp(JVal a) { return ScriptRunner.RunCSharp(a); }

        static object A_CreateScript(JVal a) { return ScriptRunner.CreateScript(a); }

        static object A_Animation(JVal a) { return ContentTools.A_Animation(a); }

        static object A_UI(JVal a) { return ContentTools.A_UI(a); }

        static object A_Timeline(JVal a) { return ContentTools.A_Timeline(a); }

        static object A_Runtime(JVal a)
        {
            var scenes = new List<object>();
            int total = 0;
            bool includeInactive = a.Bool("includeInactive", true);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (!s.isLoaded) continue;
                int count = 0;
                foreach (var r in s.GetRootGameObjects())
                {
                    if (r == null) continue;
                    count += includeInactive ? r.GetComponentsInChildren<Transform>(true).Length : r.GetComponentsInChildren<Transform>(false).Length;
                }
                total += count;
                scenes.Add(new Dictionary<string, object>
                {
                    { "name", s.name },
                    { "path", s.path },
                    { "isDirty", s.isDirty },
                    { "rootCount", s.rootCount },
                    { "objectCount", count },
                    { "isActive", s == SceneManager.GetActiveScene() }
                });
            }
            var active = SceneManager.GetActiveScene();
            return new Dictionary<string, object>
            {
                { "isPlaying", EditorApplication.isPlaying },
                { "isPaused", EditorApplication.isPaused },
                { "time", EditorApplication.isPlaying ? (object)Time.time : null },
                { "frameCount", EditorApplication.isPlaying ? (object)Time.frameCount : null },
                { "fps", EditorApplication.isPlaying && Time.smoothDeltaTime > 0 ? (object)Mathf.Round(1f / Time.smoothDeltaTime) : null },
                { "activeScene", active.name },
                { "scenes", scenes },
                { "totalObjects", total }
            };
        }

        static object A_Prefab(JVal a)
        {
            var action = (a.Str("action", "instantiate") ?? "instantiate").ToLowerInvariant();
            var path = ObjectUtil.NormPath(a.Str("path"));
            if (action == "instantiate")
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset == null) throw new Exception("prefab not found: " + path);
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(asset);
                var parentRef = a.Str("parent");
                if (!string.IsNullOrEmpty(parentRef))
                {
                    var parent = ObjectUtil.FindGo(parentRef);
                    if (parent != null) inst.transform.SetParent(parent.transform, false);
                }
                EditUtil.RegisterCreated(inst, "MCP Instantiate Prefab");
                EditUtil.MarkDirty(inst.scene);
                return new Dictionary<string, object> { { "instantiated", ObjectUtil.PathOf(inst.transform) }, { "source", path } };
            }
            if (action == "save")
            {
                var go = ObjectUtil.FindGo(a.Str("target"));
                if (go == null) throw new Exception("target object not found: " + a.Str("target"));
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var saved = PrefabUtility.SaveAsPrefabAssetAndConnect(go, path, InteractionMode.UserAction);
                AssetDatabase.Refresh();
                return new Dictionary<string, object> { { "saved", path }, { "object", ObjectUtil.PathOf(go.transform) }, { "ok", saved != null } };
            }
            throw new Exception("unknown prefab action: " + action);
        }
    }
}
