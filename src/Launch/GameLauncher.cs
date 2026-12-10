using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rebirth
{
    sealed class LaunchSettings
    {
        public string GamePath = "";
        /// <summary>空 = 还没填过名字，首次启动要弹窗问玩家。</summary>
        public string RiderName = "";
        /// <summary>一次性标记：下次建站时按“全新玩家”重建存档（旧档自动备份）。</summary>
        public bool FreshStart;
        public int ResX = 1280;
        public int ResY = 720;
        public bool Windowed = true;
        public string Culture = "zh-Hans";
        /// <summary>界面用深色还是浅色（默认深色，跟启动器原本的面板一致）。</summary>
        public bool Dark = true;
        /// <summary>上次退出时的窗口尺寸（设备像素）；0 表示没记录过，按默认尺寸开。</summary>
        public int WinW;
        public int WinH;

        public static LaunchSettings Load(string configPath, out Dictionary<string, object> raw)
        {
            var settings = new LaunchSettings();
            raw = J.M();
            try
            {
                if (File.Exists(configPath))
                {
                    raw = J.D(J.Read(File.ReadAllText(configPath)));
                    settings.GamePath = J.S(J.Get(raw, "gamePath", settings.GamePath));
                    settings.RiderName = J.S(J.Get(raw, "riderName", settings.RiderName));
                    settings.FreshStart = J.Truth(J.Get(raw, "freshStart", false));
                    settings.ResX = (int)J.I(J.Get(raw, "resX", settings.ResX));
                    settings.ResY = (int)J.I(J.Get(raw, "resY", settings.ResY));
                    settings.Windowed = J.Truth(J.Get(raw, "windowed", false));
                    settings.Culture = J.S(J.Get(raw, "culture", settings.Culture));
                    settings.Dark = J.Truth(J.Get(raw, "dark", settings.Dark));
                    settings.WinW = (int)J.I(J.Get(raw, "winW", 0));
                    settings.WinH = (int)J.I(J.Get(raw, "winH", 0));
                }
            }
            catch { }
            return settings;
        }

        public void Save(string configPath)
        {
            var value = J.M("gamePath", GamePath, "riderName", RiderName, "freshStart", FreshStart,
                "resX", ResX, "resY", ResY, "windowed", Windowed, "culture", Culture, "dark", Dark,
                "winW", WinW, "winH", WinH);
            File.WriteAllText(configPath, J.Write(value), new System.Text.UTF8Encoding(false));
        }
    }

    static class GameLocator
    {
        const string Exe = "KartDrift-Win64-Shipping.exe";

        public static string Find(string hint)
        {
            foreach (string candidate in Candidates(hint))
            {
                string exe = Resolve(candidate);
                if (exe != null) return exe;
            }
            return null;
        }

        static IEnumerable<string> Candidates(string hint)
        {
            if (!String.IsNullOrWhiteSpace(hint)) yield return hint;
            // 不写死任何人的盘符：先按 Steam 自己登记的库位置找，再把每个固定盘上
            // 常见的 Steam 库目录扫一遍，最后才是手动选目录兜底。
            foreach (string root in SteamLibraries())
                yield return Path.Combine(root, @"steamapps\common\KartRider Drift");
            yield return @"C:\Program Files (x86)\Steam\steamapps\common\KartRider Drift";
            yield return @"C:\Program Files\Steam\steamapps\common\KartRider Drift";
            foreach (string drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).Select(d => d.RootDirectory.FullName))
            {
                yield return Path.Combine(drive, @"SteamLibrary\steamapps\common\KartRider Drift");
                yield return Path.Combine(drive, @"Steam\steamapps\common\KartRider Drift");
                yield return Path.Combine(drive, @"Games\SteamLibrary\steamapps\common\KartRider Drift");
            }
        }

        /// <summary>
        /// Steam 的库根目录表：先读注册表里的 Steam 安装位置，再解析
        /// steamapps\libraryfolders.vdf 里登记的每个库（VDF 是键值文本，逐行找 "path"）。
        /// 读不到就返回空表，由调用方退回全盘扫描。
        /// </summary>
        static List<string> SteamLibraries()
        {
            var roots = new List<string>();
            try
            {
                string steam = null;
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    if (key != null) steam = key.GetValue("SteamPath") as string;
                if (String.IsNullOrEmpty(steam))
                    using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam"))
                        if (key != null) steam = key.GetValue("InstallPath") as string;
                if (String.IsNullOrEmpty(steam)) return roots;

                steam = steam.Replace('/', '\\');
                if (!roots.Contains(steam, StringComparer.OrdinalIgnoreCase)) roots.Add(steam);
                string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                if (!File.Exists(vdf)) return roots;
                foreach (string line in File.ReadAllLines(vdf))
                {
                    int tag = line.IndexOf("\"path\"", StringComparison.OrdinalIgnoreCase);
                    if (tag < 0) continue;
                    string rest = line.Substring(tag + 6).Trim();
                    int open = rest.IndexOf('"'), close = open < 0 ? -1 : rest.IndexOf('"', open + 1);
                    if (open < 0 || close < 0) continue;
                    string path = rest.Substring(open + 1, close - open - 1).Replace("\\\\", "\\").TrimEnd('\\');
                    if (path.Length > 2 && !roots.Contains(path, StringComparer.OrdinalIgnoreCase)) roots.Add(path);
                }
            }
            catch { }
            return roots;
        }

        public static string Resolve(string dirOrExe)
        {
            if (String.IsNullOrWhiteSpace(dirOrExe)) return null;
            string path;
            try { path = Path.GetFullPath(dirOrExe.Trim('"')); } catch { return null; }
            var tries = new[]
            {
                path,
                Path.Combine(path, @"KartDrift\Binaries\Win64\" + Exe),
                Path.Combine(path, @"Binaries\Win64\" + Exe)
            };
            return tries.FirstOrDefault(p => File.Exists(p) && Path.GetFileName(p).Equals(Exe, StringComparison.OrdinalIgnoreCase));
        }
    }

    sealed class ServerRoute
    {
        public string Name;
        public int Port;
        public bool UsesClassicPak;
    }

    /// <summary>启动并守候游戏进程，同时汇报“是否已完成本地登录”。</summary>
    sealed class GameLauncher : IDisposable
    {
        readonly LaunchSettings settings;
        readonly string exe;
        readonly Log log;
        Process process;

        /// <summary>本地网关的 ws 端口。写进 User 层 Game.ini 的 ServerAddrs，必须与实际监听一致。</summary>
        public int GatewayPort = Gateway.LocalPort;

        /// <summary>
        /// ServerAddrs 条目的名字，同时决定命令行 -Server:xxx。
        /// 默认 Local；若客户端带了第三方 pak，pak 内的 DefaultGame.ini 会用
        /// 「!ServerAddrs=ClearArray + 只留自己一条」把 Local 清掉，此时必须改成 pak 里那条的名字，
        /// 否则客户端找不到服务器，会停在登录界面且不发起任何连接。
        /// </summary>
        public string ServerName = "Local";

        public GameLauncher(string exe, LaunchSettings settings, Log logger)
        {
            this.exe = exe; this.settings = settings; log = logger;
        }

        public bool IsRunning { get { return process != null && !SafeHasExited(process); } }

        /// <summary>刚拉起的客户端进程：网关要靠它读取客户端本体的频道物理参数。</summary>
        public Process Process { get { return process; } }

        /// <summary>客户端存档目录（UserDir），固定在启动器自己的目录下，不污染游戏安装目录。</summary>
        static string ProfileDir()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profile");
            Directory.CreateDirectory(dir);
            return dir;
        }

        static bool SafeHasExited(Process p)
        {
            try { return p.HasExited; }
            catch { return true; }
        }

        /// <summary>
        /// 把窗口模式/分辨率写进 UserDir 下的 GameUserSettings.ini。
        /// 实测命令行 -windowed/-ResX 对这台客户端无效（4K 机器上仍然铺满全屏），
        /// 只有 ini 里的 ResolutionSizeX/Y + FullscreenMode 才会被真正应用。
        /// 这份 ini 在启动器自己的 profile 目录内，不涉及游戏安装目录。
        /// </summary>
        void ApplyDisplaySettings()
        {
            if (settings.ResX <= 0 || settings.ResY <= 0) return;
            // 这台客户端的设置类把全部键都存在 [/Script/KartDrift.KartGameUserSettings] 段里，
            // 只往 [/Script/Engine.GameUserSettings] 写是没人读的（上一版就是这个错）。
            // 两段都写，并且必须是 UTF-8 无 BOM —— 带 BOM 时首行段名解析不出来，整段设置会被丢弃。
            var sections = new[] { "[/Script/KartDrift.KartGameUserSettings]", "[/Script/Engine.GameUserSettings]" };
            string path = Path.Combine(ProfileDir(), @"Saved\Config\WindowsNoEditor\GameUserSettings.ini");
            var lines = new List<string>();
            if (File.Exists(path)) lines.AddRange(File.ReadAllText(path).TrimStart('\uFEFF').Split('\n').Select(l => l.TrimEnd('\r')));
            if (lines.Count == 0) { lines.Add(""); lines.Add(sections[0]); lines.Add(""); }

            // UE4：0=独占全屏 1=无边框全屏 2=窗口
            string mode = settings.Windowed ? "2" : "0";
            foreach (string section in sections)
            {
                int start = lines.FindIndex(l => l.Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
                if (start < 0) { lines.Add(""); lines.Add(section); start = lines.Count - 1; }
                int end = lines.FindIndex(start + 1, l => l.Trim().StartsWith("[") && l.Trim().EndsWith("]"));
                if (end < 0) end = lines.Count;
                SetIni(lines, start, end, "ResolutionSizeX", settings.ResX.ToString());
                SetIni(lines, start, end, "ResolutionSizeY", settings.ResY.ToString());
                SetIni(lines, start, end, "LastUserConfirmedResolutionSizeX", settings.ResX.ToString());
                SetIni(lines, start, end, "LastUserConfirmedResolutionSizeY", settings.ResY.ToString());
                SetIni(lines, start, end, "ResolutionWindowedModeSizeX", settings.ResX.ToString());
                SetIni(lines, start, end, "ResolutionWindowedModeSizeY", settings.ResY.ToString());
                SetIni(lines, start, end, "FullscreenMode", mode);
                SetIni(lines, start, end, "LastConfirmedFullscreenMode", mode);
                SetIni(lines, start, end, "PreferredFullscreenMode", mode);
                SetIni(lines, start, end, "bUseDesiredScreenHeight", "False");
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, String.Join("\r\n", lines), new System.Text.UTF8Encoding(false));
                log.Write("已写入客户端画面设置：" + settings.ResX + "x" + settings.ResY + (settings.Windowed ? " 窗口" : " 全屏"));
            }
            catch (Exception e) { log.Write("画面设置写入失败（不影响启动）：" + e.Message); }
        }

        /// <summary>
        /// 写 UserDir 下的 Game.ini，补上「进赛道」必需的引擎级配置。
        ///
        /// 为什么需要这几段：客户端是 Shipping 包，出厂配置里
        ///   · [/Script/Engine.AssetManagerSettings] 只登记了编辑器用的扫描规则，
        ///     运行时拿不到 TrackPrimaryData / BelongingDataAsset 这两类主资产；
        ///   · bShouldAcquireMissingChunksOnLoad=True，缺块时它会去网上下载并无限等待。
        /// 结果就是选完图以后一直停在加载界面，且一个请求都不再发。
        ///
        /// 这里只写引擎自己的设置项（配置层覆盖，不碰游戏文件、不加载任何第三方 pak）：
        /// 把两类主资产改成运行时可见，并关掉缺块自动下载。
        /// 另外 LevelLoadPostFixSettings 的平台后缀也是关卡名解析用的。
        /// </summary>
        void ApplyGameConfig()
        {
            string path = Path.Combine(ProfileDir(), @"Saved\Config\WindowsNoEditor\Game.ini");
            // 诊断开关：设 REBIRTH_SKIP_GAMEINI=1 启动时不写这段引擎配置（并清掉上次写的），
            // 用来判断“卡加载”到底是不是这几行配置引起的（二分定位），不影响正式使用。
            if (Environment.GetEnvironmentVariable("REBIRTH_SKIP_GAMEINI") == "1")
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                log.Write("已跳过 Game.ini 引擎配置（诊断模式）");
                return;
            }
            var text = new System.Text.StringBuilder();
            text.AppendLine("; KartDrift Rebirth 本地配置（自动生成，可删除）");
            text.AppendLine("; 只使用引擎自带的配置项，用于离线进赛道，不改动游戏安装目录。");
            text.AppendLine("");
            text.AppendLine("[/Script/Engine.AssetManagerSettings]");
            // 车身/部件资产：换装、进赛道时客户端要按主资产查这些蓝图资源。
            text.AppendLine("+PrimaryAssetTypesToScan=(PrimaryAssetType=\"UBelongingDataAsset\",AssetBaseClass=/Script/KartDrift.BelongingDataAsset,bHasBlueprintClasses=False,bIsEditorOnly=False,Directories=((Path=\"/Game/ART/Kart/Kart_Item\"),(Path=\"/Game/ART/Kart/Kart_Speed\"),(Path=\"/Game/ART/Character\"),(Path=\"/Game/ART/Kart/Common/Fx/Booster/\"),(Path=\"/Game/ART/Kart/ETC/Wheel/\"),(Path=\"/Game/ART/Kart/ETC/Plate/\"),(Path=\"/Game/ART/Kart/ETC/SkidMark\"),(Path=\"/Game/ART/Kart/ETC/Balloon\")),SpecificAssets=,Rules=(Priority=-1,ChunkId=-1,bApplyRecursively=True,CookRule=Unknown))");
            // 赛道主资产：加载界面的地图就是按这个类型找的。
            text.AppendLine("+PrimaryAssetTypesToScan=(PrimaryAssetType=\"TrackPrimaryData\",AssetBaseClass=/Script/KartDrift.TrackPrimaryData,bHasBlueprintClasses=False,bIsEditorOnly=False,Directories=((Path=\"/Game/DataAsset/TrackData\")),SpecificAssets=,Rules=(Priority=-1,ChunkId=-1,bApplyRecursively=True,CookRule=Unknown))");
            // 特效材质映射表。
            text.AppendLine("+PrimaryAssetTypesToScan=(PrimaryAssetType=\"DataAsset\",AssetBaseClass=/Script/KartDrift.MaterialFxDataAsset,bHasBlueprintClasses=False,bIsEditorOnly=False,Directories=,SpecificAssets=(/Game/ART/Common/Materials/Fx/MaterialFxMap.MaterialFxMap),Rules=(Priority=-1,ChunkId=-1,bApplyRecursively=True,CookRule=Unknown))");
            // 缺块时不要联网下载（停服后那个地址已经没了，会一直等）。
            text.AppendLine("bShouldAcquireMissingChunksOnLoad=False");
            text.AppendLine("");
            text.AppendLine("[/Script/KartDrift.LevelLoadPostFixSettings]");
            text.AppendLine("+PlatformPostfix=(PlatformPostfix=PP_PC,PostFix=\"PC\")");
            text.AppendLine("+PlatformPostfix=(PlatformPostfix=PP_MOBILE,PostFix=\"Mobile\")");
            text.AppendLine("");
            text.AppendLine("[/Script/Engine.WorldSettings]");
            text.AppendLine("MaxUndilatedFrameTime=5.0");
            text.AppendLine("");
            // 服务器路由必须在 User 层显式声明一遍。
            // 原因：pak 里的 DefaultGame.ini 会用「!ServerAddrs=ClearArray + 只留自己一条」的方式
            // 覆盖整张服务器表，原版 pakchunk0 里那条 Name="Local" 会被一起清掉；
            // 一旦被清掉，-Server:Local 就找不到条目，客户端连不上本地网关。
            // User 层（Saved/Config/WindowsNoEditor/Game.ini）优先级高于 pak 内的 Default 层，
            // 所以这里先清空再重建 Local，保证无论有没有第三方 pak，都只连自己的网关。
            // 同理清掉已停服的云端服务器列表，避免客户端去解析早已下线的地址。
            text.AppendLine("[/Script/KartDrift.KdServerConfig]");
            text.AppendLine("!ServerAddrs=ClearArray");
            // 字段必须和出厂条目同构：Port 恒为 UDP 侧的 10206（原版所有条目都是这个值），
            // HttpUrl 才是 ws 地址。把 Port 写成 ws 端口会让客户端在 UDP 探测阶段超时，表现为卡登录。
            text.AppendLine("+ServerAddrs=(Name=\"" + ServerName + "\",Addr=\"127.0.0.1\",Port=10206,HttpUrl=\"ws://127.0.0.1:" + GatewayPort + "\")");
            text.AppendLine("!ServerListUrls=ClearArray");
            text.AppendLine("");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text.ToString(), new System.Text.UTF8Encoding(false));
                log.Write("已写入离线进赛道所需的引擎配置：" + path);
            }
            catch (Exception e) { log.Write("引擎配置写入失败（进赛道会卡加载）：" + e.Message); }
        }

        /// <summary>
        /// 把用户本机（%LOCALAPPDATA%\KartDrift）里已有的计时赛记录与回放搬进 profile。
        /// 这些 .sav 是客户端自己写的本地数据，搬过来后进计时赛就能看到以前的成绩/幽灵车，
        /// 也不会去动原目录（只复制不移动）。
        /// </summary>
        void ImportLocalSaves()
        {
            try
            {
                string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"KartDrift\Saved\SaveGames");
                if (!Directory.Exists(source)) return;
                string target = Path.Combine(ProfileDir(), @"Saved\SaveGames");
                int copied = 0;
                foreach (string dir in new[] { "TimeAttackRecord", "Replay" })
                {
                    string from = Path.Combine(source, dir), to = Path.Combine(target, dir);
                    if (!Directory.Exists(from)) continue;
                    foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                    {
                        string dest = Path.Combine(to, file.Substring(from.Length).TrimStart('\\'));
                        if (File.Exists(dest)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        File.Copy(file, dest); copied++;
                    }
                }
                Directory.CreateDirectory(target);
                foreach (string file in Directory.GetFiles(source, "*.sav"))
                {
                    string dest = Path.Combine(target, Path.GetFileName(file));
                    if (File.Exists(dest)) continue;
                    File.Copy(file, dest); copied++;
                }
                if (copied > 0) log.Write("已导入本机存档 " + copied + " 个文件（计时赛记录/回放）");
            }
            catch (Exception e) { log.Write("导入本机存档失败（不影响启动）：" + e.Message); }
        }

        /// <summary>在第 [start,end) 行范围内设置 key=value，缺行就补在段尾。</summary>
        static void SetIni(List<string> lines, int start, int end, string key, string value)
        {
            for (int i = start + 1; i < end && i < lines.Count; i++)
            {
                string text = lines[i].Trim();
                if (!text.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) continue;
                lines[i] = key + "=" + value;
                return;
            }
            lines.Insert(end, key + "=" + value);
        }

        public static bool AnotherInstanceRunning()
        {
            return Process.GetProcesses().Any(p =>
            {
                try { using (p) return p.ProcessName.Equals("KartDrift-Win64-Shipping", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
        }

        /// <summary>清掉本进程的代理变量；SetEnvironmentVariable(name, null) 即删除，且不依赖环境字典枚举。</summary>
        static void ClearProxyEnv()
        {
            foreach (string name in new[]
            {
                "http_proxy", "https_proxy", "all_proxy", "no_proxy", "__compat_layer",
                "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY"
            })
            {
                try { Environment.SetEnvironmentVariable(name, null); }
                catch { }
            }
        }

        /// <summary>
        /// 另一套 ClassicDriftLauncher 关闭界面后可能留下 LocalQa.Host。
        /// 该宿主会继续占用/接管游戏本地服务，导致本启动器拉起游戏后连不上网关，
        /// 游戏约 20 秒无声退出。只清理这个已知冲突进程，不碰其它软件。
        /// </summary>
        public static void StopClassicLauncherHosts(Log log)
        {
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (!process.ProcessName.Equals("LocalQa.Host", StringComparison.OrdinalIgnoreCase)) continue;
                    string path = process.MainModule.FileName;
                    if (path.IndexOf(@"\ClassicDriftLauncher\", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    int id = process.Id;
                    log.Write("发现另一启动器残留宿主，正在停止：PID " + id + " " + path);
                    process.Kill();
                    if (!process.WaitForExit(3000)) log.Write("冲突宿主未在 3 秒内退出：PID " + id);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                finally { process.Dispose(); }
            }
        }

        /// <summary>
        /// ClassicLauncher 的 PAK 会清空默认服务器表，只留下 11287 端口。
        /// 识别到它时直接使用该条目，并让我们的网关监听同一端口；不改动、不删除游戏文件。
        /// </summary>
        public static ServerRoute ResolveServerRoute(string exe, string requestedName, int requestedPort)
        {
            var route = new ServerRoute { Name = requestedName, Port = requestedPort };
            if (!requestedName.Equals("Local", StringComparison.OrdinalIgnoreCase) || requestedPort != Gateway.LocalPort) return route;
            try
            {
                string gameRoot = Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(Path.GetFullPath(exe))).FullName).FullName;
                string paks = Path.Combine(gameRoot, "Content", "Paks");
                route.UsesClassicPak = Directory.Exists(paks) && Directory.GetFiles(paks, "*ClassicLauncher*.pak").Length > 0;
                if (route.UsesClassicPak) { route.Name = "ClassicLauncher"; route.Port = 11287; }
            }
            catch { }
            return route;
        }

        public void Start()
        {
            StopClassicLauncherHosts(log);
            // 上一个实例刚被关掉时，客户端可能还在收尾（单实例锁没释放）。
            // 这时立刻拉新进程会直接退出（实测退出码 5，日志里只有一行“游戏已退出”）。
            // 先给它最多 8 秒自己退干净，再不行才报“已经在运行”。
            var wait = Stopwatch.StartNew();
            while (AnotherInstanceRunning() && wait.Elapsed.TotalSeconds < 8) Thread.Sleep(300);
            if (AnotherInstanceRunning()) throw new InvalidOperationException("游戏已经在运行，请先正常退出");

            string workDir = Path.GetDirectoryName(exe);
            // 走客户端自带的本地开发入口：原版配置里就有
            //   +ServerAddrs=(Name="Local",Addr="127.0.0.1",Port=10206,HttpUrl="ws://127.0.0.1:10207")
            // 所以 -Server:Local 即可，既不依赖第三方补丁包，也不写游戏目录里任何配置。
            // -logintoken 必须和网关回给客户端的 token 一致，否则登录完成即判会话失效。
            // 分辨率/窗口模式只走命令行是不行的（实测 4K 显示器上照样铺满全屏），
            // 必须先把 UserDir 里的 GameUserSettings.ini 写成目标值，客户端启动时才照着它来。
            ApplyDisplaySettings();
            ApplyGameConfig();
            ImportLocalSaves();
            var args = new List<string>
            {
                "KartDrift",
                "-UserDir=\"" + ProfileDir() + "\"",
                "-logintoken:" + Gateway.Account,
                "-Server:" + ServerName, "-serverprotocol:ws", "-reconnectable:false"
            };
            if (settings.ResX > 0 && settings.ResY > 0) { args.Add("-ResX=" + settings.ResX); args.Add("-ResY=" + settings.ResY); }
            if (settings.Windowed) args.Add("-windowed"); else args.Add("-fullscreen");
            args.Add("-Culture=" + settings.Culture);
            // -log：把客户端自己的 UE4 日志写到 profile\Saved\Logs\KartDrift.log，
            // 卡加载/黑屏这类问题只能从这份日志里看原因。
            // -abslog 指定绝对路径：Shipping 版只给 -log 时经常不落地文件。
            args.Add("-log");
            args.Add("-abslog=\"" + Path.Combine(ProfileDir(), @"Saved\Logs\KartDrift.log") + "\"");

            var info = new ProcessStartInfo(exe, String.Join(" ", args))
            {
                // 必须走 ShellExecute：UseShellExecute=false 会重定向/继承父进程句柄，
                // 游戏可能把网关的监听套接字一起继承走。启动器超时关闭网关后，
                // 游戏仍占着 10207，导致下一次“端口在监听但无人 accept”的假活状态。
                UseShellExecute = true,
                WorkingDirectory = workDir
            };
            // 本地 ws 固定走 127.0.0.1；清掉本进程代理变量，避免系统代理接管回环连接。
            ClearProxyEnv();

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                process = Process.Start(info);
                log.Write("游戏已启动 PID=" + process.Id + "（" + workDir + "）");
                // 把完整命令行也记下来：GUI 与命令行走的是同一套参数，出问题只能靠这行对照。
                log.Write("启动参数：" + exe + " " + String.Join(" ", args));
                if (!DiedQuickly(process, 2500)) return;
                int code = -1;
                try { code = process.ExitCode; } catch { }
                log.Write("游戏启动后立即退出（退出码 " + code + "），3 秒后重试");
                Thread.Sleep(3000);
            }
            throw new InvalidOperationException("游戏连续两次启动失败，请先在 Steam 里确认游戏能单独启动");
        }

        /// <summary>启动后的观察窗：这段时间内进程就没了，说明它自己退了（多半是单实例锁或平台校验）。</summary>
        static bool DiedQuickly(Process p, int windowMs)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < windowMs)
            {
                if (SafeHasExited(p)) return true;
                Thread.Sleep(150);
            }
            return SafeHasExited(p);
        }

        /// <summary>等到进程退出；回调参数是“本次是否完成登录”。</summary>
        public void WaitForExit(Func<bool> loginComplete, Action<bool> onLogin, int timeoutSeconds = 120)
        {
            if (process == null) return;
            bool settled = false;
            var watch = Stopwatch.StartNew();
            // 不再用 Process.WaitForExit(300)：句柄被回收时它会立刻返回 true，
            // 于是刚拉起的进程会被误判成“已退出”（表现为启动流水一闪而过、游戏其实还在加载）。
            // 统一用 HasExited 轮询，并在退出时把退出码记下来。
            while (!SafeHasExited(process))
            {
                Thread.Sleep(250);
                if (!settled && loginComplete())
                {
                    settled = true;
                    log.Write("本地登录完成，游戏进入大厅");
                    if (onLogin != null) onLogin(true);
                }
                if (!settled && watch.Elapsed.TotalSeconds > timeoutSeconds)
                {
                    log.Write("等待登录超时（" + timeoutSeconds + "s），请检查 logs/gateway.log");
                    settled = true;
                    if (onLogin != null) onLogin(false);
                    // 超时后不要留下一个既没登录、又占着单实例锁的游戏进程。
                    // 否则玩家下一次点启动只会看到“游戏已经在运行”。
                    try { Stop(); } catch { }
                    break;
                }
            }
            int exitCode = -1;
            try { exitCode = process.ExitCode; } catch { }
            if (!settled) { if (onLogin != null) onLogin(loginComplete()); }
            log.Write("游戏已退出（退出码 " + exitCode + "，运行 " + (int)watch.Elapsed.TotalSeconds + " 秒）");
        }

        public void Stop()
        {
            try
            {
                if (process != null && !process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(8000);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            try { if (process != null) process.Dispose(); } catch { }
            process = null;
        }
    }
}
