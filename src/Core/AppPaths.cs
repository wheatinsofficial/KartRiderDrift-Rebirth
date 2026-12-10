using System;
using System.IO;
using System.Text;

namespace Rebirth
{
    /// <summary>应用目录与所有落盘路径的唯一来源。</summary>
    sealed class AppPaths
    {
        public readonly string Root;
        public AppPaths(string root = null)
        {
            Root = (root ?? AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\', '/');
        }

        public string Data { get { return Path.Combine(Root, "data"); } }
        public string Profile { get { return Path.Combine(Root, "profile"); } }
        public string Logs { get { return Path.Combine(Root, "logs"); } }
        public string Work { get { return Path.Combine(Root, "work"); } }
        public string Assets { get { return Path.Combine(Data, "assets"); } }

        public string StateFile { get { return Path.Combine(Data, "state.json"); } }
        public string ConfigFile { get { return Path.Combine(Root, "launcher.json"); } }
        public string GatewayLog { get { return Path.Combine(Logs, "gateway.log"); } }
        public string LauncherLog { get { return Path.Combine(Logs, "launcher.log"); } }

        public string File(string name) { return Path.Combine(Work, name); }

        public void EnsureDirectories()
        {
            foreach (string dir in new[] { Data, Profile, Logs, Work, Assets }) Directory.CreateDirectory(dir);
        }
    }

    /// <summary>线程安全、带归档的追加日志。UI 与网关共用一个实例。</summary>
    sealed class Log
    {
        readonly object gate = new object();
        readonly string path;
        public event Action<string> Line;

        public Log(string path)
        {
            this.path = path;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (File.Exists(path) && new FileInfo(path).Length > 4 * 1024 * 1024)
                    File.Move(path, path + "." + DateTime.Now.ToString("MMdd-HHmmss") + ".bak");
            }
            catch { }
        }

        public string Path_ { get { return path; } }

        public void Write(string text)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text;
            lock (gate)
            {
                try { File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false)); }
                catch { }
            }
            var handler = Line;
            if (handler != null) { try { handler(line); } catch { } }
        }

        public string Tail(int lines)
        {
            try
            {
                if (!File.Exists(path)) return "";
                var all = File.ReadAllLines(path);
                int from = Math.Max(0, all.Length - Math.Max(1, lines));
                var sb = new StringBuilder();
                for (int i = from; i < all.Length; i++) sb.AppendLine(all[i]);
                return sb.ToString();
            }
            catch { return ""; }
        }
    }
}
