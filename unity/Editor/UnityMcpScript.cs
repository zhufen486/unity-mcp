// Unity MCP Bridge - compiles and runs C# snippets against the live editor.
//
// Compilation is pure file + process work, so it runs on the calling worker thread.
// Only the compiled entry point executes on the Unity main thread. That keeps a slow
// compiler from freezing the editor.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityMcp
{
    public class ExecResult
    {
        public int ExitCode;
        public string StdOut;
        public string StdErr;
    }

    public static class ScriptRunner
    {
        const string DefaultUsings =
            "System;System.Collections.Generic;System.Linq;System.Text;" +
            "UnityEngine;UnityEditor;UnityEngine.SceneManagement";

        // cached on the main thread at startup: Application.dataPath is not safe off-main
        public static string ContentsPath = "";
        public static string ProjectRoot = "";

        public static object RunCSharp(JVal a)
        {
            string code = a.Str("code");
            string source = a.Str("source");
            if (string.IsNullOrEmpty(code) && string.IsNullOrEmpty(source))
                throw new Exception("provide `code` (method body, auto-wrapped) or `source` (complete file)");

            string usings = a.Str("usings", DefaultUsings);
            string entryType = a.Str("type");
            string entryMethod = a.Str("method", "Run");
            if (string.IsNullOrEmpty(source)) source = BuildSource(code, usings);

            var dir = Path.Combine(Path.GetTempPath(), "UnityMcpScript");
            Directory.CreateDirectory(dir);
            string id = "McpScript_" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string srcPath = Path.Combine(dir, id + ".cs");
            string dllPath = Path.Combine(dir, id + ".dll");
            string rspPath = Path.Combine(dir, id + ".rsp");
            File.WriteAllText(srcPath, source, new UTF8Encoding(false));

            var dotnet = Path.Combine(ContentsPath, "NetCoreRuntime", "dotnet.exe");
            var csc = Path.Combine(ContentsPath, "DotNetSdkRoslyn", "csc.dll");
            if (!File.Exists(dotnet)) throw new Exception("dotnet runtime not found: " + dotnet);
            if (!File.Exists(csc)) throw new Exception("Roslyn compiler not found: " + csc);

            var refs = BuildReferences(a);
            File.WriteAllText(rspPath, BuildRsp(dllPath, srcPath, refs), new UTF8Encoding(false));

            var started = DateTime.UtcNow;
            var exec = ExecProcess(dotnet, "\"" + csc + "\" @" + Quote(rspPath), Math.Max(10000, a.Int("compileTimeoutMs", 120000)));
            int compileMs = (int)(DateTime.UtcNow - started).TotalMilliseconds;

            if (exec.ExitCode != 0 || !File.Exists(dllPath))
            {
                var errors = ParseDiagnostics(exec.StdOut + "\n" + exec.StdErr);
                throw new Exception("compile failed (" + compileMs + "ms):\n" + string.Join("\n", errors.ToArray()));
            }

            Assembly asm;
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(dllPath);
                asm = Assembly.Load(bytes);
            }
            catch (Exception e)
            {
                throw new Exception("compiled but could not load the assembly: " + e.Message);
            }

            Type type = null;
            if (!string.IsNullOrEmpty(entryType))
                type = asm.GetType(entryType) ?? asm.GetTypes().FirstOrDefault(t => t.Name == entryType);
            if (type == null)
                type = asm.GetTypes().FirstOrDefault(t => t.GetMethod(entryMethod, BindingFlags.Public | BindingFlags.Static) != null);
            if (type == null)
                throw new Exception("no entry type found. Provide `type`, or make sure the source has a public static " + entryMethod + "().");

            var method = type.GetMethod(entryMethod, BindingFlags.Public | BindingFlags.Static);
            if (method == null)
                throw new Exception("type " + type.FullName + " has no public static " + entryMethod + "()");

            var entry = new EntryCall { Type = type, Method = method, CompileMs = compileMs, DllPath = dllPath, SourcePath = srcPath };
            // the snippet touches Unity APIs, so the invocation itself belongs on the main thread
            return UnityMcpBridge.RunOnMain(() => InvokeEntry(entry), 180000);
        }

        class EntryCall
        {
            public Type Type;
            public MethodInfo Method;
            public int CompileMs;
            public string DllPath;
            public string SourcePath;
        }

        static object InvokeEntry(EntryCall e)
        {
            var logs = new List<Dictionary<string, object>>();
            Application.LogCallback sink = (msg, stack, lvl) =>
            {
                if (logs.Count < 200)
                    logs.Add(new Dictionary<string, object> { { "level", lvl.ToString().ToLowerInvariant() }, { "message", msg } });
            };
            Application.logMessageReceived += sink;
            object returned;
            var runStart = DateTime.UtcNow;
            try
            {
                returned = e.Method.Invoke(null, null);
            }
            catch (TargetInvocationException tie)
            {
                var inner = tie.InnerException ?? tie;
                throw new Exception("runtime error: " + inner.Message + "\n" + Trim(inner.StackTrace, 1200));
            }
            finally
            {
                Application.logMessageReceived -= sink;
            }
            int runMs = (int)(DateTime.UtcNow - runStart).TotalMilliseconds;
            EditUtil.MarkAllDirty();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "type", e.Type.FullName },
                { "method", e.Method.Name },
                { "compileMs", e.CompileMs },
                { "runMs", runMs },
                { "dll", e.DllPath },
                { "returned", returned },
                { "logs", logs }
            };
        }

        static string BuildSource(string code, string usings)
        {
            var sb = new StringBuilder();
            foreach (var u in (usings ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                sb.Append("using ").Append(u.Trim()).Append(";\n");
            sb.Append("using Object = UnityEngine.Object;\n");
            sb.Append("namespace McpScript {\n");
            sb.Append("  public static class Program {\n");
            sb.Append("    public static object Run() {\n");
            sb.Append(code ?? "");
            if (!Regex.IsMatch(code ?? "", @"\breturn\b")) sb.Append("\n      return null;\n");
            sb.Append("    }\n  }\n}\n");
            return sb.ToString();
        }

        static List<string> BuildReferences(JVal a)
        {
            var refs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = p =>
            {
                if (!string.IsNullOrEmpty(p) && File.Exists(p) && seen.Add(p)) refs.Add(p);
            };

            add(Path.Combine(ContentsPath, "NetStandard", "ref", "2.1.0", "netstandard.dll"));
            add(Path.Combine(ContentsPath, "Managed", "UnityEditor.dll"));
            add(Path.Combine(ContentsPath, "Managed", "UnityEngine.dll"));

            var engineDir = Path.Combine(ContentsPath, "Managed", "UnityEngine");
            if (Directory.Exists(engineDir))
                foreach (var f in Directory.GetFiles(engineDir, "*.dll")) add(f);

            var scriptAssemblies = Path.Combine(ProjectRoot, "Library", "ScriptAssemblies");
            if (Directory.Exists(scriptAssemblies))
                foreach (var f in Directory.GetFiles(scriptAssemblies, "*.dll")) add(f);

            var extra = a["references"];
            if (extra != null && extra.Kind == JKind.Arr)
                foreach (var r in extra.Arr) add(r.AsString());

            return refs;
        }

        static string BuildRsp(string dllPath, string srcPath, List<string> refs)
        {
            var sb = new StringBuilder();
            sb.Append("-nologo\n-utf8output\n-nostdlib+\n-target:library\n-langversion:9\n-nowarn:1701,1702,0169,0414,0649\n");
            sb.Append("-define:UNITY_EDITOR;UNITY_6000_0_OR_NEWER;UNITY_STANDALONE_WIN\n");
            sb.Append("-out:").Append(Quote(dllPath)).Append('\n');
            foreach (var r in refs) sb.Append("-r:").Append(Quote(r)).Append('\n');
            sb.Append(Quote(srcPath)).Append('\n');
            return sb.ToString();
        }

        static string Quote(string s) { return "\"" + (s ?? "").Replace("\"", "\\\"") + "\""; }

        // Mono's Process.WaitForExit(int) is unreliable, so the wait happens on a task.
        static ExecResult ExecProcess(string file, string args, int timeoutMs)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetTempPath()
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                try { p.StandardInput.Close(); } catch { }

                bool exited;
                try
                {
                    exited = Task.Run(() => p.WaitForExit()).Wait(timeoutMs);
                }
                catch (AggregateException)
                {
                    exited = true;
                }
                if (!exited)
                {
                    try { p.Kill(); } catch { }
                    throw new Exception("compiler timed out after " + timeoutMs + "ms");
                }
                int code;
                try { code = p.ExitCode; } catch { code = -1; }
                return new ExecResult
                {
                    ExitCode = code,
                    StdOut = SafeResult(stdout),
                    StdErr = SafeResult(stderr)
                };
            }
        }

        static string SafeResult(Task<string> t)
        {
            try { return t.Wait(5000) ? t.Result : ""; } catch { return ""; }
        }

        static List<string> ParseDiagnostics(string text)
        {
            var lines = new List<string>();
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.Contains("error CS") || line.Contains("error :") || line.Contains("warning CS"))
                    lines.Add(line);
                if (lines.Count >= 25) break;
            }
            if (lines.Count == 0)
            {
                var t = Trim(text, 800);
                if (!string.IsNullOrEmpty(t)) lines.Add(t);
            }
            return lines;
        }

        static string Trim(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        // ---------------- script asset creation ----------------

        public static object CreateScript(JVal a)
        {
            var path = ObjectUtil.NormPath(a.Str("path"));
            if (string.IsNullOrEmpty(path)) throw new Exception("path required, e.g. Assets/Scripts/Spinner.cs");
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) path += ".cs";

            string content = a.Str("code");
            if (string.IsNullOrEmpty(content))
            {
                var className = a.Str("className", Path.GetFileNameWithoutExtension(path));
                var body = a.Str("body", "");
                var ns = a.Str("namespace");
                var baseType = a.Str("baseType", "MonoBehaviour");
                var sb = new StringBuilder();
                sb.Append("using UnityEngine;\n\n");
                if (!string.IsNullOrEmpty(ns)) sb.Append("namespace ").Append(ns).Append(" {\n\n");
                sb.Append("public class ").Append(className).Append(" : ").Append(baseType).Append("\n{\n");
                sb.Append(body ?? "");
                sb.Append("\n}\n");
                if (!string.IsNullOrEmpty(ns)) sb.Append("\n}\n");
                content = sb.ToString();
            }

            var full = Path.Combine(ObjectUtil.ProjectRoot, path.Replace('/', Path.DirectorySeparatorChar));
            var dir = Path.GetDirectoryName(full);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            bool existed = File.Exists(full);
            if (existed && !a.Bool("overwrite", true))
                throw new Exception("script already exists: " + path);

            File.WriteAllText(full, content, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            bool compiled = a.Bool("compile", false);
            if (compiled) AssetDatabase.Refresh();

            return new Dictionary<string, object>
            {
                { "path", path },
                { "created", !existed },
                { "lines", content.Split('\n').Length },
                { "refreshStarted", compiled },
                { "hint", compiled ? "Unity is compiling; new types become callable after the reload." : "Call unity_refresh to compile, or let auto-refresh pick it up." }
            };
        }
    }
}
