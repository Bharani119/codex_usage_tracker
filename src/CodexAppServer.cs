using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexUsageTray
{
    static class CodexAppServer
    {
        const int TimeoutMs = 20000;
        const string CodexExeVariable = "CODEX_USAGE_TRAY_EXE";

        public static Dictionary<string, object> ReadRateLimits()
        {
            var start = new ProcessStartInfo(FindExecutable(), "app-server")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };

            using (var server = new Process { StartInfo = start })
            {
                try { server.Start(); }
                catch (Win32Exception) { throw new PlanUsageException("Couldn't start the Codex CLI"); }

                try
                {
                    // Drain stderr without displaying it. All protocol messages arrive on stdout.
                    server.BeginErrorReadLine();
                    var timer = Stopwatch.StartNew();
                    var json = new JavaScriptSerializer();

                    server.StandardInput.WriteLine(
                        "{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{" +
                        "\"name\":\"codex_usage_tray\",\"title\":\"Codex Usage Tray\",\"version\":\"1.0.0\"}}}");
                    ReadResult(server.StandardOutput, json, timer, 1);
                    server.StandardInput.WriteLine("{\"method\":\"initialized\"}");

                    server.StandardInput.WriteLine("{\"id\":2,\"method\":\"account/rateLimits/read\"}");
                    return ReadResult(server.StandardOutput, json, timer, 2);
                }
                catch (IOException)
                {
                    throw new PlanUsageException("Codex App Server disconnected");
                }
                finally
                {
                    StopServer(server);
                }
            }
        }

        static Dictionary<string, object> ReadResult(StreamReader output, JavaScriptSerializer json, Stopwatch timer, long id)
        {
            while (true)
            {
                int remaining = TimeoutMs - (int)timer.ElapsedMilliseconds;
                if (remaining <= 0) throw new PlanUsageException("Codex App Server timed out");

                Task<string> read = output.ReadLineAsync();
                if (Task.WaitAny(new Task[] { read }, remaining) == -1)
                    throw new PlanUsageException("Codex App Server timed out");

                string line = read.GetAwaiter().GetResult();
                if (line == null) throw new PlanUsageException("Codex App Server closed early. Run codex in PowerShell to check setup.");

                Dictionary<string, object> message;
                try { message = json.DeserializeObject(line) as Dictionary<string, object>; }
                catch (ArgumentException) { throw new PlanUsageException("Unexpected response from Codex"); }
                catch (InvalidOperationException) { throw new PlanUsageException("Unexpected response from Codex"); }
                if (message == null) throw new PlanUsageException("Unexpected response from Codex");

                // Notifications and server requests can arrive between request and response.
                if (message.ContainsKey("method") || IntegerAt(message, "id") != id) continue;
                var error = ObjectAt(message, "error");
                if (error != null) throw ReadError(error);
                var result = ObjectAt(message, "result");
                if (result == null) throw new PlanUsageException("Unexpected response from Codex");
                return result;
            }
        }

        static PlanUsageException ReadError(Dictionary<string, object> error)
        {
            long? code = IntegerAt(error, "code");
            object raw;
            string message = (error.TryGetValue("message", out raw) ? raw as string : null) ?? "";

            // Show fixed messages rather than arbitrary output from the server.
            if (code == -32601)
                return new PlanUsageException("Update the Codex CLI to read account limits");
            if (message.IndexOf("authentication required", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("401 Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0)
                return new PlanUsageException("In Codex CLI, run codex login and sign in with ChatGPT");
            if (code == 429 || message.IndexOf("429 Too Many Requests", StringComparison.OrdinalIgnoreCase) >= 0)
                return new PlanUsageException("Codex is rate limiting refreshes. Retrying in 5 minutes.", TimeSpan.FromMinutes(5));
            return new PlanUsageException("Couldn't read Codex account limits");
        }

        static void StopServer(Process server)
        {
            // Closing stdin normally makes the stdio server exit on its own.
            try { server.StandardInput.Close(); }
            catch (IOException) { }
            try
            {
                if (!server.WaitForExit(500)) server.Kill();
            }
            catch (InvalidOperationException) { }  // exited between the wait and kill
            catch (Win32Exception)
            {
                if (!server.HasExited) throw;
            }
        }

        static string FindExecutable()
        {
            string configured = Environment.GetEnvironmentVariable(CodexExeVariable);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                if (IsAbsolute(configured) && configured.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(configured))
                    return configured;
                throw new PlanUsageException("Set " + CodexExeVariable + " to the full path to codex.exe");
            }

            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string entry in path.Split(Path.PathSeparator))
            {
                string directory = entry.Trim().Trim('"');
                if (!IsAbsolute(directory) || !Directory.Exists(directory)) continue;

                string exe = Path.Combine(directory, "codex.exe");
                if (File.Exists(exe)) return exe;

                // Global npm installs place a shim on PATH and the native binary in the package.
                // Running the binary directly keeps the child process under our control.
                if (!File.Exists(Path.Combine(directory, "codex.cmd"))) continue;
                exe = FindNpmExecutable(directory);
                if (exe != null) return exe;
            }
            throw new PlanUsageException("Install the Windows Codex CLI and add it to PATH");
        }

        static bool IsAbsolute(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                (path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));
        }

        static string FindNpmExecutable(string directory)
        {
            string architecture = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
                Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            bool arm = string.Equals(architecture, "ARM64", StringComparison.OrdinalIgnoreCase);
            string[] platforms = arm ? new[] { "arm64", "x64" } : new[] { "x64" };
            string modules = Path.Combine(directory, "node_modules", "@openai");
            string package = Path.Combine(modules, "codex");

            foreach (string platform in platforms)
            {
                string native = "codex-win32-" + platform;
                string target = platform == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
                string subpath = Path.Combine("vendor", target, "bin", "codex.exe");
                string[] roots = { Path.Combine(package, "node_modules", "@openai", native), Path.Combine(modules, native), package };
                foreach (string root in roots)
                {
                    string exe = Path.Combine(root, subpath);
                    if (File.Exists(exe)) return exe;
                }
            }
            return null;
        }

        internal static Dictionary<string, object> ObjectAt(Dictionary<string, object> parent, string key)
        {
            object value;
            return parent != null && parent.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        internal static long? IntegerAt(Dictionary<string, object> parent, string key)
        {
            object value;
            if (!parent.TryGetValue(key, out value)) return null;
            if (value is int) return (int)value;
            return value is long ? (long?)value : null;
        }
    }
}
