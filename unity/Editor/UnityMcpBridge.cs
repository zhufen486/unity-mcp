// Unity MCP Bridge - local HTTP/TCP bridge that exposes editor actions to an MCP server.
// ASCII only. Requires Unity 2019.4+ (tested on 6000.0.84f1). Editor-only.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    [InitializeOnLoad]
    public static class UnityMcpBridge
    {
        public const int DefaultPort = 17653;
        public const string PortPrefKey = "UnityMcp.Port";
        public const string AutoStartPrefKey = "UnityMcp.AutoStart";
        public const string BindPrefKey = "UnityMcp.Bind";
        public const string TokenPrefKey = "UnityMcp.Token";

        public static string BindAddress { get { return EditorPrefs.GetString(BindPrefKey, "127.0.0.1"); } }
        // EditorPrefs is main-thread only, so the token is read once on Start and cached for
        // the worker threads that handle requests.
        static volatile string _tokenCache = "";
        public static string AuthToken { get { return _tokenCache; } }

        public static int Port { get; private set; }
        public static bool IsRunning { get { return _running; } }
        public static string LastError { get; private set; }

        static TcpListener _listener;
        static volatile bool _running;
        static bool _startAttempted;
        static int _mainThreadId;
        static readonly ConcurrentQueue<Action> _mainQueue = new ConcurrentQueue<Action>();

        static UnityMcpBridge()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            try
            {
                // Application.* is main-thread only; workers need these cached
                ScriptRunner.ContentsPath = Path.GetFullPath(EditorApplication.applicationContentsPath);
                ScriptRunner.ProjectRoot = Path.GetDirectoryName(Application.dataPath);
            }
            catch { }
            LogBuffer.Init();
            bool autoStart = EditorPrefs.GetBool(AutoStartPrefKey, true);
            EditorApplication.update += Pump;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            if (!autoStart) _startAttempted = true;
            else
            {
                _startAttempted = true;
                Start();
            }
        }

        static bool IsMainThread { get { return Thread.CurrentThread.ManagedThreadId == _mainThreadId; } }

        static void Pump()
        {
            if (!_startAttempted)
            {
                _startAttempted = true;
                Start();
            }
            Action job;
            int guard = 0;
            while (guard++ < 32 && _mainQueue.TryDequeue(out job))
            {
                try { job(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        public static void Start()
        {
            if (_running) return;
            _tokenCache = EditorPrefs.GetString(TokenPrefKey, "") ?? "";
            IPAddress bind;
            var bindText = BindAddress;
            if (!IPAddress.TryParse(bindText, out bind))
            {
                LastError = "invalid bind address: " + bindText + " (use 127.0.0.1 or 0.0.0.0)";
                Debug.LogError("[UnityMcp] " + LastError);
                return;
            }
            int preferred = EditorPrefs.GetInt(PortPrefKey, DefaultPort);
            for (int p = preferred; p < preferred + 40; p++)
            {
                try
                {
                    var listener = new TcpListener(bind, p);
                    listener.ExclusiveAddressUse = false;
                    listener.Start();
                    _listener = listener;
                    Port = p;
                    _running = true;
                    var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "UnityMcpBridge:" + p };
                    thread.Start();
                    EditorPrefs.SetInt(PortPrefKey, p);
                    WritePortFile();
                    LastError = null;
                    Debug.Log("[UnityMcp " + Stamp + "] bridge listening on http://" + bindText + ":" + p + " (" + McpTools.All.Count + " tools" +
                              (string.IsNullOrEmpty(AuthToken) ? "" : ", token required") + ")");
                    return;
                }
                catch (SocketException)
                {
                    // port busy, try next
                }
                catch (Exception e)
                {
                    // a stale listener from a previous domain can hold a port in a way that
                    // surprises the socket layer; keep trying the rest of the range instead
                    LastError = e.Message;
                    Debug.LogWarning("[UnityMcp] port " + p + " failed: " + e.Message);
                }
            }
            LastError = "no free port in range " + preferred + ".." + (preferred + 39);
            Debug.LogError("[UnityMcp] " + LastError);
        }

        static string Stamp { get { return DateTime.Now.ToString("HH:mm:ss.fff"); } }

        public static void Stop()
        {
            var l = _listener;
            _running = false;
            if (l == null) return;
            try { l.Server.Close(0); } catch { }
            try { l.Stop(); } catch { }
            _listener = null;
            Debug.Log("[UnityMcp " + Stamp + "] bridge stopped");
        }

        public static void Restart()
        {
            Stop();
            Thread.Sleep(150);
            Start();
        }

        static void WritePortFile()
        {
            try
            {
                var info = new Dictionary<string, object>
                {
                    { "port", Port },
                    { "bind", BindAddress },
                    { "requiresToken", !string.IsNullOrEmpty(AuthToken) },
                    { "pid", System.Diagnostics.Process.GetCurrentProcess().Id },
                    { "project", ObjectUtil.ProjectRoot },
                    { "unityVersion", Application.unityVersion },
                    { "tools", McpTools.All.Count }
                };
                File.WriteAllText(Path.Combine(ObjectUtil.ProjectRoot, "Temp", "UnityMcpBridge.json"), JsonOut.Write(info));
            }
            catch { }
        }

        /// <summary>Runs a delegate on the Unity main thread and returns its value.</summary>
        public static T RunOnMain<T>(Func<T> fn, int timeoutMs = 120000)
        {
            if (IsMainThread) return fn();
            T result = default(T);
            Exception error = null;
            using (var done = new ManualResetEventSlim(false))
            {
                _mainQueue.Enqueue(() =>
                {
                    try { result = fn(); }
                    catch (Exception e) { error = e; }
                    finally { done.Set(); }
                });
                if (!done.Wait(timeoutMs))
                    throw new TimeoutException("unity main thread did not respond within " + timeoutMs + "ms (editor busy, compiling, or a modal dialog is open)");
            }
            if (error != null) throw new Exception(error.Message, error);
            return result;
        }

        static void AcceptLoop()
        {
            var listener = _listener;
            Debug.Log("[UnityMcp " + Stamp + "] accept loop start (port " + Port + ")");
            while (_running && listener != null)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (Exception e)
                {
                    Debug.LogWarning("[UnityMcp " + Stamp + "] accept loop stop: " + e.GetType().Name + " " + e.Message);
                    break;
                }
                var c = client;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Handle(c); }
                    catch (Exception e) { Debug.LogError("[UnityMcp " + Stamp + "] handle crashed: " + e); }
                });
            }
            Debug.Log("[UnityMcp " + Stamp + "] accept loop exit");
        }

        class HttpReq
        {
            public string Method;
            public string Path;
            public string Body;
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        static void Handle(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 30000;
                    var stream = client.GetStream();
                    var req = ReadRequest(stream);
                    if (req == null) { Respond(stream, 400, "{\"ok\":false,\"error\":\"malformed http request\"}"); return; }

                    var route = req.Path.Split('?')[0];

                    // optional shared-secret guard, for when the bridge is bound beyond loopback
                    var token = AuthToken;
                    if (!string.IsNullOrEmpty(token) && route != "/ping" && route != "/health")
                    {
                        string given;
                        req.Headers.TryGetValue("x-mcp-token", out given);
                        if (!string.Equals(given, token, StringComparison.Ordinal))
                        {
                            Respond(stream, 401, "{\"ok\":false,\"error\":\"invalid or missing x-mcp-token\"}");
                            return;
                        }
                    }

                    if (req.Method == "GET" && (route == "/ping" || route == "/health"))
                    {
                        var payload = RunOnMain(() => JsonOut.Write(new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "service", "UnityMcpBridge" },
                            { "port", Port },
                            { "pid", System.Diagnostics.Process.GetCurrentProcess().Id },
                            { "unityVersion", Application.unityVersion },
                            { "project", ObjectUtil.ProjectRoot },
                            { "product", Application.productName },
                            { "shotDir", ObjectUtil.ShotsDir },
                            { "isPlaying", EditorApplication.isPlaying },
                            { "tools", McpTools.All.Count }
                        }));
                        Respond(stream, 200, payload);
                        return;
                    }

                    if (req.Method == "GET" && route == "/tools")
                    {
                        var payload = RunOnMain(() => JsonOut.Write(BuildToolList()));
                        Respond(stream, 200, payload);
                        return;
                    }

                    if (req.Method == "POST" && route == "/call")
                    {
                        var payload = HandleCall(req.Body);
                        Respond(stream, 200, payload);
                        return;
                    }

                    if (req.Method == "OPTIONS")
                    {
                        Respond(stream, 204, "");
                        return;
                    }

                    Respond(stream, 404, "{\"ok\":false,\"error\":\"no route: " + Escape(route) + "\"}");
                }
            }
            catch (Exception e)
            {
                Debug.LogError("[UnityMcp " + Stamp + "] request failed: " + e);
                try
                {
                    var s = client.GetStream();
                    Respond(s, 500, "{\"ok\":false,\"error\":" + JsonOut.Write("bridge exception: " + e.Message) + "}");
                }
                catch { }
            }
        }

        static object BuildToolList()
        {
            var list = new List<object>();
            foreach (var t in McpTools.All)
                list.Add(new Dictionary<string, object> { { "name", t.Name }, { "description", t.Description }, { "inputSchema", t.Schema } });
            return new Dictionary<string, object> { { "ok", true }, { "tools", list } };
        }

        static string HandleCall(string body)
        {
            string toolName = null;
            try
            {
                var root = JVal.Parse(body ?? "");
                toolName = root.Str("tool");
                var args = root["args"] ?? JVal.NewObj();
                if (string.IsNullOrEmpty(toolName))
                    return "{\"ok\":false,\"error\":\"missing 'tool' field\"}";

                var started = DateTime.UtcNow;
                var def = McpTools.Find(toolName);

                // Compile-style tools do their heavy work on this worker thread and hop to the
                // main thread only for the parts that touch Unity.
                if (def != null && def.OffMainThread)
                {
                    var result = def.Handler(args);
                    return RunOnMain(() => JsonOut.Write(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "tool", toolName },
                        { "result", result },
                        { "ms", (int)(DateTime.UtcNow - started).TotalMilliseconds }
                    }));
                }

                var json = RunOnMain(() =>
                {
                    var result = McpTools.Run(toolName, args);
                    return JsonOut.Write(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "tool", toolName },
                        { "result", result },
                        { "ms", (int)(DateTime.UtcNow - started).TotalMilliseconds }
                    });
                });
                return json;
            }
            catch (Exception e)
            {
                var inner = e.InnerException ?? e;
                return JsonOut.Write(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "tool", toolName },
                    { "error", inner.Message },
                    { "type", inner.GetType().Name }
                });
            }
        }

        static HttpReq ReadRequest(NetworkStream stream)
        {
            var buffer = new List<byte>(8192);
            var one = new byte[1];
            int headerEnd = -1;

            // read headers byte by byte until \r\n\r\n (requests are small)
            while (headerEnd < 0)
            {
                int n;
                try { n = stream.Read(one, 0, 1); } catch { return null; }
                if (n <= 0) break;
                buffer.Add(one[0]);
                int c = buffer.Count;
                if (c >= 4 && buffer[c - 4] == 13 && buffer[c - 3] == 10 && buffer[c - 2] == 13 && buffer[c - 1] == 10)
                {
                    headerEnd = c;
                    break;
                }
                if (c > 65536) return null;
            }
            if (headerEnd < 0) return null;

            var headerText = Encoding.ASCII.GetString(buffer.ToArray(), 0, headerEnd);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return null;

            var req = new HttpReq { Method = parts[0].ToUpperInvariant(), Path = parts[1], Body = "" };
            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                var key = line.Substring(0, idx).Trim().ToLowerInvariant();
                var val = line.Substring(idx + 1).Trim();
                req.Headers[key] = val;
                if (key == "content-length")
                {
                    int.TryParse(val, out contentLength);
                }
            }

            if (contentLength > 0)
            {
                var bodyBytes = new byte[contentLength];
                int read = 0;
                while (read < contentLength)
                {
                    int n;
                    try { n = stream.Read(bodyBytes, read, contentLength - read); } catch { return null; }
                    if (n <= 0) break;
                    read += n;
                }
                req.Body = Encoding.UTF8.GetString(bodyBytes, 0, read);
            }
            return req;
        }

        static void Respond(NetworkStream stream, int status, string json)
        {
            var body = Encoding.UTF8.GetBytes(json ?? "");
            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(status).Append(' ').Append(StatusText(status)).Append("\r\n");
            head.Append("Content-Type: application/json; charset=utf-8\r\n");
            head.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            head.Append("Access-Control-Allow-Origin: *\r\n");
            head.Append("Access-Control-Allow-Headers: content-type\r\n");
            head.Append("Access-Control-Allow-Methods: GET,POST,OPTIONS\r\n");
            head.Append("Cache-Control: no-store\r\n");
            head.Append("Connection: close\r\n\r\n");
            var headBytes = Encoding.ASCII.GetBytes(head.ToString());
            try
            {
                stream.Write(headBytes, 0, headBytes.Length);
                if (body.Length > 0) stream.Write(body, 0, body.Length);
                stream.Flush();
            }
            catch { }
        }

        static string StatusText(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 404: return "Not Found";
                case 500: return "Internal Server Error";
                default: return "OK";
            }
        }

        static string Escape(string s)
        {
            var sb = new StringBuilder();
            JsonOut.WriteString(sb, s);
            return sb.ToString();
        }
    }

    /// <summary>Ring buffer fed by Unity's log callback, queried through unity_console.</summary>
    public static class LogBuffer
    {
        const int Max = 2000;
        static readonly object Lock = new object();
        static readonly List<Dictionary<string, object>> Items = new List<Dictionary<string, object>>();
        static bool _init;

        public static void Init()
        {
            if (_init) return;
            _init = true;
            Application.logMessageReceivedThreaded -= OnLog;
            Application.logMessageReceivedThreaded += OnLog;
        }

        static void OnLog(string message, string stackTrace, LogType type)
        {
            string level;
            switch (type)
            {
                case LogType.Warning: level = "warning"; break;
                case LogType.Error:
                case LogType.Exception:
                case LogType.Assert: level = "error"; break;
                default: level = "log"; break;
            }
            var entry = new Dictionary<string, object>
            {
                { "time", DateTime.Now.ToString("HH:mm:ss.fff") },
                { "level", level },
                { "message", message },
                { "stack", string.IsNullOrEmpty(stackTrace) || stackTrace.Length < 400 ? stackTrace : stackTrace.Substring(0, 400) }
            };
            lock (Lock)
            {
                Items.Add(entry);
                if (Items.Count > Max) Items.RemoveRange(0, Items.Count - Max);
            }
        }

        public static List<Dictionary<string, object>> Snapshot(int limit, string level)
        {
            var list = new List<Dictionary<string, object>>();
            lock (Lock)
            {
                for (int i = Items.Count - 1; i >= 0 && list.Count < limit; i--)
                {
                    var e = Items[i];
                    if (level != "all" && level != null && !string.Equals((string)e["level"], level, StringComparison.OrdinalIgnoreCase))
                        continue;
                    list.Add(e);
                }
            }
            list.Reverse();
            return list;
        }

        public static void Clear()
        {
            lock (Lock) Items.Clear();
        }
    }
}
