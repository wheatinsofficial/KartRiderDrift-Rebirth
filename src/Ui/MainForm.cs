using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Rebirth
{
    sealed class MainForm : Form
    {
        readonly AppPaths paths;
        readonly Log log;
        LaunchSettings settings;
        Profile profile;
        Gateway gateway;
        GameLauncher launcher;
        Task running;

        // 外壳
        Panel rail, header, content;
        readonly List<NavItem> navs = new List<NavItem>();
        readonly List<Control> pages = new List<Control>();
        int page;
        Label titleLabel, subtitleLabel, stateChip;
        readonly string version;

        // 启动页
        InputBox pathBox;
        Fab launchButton;
        Label statusLine, portLine, loginLine;
        Meter loginMeter;
        TextBox launchLog;
        Label inventoryLine;

        // 车库页
        KartList kartList;
        InputBox searchBox;
        Label garageCount, detailTitle, detailInfo;
        FlatButton fullGradeButton, fullGearButton, resetGearButton, unlockButton;
        string selectedKart;

        // 设置页
        Dropdown cultureBox;
        Toggle darkToggle;

        // 日志页
        TextBox logBox;

        // 窗口：最大化状态与还原前的位置
        IconButton maximizeButton, minButton, closeButton;
        Label versionLabel;
        bool maximized;
        Rectangle restoreBounds;

        public MainForm(AppPaths paths, Log log, string version)
        {
            this.paths = paths; this.log = log; this.version = version;
            Dictionary<string, object> ignored;
            settings = LaunchSettings.Load(paths.ConfigFile, out ignored);
            Theme.Apply(settings.Dark);
            DarkNative.Enabled = settings.Dark;
            Text = "KartDrift Rebirth";
            // 任务栏 / Alt-Tab 用游戏本体的图标（exe 里已经嵌了同款 ico，这里再显式挂一次，避免落到 .NET 默认图标）。
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            // 版面按 1044 的内容宽度设计（车库右栏到 x=1020），窗口再小右栏就会被切掉。
            // 这里先按 96 DPI 的逻辑尺寸建，全部建完再整体乘 DPI 系数（见 ApplyDpi）。
            Size = new Size(1252, 720);
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            // 无边框窗口默认是硬直角，切一圈圆角才和卡片语言一致（否则四周会顶出方角）。
            M3Window.Round(this, Theme.Px(Theme.RadiusMedium));

            BuildShell();
            BuildLaunchPage();
            BuildGaragePage();
            BuildSettingsPage();
            BuildLogPage();
            ApplyDpi();
            ApplySavedBounds();
            // 用户拉窗口时按新尺寸重排一次，卡片跟着窗口走。
            Resize += delegate { RelayoutAll(); };
            Switch(0);

            log.Line += OnLogLine;
            FormClosing += delegate { Cleanup(); };
            Shown += delegate
            {
                if (Environment.GetEnvironmentVariable("REBIRTH_DUMP") == "1") DumpLayout();
                EnsureProfile();
                RefreshGarage();
                // 诊断开关：REBIRTH_AUTOSTART=1 时打开窗口就自动点一次“启动游戏”，
                // 用来在没有人工点击的情况下复现启动链问题。
                if (Environment.GetEnvironmentVariable("REBIRTH_AUTOSTART") == "1")
                {
                    var once = new System.Windows.Forms.Timer { Interval = 2000 };
                    once.Tick += delegate { once.Stop(); once.Dispose(); StartGame(); };
                    once.Start();
                }
            };
        }

        // ---------------- 外壳 ----------------
        /// <summary>
        /// 按当前 DPI 把整棵树放大：控件尺寸/坐标乘系数，窗口尺寸同步，
        /// 各控件内部的自绘坐标靠 Graphics 的世界变换放大（见各自 OnPaint）。
        /// </summary>
        void ApplyDpi()
        {
            // 手动放大和 Anchor 会抢同一件事：改窗口大小时 Anchor 把“逻辑→设备”的差值当成拉伸量，
            // 叠在已经放大的控件上，右侧卡片和窗口按钮就被推出屏幕。这里统一把 Anchor 归零，
            // 之后的位置全部由 RelayoutAll 按当前尺寸算，拖动拉伸也走同一套。
            ClearAnchors(this);
            if (Theme.Scale != 1f) ScaleTree(this);
            Size = new Size(Theme.Px(1252), Theme.Px(720));
            M3Window.Round(this, Theme.Px(Theme.RadiusMedium));
            RelayoutAll();
        }

        static void ClearAnchors(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                child.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                ClearAnchors(child);
            }
        }

        Rectangle R(int x, int y, int w, int h)
        {
            return new Rectangle(Theme.Px(x), Theme.Px(y), Math.Max(1, Theme.Px(w)), Math.Max(1, Theme.Px(h)));
        }

        List<Action> relayouts = new List<Action>();
        bool inRelayout;

        /// <summary>按当前窗口大小重排外壳与各页面。所有坐标都是 96 DPI 的逻辑值，这里统一乘 DPI 系数。</summary>
        void RelayoutAll()
        {
            if (inRelayout || rail == null || content == null) return;
            inRelayout = true;
            try
            {
                int railW = Theme.Px(RailWidth), headerH = Theme.Px(HeaderHeight);
                rail.Bounds = new Rectangle(0, 0, railW, Height);
                header.Bounds = new Rectangle(railW, 0, Math.Max(1, Width - railW), headerH);
                content.Bounds = new Rectangle(railW, headerH, Math.Max(1, Width - railW), Math.Max(1, Height - headerH));
                foreach (var pageControl in pages) pageControl.Bounds = new Rectangle(0, 0, content.Width, content.Height);

                // 顶栏：标题靠左固定，状态与三个窗口按钮贴右边。
                int hw = Theme.U(header.Width);
                stateChip.Bounds = R(hw - 340, 44, 240, 24);
                minButton.Bounds = R(hw - 140, 12, 40, 40);
                maximizeButton.Bounds = R(hw - 96, 12, 40, 40);
                closeButton.Bounds = R(hw - 52, 12, 40, 40);

                // 左栏底部版本号贴底。
                versionLabel.Bounds = R(28, Theme.U(rail.Height) - 40, RailWidth - 40, 18);

                foreach (Action layout in relayouts) layout();
                foreach (var pageControl in pages) pageControl.Invalidate();
            }
            finally { inRelayout = false; }
        }

        /// <summary>滚轮：只要指针在车库列表上就滚它，不必先点一下让它拿到焦点。</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (kartList != null && kartList.Parent != null && kartList.Visible && !kartList.HandledWheelRecently
                && kartList.ClientRectangle.Contains(kartList.PointToClient(Cursor.Position)))
            {
                kartList.ScrollBy(e.Delta);
                return;
            }
            base.OnMouseWheel(e);
        }

        /// <summary>窗口能拉到的最小尺寸 + 上次退出时的尺寸。太小的话左右两栏会压在一起。</summary>
        void ApplySavedBounds()
        {
            int minW = Theme.Px(1100), minH = Theme.Px(660);
            MinimumSize = new Size(minW, minH);
            if (settings.WinW > 0 && settings.WinH > 0)
                Size = new Size(Math.Max(settings.WinW, minW), Math.Max(settings.WinH, minH));
            CenterOnScreen();
        }

        /// <summary>
        /// 尺寸是按设计稿算的，高 DPI 下可能比桌面还大（100% 的外接屏尤其明显），
        /// 这里先压到工作区内，再居中，避免启动就顶到屏幕外、右侧按钮看不见。
        /// </summary>
        void CenterOnScreen()
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(Width, area.Width - 8), h = Math.Min(Height, area.Height - 8);
            if (w != Width || h != Height) Size = new Size(Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        }

        /// <summary>诊断用：把窗口尺寸和几个关键控件的实际位置写出来，排查布局错位时用（REBIRTH_DUMP=1）。</summary>
        void DumpLayout()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("scale=" + Theme.Scale + " form=" + Width + "x" + Height + " loc=" + Location + " client=" + ClientSize.Width + "x" + ClientSize.Height);
                var sc = Screen.FromPoint(Cursor.Position);
                sb.AppendLine("screen=" + sc.DeviceName + " bounds=" + sc.Bounds + " work=" + sc.WorkingArea + " dpi=" + Theme.Scale);
                sb.AppendLine("rail=" + rail.Bounds + " header=" + header.Bounds + " content=" + content.Bounds);
                if (pages.Count > 0) sb.AppendLine("page0=" + pages[0].Bounds + " children=" + pages[0].Controls.Count);
                foreach (Control c in content.Controls)
                    sb.AppendLine("  page " + c.Bounds);
                if (pages.Count > 1)
                {
                    sb.AppendLine("garage page children=" + pages[1].Controls.Count);
                    foreach (Control c in pages[1].Controls) sb.AppendLine("  " + c.GetType().Name + " " + c.Bounds);
                    foreach (Control c in pages[1].Controls)
                        foreach (Control d in c.Controls)
                            sb.AppendLine("    " + d.GetType().Name + " " + d.Bounds);
                }
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "rebirth-layout.txt"), sb.ToString());
            }
            catch { }
        }

        static void ScaleTree(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var b = child.Bounds;
                child.Bounds = new Rectangle(Theme.Px(b.X), Theme.Px(b.Y),
                    Math.Max(1, Theme.Px(b.Width)), Math.Max(1, Theme.Px(b.Height)));
                ScaleTree(child);
            }
        }

        void BuildShell()
        {
            rail = new Panel { Bounds = new Rectangle(0, 0, RailWidth, Height), BackColor = Theme.SurfaceDim, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left };
            rail.Paint += PaintRail;
            Controls.Add(rail);

            var logo = new Label
            {
                Text = "KARTDRIFT",
                Font = Theme.Caption,
                ForeColor = Theme.Primary, BackColor = Color.Transparent,
                Bounds = new Rectangle(28, 26, 160, 16)
            };
            rail.Controls.Add(logo);
            var brand = new Label
            {
                Text = "REBIRTH",
                Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold),
                ForeColor = Theme.OnSurface, BackColor = Color.Transparent,
                Bounds = new Rectangle(28, 42, 180, 30)
            };
            rail.Controls.Add(brand);

            string[] names = { "启动游戏", "车 库", "设 置", "运行日志" };
            for (int i = 0; i < names.Length; i++)
            {
                var item = new NavItem(i) { Text = names[i], Bounds = new Rectangle(16, 112 + i * 52, RailWidth - 32, 48), Tag = i };
                int index = i;
                item.Click += delegate { Switch(index); };
                rail.Controls.Add(item);
                navs.Add(item);
            }

            var ver = versionLabel = new Label
            {
                Text = "v" + version + "  ·  Material 3",
                Font = Theme.Caption,
                ForeColor = Theme.Outline,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(28, Height - 40, RailWidth - 40, 18)
            };
            rail.Controls.Add(ver);

            header = new Panel { Bounds = new Rectangle(RailWidth, 0, Width - RailWidth, HeaderHeight), BackColor = Theme.Surface, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.OutlineVariant))
                {
                    // 高度要用设备像素（DPI 放大后 HeaderHeight 只是逻辑值）。
                    e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
                    e.Graphics.DrawLine(pen, 0, 0, 0, header.Height);
                }
            };
            header.MouseDown += DragWindow;
            header.MouseMove += DragMove;
            // 双击标题栏最大化/还原，跟原生窗口的习惯一致。
            header.DoubleClick += delegate { if (HitEdge(header, header.PointToClient(Cursor.Position)) == 0) ToggleMaximize(); };
            Controls.Add(header);

            // M3 medium top app bar：标题压在底边，上方留出状态区。
            titleLabel = new Label
            {
                Text = "启动游戏",
                Font = Theme.H1,
                ForeColor = Theme.OnSurface,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(32, 40, 520, 32)
            };
            titleLabel.MouseDown += DragWindow;
            titleLabel.MouseMove += DragMove;
            header.Controls.Add(titleLabel);

            subtitleLabel = new Label
            {
                Text = "",
                Font = Theme.Small,
                ForeColor = Theme.OnSurfaceVariant,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(32, 70, 620, 18)
            };
            subtitleLabel.MouseDown += DragWindow;
            subtitleLabel.MouseMove += DragMove;
            header.Controls.Add(subtitleLabel);

            stateChip = new Label
            {
                Text = "●  待机",
                Font = Theme.Small,
                ForeColor = Theme.Outline,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleRight,
                Bounds = new Rectangle(header.Width - 340, 44, 240, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            header.Controls.Add(stateChip);

            var min = minButton = new IconButton(Icons.Minimize) { Bounds = new Rectangle(header.Width - 140, 12, 40, 40) };
            min.Click += delegate { WindowState = FormWindowState.Minimized; };
            maximizeButton = new IconButton(Icons.Maximize) { Bounds = new Rectangle(header.Width - 96, 12, 40, 40) };
            maximizeButton.Click += delegate { ToggleMaximize(); };
            var close = closeButton = new IconButton(Icons.Close) { Danger = true, Bounds = new Rectangle(header.Width - 52, 12, 40, 40) };
            close.Click += delegate { Close(); };
            header.Controls.Add(min);
            header.Controls.Add(maximizeButton);
            header.Controls.Add(close);

            content = new Panel { Bounds = new Rectangle(RailWidth, HeaderHeight, Width - RailWidth, Height - HeaderHeight), BackColor = Theme.Surface, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            Controls.Add(content);
            content.Resize += delegate { foreach (var pageControl in pages) pageControl.Bounds = new Rectangle(0, 0, content.Width, content.Height); };

            // 自绘标题栏没有系统边框，拉伸要靠自己抓边：这几个铺满客户区的面板负责命中边缘。
            HookResize(rail);
            HookResize(header);
            HookResize(content);
        }

        const int RailWidth = 236;
        const int HeaderHeight = 104;

        void PaintRail(object sender, PaintEventArgs e)
        {
            using (var pen = new Pen(Theme.OutlineVariant)) e.Graphics.DrawLine(pen, rail.Width - 1, 0, rail.Width - 1, rail.Height);
        }

        Point dragOffset;
        bool dragging;
        void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            // 边缘几像素是拉伸区，让给拉伸，别在同一个点上又拖窗又改尺寸。
            if (resizeEdge != 0 || HitEdge((Control)sender, e.Location) != 0) return;
            dragging = true;
            // 用“鼠标屏幕坐标 − 窗口左上角”存偏移：这样点标题、点副标题都不会把窗口弹开一截。
            var screen = ((Control)sender).PointToScreen(e.Location);
            dragOffset = new Point(screen.X - Left, screen.Y - Top);
        }
        void DragMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            // 左键已经松开却没收到 MouseUp（比如在窗口外松手、或在子控件上松手）时，必须自己收尾，
            // 否则光标再回到顶栏就会在没按键的情况下继续拖动窗口。
            if ((Control.MouseButtons & MouseButtons.Left) == 0)
            {
                dragging = false;
                return;
            }
            var screen = ((Control)sender).PointToScreen(e.Location);
            Location = new Point(screen.X - dragOffset.X, screen.Y - dragOffset.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }
        protected override void OnDeactivate(EventArgs e) { dragging = false; base.OnDeactivate(e); }

        /// <summary>
        /// 把某个页面渲染成图片后退出。只用于自检排版（车名/编号是否挤在一起这类问题），
        /// 不上屏、不启动服务，也不碰用户桌面。
        /// </summary>
        public void Shot(string file, int pageIndex)
        {
            Show();
            Application.DoEvents();
            if (pageIndex >= 0 && pageIndex < pages.Count) Switch(pageIndex);
            Application.DoEvents();
            Thread.Sleep(350);
            Application.DoEvents();
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            Close();
        }

        void Switch(int index)
        {
            page = index;
            for (int i = 0; i < navs.Count; i++) { navs[i].Selected = i == index; navs[i].Invalidate(); }
            for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == index;
            titleLabel.Text = new[] { "启动游戏", "车 库", "设 置", "运行日志" }[index];
            subtitleLabel.Text = new[]
            {
                "把客户端指向本机服务，登录、车库、改装全部离线完成",
                "等级、齿轮与实测数据在这里改，写入存档后下次进游戏生效",
                "偏好设置与本地数据位置",
                "客户端与服务端的每一条往返都在这里"
            }[index];
            if (index == 1) RefreshGarage();
            if (index == 3) RefreshLog();
        }

        Control NewPage()
        {
            var pageControl = new Panel { Bounds = new Rectangle(0, 0, content.Width, content.Height), BackColor = Theme.Bg };
            content.Controls.Add(pageControl);
            pages.Add(pageControl);
            HookResize(pageControl);
            return pageControl;
        }

        // ---------------- 窗口拉伸 ----------------
        const int EdgeBand = 7;          // 逻辑像素，实际按 DPI 放大
        int resizeEdge;                   // 0 无 / 1 左 / 2 右 / 3 上 / 4 下 / 5 左上 / 6 右上 / 7 左下 / 8 右下
        Rectangle resizeStartBounds;
        Point resizeStartMouse;

        void HookResize(Control c)
        {
            c.MouseDown += ResizeDown;
            c.MouseMove += ResizeMove;
            c.MouseUp += delegate { resizeEdge = 0; };
            c.MouseLeave += delegate { if (resizeEdge == 0) c.Cursor = Cursors.Default; };
        }

        /// <summary>鼠标落在窗口边缘几像素内就当成拉伸区（0 表示不在边缘）。</summary>
        int HitEdge(Control c, Point clientPoint)
        {
            if (maximized) return 0;
            var p = PointToClient(c.PointToScreen(clientPoint));
            int band = Theme.Px(EdgeBand);
            bool left = p.X <= band, right = p.X >= Width - band;
            bool top = p.Y <= band, bottom = p.Y >= Height - band;
            if (left && top) return 5;
            if (right && top) return 6;
            if (left && bottom) return 7;
            if (right && bottom) return 8;
            if (left) return 1;
            if (right) return 2;
            if (top) return 3;
            if (bottom) return 4;
            return 0;
        }

        static Cursor CursorFor(int edge)
        {
            if (edge == 1 || edge == 2) return Cursors.SizeWE;
            if (edge == 3 || edge == 4) return Cursors.SizeNS;
            if (edge == 5 || edge == 8) return Cursors.SizeNWSE;
            if (edge == 6 || edge == 7) return Cursors.SizeNESW;
            return Cursors.Default;
        }

        void ResizeDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var c = (Control)sender;
            int edge = HitEdge(c, e.Location);
            if (edge == 0) return;
            resizeEdge = edge;
            dragging = false;
            resizeStartBounds = Bounds;
            resizeStartMouse = Cursor.Position;
            c.Capture = true;
        }

        void ResizeMove(object sender, MouseEventArgs e)
        {
            var c = (Control)sender;
            if (resizeEdge == 0)
            {
                c.Cursor = CursorFor(HitEdge(c, e.Location));
                return;
            }
            // 和拖动窗口一样：左键已经松开却没收到 MouseUp 时自己收尾。
            if ((Control.MouseButtons & MouseButtons.Left) == 0)
            {
                resizeEdge = 0;
                c.Capture = false;
                return;
            }
            var cur = Cursor.Position;
            int dx = cur.X - resizeStartMouse.X, dy = cur.Y - resizeStartMouse.Y;
            int l = resizeStartBounds.Left, t = resizeStartBounds.Top;
            int r = resizeStartBounds.Right, b = resizeStartBounds.Bottom;
            int minW = MinimumSize.Width, minH = MinimumSize.Height;
            if (resizeEdge == 1 || resizeEdge == 5 || resizeEdge == 7) l = Math.Min(l + dx, r - minW);
            if (resizeEdge == 2 || resizeEdge == 6 || resizeEdge == 8) r = Math.Max(r + dx, l + minW);
            if (resizeEdge == 3 || resizeEdge == 5 || resizeEdge == 6) t = Math.Min(t + dy, b - minH);
            if (resizeEdge == 4 || resizeEdge == 7 || resizeEdge == 8) b = Math.Max(b + dy, t + minH);
            Bounds = new Rectangle(l, t, r - l, b - t);
        }

        void ToggleMaximize()
        {
            if (!maximized)
            {
                restoreBounds = Bounds;
                maximized = true;
                M3Window.Enabled = false;
                Bounds = Screen.FromHandle(Handle).WorkingArea;
            }
            else
            {
                maximized = false;
                Bounds = restoreBounds;
                M3Window.Enabled = true;
                M3Window.Round(this, Theme.Px(Theme.RadiusMedium));
            }
            if (maximizeButton != null)
            {
                maximizeButton.Icon = maximized ? Icons.Restore : Icons.Maximize;
                maximizeButton.Invalidate();
            }
        }

        // ---------------- 启动页 ----------------
        void BuildLaunchPage()
        {
            var page = NewPage();

            var startCard = new Card { Bounds = new Rectangle(24, 24, 580, 192), Title = "本地启动", Hint = "把客户端指向本机服务，登录、车库、改装全部离线完成", Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            page.Controls.Add(startCard);

            startCard.Controls.Add(Caption("游戏目录", 24, 82));
            pathBox = new InputBox { Bounds = new Rectangle(24, 104, 372, 44), Text = settings.GamePath, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            startCard.Controls.Add(pathBox);
            var browseButton = new FlatButton { Text = "更改目录", Accent = false, Icon = Icons.Folder, Bounds = new Rectangle(408, 104, 148, 44), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            browseButton.Click += delegate { BrowseGame(); };
            startCard.Controls.Add(browseButton);

            var tips = new Label
            {
                Text = "启动器会自动拉起本地服务并接管频道参数，游戏里不用再配服务器。",
                Font = Theme.Small,
                ForeColor = Theme.OnSurfaceVariant,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(24, 156, 532, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            startCard.Controls.Add(tips);

            var stateCard = new Card { Bounds = new Rectangle(620, 24, 372, 200), Title = "运行状态", Hint = "启动后无需人工干预，本地服务自动接管", Anchor = AnchorStyles.Top | AnchorStyles.Right };
            page.Controls.Add(stateCard);

            statusLine = new Label { Text = "●  待机", Font = Theme.Body, ForeColor = Theme.OnSurface, BackColor = Color.Transparent, Bounds = new Rectangle(24, 74, 324, 24) };
            portLine = new Label { Text = "本地服务：未启动", Font = Theme.Small, ForeColor = Theme.OnSurfaceVariant, BackColor = Color.Transparent, Bounds = new Rectangle(24, 102, 324, 20) };
            loginLine = new Label { Text = "登录状态：未登录", Font = Theme.Small, ForeColor = Theme.OnSurfaceVariant, BackColor = Color.Transparent, Bounds = new Rectangle(24, 124, 324, 20) };
            loginMeter = new Meter { Bounds = new Rectangle(24, 164, 324, 6), Value = 0, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            stateCard.Controls.Add(statusLine);
            stateCard.Controls.Add(portLine);
            stateCard.Controls.Add(loginLine);
            stateCard.Controls.Add(loginMeter);

            var infoCard = new Card { Bounds = new Rectangle(620, 240, 372, 160), Title = "本地存档", Hint = "所有改动都写在这份存档里", Anchor = AnchorStyles.Top | AnchorStyles.Right };
            page.Controls.Add(infoCard);
            inventoryLine = new Label { Text = "库存：读取中…", Font = Theme.Body, ForeColor = Theme.OnSurface, BackColor = Color.Transparent, Bounds = new Rectangle(24, 74, 324, 24) };
            infoCard.Controls.Add(inventoryLine);
            var openProfile = new FlatButton { Text = "存档目录", Accent = false, Icon = Icons.Folder, Bounds = new Rectangle(24, 106, 140, 40) };
            openProfile.Click += delegate { Shell(paths.Data); };
            infoCard.Controls.Add(openProfile);
            var resetProfile = new FlatButton { Text = "重置存档", Accent = false, Danger = true, TextOnly = true, Icon = Icons.Trash, Bounds = new Rectangle(172, 106, 120, 40) };
            resetProfile.Click += delegate { ResetProfile(); };
            infoCard.Controls.Add(resetProfile);

            var logCard = new Card { Bounds = new Rectangle(24, 232, 580, 364), Title = "启动流水", Hint = "", Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            page.Controls.Add(logCard);
            launchLog = new TextBox
            {
                Bounds = new Rectangle(22, 56, 536, 288),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.ContainerLow,
                ForeColor = Theme.OnSurfaceVariant,
                Font = Theme.Mono,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            DarkNative.Apply(launchLog);
            logCard.Controls.Add(launchLog);

            // 主操作用扩展 FAB，放在内容区右下角（M3 里 FAB 就是"当前界面最重要的一件事"）。
            launchButton = new Fab { Text = "启动游戏", Icon = Icons.Play, Bounds = new Rectangle(620 + 372 - 168, 616 - 56 - 20, 168, 56), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            launchButton.Click += delegate { StartGame(); };
            page.Controls.Add(launchButton);
            launchButton.BringToFront();

            // 窗口被拉成什么比例都按这套算：左栏卡片跟着变宽，右栏固定宽度贴右边，右下角留给 FAB。
            relayouts.Add(delegate
            {
                int W = Theme.U(page.Width), H = Theme.U(page.Height);
                const int margin = 24, gap = 16, rightW = 372;
                int leftW = Math.Max(420, W - margin * 2 - gap - rightW);
                startCard.Bounds = R(margin, margin, leftW, 192);
                stateCard.Bounds = R(margin + leftW + gap, margin, rightW, 200);
                infoCard.Bounds = R(margin + leftW + gap, 240, rightW, 160);
                int logH = Math.Max(160, H - 232 - margin);
                logCard.Bounds = R(margin, 232, leftW, logH);
                launchButton.Bounds = R(W - margin - 168, H - margin - 56, 168, 56);

                browseButton.Bounds = R(leftW - margin - 148, 104, 148, 44);
                pathBox.Bounds = R(24, 104, Math.Max(160, leftW - 208), 44);
                tips.Bounds = R(24, 156, Math.Max(160, leftW - 48), 20);
                launchLog.Bounds = R(22, 56, Math.Max(160, leftW - 44), Math.Max(80, logH - 76));

                statusLine.Bounds = R(24, 74, rightW - 48, 24);
                portLine.Bounds = R(24, 102, rightW - 48, 20);
                loginLine.Bounds = R(24, 124, rightW - 48, 20);
                loginMeter.Bounds = R(24, 164, rightW - 48, 6);
            });
        }

        Label Caption(string text, int x, int y)
        {
            return new Label
            {
                Text = text,
                Font = Theme.Small,
                ForeColor = Theme.OnSurfaceVariant,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(x, y, 300, 18)
            };
        }

        void BrowseGame()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择包含 KartDrift 文件夹的游戏目录";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    string exe = GameLocator.Resolve(dialog.SelectedPath);
                    if (exe == null) { Info("这个目录里没找到 KartDrift-Win64-Shipping.exe"); return; }
                    pathBox.Text = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(exe)));
                    settings.GamePath = pathBox.Text;
                    settings.Save(paths.ConfigFile);
                    Info("已识别游戏目录");
                }
            }
        }

        void ApplySettingsFromUi()
        {
            // 玩家名、分辨率、窗口模式已从界面移除：这三项交给游戏本身（游戏内的起名/画面设置）
            // 或配置文件默认值，启动器只负责记住游戏目录。
            settings.GamePath = pathBox.Text.Trim();
            settings.Save(paths.ConfigFile);
        }

        void EnsureProfile()
        {
            try
            {
                if (profile == null)
                {
                    profile = new Profile(paths.StateFile, paths.Assets, Bundle.Templates(), log.Write,
                        settings.RiderName, settings.FreshStart);
                    if (settings.FreshStart) { settings.FreshStart = false; settings.Save(paths.ConfigFile); }
                    profile.Performance = new Performance(J.S(J.Get(Bundle.Templates(), "PqLogin") is string
                        ? J.D(J.Read(J.S(Bundle.Templates()["PqLogin"])))["accountId"] : "LocalQA"));
                    // account 用模板里的真实账号，车身密文的密钥由它派生
                    var login = J.D(J.Read(J.S(Bundle.Templates()["PqLogin"])));
                    profile.Performance = new Performance(J.S(login["accountId"]));
                }
                inventoryLine.Text = "库存：" + profile.InventoryCount() + " 件 / 车辆 " + profile.OwnedKarts().Count + " 台";
            }
            catch (Exception e)
            {
                Info("存档初始化失败：" + e.Message);
            }
        }

        void StartGame()
        {
            if (running != null && !running.IsCompleted) return;
            ApplySettingsFromUi();
            string exe = GameLocator.Find(settings.GamePath);
            if (exe == null)
            {
                Info("没有找到游戏，请点「更改目录」选中 KartDrift-Win64-Shipping.exe");
                return;
            }
            settings.GamePath = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(exe)));
            settings.Save(paths.ConfigFile);
            pathBox.Text = settings.GamePath;

            launchButton.Enabled = false;
            SetState("正在准备…", Theme.Accent, "窗口已锁定，请勿关闭启动器");
            loginMeter.Value = 0.1;

            running = Task.Run(delegate
            {
                try
                {
                    EnsureProfile();
                    // 名字只由游戏内的起名/改名界面写档，这里不再回填启动器输入框的值，
                    // 否则会把“游戏里还没起名”的状态直接盖掉。

                    // 释放上一轮资源
                    if (gateway != null) { gateway.Dispose(); gateway = null; }
                    if (launcher != null) { launcher.Dispose(); launcher = null; }

                    Ui(delegate
                    {
                        SetState("正在启动本地服务…", Theme.Accent, "");
                        loginMeter.Value = 0.25;
                    });
                    GameLauncher.StopClassicLauncherHosts(log);
                    var route = GameLauncher.ResolveServerRoute(exe, "Local", Gateway.LocalPort);
                    if (route.UsesClassicPak) log.Write("检测到 ClassicLauncher PAK，网关适配为 " + route.Name + " / " + route.Port);
                    gateway = new Gateway(profile, log, route.Port);
                    Ui(delegate
                    {
                        portLine.Text = "本地服务：ws " + gateway.Port + " / ping " + gateway.PingPort;
                        loginMeter.Value = 0.4;
                    });

                    launcher = new GameLauncher(exe, settings, log);
                    launcher.ServerName = route.Name;
                    launcher.GatewayPort = route.Port;
                    Ui(delegate { SetState("正在拉起游戏…", Theme.Accent, ""); loginMeter.Value = 0.55; });
                    launcher.Start();
                    // 频道物理参数只能从客户端自己的代码段读，把进程交给网关。
                    if (gateway != null) gateway.GameProcess = launcher.Process;
                    launcher.WaitForExit(() => gateway.LoginComplete, ok =>
                    {
                        Ui(delegate
                        {
                            if (ok) { SetState("游戏运行中", Theme.Good, "已进入大厅；退出游戏后本窗口可继续管理存档"); loginMeter.Value = 1.0; loginLine.Text = "登录状态：已登录"; }
                            else { SetState("未检测到登录", Theme.Bad, "游戏已退出或超时，详见运行日志"); loginMeter.Value = 0.6; loginLine.Text = "登录状态：未完成"; }
                        });
                    });

                    Ui(delegate
                    {
                        SetState("已退出游戏", Theme.Muted, "存档已保存");
                        loginMeter.Value = gateway != null && gateway.LoginComplete ? 1 : 0;
                        launchButton.Enabled = true;
                        // 游戏内的起名/改装会写回 state.json；重新加载一次，
                        // 避免启动器还显示重置前的空名字或旧车辆状态。
                        profile = null;
                        EnsureProfile();
                        RefreshGarage();
                    });
                }
                catch (Exception e)
                {
                    log.Write("启动失败：" + e);
                    Ui(delegate
                    {
                        SetState("启动失败", Theme.Bad, e.Message);
                        loginMeter.Value = 0;
                        launchButton.Enabled = true;
                    });
                }
            });
        }

        void Ui(Action action)
        {
            if (IsDisposed) return;
            try { BeginInvoke(new Action(delegate { if (!IsDisposed) action(); })); }
            catch { }
        }

        void SetState(string text, Color color, string detail)
        {
            statusLine.Text = "●  " + text;
            statusLine.ForeColor = color;
            stateChip.Text = "●  " + text;
            stateChip.ForeColor = color;
            if (!String.IsNullOrEmpty(detail)) log.Write(detail);
        }

        void Cleanup()
        {
            try { if (launcher != null) launcher.Stop(); } catch { }
            try { if (gateway != null) gateway.Dispose(); } catch { }
            // 记下这次的窗口尺寸，下次打开按用户拉出来的比例还原。
            var bounds = maximized ? restoreBounds : Bounds;
            if (bounds.Width > 0 && bounds.Height > 0) { settings.WinW = bounds.Width; settings.WinH = bounds.Height; }
            try { settings.Save(paths.ConfigFile); } catch { }
        }

        // ---------------- 车库页 ----------------
        void BuildGaragePage()
        {
            var page = NewPage();

            var toolbar = new Card { Bounds = new Rectangle(24, 24, 968, 76), Radius = Theme.RadiusLarge, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            page.Controls.Add(toolbar);
            searchBox = new InputBox { Bounds = new Rectangle(24, 16, 300, 44), Placeholder = "搜索车名 / 编号" };
            searchBox.TextChanged += delegate { RefreshGarage(); };
            toolbar.Controls.Add(searchBox);
            garageCount = new Label { Text = "", Font = Theme.Small, ForeColor = Theme.OnSurfaceVariant, BackColor = Color.Transparent, Bounds = new Rectangle(340, 27, 140, 22) };
            toolbar.Controls.Add(garageCount);

            unlockButton = new FlatButton { Text = "补齐库存", Accent = false, Icon = Icons.Bolt, Bounds = new Rectangle(588, 16, 140, 44), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            unlockButton.Click += delegate { UnlockInventory(); };
            fullGradeButton = new FlatButton { Text = "等级拉满", Bounds = new Rectangle(736, 16, 100, 44), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            fullGradeButton.Click += delegate { ApplyToSelected(p => profile.MaxGrade(p)); };
            fullGearButton = new FlatButton { Text = "齿轮拉满", Bounds = new Rectangle(844, 16, 100, 44), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            fullGearButton.Click += delegate { ApplyToSelected(p => profile.MaxGears(p)); };
            toolbar.Controls.Add(unlockButton);
            toolbar.Controls.Add(fullGradeButton);
            toolbar.Controls.Add(fullGearButton);

            var listCard = new Card { Bounds = new Rectangle(24, 116, 612, 480), Radius = Theme.RadiusLarge, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            page.Controls.Add(listCard);
            kartList = new KartList
            {
                Bounds = new Rectangle(16, 16, 580, 448),
                RowHeight = 44
            };
            kartList.RowPainter = PaintKartRow;
            kartList.SelectionChanged += delegate { ShowDetail(); };
            listCard.Controls.Add(kartList);

            var detailCard = new Card { Bounds = new Rectangle(652, 116, 340, 480), Title = "车辆详情", Radius = Theme.RadiusLarge, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right };
            page.Controls.Add(detailCard);
            detailTitle = new Label { Text = "未选择", Font = Theme.H2, ForeColor = Theme.OnSurface, BackColor = Color.Transparent, Bounds = new Rectangle(24, 64, 292, 24) };
            detailCard.Controls.Add(detailTitle);
            detailInfo = new Label { Text = "在左侧选择一台车", Font = Theme.Small, ForeColor = Theme.OnSurfaceVariant, BackColor = Color.Transparent, Bounds = new Rectangle(24, 96, 292, 220) };
            detailCard.Controls.Add(detailInfo);

            resetGearButton = new FlatButton { Text = "重置齿轮", Accent = false, Danger = true, TextOnly = true, Icon = Icons.Refresh, Bounds = new Rectangle(24, 300, 292, 40) };
            resetGearButton.Click += delegate { ApplyToSelected(p => profile.ResetGears(p)); };
            detailCard.Controls.Add(resetGearButton);

            var tip = new Label
            {
                Text = "提示：先『齿轮拉满』再进游戏，改装差异最明显；\r\n齿轮预算固定 51 点，超出上限的档位会自动跳过。",
                Font = Theme.Small,
                ForeColor = Theme.Outline,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(24, 352, 292, 54)
            };
            detailCard.Controls.Add(tip);

            relayouts.Add(delegate
            {
                int W = Theme.U(page.Width), H = Theme.U(page.Height);
                const int margin = 24, gap = 16, detailW = 340;
                int listW = Math.Max(420, W - margin * 2 - gap - detailW);
                int bodyH = Math.Max(200, H - 116 - margin);
                toolbar.Bounds = R(margin, margin, W - margin * 2, 76);
                listCard.Bounds = R(margin, 116, listW, bodyH);
                detailCard.Bounds = R(margin + listW + gap, 116, detailW, bodyH);

                // 三个动作按钮贴工具条右边，搜索框宽度固定，避免和计数挤在一起。
                int cw = Theme.U(toolbar.Width);
                fullGearButton.Bounds = R(cw - 124, 16, 100, 44);
                fullGradeButton.Bounds = R(cw - 232, 16, 100, 44);
                unlockButton.Bounds = R(cw - 380, 16, 140, 44);
                kartList.Bounds = R(16, 16, Math.Max(200, Theme.U(listCard.Width) - 32), Math.Max(120, Theme.U(listCard.Height) - 32));
            });
        }

        List<string> garageRows = new List<string>();

        void RefreshGarage()
        {
            if (kartList == null) return;
            EnsureProfile();
            string filter = searchBox == null ? "" : searchBox.Text.Trim();
            var all = profile == null ? new List<string>() : profile.OwnedKarts();
            // 搜车名也搜编号：名字是给人看的，编号是排障/对表用的，两样都认。
            garageRows = String.IsNullOrEmpty(filter)
                ? all
                : all.Where(k => k.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                              || KartNames.Display(k).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            // 列表按车名排序，玩家找车时不会看到一串无序的编号。
            garageRows.Sort((a, b) => String.Compare(KartNames.Display(a), KartNames.Display(b), StringComparison.CurrentCulture));
            kartList.ResetScroll();
            kartList.Items.Clear();
            foreach (string kart in garageRows) kartList.Items.Add(kart);
            if (garageCount != null) garageCount.Text = garageRows.Count + " / " + all.Count + " 台";
            if (kartList.Items.Count > 0 && kartList.SelectedIndex < 0) kartList.SelectedIndex = 0;
        }

        /// <summary>画一行：坐标已是逻辑像素（g 也按 DPI 缩放好了），背景由 KartList 负责。</summary>
        void PaintKartRow(Graphics g, Rectangle row, string kart, bool selected, int index)
        {
            var info = profile == null ? null : profile.KartRow(kart);
            string type = info == null ? "" : J.S(J.Get(info, "type", ""));
            long grade = info == null ? 0 : J.I(J.Get(info, "grade", 0));
            long level = info == null ? 0 : J.I(J.Get(info, "level", 0));
            long gear = info == null ? 0 : J.I(J.Get(info, "gear", 0));
            bool hasData = info != null && J.Truth(J.Get(info, "hasData", false));

            // 右侧几列按行宽右对齐，窗口拉宽时不会挤在左边留一大片空白；
            // 窄窗口放不下时先丢掉“齿轮”“类型”，保证车名不被压着。
            const int statusW = 64, gearW = 72, lvW = 76, typeW = 52;
            bool showGear = row.Width >= 480;
            bool showType = row.Width >= 420;
            int xStatus = row.Width - 12 - statusW;
            int xDot = xStatus - 14;
            int cursor = xDot - 12;
            int xGear = 0, xType = 0, nameRight = cursor;
            if (showGear) { xGear = cursor - gearW; cursor = xGear - 8; }
            int xLv = cursor - lvW;
            cursor = xLv - 8;
            if (showType) { xType = cursor - typeW; cursor = xType - 8; }
            nameRight = cursor;
            int nameW = Math.Max(60, nameRight - 16 - 12);

            // 第一行车名，第二行小字编号：既方便认，也方便和存档/日志对照。
            Color nameColor = selected ? Theme.OnSecondaryContainer : Theme.OnSurface;
            Color subColor = selected ? Theme.OnSecondaryContainer : Theme.OnSurfaceVariant;
            Theme.Draw(g, KartNames.Display(kart), Theme.Body, nameColor,
                new Rectangle(row.X + 16, row.Y + 2, nameW, 20), ContentAlignment.MiddleLeft);
            Theme.Draw(g, KartNames.ShortId(kart), Theme.Mono, subColor,
                new Rectangle(row.X + 16, row.Y + 22, nameW, 16), ContentAlignment.MiddleLeft);

            if (showType)
                Theme.Draw(g, type == "Speed" ? "竞速" : type == "Item" ? "道具" : type,
                    Theme.Small, subColor, new Rectangle(row.X + xType, row.Y, typeW, row.Height), ContentAlignment.MiddleLeft);
            Theme.Draw(g, "Lv " + grade + (level > 0 ? "." + level : ""),
                Theme.Small, nameColor, new Rectangle(row.X + xLv, row.Y, lvW, row.Height), ContentAlignment.MiddleLeft);
            if (showGear)
                Theme.Draw(g, "齿轮 " + gear, Theme.Small, subColor,
                    new Rectangle(row.X + xGear, row.Y, gearW, row.Height), ContentAlignment.MiddleLeft);
            Theme.Dot(g, new Point(row.X + xDot, row.Y + row.Height / 2), 4, hasData ? Theme.Tertiary : Theme.Outline);
            Theme.Draw(g, hasData ? "有实测" : "无数据", Theme.Small, hasData ? Theme.Tertiary : Theme.Outline,
                new Rectangle(row.X + xStatus, row.Y, statusW, row.Height), ContentAlignment.MiddleLeft);
        }

        void ShowDetail()
        {
            if (kartList == null || kartList.SelectedIndex < 0 || kartList.SelectedIndex >= kartList.Items.Count) return;
            selectedKart = (string)kartList.Items[kartList.SelectedIndex];
            if (profile == null) return;
            var row = profile.KartRow(selectedKart);
            detailTitle.Text = KartNames.Display(selectedKart);
            string type = J.S(J.Get(row, "type", ""));
            long grade = J.I(J.Get(row, "grade", 0));
            long level = J.I(J.Get(row, "level", 0));
            long gear = J.I(J.Get(row, "gear", 0));
            long budget = J.I(J.Get(row, "gearBudget", 51));
            bool hasData = J.Truth(J.Get(row, "hasData", false));
            detailInfo.Text =
                "编号：" + KartNames.ShortId(selectedKart) + "\r\n" +
                "类型：" + (type == "Speed" ? "竞速车" : type == "Item" ? "道具车" : type) + "\r\n" +
                "等级：" + grade + (level > 0 ? "  ·  强化 " + level : "") + "\r\n" +
                "已用齿轮：" + gear + " / " + budget + "\r\n" +
                "性能数据：" + (hasData ? "有逐档实测" : "未覆盖，改装按差值算法") + "\r\n\r\n" +
                (J.Truth(J.Get(row, "tunable", false)) ? "可调：齿轮与等级\r\n\r\n点击右侧按钮立即写入存档，\r\n下次进游戏生效。" : "该车不可调齿轮。");
        }

        void ApplyToSelected(Func<string, string> action)
        {
            if (String.IsNullOrEmpty(selectedKart)) { Info("请先在左侧选择一台车"); return; }
            try
            {
                string result = action(selectedKart);
                log.Write("[" + KartNames.Display(selectedKart) + "] " + result);
                Info(result);
                RefreshGarage();
                int index = garageRows.IndexOf(selectedKart);
                if (index >= 0) kartList.SelectedIndex = index;
            }
            catch (Exception e) { Info("操作失败：" + e.Message); }
        }

        void UnlockInventory()
        {
            try
            {
                if (profile == null) return;
                profile.Save();
                int count = profile.InventoryCount();
                Info("库存已补齐：" + count + " 件");
                RefreshGarage();
                inventoryLine.Text = "库存：" + count + " 件 / 车辆 " + profile.OwnedKarts().Count + " 台";
            }
            catch (Exception e) { Info("补齐失败：" + e.Message); }
        }

        // ---------------- 设置页 ----------------
        void BuildSettingsPage()
        {
            var page = NewPage();

            var card = new Card { Bounds = new Rectangle(24, 24, 560, 280), Title = "偏好设置", Hint = "启动器自身的行为；玩家名与画面参数交给游戏内的设置界面", Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            page.Controls.Add(card);

            card.Controls.Add(Caption("界面语言", 24, 76));
            cultureBox = new Dropdown { Bounds = new Rectangle(24, 98, 264, 44), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            cultureBox.AddItems("简体中文", "English");
            cultureBox.SelectedIndex = settings.Culture == "en-US" ? 1 : 0;
            card.Controls.Add(cultureBox);

            card.Controls.Add(Caption("深色模式", 24, 160));
            darkToggle = new Toggle { Bounds = new Rectangle(120, 156, 52, 32), Checked = settings.Dark };
            darkToggle.CheckedChanged += delegate { SwitchTheme(darkToggle.Checked); };
            card.Controls.Add(darkToggle);
            // 透明 Label 是“先加的在前”，会把开关上半截重新刷成卡片色（看着就是缺一块），所以把开关提到最前。
            darkToggle.BringToFront();

            var save = new FlatButton { Text = "保存设置", Bounds = new Rectangle(24, 208, 160, 44) };
            save.Click += delegate
            {
                settings.Culture = cultureBox.SelectedIndex == 1 ? "en-US" : "zh-Hans";
                settings.Dark = darkToggle.Checked;
                settings.Save(paths.ConfigFile);
                Info("设置已保存");
            };
            card.Controls.Add(save);

            var about = new Card { Bounds = new Rectangle(600, 24, 392, 220), Title = "关于", Hint = "", Anchor = AnchorStyles.Top | AnchorStyles.Right };
            page.Controls.Add(about);
            about.Controls.Add(new Label
            {
                Text = "KartDrift Rebirth  ·  v" + version + "\r\n本地离线启动器：自建本地服务，\r\n不修改游戏安装目录，不改官方 SDK。",
                Font = Theme.Small,
                ForeColor = Theme.OnSurfaceVariant,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(24, 66, 344, 66)
            });
            var openData = new FlatButton { Text = "存档目录", Accent = false, Icon = Icons.Folder, Bounds = new Rectangle(24, 146, 158, 44) };
            openData.Click += delegate { Shell(paths.Data); };
            var openLogs = new FlatButton { Text = "日志目录", Accent = false, Icon = Icons.Doc, Bounds = new Rectangle(194, 146, 158, 44) };
            openLogs.Click += delegate { Shell(paths.Logs); };
            about.Controls.Add(openData);
            about.Controls.Add(openLogs);

            relayouts.Add(delegate
            {
                int W = Theme.U(page.Width);
                const int margin = 24, gap = 16, aboutW = 392;
                about.Bounds = R(W - margin - aboutW, margin, aboutW, 220);
                card.Bounds = R(margin, margin, Math.Max(420, W - margin * 2 - gap - aboutW), 280);
                cultureBox.Bounds = R(24, 98, Math.Max(120, Theme.U(card.Width) - 48), 44);
            });
        }

        // ---------------- 换肤 ----------------
        /// <summary>深色/浅色即时切换：先记旧色板，换完按“旧色→新色”把已有控件的底色/字色原地改一遍。</summary>
        void SwitchTheme(bool dark)
        {
            settings.Dark = dark;
            settings.Save(paths.ConfigFile);
            ApplyTheme(dark);
        }

        void ApplyTheme(bool dark)
        {
            var before = Theme.Snapshot();
            Theme.Apply(dark);
            var after = Theme.Snapshot();
            var map = new Dictionary<Color, Color>();
            for (int i = 0; i < before.Length; i++)
                // 两套色板里可能出现同值不同角色（例如浅色的 containerLow 和 onPrimary 都是纯白），
                // 用“先出现的角色优先”，否则白底会被映射成 onPrimary 的深棕，输入框和日志框就变棕。
                if (before[i].ToArgb() != after[i].ToArgb() && !map.ContainsKey(before[i])) map[before[i]] = after[i];

            DarkNative.Enabled = dark;
            BackColor = Theme.Surface;
            RepaintTree(this, map);
            Invalidate(true);
            Update();
        }

        void RepaintTree(Control root, Dictionary<Color, Color> map)
        {
            foreach (Control child in root.Controls)
            {
                Color swap;
                if (map.TryGetValue(child.BackColor, out swap)) child.BackColor = swap;
                if (map.TryGetValue(child.ForeColor, out swap)) child.ForeColor = swap;
                // Base / Tint 是构造时抄下来的色值，换肤时必须一起映射，否则浅色下会留下一块深色底。
                var flat = child as FlatButton;
                if (flat != null && map.TryGetValue(flat.Base, out swap)) flat.Base = swap;
                var sw = child as Toggle;
                if (sw != null && map.TryGetValue(sw.Base, out swap)) sw.Base = swap;
                if (child is TextBox || child is ListBox) DarkNative.Refresh(child);
                RepaintTree(child, map);
            }
        }

        // ---------------- 日志页 ----------------
        void BuildLogPage()
        {
            var page = NewPage();
            var card = new Card { Bounds = new Rectangle(24, 24, 968, 572), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            page.Controls.Add(card);

            logBox = new TextBox
            {
                Bounds = new Rectangle(24, 24, 920, 448),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.ContainerLow,
                ForeColor = Theme.OnSurfaceVariant,
                Font = Theme.Mono,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            DarkNative.Apply(logBox);
            card.Controls.Add(logBox);

            var refresh = new FlatButton { Text = "刷新", Accent = false, Icon = Icons.Refresh, Bounds = new Rectangle(24, 500, 130, 44), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            refresh.Click += delegate { RefreshLog(); };
            var open = new FlatButton { Text = "打开日志目录", Accent = false, Icon = Icons.Folder, Bounds = new Rectangle(166, 500, 178, 44), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            open.Click += delegate { Shell(paths.Logs); };
            var copy = new FlatButton { Text = "复制全部", Accent = false, Icon = Icons.Copy, Bounds = new Rectangle(356, 500, 150, 44), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            copy.Click += delegate
            {
                try { Clipboard.SetText(logBox.Text); Info("已复制到剪贴板"); } catch { }
            };
            card.Controls.Add(refresh);
            card.Controls.Add(open);
            card.Controls.Add(copy);

            relayouts.Add(delegate
            {
                int W = Theme.U(page.Width), H = Theme.U(page.Height);
                const int margin = 24;
                card.Bounds = R(margin, margin, Math.Max(400, W - margin * 2), Math.Max(200, H - margin * 2));
                int cw = Theme.U(card.Width), ch = Theme.U(card.Height);
                logBox.Bounds = R(24, 24, Math.Max(200, cw - 48), Math.Max(100, ch - 124));
                refresh.Bounds = R(24, ch - 72, 130, 44);
                open.Bounds = R(166, ch - 72, 178, 44);
                copy.Bounds = R(356, ch - 72, 150, 44);
            });
        }

        void RefreshLog()
        {
            if (logBox == null) return;
            logBox.Text = log.Tail(400);
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        void OnLogLine(string line)
        {
            Ui(delegate
            {
                if (launchLog != null)
                {
                    launchLog.AppendText(line + Environment.NewLine);
                    if (launchLog.TextLength > 40000) launchLog.Text = launchLog.Text.Substring(launchLog.TextLength - 30000);
                    launchLog.SelectionStart = launchLog.TextLength;
                    launchLog.ScrollToCaret();
                }
                if (page == 3 && logBox != null)
                {
                    logBox.AppendText(line + Environment.NewLine);
                    logBox.SelectionStart = logBox.TextLength;
                    logBox.ScrollToCaret();
                }
            });
        }

        // ---------------- 杂项 ----------------
        void Info(string text)
        {
            log.Write(text);
            M3Dialog.Info(this, "KartDrift Rebirth", text);
        }

        void ResetProfile()
        {
            if (running != null && !running.IsCompleted)
            {
                Info("请先退出游戏，再重置存档。");
                return;
            }
            if (!M3Dialog.Confirm(this, "重置存档",
                    "会先备份当前存档，再清空车手名、车辆等级、齿轮和成绩。\r\n下次进入游戏时由游戏内重新起名，确定继续？", "确定重置")) return;
            try
            {
                // 不能只删 state.json：还要清掉启动器记住的名字，并把 FreshStart 打开。
                // Profile 构造器会把旧档移动为 state.json.old-时间戳，再按空档重建；
                // 游戏内认证看到 riderName 为空，才会重新弹出起名界面。
                settings.RiderName = "";
                settings.FreshStart = true;
                settings.Save(paths.ConfigFile);
                profile = null;
                EnsureProfile();
                if (profile == null) return;
                RefreshGarage();
                SetState("存档已重置", Theme.Accent, "下次启动游戏将重新填写玩家名字，所有车辆恢复原厂未升级状态");
            }
            catch (Exception e) { Info("重置失败：" + e.Message); }
        }

        static void Shell(string path)
        {
            try { Process.Start("explorer.exe", "\"" + path + "\""); } catch { }
        }
    }
}
