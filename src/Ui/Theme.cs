using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Rebirth
{
    /// <summary>
    /// Material 3 设计令牌：颜色角色、字阶、圆角与绘制工具。
    /// 色板按 M3 深色主题的 color role 命名（surface / surfaceContainerLow / primary …），
    /// 由品牌琥珀 #FFC43D 作种子色生成；换种子色即可整体换肤，所以界面里不再出现硬编码色值。
    /// </summary>
    static class Theme
    {
        // ---------- 颜色角色（运行时可变：深色/浅色切换就是重写这一组）----------
        public static Color Surface;
        public static Color SurfaceDim;
        public static Color ContainerLow;
        public static Color Container;
        public static Color ContainerHigh;
        public static Color ContainerHighest;
        public static Color OnSurface;
        public static Color OnSurfaceVariant;
        public static Color Outline;
        public static Color OutlineVariant;
        public static Color Primary;
        public static Color PrimaryPressed;
        public static Color OnPrimary;
        public static Color PrimaryContainer;
        public static Color OnPrimaryContainer;
        public static Color SecondaryContainer;
        public static Color OnSecondaryContainer;
        public static Color Tertiary;
        public static Color Error;
        public static Color ErrorContainer;
        public static Color Info;

        // 兼容旧调用点的别名（指向对应 M3 角色，避免同一个界面里出现两套色）
        public static Color Bg, BgDeep, Rail, Card, CardHi, Line, Text, Muted, Faint, Accent, AccentDeep, Good, Bad;

        public static bool IsDark { get; private set; }

        static Theme() { Apply(true); }

        /// <summary>按深色/浅色重写整套色板，并同步别名。</summary>
        public static void Apply(bool dark)
        {
            IsDark = dark;
            if (dark)
            {
                // 深色：跑跑卡丁车漂移的夜赛配色——深海军蓝底 + 橙红主色 + 青蓝副色。
                Surface = Color.FromArgb(13, 18, 33);
                SurfaceDim = Color.FromArgb(9, 13, 25);
                ContainerLow = Color.FromArgb(20, 27, 46);
                Container = Color.FromArgb(25, 33, 55);
                ContainerHigh = Color.FromArgb(33, 43, 68);
                ContainerHighest = Color.FromArgb(41, 54, 82);
                OnSurface = Color.FromArgb(233, 240, 255);
                OnSurfaceVariant = Color.FromArgb(167, 184, 214);
                Outline = Color.FromArgb(108, 128, 166);
                OutlineVariant = Color.FromArgb(45, 59, 88);
                Primary = Color.FromArgb(255, 138, 61);
                PrimaryPressed = Color.FromArgb(221, 105, 28);
                OnPrimary = Color.FromArgb(43, 18, 0);
                PrimaryContainer = Color.FromArgb(76, 40, 12);
                OnPrimaryContainer = Color.FromArgb(255, 219, 190);
                SecondaryContainer = Color.FromArgb(16, 53, 74);
                OnSecondaryContainer = Color.FromArgb(168, 232, 255);
                Tertiary = Color.FromArgb(84, 216, 255);
                Error = Color.FromArgb(255, 138, 128);
                ErrorContainer = Color.FromArgb(74, 21, 18);
                Info = Color.FromArgb(126, 208, 255);
            }
            else
            {
                // 浅色：同一套品牌色放到冷白底上，主色压深保证正文对比度。
                Surface = Color.FromArgb(246, 249, 255);
                SurfaceDim = Color.FromArgb(226, 233, 246);
                ContainerLow = Color.FromArgb(255, 255, 255);
                Container = Color.FromArgb(238, 243, 252);
                ContainerHigh = Color.FromArgb(230, 237, 249);
                ContainerHighest = Color.FromArgb(219, 228, 244);
                OnSurface = Color.FromArgb(16, 24, 40);
                OnSurfaceVariant = Color.FromArgb(72, 86, 114);
                Outline = Color.FromArgb(120, 134, 164);
                OutlineVariant = Color.FromArgb(203, 214, 232);
                Primary = Color.FromArgb(206, 79, 22);
                PrimaryPressed = Color.FromArgb(167, 60, 12);
                OnPrimary = Color.FromArgb(255, 255, 255);
                PrimaryContainer = Color.FromArgb(255, 223, 203);
                OnPrimaryContainer = Color.FromArgb(58, 20, 0);
                SecondaryContainer = Color.FromArgb(205, 239, 255);
                OnSecondaryContainer = Color.FromArgb(0, 54, 74);
                Tertiary = Color.FromArgb(0, 112, 143);
                Error = Color.FromArgb(186, 26, 26);
                ErrorContainer = Color.FromArgb(255, 218, 212);
                Info = Color.FromArgb(11, 98, 166);
            }
            Bg = Surface; BgDeep = SurfaceDim; Rail = SurfaceDim;
            Card = ContainerLow; CardHi = ContainerHigh; Line = OutlineVariant;
            Text = OnSurface; Muted = OnSurfaceVariant; Faint = Outline;
            Accent = Primary; AccentDeep = PrimaryPressed; Good = Tertiary; Bad = Error;
        }

        /// <summary>按固定顺序取一份色板快照，配合 Apply 做“旧色 → 新色”的原地换肤映射。</summary>
        public static Color[] Snapshot()
        {
            return new[]
            {
                Surface, SurfaceDim, ContainerLow, Container, ContainerHigh, ContainerHighest,
                OnSurface, OnSurfaceVariant, Outline, OutlineVariant, Primary, PrimaryPressed,
                OnPrimary, PrimaryContainer, OnPrimaryContainer, SecondaryContainer, OnSecondaryContainer,
                Tertiary, Error, ErrorContainer, Info
            };
        }

        // ---------- 圆角（M3 corner scale）----------
        public const int RadiusExtraSmall = 4;
        public const int RadiusSmall = 8;
        public const int RadiusMedium = 12;
        public const int RadiusLarge = 16;
        public const int RadiusExtraLarge = 28;

        // ---------- 字阶（M3 type scale，px → pt = px * 0.75）----------
        // 字号会按 DPI 缩放重算，所以不是 readonly：InitScale 里整套重建一次。
        public static Font H1 = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold);   // headlineSmall 24px
        public static Font H2 = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);   // titleMedium 16px
        public static Font Body = new Font("Microsoft YaHei UI", 10.5F);               // bodyMedium 14px
        public static Font Label = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold); // labelLarge 14px
        public static Font Small = new Font("Microsoft YaHei UI", 9F);                 // labelMedium 12px
        public static Font Caption = new Font("Microsoft YaHei UI", 8.25F);            // labelSmall 11px
        // 日志里有中文，Consolas 没有 CJK 字形会画成方框，所以用雅黑（同字号等宽感损失可接受）。
        public static Font Mono = new Font("Microsoft YaHei UI", 9F);

        // ---------- DPI ----------
        /// <summary>界面缩放系数：96 DPI 时为 1，150% 缩放时为 1.5。所有布局按 96 DPI 写死，画的时候乘它。</summary>
        public static float Scale = 1f;

        /// <summary>按系统 DPI 重建字阶与缩放系数（必须在任何界面创建之前调用）。</summary>
        public static void InitScale(float scale)
        {
            if (scale < 1f) scale = 1f;
            if (scale > 4f) scale = 4f;
            Scale = scale;
            // 字阶按 M3 的 px 值给（24/16/14/12/11），并用 GraphicsUnit.Pixel 直接指定像素：
            // 这样字号的放大倍数只由 Scale 决定，不受系统 DPI 二次换算影响。
            H1 = new Font("Microsoft YaHei UI", 24f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            H2 = new Font("Microsoft YaHei UI", 16f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            Body = new Font("Microsoft YaHei UI", 14f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Label = new Font("Microsoft YaHei UI", 14f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            Small = new Font("Microsoft YaHei UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Caption = new Font("Microsoft YaHei UI", 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            Mono = new Font("Microsoft YaHei UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        /// <summary>逻辑像素 → 物理像素。</summary>
        public static int Px(int v) { return (int)Math.Round(v * Scale); }
        public static int Px(float v) { return (int)Math.Round(v * Scale); }

        /// <summary>物理像素 → 逻辑像素（控件里 Width/Height 是物理值，画图前要换回来）。</summary>
        public static int U(int v) { return (int)Math.Round(v / Scale); }

        // ---------- 绘制工具 ----------
        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 1)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Rectangle r, int radius, Color color)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var path = Round(r, radius))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        public static void StrokeRound(Graphics g, Rectangle r, int radius, Color color, float width = 1f)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var path = Round(r, radius))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        /// <summary>
        /// M3 elevation：不做安卓那种大投影，只用两层极淡的扩散光晕表达层级，
        /// 深色主题下几乎只用来把卡片和背景分开一点。
        /// </summary>
        public static void Shadow(Graphics g, Rectangle r, int radius, int level)
        {
            if (level <= 0) return;
            int alpha = level >= 2 ? 26 : 16;
            for (int i = 1; i <= 3; i++)
            {
                var rect = new Rectangle(r.X, r.Y + i, r.Width, r.Height);
                using (var path = Round(rect, radius))
                using (var brush = new SolidBrush(Color.FromArgb(Math.Max(3, alpha / i), 0, 0, 0)))
                    g.FillPath(brush, path);
            }
        }

        /// <summary>
        /// 文字统一走 GDI（TextRenderer，ClearType）而不是 GDI+ 的 DrawString：
        /// 同一块 96 DPI 屏上，GDI+ 只有灰阶抗锯齿，看着就是“糊”，GDI 是系统的次像素渲染，笔画更实。
        /// </summary>
        public static void Draw(Graphics g, string text, Font font, Color color, Rectangle bounds,
            ContentAlignment align = ContentAlignment.MiddleLeft, bool ellipsis = true)
        {
            // TextRenderer 走 GDI，不认 Graphics 的世界变换：这里把逻辑矩形换算成设备像素再画。
            if (Scale != 1f) bounds = new Rectangle(Px(bounds.X), Px(bounds.Y), Px(bounds.Width), Px(bounds.Height));
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
                        | TextFormatFlags.PreserveGraphicsClipping;
            if (ellipsis) flags |= TextFormatFlags.EndEllipsis;
            switch (align)
            {
                case ContentAlignment.MiddleCenter:
                    flags |= TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter; break;
                case ContentAlignment.MiddleRight:
                    flags |= TextFormatFlags.Right | TextFormatFlags.VerticalCenter; break;
                case ContentAlignment.TopLeft:
                    flags |= TextFormatFlags.Left | TextFormatFlags.Top; break;
                default:
                    flags |= TextFormatFlags.Left | TextFormatFlags.VerticalCenter; break;
            }
            TextRenderer.DrawText(g, text ?? "", font, bounds, color, flags);
        }

        public static void Dot(Graphics g, Point center, int radius, Color color)
        {
            using (var brush = new SolidBrush(color))
                g.FillEllipse(brush, center.X - radius, center.Y - radius, radius * 2, radius * 2);
        }

        /// <summary>M3 state layer：hover / pressed 时在控件底色上叠一层极淡的 onSurface。</summary>
        public static Color StateLayer(Color baseColor, Color onColor, int percent)
        {
            int a = Math.Max(0, Math.Min(255, percent * 255 / 100));
            return Blend(baseColor, Color.FromArgb(a, onColor), true);
        }

        public static Color Blend(Color back, Color front, bool useFrontAlpha)
        {
            double a = useFrontAlpha ? front.A / 255.0 : 1.0;
            return Color.FromArgb(
                (int)(front.R * a + back.R * (1 - a)),
                (int)(front.G * a + back.G * (1 - a)),
                (int)(front.B * a + back.B * (1 - a)));
        }

        public static void HiDpi(Control control)
        {
            try { control.Font = Body; } catch { }
        }
    }

    /// <summary>M3 卡片：圆角 large、surfaceContainerLow 底、outlineVariant 描边，可选 elevation。</summary>
    class Card : Panel
    {
        public int Radius = Theme.RadiusLarge;
        public bool Highlight;
        public string Title;
        public string Hint;
        public int Elevation = 1;
        public bool Outlined = true;

        public Card()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // 版面一律按 96 DPI 的逻辑坐标写，绘制时整体放大到当前 DPI。
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            var rect = new Rectangle(0, 0, w - 1, h - 1);
            Theme.Shadow(g, new Rectangle(2, 2, w - 5, h - 5), Radius, Elevation);
            Theme.FillRound(g, rect, Radius, Highlight ? Theme.ContainerHigh : Theme.ContainerLow);
            if (Outlined) Theme.StrokeRound(g, rect, Radius, Theme.OutlineVariant);

            if (!String.IsNullOrEmpty(Title))
                Theme.Draw(g, Title, Theme.H2, Theme.OnSurface, new Rectangle(24, 18, w - 48, 24), ContentAlignment.MiddleLeft);
            if (!String.IsNullOrEmpty(Hint))
                Theme.Draw(g, Hint, Theme.Small, Theme.OnSurfaceVariant, new Rectangle(24, 42, w - 48, 20), ContentAlignment.MiddleLeft);
        }
    }
}