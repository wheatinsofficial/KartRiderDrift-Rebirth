using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Linq;

namespace Rebirth
{
    /// <summary>控制台入口：自测与无界面服务，输出走 stdout，便于脚本/CI 使用。</summary>
    static class Cli
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int processId);

        [DllImport("kernel32.dll")]
        static extern bool AllocConsole();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 0) return -1;
            try { if (!AttachConsole(-1)) AllocConsole(); } catch { }
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            try { Console.SetOut(stdout); Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            try
            {
                switch (args[0])
                {
                    case "--selftest":
                        return args.Length > 1 ? SelfTest.Run(args[1]) : 2;
                    case "--serve":
                        return Serve(args.Length > 1 ? args[1] : ".", args.Length > 2 ? int.Parse(args[2]) : 0,
                            args.Length > 3 && args[3] == "--keep");
                    case "--garage":
                        return Garage(args.Length > 1 ? args[1] : ".");
                    case "--level":
                        return LevelCommand(args.Length > 1 ? args[1] : ".",
                            args.Length > 2 ? args[2] : "", args.Length > 3 ? args[3] : "");
                    case "--body":
                        return Body(args.Length > 1 ? args[1] : ".", args.Length > 2 ? args[2] : "",
                            args.Length > 3 ? args[3] : null);
                    case "--launch":
                        return Launch(args.Length > 1 ? args[1] : ".", args.Length > 2 ? int.Parse(args[2]) : Gateway.LocalPort,
                            args.Length > 3 ? args[3] : "Local");
                    default:
                        Console.WriteLine("用法：--selftest <目录> | --serve <目录> [端口] [--keep] | --launch <目录> [端口] | --garage <目录> | --level <目录> [add <经验> | lucci <数量> | reset]");
                        return 2;
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("失败：" + e);
                return 1;
            }
        }

        /// <summary>统一建档入口：名字与“按新档重建”的标记都来自 launcher.json。</summary>
        static Profile CreateProfile(AppPaths paths, Log log, Dictionary<string, object> templates, LaunchSettings settings)
        {
            var profile = new Profile(paths.StateFile, paths.Assets, templates, log.Write, settings.RiderName, settings.FreshStart);
            if (settings.FreshStart) { settings.FreshStart = false; settings.Save(paths.ConfigFile); }
            profile.Performance = new Performance(J.S(J.D(J.Read(J.S(templates["PqLogin"])))["accountId"]));
            return profile;
        }

        static int Serve(string dir, int port, bool keep)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            LaunchSettings settings;
            Dictionary<string, object> ignored;
            settings = LaunchSettings.Load(paths.ConfigFile, out ignored);
            var profile = CreateProfile(paths, log, templates, settings);
            using (var gateway = new Gateway(profile, log, port))
            {
                File.WriteAllText(Path.Combine(paths.Work, "serve.json"),
                    J.Write(J.M("port", gateway.Port, "ping", gateway.PingPort)), new UTF8Encoding(false));
                Console.WriteLine("READY port=" + gateway.Port + " ping=" + gateway.PingPort);
                // --keep：常驻模式。默认行为是“标准输入关闭就退出”，
                // 方便用管道托管；而脱离宿主独立运行时（隐藏窗口、stdin 为空）必须显式常驻。
                if (keep) new System.Threading.ManualResetEvent(false).WaitOne();
                else while (Console.ReadLine() != null) { }
            }
            return 0;
        }

        // 无界面启动：网关 + 画面设置 + 游戏进程一条链跑完，便于脚本化验证（UI 走的是同一套 GameLauncher）。
        static int Launch(string dir, int port, string serverName)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            Dictionary<string, object> raw;
            var settings = LaunchSettings.Load(paths.ConfigFile, out raw);
            var profile = CreateProfile(paths, log, templates, settings);
            string exe = GameLocator.Find(settings.GamePath);
            if (exe == null) { Console.WriteLine("未找到游戏可执行文件（launcher.json 的 gamePath）"); return 3; }
            GameLauncher.StopClassicLauncherHosts(log);
            var route = GameLauncher.ResolveServerRoute(exe, serverName, port);
            if (route.UsesClassicPak) log.Write("检测到 ClassicLauncher PAK，网关适配为 " + route.Name + " / " + route.Port);
            using (var gateway = new Gateway(profile, log, route.Port))
            using (var launcher = new GameLauncher(exe, settings, log))
            {
                File.WriteAllText(Path.Combine(paths.Work, "serve.json"),
                    J.Write(J.M("port", gateway.Port, "ping", gateway.PingPort)), new UTF8Encoding(false));
                Console.WriteLine("READY port=" + gateway.Port + " ping=" + gateway.PingPort);
                launcher.GatewayPort = gateway.Port;
                launcher.ServerName = route.Name;
                launcher.Start();
                gateway.GameProcess = launcher.Process;
                launcher.WaitForExit(() => gateway.LoginComplete, ok => Console.WriteLine(ok ? "LOGIN OK" : "LOGIN TIMEOUT"));
            }
            return 0;
        }

        /// <summary>
        /// 打印某台车当前会下发的车速车身包（205 字节明文＋逐字段）。
        /// 齿轮可以写成 "DriftEscapeForce=8,TransAccelFactor=4" 临时试；不写就用存档里的档位。
        /// 用于不启动游戏也能核对“这台车到底给了什么物理参数”。
        /// </summary>
        static int Body(string dir, string kart, string gearsText)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            Dictionary<string, object> ignoredBody;
            var profile = CreateProfile(paths, log, templates, LaunchSettings.Load(paths.ConfigFile, out ignoredBody));
            if (String.IsNullOrEmpty(kart)) kart = profile.RaceKart();
            if (String.IsNullOrEmpty(kart)) { Console.WriteLine("没有可用的车型（先用 --garage 看看存档）"); return 3; }

            Dictionary<string, object> gears = profile.RaceGears(kart);
            if (!String.IsNullOrEmpty(gearsText))
            {
                gears = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (string part in gearsText.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int cut = part.IndexOf('=');
                    if (cut <= 0) continue;
                    gears[part.Substring(0, cut).Trim()] = long.Parse(part.Substring(cut + 1).Trim());
                }
            }

            var fields = KartBodies.Build(kart, gears);
            Console.WriteLine("车型 " + kart);
            Console.WriteLine("齿轮 " + (gears.Count == 0 ? "（无）" : J.Write(gears)));
            if (fields == null)
            {
                Console.WriteLine("没有该车的物理参数，将按全零增量下发（手感＝频道基线）");
                return 1;
            }
            // 走与真实下发同一套过滤，否则这里看到的值和游戏里收到的不是一回事。
            Performance.Sanitize(fields);
            byte[] plain = RaceBody.Pack(fields);
            Console.WriteLine("明文 " + plain.Length + " 字节：" + BitConverter.ToString(plain).Replace("-", "").ToLowerInvariant());
            Console.WriteLine(RaceBody.Describe(fields));
            return 0;
        }

        static int Garage(string dir)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            Dictionary<string, object> ignoredSettings;
            var profile = CreateProfile(paths, log, templates, LaunchSettings.Load(paths.ConfigFile, out ignoredSettings));
            Console.WriteLine("库存 " + profile.InventoryCount() + " 件 / 车辆 " + profile.OwnedKarts().Count + " 台");
            foreach (string kart in profile.OwnedKarts().Take(8))
                Console.WriteLine("  " + J.Write(profile.KartRow(kart)));
            return 0;
        }

        /// <summary>
        /// 车手等级：不带参数就打印当前等级/经验/卢币；add &lt;经验&gt; 按真实曲线结算一次；
        /// lucci &lt;数量&gt; 把卢币改写成合理起始值（存档里默认是 2147483647，奖励加不进去）；reset 回 1 级 0 经验。
        /// </summary>
        static int LevelCommand(string dir, string action, string value)
        {
            var paths = new AppPaths(dir);
            paths.EnsureDirectories();
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            Dictionary<string, object> ignoredSettings;
            var profile = CreateProfile(paths, log, templates, LaunchSettings.Load(paths.ConfigFile, out ignoredSettings));

            switch ((action ?? "").Trim().ToLowerInvariant())
            {
                case "":
                    break;
                case "add":
                    {
                        long exp;
                        if (!long.TryParse(value, out exp) || exp < 0) { Console.WriteLine("经验值非法"); return 2; }
                        // 走同一套结算：加经验 → 换算等级 → 补发里程碑奖励。
                        var reward = profile.Settle(exp, 0L);
                        Console.WriteLine("+" + reward.ExpGained + " 经验 → " + reward.LevelAfter + " 级");
                        foreach (object up in reward.LevelUps)
                            {
                                var row = J.D(up);
                                Console.WriteLine("  升级奖励 Lv" + J.I(J.Get(row, "level", 0L)) + "：" + J.Write(J.Get(row, "items", J.L())));
                            }
                        break;
                    }
                case "lucci":
                    {
                        long lucci;
                        if (!long.TryParse(value, out lucci) || lucci < 0) { Console.WriteLine("卢币值非法"); return 2; }
                        var diff = profile.LucciReset(lucci);
                        Console.WriteLine("卢币 " + J.I(J.Get(diff, "before", 0L)) + " → " + J.I(J.Get(diff, "after", 0L)));
                        break;
                    }
                case "reset":
                    profile.SetRiderProgress(1, 0);
                    Console.WriteLine("车手等级已回到 1 级 0 经验（已领里程碑保留）");
                    break;
                default:
                    Console.WriteLine("未知参数：" + action);
                    return 2;
            }

            var info2 = profile.RiderInfo();
            Console.WriteLine("车手 Lv" + J.I(J.Get(info2, "level", 0L)) + " / 经验 " + J.I(J.Get(info2, "exp", 0L))
                + "（本级 " + J.I(J.Get(info2, "levelExp", 0L)) + "/" + J.I(J.Get(info2, "levelSpan", 0L)) + "，满级 "
                + J.I(J.Get(info2, "maxLevel", 0L)) + "）");
            Console.WriteLine("卢币 " + J.I(J.Get(info2, "lucci", 0L)));
            return 0;
        }
    }
}
