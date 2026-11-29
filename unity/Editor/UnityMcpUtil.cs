// Unity MCP Bridge - object / type / value resolution helpers.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    public static class ObjectUtil
    {
        static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        static List<Type> _componentTypes;

        public static string PathOf(Transform t)
        {
            if (t == null) return null;
            var parts = new List<string>();
            var cur = t;
            while (cur != null) { parts.Add(cur.name); cur = cur.parent; }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        public static GameObject FindGo(string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            var path = reference.Trim().TrimStart('/');

            // every loaded scene, including DontDestroyOnLoad, so play-mode objects resolve too
            var roots = new List<GameObject>();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                roots.AddRange(sc.GetRootGameObjects());
            }

            // 1) exact full path from a scene root
            foreach (var r in roots)
            {
                if (r == null) continue;
                if (string.Equals(r.name, path, StringComparison.Ordinal)) return r;
                var child = r.transform.Find(path);
                if (child != null) return child.gameObject;
            }

            // 2) fallback: unique-ish name / partial path scan
            GameObject firstMatch = null;
            int matches = 0;
            foreach (var r in roots)
            {
                if (r == null) continue;
                foreach (var t in r.GetComponentsInChildren<Transform>(true))
                {
                    if (string.Equals(t.name, path, StringComparison.Ordinal) || PathOf(t).EndsWith("/" + path, StringComparison.Ordinal))
                    {
                        matches++;
                        if (firstMatch == null) firstMatch = t.gameObject;
                    }
                }
            }
            return firstMatch;
        }

        public static Component FindComponent(GameObject go, string typeName)
        {
            if (go == null) return null;
            if (string.IsNullOrEmpty(typeName)) return null;
            var t = ResolveType(typeName);
            if (t == null) return null;
            return go.GetComponent(t);
        }

        public static Type ResolveType(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string key = name.Trim();
            Type cached;
            if (TypeCache.TryGetValue(key, out cached)) return cached;

            if (_componentTypes == null)
            {
                var list = new List<Type>();
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] types;
                    try { types = asm.GetTypes(); } catch { continue; }
                    foreach (var t in types)
                    {
                        if (t == null || t.IsAbstract || t.IsGenericTypeDefinition) continue;
                        if (typeof(Component).IsAssignableFrom(t)) list.Add(t);
                    }
                }
                _componentTypes = list;
            }

            Type result = _componentTypes.FirstOrDefault(t => string.Equals(t.Name, key, StringComparison.OrdinalIgnoreCase));
            if (result == null) result = _componentTypes.FirstOrDefault(t => string.Equals(t.FullName, key, StringComparison.OrdinalIgnoreCase));
            if (result == null) result = _componentTypes.FirstOrDefault(t => string.Equals(t.Name, key + "Behaviour", StringComparison.OrdinalIgnoreCase));
            if (result == null) result = _componentTypes.FirstOrDefault(t => t.Name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0);

            if (result != null) TypeCache[key] = result;
            return result;
        }

        public static Vector3 ToVector3(JVal v, Vector3 fallback)
        {
            if (v == null) return fallback;
            if (v.Kind == JKind.Arr)
            {
                var a = v.Arr;
                return new Vector3(
                    a.Count > 0 ? (float)a[0].AsDouble() : fallback.x,
                    a.Count > 1 ? (float)a[1].AsDouble() : fallback.y,
                    a.Count > 2 ? (float)a[2].AsDouble() : fallback.z);
            }
            if (v.Kind == JKind.Obj) return new Vector3((float)v.Num("x", fallback.x), (float)v.Num("y", fallback.y), (float)v.Num("z", fallback.z));
            if (v.Kind == JKind.Str)
            {
                var parts = v.S.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                    return new Vector3(ParseF(parts[0], fallback.x), ParseF(parts[1], fallback.y), ParseF(parts[2], fallback.z));
            }
            float single = (float)v.AsDouble();
            return new Vector3(single, single, single);
        }

        static float ParseF(string s, float fallback)
        {
            float f;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : fallback;
        }

        public static Color ToColor(JVal v, Color fallback)
        {
            if (v == null) return fallback;
            if (v.Kind == JKind.Str)
            {
                var s = v.S.Trim();
                if (s.StartsWith("#"))
                {
                    Color c;
                    return ColorUtility.TryParseHtmlString(s, out c) ? c : fallback;
                }
                var parts = s.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                    return new Color(ParseF(parts[0], 0), ParseF(parts[1], 0), ParseF(parts[2], 0), parts.Length > 3 ? ParseF(parts[3], 1) : 1f);
                return fallback;
            }
            if (v.Kind == JKind.Arr)
            {
                var a = v.Arr;
                return new Color(
                    a.Count > 0 ? (float)a[0].AsDouble() : 0,
                    a.Count > 1 ? (float)a[1].AsDouble() : 0,
                    a.Count > 2 ? (float)a[2].AsDouble() : 0,
                    a.Count > 3 ? (float)a[3].AsDouble() : 1f);
            }
            if (v.Kind == JKind.Obj) return new Color((float)v.Num("r", 0), (float)v.Num("g", 0), (float)v.Num("b", 0), (float)v.Num("a", 1));
            return fallback;
        }

        /// <summary>Converts a JSON value into the CLR type a serialized property / field needs.</summary>
        public static object Coerce(Type target, JVal v)
        {
            if (target == null) return null;
            if (v == null || v.IsNull) return target.IsValueType ? Activator.CreateInstance(target) : null;

            if (target == typeof(string)) return v.AsString();
            if (target == typeof(bool)) return v.AsBool();
            if (target == typeof(int)) return v.AsInt();
            if (target == typeof(float)) return (float)v.AsDouble();
            if (target == typeof(double)) return v.AsDouble();
            if (target == typeof(long)) return (long)v.AsDouble();
            if (target == typeof(byte)) return (byte)v.AsInt();
            if (target == typeof(Vector2))
            {
                var a = ToVector3(v, Vector3.zero);
                return new Vector2(a.x, a.y);
            }
            if (target == typeof(Vector3)) return ToVector3(v, Vector3.zero);
            if (target == typeof(Vector4) || target == typeof(Quaternion))
            {
                var a = v.Kind == JKind.Arr ? v.Arr : null;
                if (a != null)
                {
                    var vec = new Vector4(
                        a.Count > 0 ? (float)a[0].AsDouble() : 0,
                        a.Count > 1 ? (float)a[1].AsDouble() : 0,
                        a.Count > 2 ? (float)a[2].AsDouble() : 0,
                        a.Count > 3 ? (float)a[3].AsDouble() : 0);
                    return target == typeof(Quaternion) ? (object)new Quaternion(vec.x, vec.y, vec.z, vec.w) : vec;
                }
                if (v.Kind == JKind.Obj)
                {
                    var q = new Quaternion((float)v.Num("x", 0), (float)v.Num("y", 0), (float)v.Num("z", 0), (float)v.Num("w", 0));
                    return target == typeof(Quaternion) ? (object)q : (object)new Vector4(q.x, q.y, q.z, q.w);
                }
                return target == typeof(Quaternion) ? (object)Quaternion.identity : (object)Vector4.zero;
            }
            if (target == typeof(Color)) return ToColor(v, Color.white);
            if (target == typeof(Color32))
            {
                var c = ToColor(v, Color.white);
                return (Color32)c;
            }
            if (target == typeof(Rect))
            {
                if (v.Kind == JKind.Arr && v.Arr.Count >= 4) return new Rect((float)v.Arr[0].AsDouble(), (float)v.Arr[1].AsDouble(), (float)v.Arr[2].AsDouble(), (float)v.Arr[3].AsDouble());
                return new Rect((float)v.Num("x", 0), (float)v.Num("y", 0), (float)v.Num("width", 1), (float)v.Num("height", 1));
            }
            if (target.IsEnum)
            {
                if (v.Kind == JKind.Str) return Enum.Parse(target, v.S, true);
                return Enum.ToObject(target, v.AsInt());
            }
            if (typeof(Object).IsAssignableFrom(target))
            {
                var s = v.AsString();
                if (string.IsNullOrEmpty(s)) return null;
                // asset path first
                var asset = AssetDatabase.LoadAssetAtPath(s, target);
                if (asset != null) return asset;
                // built-in editor resources such as "Default-Material"
                if (typeof(Material).IsAssignableFrom(target))
                {
                    try
                    {
                        var matName = Path.GetFileName(s);
                        if (!matName.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) matName += ".mat";
                        var builtin = AssetDatabase.GetBuiltinExtraResource<Material>(matName);
                        if (builtin != null) return builtin;
                    }
                    catch { }
                }
                // Resources folder
                try
                {
                    var res = Resources.Load(s, target);
                    if (res != null) return res;
                }
                catch { }
                // scene object reference
                var go = FindGo(s);
                if (go != null)
                {
                    if (target == typeof(GameObject)) return go;
                    var comp = go.GetComponent(target);
                    if (comp != null) return comp;
                }
                return null;
            }
            if (target == typeof(LayerMask)) return (LayerMask)v.AsInt();

            // last resort: try MethodInfo Parse(string) or string ctor
            var parse = target.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (parse != null)
            {
                try { return parse.Invoke(null, new object[] { v.AsString() }); } catch { }
            }
            return null;
        }

        public static bool SetSerializedProperty(SerializedObject so, string propertyPath, JVal value, out string note)
        {
            note = null;
            var prop = so.FindProperty(propertyPath);
            if (prop == null) return false;

            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: prop.intValue = value.AsInt(); break;
                case SerializedPropertyType.LayerMask: prop.intValue = value.AsInt(); break;
                case SerializedPropertyType.Enum: prop.enumValueIndex = ResolveEnumIndex(prop, value); break;
                case SerializedPropertyType.Boolean: prop.boolValue = value.AsBool(); break;
                case SerializedPropertyType.Float: prop.floatValue = (float)value.AsDouble(); break;
                case SerializedPropertyType.String: prop.stringValue = value.AsString(); break;
                case SerializedPropertyType.Color: prop.colorValue = ToColor(value, prop.colorValue); break;
                case SerializedPropertyType.Vector2: prop.vector2Value = (Vector2)Coerce(typeof(Vector2), value); break;
                case SerializedPropertyType.Vector3: prop.vector3Value = ToVector3(value, prop.vector3Value); break;
                case SerializedPropertyType.Vector4: prop.vector4Value = (Vector4)Coerce(typeof(Vector4), value); break;
                case SerializedPropertyType.Quaternion: prop.quaternionValue = (Quaternion)Coerce(typeof(Quaternion), value); break;
                case SerializedPropertyType.Rect: prop.rectValue = (Rect)Coerce(typeof(Rect), value); break;
                case SerializedPropertyType.ObjectReference:
                    var obj = Coerce(prop.objectReferenceValue != null ? prop.objectReferenceValue.GetType() : typeof(Object), value);
                    if (obj == null)
                    {
                        var t = typeof(Object);
                        if (!string.IsNullOrEmpty(value.AsString()))
                        {
                            var go2 = FindGo(value.AsString());
                            if (go2 != null) { prop.objectReferenceValue = go2; break; }
                        }
                        if (prop.objectReferenceValue != null) { note = "could not resolve reference: " + value.AsString(); break; }
                    }
                    prop.objectReferenceValue = (Object)obj;
                    break;
                default:
                    note = "unsupported property type: " + prop.propertyType;
                    return false;
            }
            return true;
        }

        static int ResolveEnumIndex(SerializedProperty prop, JVal value)
        {
            if (value.Kind == JKind.Num) return value.AsInt();
            var names = prop.enumNames;
            var target = value.AsString();
            if (names != null)
            {
                for (int i = 0; i < names.Length; i++)
                    if (string.Equals(names[i], target, StringComparison.OrdinalIgnoreCase)) return i;
            }
            int parsed;
            if (int.TryParse(target, out parsed)) return parsed;
            return prop.enumValueIndex;
        }

        public static string NormPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            return p.Replace('\\', '/');
        }

        public static string ProjectRoot { get { return Directory.GetParent(Application.dataPath).FullName; } }

        public static string ShotsDir
        {
            get
            {
                var d = Path.Combine(ProjectRoot, "Library", "UnityMcpShots");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }
    }

    /// <summary>
    /// Undo and scene-dirty APIs throw while the editor is in play mode, but runtime
    /// inspection and editing is a first-class use case. This wrapper degrades to plain
    /// object operations when playing.
    /// </summary>
    public static class EditUtil
    {
        static bool Playing { get { return EditorApplication.isPlaying; } }

        public static void Record(Object o, string label)
        {
            if (!Playing && o != null) Undo.RecordObject(o, label);
        }

        public static void RegisterCreated(Object o, string label)
        {
            if (!Playing && o != null) Undo.RegisterCreatedObjectUndo(o, label);
        }

        public static void Destroy(Object o)
        {
            if (o == null) return;
            if (Playing) Object.DestroyImmediate(o);
            else Undo.DestroyObjectImmediate(o);
        }

        public static Component AddComponent(GameObject go, Type type)
        {
            if (!Playing) return Undo.AddComponent(go, type);
            return go.AddComponent(type);
        }

        public static T AddComponent<T>(GameObject go) where T : Component
        {
            if (!Playing) return Undo.AddComponent<T>(go);
            return go.AddComponent<T>();
        }

        public static void MarkDirty(UnityEngine.SceneManagement.Scene s)
        {
            if (!Playing && s.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s);
        }

        public static void MarkDirty(GameObject go)
        {
            if (go != null) MarkDirty(go.scene);
        }

        public static void MarkAllDirty()
        {
            if (!Playing) UnityEditor.SceneManagement.EditorSceneManager.MarkAllScenesDirty();
        }
    }
}
