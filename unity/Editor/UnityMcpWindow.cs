// Unity MCP Bridge - editor window (status, port, one-click config copy, workflow studio link).
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    public class UnityMcpWindow : EditorWindow
    {
        const string StudioUrl = "http://127.0.0.1:17800/";
        Vector2 _scroll;
        string _portInput = "";
        string _bindInput = "127.0.0.1";
        string _tokenInput = "";
        bool _autoStart = true;

        [MenuItem("Tools/Unity MCP/Bridge Window", false, 1)]
        public static void Open()
        {
            var w = GetWindow<UnityMcpWindow>("Unity MCP");
            w.minSize = new Vector2(380, 320);
            w.Show();
        }

        [MenuItem("Tools/Unity MCP/Open Workflow Studio", false, 2)]
        public static void OpenStudio()
        {
            Application.OpenURL(StudioUrl);
        }

        void OnEnable()
        {
            _portInput = EditorPrefs.GetInt(UnityMcpBridge.PortPrefKey, UnityMcpBridge.DefaultPort).ToString();
            _autoStart = EditorPrefs.GetBool(UnityMcpBridge.AutoStartPrefKey, true);
            _bindInput = EditorPrefs.GetString(UnityMcpBridge.BindPrefKey, "127.0.0.1");
            _tokenInput = EditorPrefs.GetString(UnityMcpBridge.TokenPrefKey, "");
        }

        void OnGUI()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Unity MCP Bridge", EditorStyles.boldLabel);
            EditorGUILayout.Space(2);

            var running = UnityMcpBridge.IsRunning;
            var dot = running ? "\u25CF" : "\u25CB";
            EditorGUILayout.LabelField(dot + (running ? "  running on 127.0.0.1:" + UnityMcpBridge.Port : "  stopped"));

            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.TextField("Unity", Application.unityVersion);
                EditorGUILayout.TextField("Project", ObjectUtil.ProjectRoot);
                EditorGUILayout.TextField("Tools", McpTools.All.Count.ToString());
                EditorGUILayout.TextField("Play mode", EditorApplication.isPlaying ? "yes" : "no");
            }

            if (!string.IsNullOrEmpty(UnityMcpBridge.LastError))
                EditorGUILayout.HelpBox(UnityMcpBridge.LastError, MessageType.Warning);

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (running)
                {
                    if (GUILayout.Button("Stop")) UnityMcpBridge.Stop();
                }
                else
                {
                    if (GUILayout.Button("Start")) UnityMcpBridge.Start();
                }
                if (GUILayout.Button("Restart")) UnityMcpBridge.Restart();
                if (GUILayout.Button("Copy MCP config")) CopyConfig();
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Settings", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                _portInput = EditorGUILayout.TextField("Preferred port", _portInput);
                if (GUILayout.Button("Apply", GUILayout.Width(64)))
                {
                    int p;
                    if (int.TryParse(_portInput, out p) && p > 1024 && p < 65535)
                    {
                        EditorPrefs.SetInt(UnityMcpBridge.PortPrefKey, p);
                        UnityMcpBridge.Restart();
                    }
                }
            }
            bool newAuto = EditorGUILayout.Toggle("Start with editor", _autoStart);
            if (newAuto != _autoStart)
            {
                _autoStart = newAuto;
                EditorPrefs.SetBool(UnityMcpBridge.AutoStartPrefKey, newAuto);
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Network", EditorStyles.boldLabel);
            _bindInput = EditorGUILayout.TextField("Bind address", _bindInput);
            EditorGUILayout.HelpBox("127.0.0.1 keeps it local. 0.0.0.0 exposes the bridge to your LAN - set a token in that case.", MessageType.None);
            _tokenInput = EditorGUILayout.TextField("Token", _tokenInput);
            if (GUILayout.Button("Apply network settings"))
            {
                EditorPrefs.SetString(UnityMcpBridge.BindPrefKey, (_bindInput ?? "127.0.0.1").Trim());
                EditorPrefs.SetString(UnityMcpBridge.TokenPrefKey, (_tokenInput ?? "").Trim());
                UnityMcpBridge.Restart();
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Visual workflow", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Start the Node server, then open the workflow studio in a browser to drag tool nodes into a graph and run them against this editor.", MessageType.None);
            if (GUILayout.Button("Open Workflow Studio")) Application.OpenURL(StudioUrl);

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Quick check", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Ping self")) RunQuick("unity_status", JVal.NewObj());
            }
        }

        void CopyConfig()
        {
            var server = Path.Combine(ObjectUtil.ProjectRoot, "unity-mcp", "server", "unity-mcp-server.mjs");
            var config = "{\n  \"mcpServers\": {\n    \"unity\": {\n      \"command\": \"node\",\n      \"args\": [" +
                         JsonOut.Write(server) + ", \"--stdio\"]\n    }\n  }\n}";
            EditorGUIUtility.systemCopyBuffer = config;
            Debug.Log("[UnityMcp] MCP config copied to clipboard:\n" + config);
            ShowNotification(new GUIContent("MCP config copied"));
        }

        void RunQuick(string tool, JVal args)
        {
            try
            {
                var r = McpTools.Run(tool, args);
                Debug.Log("[UnityMcp] " + tool + " -> " + JsonOut.Write(r));
            }
            catch (Exception e)
            {
                Debug.LogError("[UnityMcp] " + tool + " failed: " + e.Message);
            }
        }
    }
}
