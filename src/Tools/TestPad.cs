using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Rebirth
{
    /// <summary>
    /// 测试台：一个窗口、一个按钮，把本地网关和游戏拉起来，右边实时滚日志。
    /// 只做测试要用的几件事，不带皮肤、不带车库管理，方便手动试模式、看背包。
    /// </summary>
    static class TestPad
    {
        static AppPaths paths;
        static Log log;
        static Profile profile;
        static Gateway gateway;
        static GameLauncher launcher;
        static Dictionary<string, object> templates;
        static bool busy;

        static Label statusText;
        static Label detailText;
        static TextBox console;
        static Button startButton;
        static Button stopButton;

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                paths = new AppPaths();
                paths.EnsureDirectories();
                log = new Log(paths.GatewayLog);
                templates = Bundle.Templates();

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // --shot <png>：把窗口渲染成图片后退出。只用于自检界面布局，
                // 不启动游戏、不碰用户桌面。
                if (args.Length >= 2 && args[0] == "--shot")
                {
                    var preview = BuildWindow();
                    preview.Show();
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(400);
                    Application.DoEvents();
                    using (var bitmap = new Bitmap(preview.Width, preview.Height))
                    {
                        preview.DrawToBitmap(bitmap, new Rectangle(0, 0, preview.Width, preview.Height));
                        bitmap.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    }
                    preview.Close();
                    return 0;
                }

                Application.Run(BuildWindow());
                Shutdown();
                return 0;
            }
            catch (Exception e)
            {
                MessageBox.Show(e.ToString(), "测试台启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static Form BuildWindow()
        {
            var form = new Form();
            form.Text = "KartDrift Rebirth 测试台";
            form.StartPosition = FormStartPosition.CenterScreen;
            form.ClientSize = new Size(760, 520);
            form.MinimumSize = new Size(640, 420);
            form.BackColor = Color.FromArgb(24, 26, 30);
            form.ForeColor = Color.Gainsboro;
            form.Font = new Font("Microsoft YaHei UI", 9f);

            var header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 84;
            header.Padding = new Padding(18, 10, 18, 8);
            header.BackColor = Color.FromArgb(32, 35, 40);

            statusText = new Label();
            statusText.Text = "未启动";
            statusText.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            statusText.ForeColor = Color.FromArgb(120, 190, 255);
            statusText.AutoSize = true;
            statusText.Location = new Point(18, 8);
            header.Controls.Add(statusText);

            detailText = new Label();
            detailText.Text = "点「启动游戏」即可。本工具只连本机 127.0.0.1。";
            detailText.ForeColor = Color.FromArgb(150, 155, 165);
            detailText.AutoSize = true;
            detailText.Location = new Point(20, 50);
            header.Controls.Add(detailText);

            var bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 54;
            bar.Padding = new Padding(18, 10, 18, 10);

            startButton = FlatButton("启动游戏", 0, 0, 128, 34);
            startButton.Click += delegate { Begin(); };
            bar.Controls.Add(startButton);

            stopButton = FlatButton("结束游戏", 138, 0, 108, 34);
            stopButton.Enabled = false;
            stopButton.Click += delegate { End(); };
            bar.Controls.Add(stopButton);

            var logButton = FlatButton("打开日志", 256, 0, 100, 34);
            logButton.Click += delegate { Open(paths.Logs); };
            bar.Controls.Add(logButton);

            var saveButton = FlatButton("打开存档", 366, 0, 100, 34);
            saveButton.Click += delegate { Open(paths.Profile); };
            bar.Controls.Add(saveButton);

            var tip = new Label();
            tip.Text = "卡住时看日志最后一行";
            tip.ForeColor = Color.FromArgb(128, 134, 144);
            tip.AutoSize = true;
            tip.Location = new Point(480, 20);
            bar.Controls.Add(tip);

            var shell = new Panel();
            shell.Dock = DockStyle.Fill;
            shell.Padding = new Padding(16, 6, 12, 10);

            console = new TextBox();
            console.Multiline = true;
            console.ReadOnly = true;
            console.ScrollBars = ScrollBars.Vertical;
            console.Dock = DockStyle.Fill;
            console.BorderStyle = BorderStyle.None;
            console.BackColor = Color.FromArgb(18, 20, 23);
            console.ForeColor = Color.FromArgb(190, 200, 210);
            console.Font = new Font("Consolas", 9f);
            console.WordWrap = false;
            shell.Controls.Add(console);

            // 先加 Fill 的容器、再加顶部面板：Dock 从后往前分配，最后添加的顶部面板才排在最上面。
            form.Controls.Add(shell);
            form.Controls.Add(bar);
            form.Controls.Add(header);

            log.Line += OnLine;

            var timer = new Timer();
            timer.Interval = 800;
            timer.Tick += delegate { Refresh(); };
            timer.Start();
            form.FormClosed += delegate { timer.Stop(); };

            return form;
        }

        static Button FlatButton(string text, int x, int y, int w, int h)
        {
            var button = new Button();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Color.FromArgb(70, 76, 86);
            button.BackColor = Color.FromArgb(44, 48, 55);
            button.ForeColor = Color.Gainsboro;
            button.UseVisualStyleBackColor = false;
            return button;
        }

        static void OnLine(string line)
        {
            if (console == null || console.IsDisposed) return;
            try
            {
                console.BeginInvoke((Action)delegate
                {
                    console.AppendText(line + Environment.NewLine);
                    // 只留最近 3000 行，免得跑久了越来越卡。
                    if (console.TextLength > 400000) console.Text = console.Text.Substring(console.TextLength - 200000);
                });
            }
            catch { }
        }

        static void Open(string dir)
        {
            try
            {
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception e) { Say("打不开目录：" + e.Message); }
        }

        static void Say(string text)
        {
            detailText.Text = text;
        }

        static void Begin()
        {
            if (busy) return;
            busy = true;
            startButton.Enabled = false;
            statusText.Text = "正在启动…";

            Task.Factory.StartNew(delegate
            {
                try
                {
                    if (gateway == null)
                    {
                        profile = new Profile(paths.StateFile, paths.Assets, templates, log.Write);
                        var login = J.D(J.Read(J.S(templates["PqLogin"])));
                        profile.Performance = new Performance(J.S(login["accountId"]));
                        gateway = new Gateway(profile, log, Gateway.LocalPort);
                        Ui(delegate
                        {
                            Say("本地服务已就绪：ws " + gateway.Port + " / ping " + gateway.PingPort);
                            statusText.Text = "服务已就绪";
                        });
                    }

                    Dictionary<string, object> raw;
                    var settings = LaunchSettings.Load(paths.ConfigFile, out raw);
                    string exe = GameLocator.Find(settings.GamePath);
                    if (exe == null)
                    {
                        Ui(delegate
                        {
                            Say("没找到游戏。请把 launcher.json 的 gamePath 指向 KartRider Drift 目录。");
                            statusText.Text = "找不到游戏";
                            Reset();
                        });
                        return;
                    }
                    settings.GamePath = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(exe)));
                    settings.Save(paths.ConfigFile);

                    if (launcher == null || !launcher.IsRunning)
                    {
                        launcher = new GameLauncher(exe, settings, log);
                        gateway.ResetLogin();
                        Ui(delegate { statusText.Text = "正在拉起游戏…"; });
                        launcher.Start();
                        gateway.GameProcess = launcher.Process;
                        Ui(delegate
                        {
                            Say("游戏已启动，等它自己连上本地服务（一般 20 秒左右）。");
                            stopButton.Enabled = true;
                        });
                    }
                    else
                    {
                        Ui(delegate { Say("游戏已经在运行了。"); });
                    }
                }
                catch (Exception e)
                {
                    log.Write("测试台启动失败：" + e);
                    Ui(delegate
                    {
                        Say("启动失败：" + e.Message);
                        statusText.Text = "启动失败";
                    });
                }
                finally
                {
                    busy = false;
                    Ui(delegate { startButton.Enabled = true; });
                }
            });
        }

        static void Reset()
        {
            busy = false;
            startButton.Enabled = true;
        }

        static void End()
        {
            try { if (launcher != null) launcher.Stop(); } catch { }
        }

        static void Shutdown()
        {
            try { if (launcher != null) launcher.Stop(); } catch { }
            try { if (gateway != null) gateway.Dispose(); } catch { }
        }

        static void Refresh()
        {
            bool running = launcher != null && launcher.IsRunning;
            bool login = gateway != null && gateway.LoginComplete;
            bool channel = gateway != null && gateway.ChannelReady;

            if (running && login)
            {
                statusText.Text = "已进入大厅";
                statusText.ForeColor = Color.FromArgb(120, 220, 150);
                Say("可以开始测试了。" + (channel ? "频道参数已就绪（进赛道不会再卡这一步）。" : "频道参数尚未读取。"));
            }
            else if (running)
            {
                statusText.Text = "游戏运行中，等待进入大厅…";
                statusText.ForeColor = Color.FromArgb(255, 200, 110);
            }
            else if (gateway != null)
            {
                statusText.Text = "服务已就绪，游戏未运行";
                statusText.ForeColor = Color.FromArgb(120, 190, 255);
            }
            stopButton.Enabled = running;
            if (!running && launcher != null && !busy) startButton.Text = "启动游戏";
        }

        static void Ui(Action action)
        {
            try
            {
                if (statusText == null || statusText.IsDisposed) return;
                statusText.BeginInvoke(action);
            }
            catch { }
        }
    }
}
