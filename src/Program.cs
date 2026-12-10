using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Rebirth
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                if (args.Length >= 2 && args[0] == "--selftest") return SelfTest.Run(args[1]);
                if (args.Length >= 2 && args[0] == "--serve") return Serve(args[1]);
                if (args.Length >= 2 && args[0] == "--garage") return GarageReport(args[1]);

                // --shot <png> [页号]：把窗口渲染成图片后退出，只用于自检排版。
                if (args.Length >= 2 && args[0] == "--shot")
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Theme.InitScale(DetectScale());
                    var shotPaths = new AppPaths();
                    shotPaths.EnsureDirectories();
                    var shotForm = new MainForm(shotPaths, new Log(shotPaths.LauncherLog), Update.Version);
                    int shotPage = 0;
                    if (args.Length > 2) Int32.TryParse(args[2].Trim(), out shotPage);
                    shotForm.Shot(args[1], shotPage);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Theme.InitScale(DetectScale());
                var paths = new AppPaths();
                paths.EnsureDirectories();
                var log = new Log(paths.LauncherLog);
                log.Write("KartDrift Rebirth 启动，目录 " + paths.Root);
                Application.Run(new MainForm(paths, log, Update.Version));
                return 0;
            }
            catch (Exception e)
            {
                // 无界面/自检模式下没有窗口可弹，异常必须落盘才看得到。
                try
                {
                    File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"),
                        DateTime.Now.ToString("HH:mm:ss.fff") + " " + e + Environment.NewLine);
                }
                catch { }
                MessageBox.Show(e.ToString(), "KartDrift Rebirth 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        /// <summary>
        /// 当前系统 DPI 系数（96 DPI = 1）。进程已在清单里声明 DPI 感知，这里拿到的就是真实值；
        /// 环境变量 REBIRTH_SCALE 可强制指定，方便在 100% 的机器上预览 150% 的排版。
        /// </summary>
        static float DetectScale()
        {
            try
            {
                var forced = Environment.GetEnvironmentVariable("REBIRTH_SCALE");
                float f;
                if (!String.IsNullOrEmpty(forced) && Single.TryParse(forced, out f) && f > 0f) return f;
            }
            catch { }
            try
            {
                using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
            }
            catch { return 1f; }
        }

        /// <summary>无界面运行本地服务，便于用真实客户端做验收。</summary>
        static int Serve(string dir)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            var profile = new Profile(paths.StateFile, paths.Assets, templates, log.Write);
            profile.Performance = new Performance(J.S(J.D(J.Read(J.S(templates["PqLogin"])))["accountId"]));
            using (var gateway = new Gateway(profile, log, Gateway.LocalPort))
            {
                Console.WriteLine("READY port=" + gateway.Port + " ping=" + gateway.PingPort);
                Console.Out.Flush();
                while (Console.ReadLine() != null) { }
            }
            return 0;
        }

        static int GarageReport(string dir)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            var profile = new Profile(paths.StateFile, paths.Assets, templates, log.Write);
            profile.Performance = new Performance(J.S(J.D(J.Read(J.S(templates["PqLogin"])))["accountId"]));
            Console.WriteLine("库存 " + profile.InventoryCount() + " / 车辆 " + profile.OwnedKarts().Count);
            foreach (string kart in profile.OwnedKarts().Take(5))
                Console.WriteLine("  " + J.Write(profile.KartRow(kart)));
            return 0;
        }
    }

    static class Update
    {
        public static string Version
        {
            get
            {
                try
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VERSION");
                    if (File.Exists(path)) return File.ReadAllText(path).Trim();
                }
                catch { }
                return "1.0.0";
            }
        }
    }
}
