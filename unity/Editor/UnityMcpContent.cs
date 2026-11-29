// Unity MCP Bridge - animation, UI, and timeline authoring.
// uGUI and Timeline are accessed through reflection so this package compiles in projects
// that do not install com.unity.ugui / com.unity.timeline.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    public static class ContentTools
    {
        // ---------------- shared helpers ----------------

        static Type FindType(string fullName)
        {
            var t = Type.GetType(fullName);
            if (t != null) return t;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    t = asm.GetType(fullName, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        static Component AddComponentOf(GameObject go, Type t)
        {
            if (t == null) return null;
            return EditUtil.AddComponent(go, t);
        }

        static SerializedProperty Prop(SerializedObject so, string name)
        {
            return so.FindProperty(name) ?? so.FindProperty("m_" + name);
        }

        static void Apply(SerializedObject so)
        {
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static Font BuiltinFont()
        {
            Font f = null;
            try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
            if (f == null) { try { f = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { } }
            if (f == null) f = Font.CreateDynamicFontFromOSFont("Arial", 16);
            return f;
        }

        static string EnsureDir(string assetPath)
        {
            var full = Path.Combine(ObjectUtil.ProjectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return full;
        }

        // ---------------- animation ----------------

        static string NormAnimProperty(string p)
        {
            if (string.IsNullOrEmpty(p)) return "m_LocalPosition.x";
            var lower = p.ToLowerInvariant();
            string axis = null;
            if (lower.EndsWith(".x") || lower.EndsWith(".y") || lower.EndsWith(".z") || lower.EndsWith(".w"))
            {
                axis = lower.Substring(lower.Length - 1);
                lower = lower.Substring(0, lower.Length - 2);
            }
            var map = new Dictionary<string, string>
            {
                { "position", "m_LocalPosition" },
                { "localposition", "m_LocalPosition" },
                { "scale", "m_LocalScale" },
                { "localscale", "m_LocalScale" },
                { "rotation", "localEulerAnglesRaw" },
                { "eulerangles", "localEulerAnglesRaw" },
                { "localeulerangles", "localEulerAnglesRaw" },
                { "localeuleranglesraw", "localEulerAnglesRaw" },
            };
            string baseProp;
            if (!map.TryGetValue(lower, out baseProp)) baseProp = p;
            return axis != null ? baseProp + "." + axis : baseProp;
        }

        public static object A_Animation(JVal a)
        {
            var action = (a.Str("action", "create_clip") ?? "").ToLowerInvariant();
            var clipPath = ObjectUtil.NormPath(a.Str("clip"));

            if (action == "create_clip")
            {
                if (string.IsNullOrEmpty(clipPath)) throw new Exception("clip required, e.g. Assets/Anim/Spin.anim");
                if (!clipPath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) clipPath += ".anim";
                EnsureDir(clipPath);
                var clip = new AnimationClip();
                clip.frameRate = a.Int("frameRate", 60);
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = a.Bool("loop", false);
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                AssetDatabase.CreateAsset(clip, clipPath);
                AssetDatabase.SaveAssets();
                return new Dictionary<string, object>
                {
                    { "clip", clipPath },
                    { "frameRate", clip.frameRate },
                    { "loop", settings.loopTime },
                    { "hint", "add curves with unity_animation action=add_curve" }
                };
            }

            if (action == "add_curve")
            {
                if (string.IsNullOrEmpty(clipPath)) throw new Exception("clip required");
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
                if (clip == null) throw new Exception("clip not found: " + clipPath);

                var keysVal = a["keys"];
                if (keysVal == null || keysVal.Kind != JKind.Arr || keysVal.Arr.Count == 0)
                    throw new Exception("keys required: [[time,value],[time,value],...]");

                var curve = new AnimationCurve();
                foreach (var k in keysVal.Arr)
                {
                    if (k == null || k.Kind != JKind.Arr || k.Arr.Count < 2) continue;
                    curve.AddKey((float)k.Arr[0].AsDouble(), (float)k.Arr[1].AsDouble());
                }

                var targetPath = a.Str("targetPath", "");
                var prop = NormAnimProperty(a.Str("property", "localPosition.x"));
                var binding = EditorCurveBinding.FloatCurve(targetPath ?? "", typeof(Transform), prop);
                AnimationUtility.SetEditorCurve(clip, binding, curve);
                EditorUtility.SetDirty(clip);
                AssetDatabase.SaveAssets();

                return new Dictionary<string, object>
                {
                    { "clip", clipPath },
                    { "targetPath", targetPath ?? "" },
                    { "property", prop },
                    { "keys", curve.length },
                    { "duration", curve.length > 0 ? curve.keys[curve.length - 1].time : 0f }
                };
            }

            if (action == "attach" || action == "play" || action == "stop")
            {
                var go = ObjectUtil.FindGo(a.Str("path"));
                if (go == null) throw new Exception("object not found: " + a.Str("path"));
                var anim = go.GetComponent<Animation>();
                if (anim == null)
                {
                    if (action != "attach") throw new Exception("no Animation component on " + a.Str("path") + "; run action=attach first");
                    anim = EditUtil.AddComponent<Animation>(go);
                }

                if (action == "attach")
                {
                    if (string.IsNullOrEmpty(clipPath)) throw new Exception("clip required for attach");
                    var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
                    if (clip == null) throw new Exception("clip not found: " + clipPath);
                    var notes = new List<string>();
                    // the legacy Animation component ignores non-legacy clips
                    if (!clip.legacy)
                    {
                        clip.legacy = true;
                        EditorUtility.SetDirty(clip);
                        AssetDatabase.SaveAssets();
                        notes.Add("set clip.legacy = true (required by the Animation component)");
                    }
                    anim.AddClip(clip, clip.name);
                    anim.clip = clip;
                    anim.playAutomatically = a.Bool("autoPlay", false);
                    EditUtil.MarkDirty(go.scene);
                    return new Dictionary<string, object>
                    {
                        { "path", ObjectUtil.PathOf(go.transform) },
                        { "attached", clip.name },
                        { "clips", anim.GetClipCount() },
                        { "inPlayMode", EditorApplication.isPlaying },
                        { "notes", notes }
                    };
                }

                if (action == "play")
                {
                    var name = a.Str("name");
                    if (!EditorApplication.isPlaying) throw new Exception("Animation.Play only takes effect in play mode; call unity_playmode action=play first");
                    if (string.IsNullOrEmpty(name)) anim.Play();
                    else anim.Play(name);
                    return new Dictionary<string, object> { { "playing", name ?? "default" }, { "path", ObjectUtil.PathOf(go.transform) } };
                }

                anim.Stop();
                return new Dictionary<string, object> { { "stopped", true }, { "path", ObjectUtil.PathOf(go.transform) } };
            }

            throw new Exception("unknown animation action: " + action + " (create_clip|add_curve|attach|play|stop)");
        }

        // ---------------- uGUI ----------------

        static bool EnsureEventSystem()
        {
            var esType = FindType("UnityEngine.EventSystems.EventSystem");
            if (esType == null) return false;
            if (Object.FindObjectOfType(esType) != null) return false;
            var go = new GameObject("EventSystem");
            EditUtil.RegisterCreated(go, "MCP EventSystem");
            go.AddComponent(esType);
            var inputType = FindType("UnityEngine.EventSystems.StandaloneInputModule");
            if (inputType != null) go.AddComponent(inputType);
            return true;
        }

        public static object A_UI(JVal a)
        {
            var action = (a.Str("action", "canvas") ?? "").ToLowerInvariant();
            var imageType = FindType("UnityEngine.UI.Image");
            if (imageType == null) throw new Exception("uGUI not available: install com.unity.ugui in this project");

            var color = ObjectUtil.ToColor(a["color"], Color.white);
            var size = ObjectUtil.ToVector3(a["size"], new Vector3(200, 50, 0));
            var pos = ObjectUtil.ToVector3(a["position"], Vector3.zero);
            var name = a.Str("name");

            GameObject go;
            if (action == "canvas")
            {
                go = new GameObject(string.IsNullOrEmpty(name) ? "Canvas" : name);
                EditUtil.RegisterCreated(go, "MCP Canvas");
                var canvas = go.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                var scalerType = FindType("UnityEngine.UI.CanvasScaler");
                if (scalerType != null)
                {
                    var scaler = AddComponentOf(go, scalerType);
                    var so = new SerializedObject(scaler);
                    var modeProp = so.FindProperty("m_UiScaleMode");
                    if (modeProp != null) modeProp.intValue = 1; // ScaleWithScreenSize
                    var refRes = so.FindProperty("m_ReferenceResolution");
                    if (refRes != null) refRes.vector2Value = new Vector2(1920, 1080);
                    Apply(so);
                }
                var rayType = FindType("UnityEngine.UI.GraphicRaycaster");
                if (rayType != null) AddComponentOf(go, rayType);
                bool createdEs = EnsureEventSystem();
                EditUtil.MarkDirty(go.scene);
                return new Dictionary<string, object>
                {
                    { "created", ObjectUtil.PathOf(go.transform) },
                    { "path", ObjectUtil.PathOf(go.transform) },
                    { "renderMode", "ScreenSpaceOverlay" },
                    { "eventSystemCreated", createdEs }
                };
            }

            if (action != "text" && action != "image" && action != "button")
                throw new Exception("unknown ui action: " + action + " (canvas|text|image|button)");

            var parentRef = a.Str("parent");
            Transform parent = null;
            if (!string.IsNullOrEmpty(parentRef))
            {
                var p = ObjectUtil.FindGo(parentRef);
                if (p == null) throw new Exception("parent not found: " + parentRef);
                parent = p.transform;
            }
            else
            {
                var canvasType = typeof(Canvas);
                var existing = Object.FindObjectOfType(canvasType);
                if (existing == null) throw new Exception("no Canvas in the scene; run unity_ui action=canvas first, or pass parent");
                parent = ((Component)existing).transform;
            }

            go = new GameObject(string.IsNullOrEmpty(name) ? action : name);
            EditUtil.RegisterCreated(go, "MCP UI " + action);
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.sizeDelta = new Vector2(size.x, size.y);
            rt.anchoredPosition = new Vector2(pos.x, pos.y);
            go.AddComponent<CanvasRenderer>();

            if (action == "text")
            {
                var textType = FindType("UnityEngine.UI.Text");
                var txt = AddComponentOf(go, textType);
                var so = new SerializedObject(txt);
                var p = Prop(so, "Text"); if (p != null) p.stringValue = a.Str("text", "Text");
                var fs = Prop(so, "FontSize"); if (fs != null) fs.intValue = a.Int("fontSize", 24);
                var c = Prop(so, "Color"); if (c != null) c.colorValue = color;
                var f = Prop(so, "Font"); if (f != null) f.objectReferenceValue = BuiltinFont();
                var al = Prop(so, "Alignment"); if (al != null) al.intValue = a.Int("alignment", 4);
                Apply(so);
            }
            else
            {
                var img = AddComponentOf(go, imageType);
                var so = new SerializedObject(img);
                var c = Prop(so, "Color"); if (c != null) c.colorValue = color;
                var spritePath = ObjectUtil.NormPath(a.Str("sprite"));
                if (!string.IsNullOrEmpty(spritePath))
                {
                    var sp = AssetDatabase.LoadAssetAtPath<Sprite>(spritePath);
                    if (sp == null) throw new Exception("sprite not found: " + spritePath + " (import it as Sprite type)");
                    var spProp = Prop(so, "Sprite"); if (spProp != null) spProp.objectReferenceValue = sp;
                }
                Apply(so);

                if (action == "button")
                {
                    var btnType = FindType("UnityEngine.UI.Button");
                    if (btnType == null) throw new Exception("UnityEngine.UI.Button not found");
                    var btn = AddComponentOf(go, btnType);
                    var btnSo = new SerializedObject(btn);
                    var target = Prop(btnSo, "TargetGraphic") ?? Prop(btnSo, "m_TargetGraphic");
                    if (target == null)
                    {
                        var it = btnType.GetProperty("targetGraphic", BindingFlags.Public | BindingFlags.Instance);
                        if (it != null) it.SetValue(btn, img, null);
                    }
                    else target.objectReferenceValue = img;
                    Apply(btnSo);
                    EditorUtility.SetDirty(btn);

                    if (!string.IsNullOrEmpty(a.Str("label")))
                    {
                        var labelGo = new GameObject("Label");
                        EditUtil.RegisterCreated(labelGo, "MCP UI label");
                        var lrt = labelGo.AddComponent<RectTransform>();
                        lrt.SetParent(rt, false);
                        lrt.anchorMin = Vector2.zero;
                        lrt.anchorMax = Vector2.one;
                        lrt.offsetMin = Vector2.zero;
                        lrt.offsetMax = Vector2.zero;
                        labelGo.AddComponent<CanvasRenderer>();
                        var lt = AddComponentOf(labelGo, FindType("UnityEngine.UI.Text"));
                        var lso = new SerializedObject(lt);
                        var lp = Prop(lso, "Text"); if (lp != null) lp.stringValue = a.Str("label");
                        var lc = Prop(lso, "Color"); if (lc != null) lc.colorValue = Color.black;
                        var lf = Prop(lso, "Font"); if (lf != null) lf.objectReferenceValue = BuiltinFont();
                        var la = Prop(lso, "Alignment"); if (la != null) la.intValue = 4;
                        Apply(lso);
                    }
                }
            }

            EditUtil.MarkDirty(go.scene);
            return new Dictionary<string, object>
            {
                { "created", ObjectUtil.PathOf(go.transform) },
                { "path", ObjectUtil.PathOf(go.transform) },
                { "size", new Vector3(rt.sizeDelta.x, rt.sizeDelta.y, 0) },
                { "components", go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).ToArray() }
            };
        }

        // ---------------- timeline ----------------

        public static object A_Timeline(JVal a)
        {
            var action = (a.Str("action", "create") ?? "").ToLowerInvariant();
            var timelineType = FindType("UnityEngine.Timeline.TimelineAsset");
            if (timelineType == null)
                throw new Exception("Timeline not available: install com.unity.timeline, or use unity_animation for clip-based animation");
            var trackAssetType = FindType("UnityEngine.Timeline.TrackAsset");

            var path = ObjectUtil.NormPath(a.Str("path"));
            if (string.IsNullOrEmpty(path)) throw new Exception("path required, e.g. Assets/Anim/Cutscene.playable");
            if (!path.EndsWith(".playable", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                path += ".playable";

            if (action == "create")
            {
                var existing = AssetDatabase.LoadAssetAtPath(path, timelineType);
                if (existing != null && !a.Bool("overwrite", false))
                    return new Dictionary<string, object> { { "exists", true }, { "timeline", path } };
                EnsureDir(path);
                var asset = ScriptableObject.CreateInstance(timelineType);
                AssetDatabase.CreateAsset(asset, path);
                AssetDatabase.SaveAssets();
                return new Dictionary<string, object>
                {
                    { "timeline", path },
                    { "duration", timelineType.GetProperty("duration") != null ? timelineType.GetProperty("duration").GetValue(asset, null) : null },
                    { "hint", "bind it to an object with action=bind" }
                };
            }

            var tl = AssetDatabase.LoadAssetAtPath(path, timelineType);
            if (tl == null) throw new Exception("timeline not found: " + path + " (create it first)");

            if (action == "add_track")
            {
                var kind = (a.Str("kind", "animation") ?? "animation").ToLowerInvariant();
                var map = new Dictionary<string, string>
                {
                    { "animation", "UnityEngine.Timeline.AnimationTrack" },
                    { "audio", "UnityEngine.Timeline.AudioTrack" },
                    { "activation", "UnityEngine.Timeline.ActivationTrack" },
                    { "group", "UnityEngine.Timeline.GroupTrack" },
                };
                string full;
                if (!map.TryGetValue(kind, out full)) throw new Exception("unknown track kind: " + kind + " (animation|audio|activation|group)");
                var trackType = FindType(full);
                if (trackType == null) throw new Exception("track type not found: " + full);

                var create = timelineType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "CreateTrack" && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Type));
                if (create == null) throw new Exception("TimelineAsset.CreateTrack(Type, TrackAsset, string) not found on this Unity version");
                var track = create.Invoke(tl, new object[] { trackType, null, a.Str("name", kind) });
                EditorUtility.SetDirty(tl);
                AssetDatabase.SaveAssets();
                return new Dictionary<string, object>
                {
                    { "timeline", path },
                    { "track", a.Str("name", kind) },
                    { "kind", kind },
                    { "trackType", track != null ? track.GetType().Name : null }
                };
            }

            if (action == "bind")
            {
                var go = ObjectUtil.FindGo(a.Str("target"));
                if (go == null) throw new Exception("target object not found: " + a.Str("target"));
                var directorType = FindType("UnityEngine.Playables.PlayableDirector");
                if (directorType == null) throw new Exception("PlayableDirector not found (com.unity.director module missing)");
                var director = go.GetComponent(directorType);
                if (director == null)
                {
                    // AddComponent returns null when the component is already there, so re-read
                    go.AddComponent(directorType);
                    director = go.GetComponent(directorType);
                }
                if (director == null) throw new Exception("could not add or find a PlayableDirector on " + a.Str("target"));
                var prop = directorType.GetProperty("playableAsset");
                if (prop == null) throw new Exception("PlayableDirector.playableAsset property not found on this Unity version");
                try
                {
                    prop.SetValue(director, tl, null);
                }
                catch (Exception e)
                {
                    var inner = (e is TargetInvocationException && e.InnerException != null) ? e.InnerException : e;
                    throw new Exception("could not assign the timeline to PlayableDirector: " + inner.Message);
                }
                EditorUtility.SetDirty(director);
                EditUtil.MarkDirty(go.scene);
                return new Dictionary<string, object>
                {
                    { "bound", path },
                    { "to", ObjectUtil.PathOf(go.transform) },
                    { "director", "PlayableDirector" }
                };
            }

            if (action == "play" || action == "stop" || action == "pause")
            {
                var go = ObjectUtil.FindGo(a.Str("target"));
                if (go == null) throw new Exception("target object not found: " + a.Str("target"));
                var directorType = FindType("UnityEngine.Playables.PlayableDirector");
                var director = directorType == null ? null : go.GetComponent(directorType);
                if (director == null) throw new Exception("no PlayableDirector on " + a.Str("target") + "; run action=bind first");
                if (!EditorApplication.isPlaying) throw new Exception("playback only runs in play mode; call unity_playmode action=play first");
                directorType.GetMethod(action == "play" ? "Play" : action == "pause" ? "Pause" : "Stop").Invoke(director, null);
                return new Dictionary<string, object> { { "action", action }, { "target", ObjectUtil.PathOf(go.transform) } };
            }

            throw new Exception("unknown timeline action: " + action + " (create|add_track|bind|play|pause|stop)");
        }
    }
}
