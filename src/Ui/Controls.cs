using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Rebirth
{
    /// <summary>
    /// M3 按钮：filled（主操作）/ outlined（次操作）/ text（低强调，Danger 时用 error 色）。
    /// 圆角用 small（8），高度 40，state layer 表现 hover 与按下。
    /// </summary>
    class FlatButton : Control
    {
        public bool Accent = true;
        public bool TextOnly;
        public bool Danger;
        /// <summary>没铺满时的底色：按钮坐在哪种卡片上就填什么色，否则未绘制区域会露出黑底。</summary>
        public Color Base = Theme.ContainerLow;
        bool hover, press;
        public int Radius = Theme.RadiusSmall;
        public int Icon = -1;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Theme.Label;
            ForeColor = Theme.OnSurface;
            Height = 40;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; press = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { press = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { press = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            g.SetClip(new Rectangle(0, 0, w, h));
            using (var pad = new SolidBrush(Base)) g.FillRectangle(pad, 0, 0, w, h);
            var rect = new Rectangle(0, 0, w - 1, h - 1);
            Color fill = Theme.Surface, border = Theme.OutlineVariant, text = Theme.OnSurface;
            bool hasFill = false, hasBorder = false;

            if (!Enabled)
            {
                fill = Theme.ContainerHigh; hasFill = !TextOnly;
                border = Theme.OutlineVariant; hasBorder = !Accent && !TextOnly;
                text = Color.FromArgb(110, Theme.OnSurfaceVariant);
            }
            else if (Danger)
            {
                fill = press ? Theme.ErrorContainer : (hover ? Theme.StateLayer(Theme.Surface, Theme.Error, 8) : Theme.Surface);
                border = Theme.ErrorContainer; hasBorder = true;
                text = Theme.Error;
                hasFill = hover || press;
            }
            else if (Accent)
            {
                fill = press ? Theme.PrimaryPressed : (hover ? Color.FromArgb(252, 202, 124) : Theme.Primary);
                border = fill; hasFill = true;
                text = Theme.OnPrimary;
            }
            else if (TextOnly)
            {
                fill = press ? Theme.StateLayer(Theme.Surface, Theme.OnSurface, 12) : (hover ? Theme.StateLayer(Theme.Surface, Theme.OnSurface, 8) : Theme.Surface);
                text = Theme.Primary;
                hasFill = hover || press;
            }
            else
            {
                fill = press ? Theme.StateLayer(Theme.Surface, Theme.OnSurface, 12) : (hover ? Theme.StateLayer(Theme.Surface, Theme.OnSurface, 8) : Theme.Surface);
                border = Theme.OutlineVariant; hasBorder = true;
                text = Theme.OnSurface;
                hasFill = hover || press;
            }

            if (hasFill) Theme.FillRound(g, rect, Radius, fill);
            else Theme.FillRound(g, rect, Radius, Base);
            if (hasBorder) Theme.StrokeRound(g, rect, Radius, border);

            bool hasIcon = Icon >= 0;
            int textLeft = hasIcon ? 44 : 12;
            if (hasIcon) Icons.Draw(g, new Rectangle(18, (h - 18) / 2, 18, 18), Icon, text);
            Theme.Draw(g, Text ?? "", Font, text, new Rectangle(textLeft, 0, w - textLeft - 12, h),
                hasIcon ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter);
        }
    }

    /// <summary>M3 图标按钮：40×40 圆形 hit 区，hover 叠 8% state layer（窗口控制、工具按钮用）。</summary>
    class IconButton : Control
    {
        public int Icon;
        public bool Danger;
        bool hover, press;

        public IconButton(int icon)
        {
            Icon = icon;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Size = new Size(40, 40);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; press = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { press = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { press = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            g.SetClip(new Rectangle(0, 0, w, h));
            if (hover || press)
            {
                int alpha = press ? 12 : 8;
                Color tint = Danger ? Theme.Error : Theme.OnSurface;
                Theme.FillRound(g, new Rectangle(0, 0, w - 1, h - 1), w / 2,
                    Theme.StateLayer(Theme.SurfaceDim, tint, alpha));
            }
            Color color = Danger ? Theme.Error : Theme.OnSurfaceVariant;
            int size = 18;
            Icons.Draw(g, new Rectangle((w - size) / 2, (h - size) / 2, size, size), Icon, color);
        }
    }

    /// <summary>左侧导航项（M3 navigation drawer item）：48 高、全圆角 pill、选中态用 primaryContainer。</summary>
    class NavItem : Control
    {
        public bool Selected;
        public int Icon;
        bool hover;

        public NavItem(int icon)
        {
            Icon = icon;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            Height = 48;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            var pill = new Rectangle(0, 2, w - 1, h - 5);
            if (Selected)
                Theme.FillRound(g, pill, pill.Height / 2, Theme.PrimaryContainer);
            else if (hover)
                Theme.FillRound(g, pill, pill.Height / 2, Theme.StateLayer(Theme.SurfaceDim, Theme.OnSurface, 6));

            Color color = Selected ? Theme.OnPrimaryContainer : Theme.OnSurfaceVariant;
            Icons.Draw(g, new Rectangle(18, h / 2 - 10, 20, 20), Icon, color);
            Theme.Draw(g, Text ?? "", Selected ? Theme.Label : Theme.Body, color,
                new Rectangle(52, 0, w - 64, h), ContentAlignment.MiddleLeft);
        }
    }

    /// <summary>M3 switch：52×32 轨道 + 24 旋钮，关闭态描边，开启态 primary。</summary>
    class Toggle : Control
    {
        public bool Checked;
        /// <summary>控件要铺的底色（默认卡片色），换肤时由父卡片同步。</summary>
        public Color Base = Theme.ContainerLow;
        bool hover;

        public event EventHandler CheckedChanged;

        public Toggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Size = new Size(52, 32);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            Invalidate();
            var handler = CheckedChanged;
            if (handler != null) handler(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            // 控件本身不占满整块底色，先铺一层所属卡片的颜色，否则四周会露出未绘制的黑块。
            // 注意：某些时刻 WM_PAINT 带来的裁剪区只有上下两条，必须先把裁剪重置成整个客户区，
            // 否则中间那条既不铺底也不画轨道，看起来就是一块黑方块（旧版本“开关是黑块”的真因）。
            g.SetClip(new Rectangle(0, 0, w, h));
            using (var brush = new SolidBrush(Base)) g.FillRectangle(brush, 0, 0, w, h);
            var track = new Rectangle(2, 4, w - 5, h - 9);
            Color trackColor = Checked ? Theme.Primary : (hover ? Theme.ContainerHighest : Theme.ContainerHigh);
            Theme.FillRound(g, track, track.Height / 2, trackColor);
            if (!Checked) Theme.StrokeRound(g, track, track.Height / 2, Theme.Outline);

            int knob = Checked ? 22 : 16;
            int x = Checked ? track.Right - knob - 5 : track.X + 5;
            int y = track.Y + (track.Height - knob) / 2;
            using (var brush = new SolidBrush(Checked ? Theme.OnPrimary : Theme.Outline))
                g.FillEllipse(brush, x, y, knob, knob);
        }
    }

    /// <summary>M3 filled 文本框：surfaceContainerHighest 底、small 圆角、聚焦时 primary 描边。</summary>
    class InputBox : Control
    {
        readonly TextBox box = new TextBox();
        string placeholder = "";
        bool focus;

        public override string Text
        {
            get { return box.Text; }
            set { box.Text = value; }
        }

        /// <summary>占位文字用系统的 cue banner 画（自绘会被内嵌 TextBox 盖住）。</summary>
        public string Placeholder
        {
            get { return placeholder; }
            set { placeholder = value; ApplyCue(); }
        }

        public InputBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Surface;
            Height = 44;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Theme.ContainerHigh;
            box.ForeColor = Theme.OnSurface;
            box.Font = Theme.Body;
            box.GotFocus += delegate { focus = true; Invalidate(); };
            box.LostFocus += delegate { focus = false; Invalidate(); };
            box.HandleCreated += delegate { ApplyCue(); DarkNative.Apply(box); };
            Controls.Add(box);
        }

        void ApplyCue()
        {
            try
            {
                if (box.IsHandleCreated) Native.CueBanner(box.Handle, placeholder ?? "");
            }
            catch { }
        }

        /// <summary>把焦点交给里面的输入框（Control.Focus 对自绘壳子不起作用）。</summary>
        public void FocusInput() { box.Focus(); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            // 里面的 TextBox 是真控件，位置和尺寸要用物理像素。
            int pad = Theme.Px(14);
            box.SetBounds(pad, (Height - box.PreferredHeight) / 2 + 1, Width - pad * 2, box.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            g.SetClip(new Rectangle(0, 0, w, h));
            using (var pad = new SolidBrush(BackColor)) g.FillRectangle(pad, 0, 0, w, h);
            var rect = new Rectangle(0, 0, w - 1, h - 1);
            Theme.FillRound(g, rect, Theme.RadiusSmall, Theme.ContainerHigh);
            if (focus)
                Theme.StrokeRound(g, rect, Theme.RadiusSmall, Theme.Primary, 2f);
            else
                Theme.StrokeRound(g, rect, Theme.RadiusSmall, Theme.OutlineVariant);
        }
    }

    /// <summary>
    /// 车库列表：自己画的滚动列表。
    /// 之前用的原生 ListBox 有两个毛病——窗口拉宽后同一行会被画两遍（旧列留在原地），
    /// 滚动条还是系统样式，跟 M3 的卡片不搭。这里整块自己画，滚动条也按 M3 画细条。
    /// </summary>
    class KartList : Control
    {
        public readonly List<string> Items = new List<string>();
        /// <summary>画一行：g 已按 DPI 缩放，row 是逻辑坐标。</summary>
        public Action<Graphics, Rectangle, string, bool, int> RowPainter;
        public int RowHeight = 44;
        public event EventHandler SelectionChanged;

        int selected = -1;
        int scroll;
        bool draggingThumb;
        int dragStartY, dragStartScroll;

        public KartList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = false;
            BackColor = Theme.ContainerLow;
            Font = Theme.Body;
            ForeColor = Theme.OnSurface;
        }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                if (value == selected) return;
                selected = value;
                EnsureVisible();
                Invalidate();
                if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
            }
        }

        int LogicalHeight { get { return Theme.U(Height); } }
        int ContentBottom { get { return 8 + Items.Count * RowHeight + 8; } }
        int MaxScroll { get { return Math.Max(0, ContentBottom - LogicalHeight); } }
        int FirstRow { get { return scroll / RowHeight; } }
        /// <summary>一屏能放下的整行数（不露半行）。</summary>
        int RowsVisible { get { return Math.Max(1, (LogicalHeight - 8) / RowHeight); } }

        /// <summary>滚动位置只取整行，顶部永远从完整一行开始，不会切出半行。</summary>
        void SetScrollValue(int value)
        {
            int max = MaxScroll;
            value = Math.Max(0, Math.Min(max, value));
            scroll = (value / RowHeight) * RowHeight;
            if (scroll > max) scroll = (max / RowHeight) * RowHeight;
        }

        void EnsureVisible()
        {
            if (selected < 0) return;
            int top = selected * RowHeight, bottom = top + RowHeight;
            int visible = RowsVisible * RowHeight;
            if (top < scroll) SetScrollValue(top);
            else if (bottom > scroll + visible) SetScrollValue(bottom - visible);
        }

        /// <summary>内容换了一批（搜索过滤后）时调用：回到顶部并重画。</summary>
        public void ResetScroll()
        {
            scroll = 0;
            Invalidate();
        }

        int lastWheelTick;

        /// <summary>滚轮：一次滚两行。</summary>
        public void ScrollBy(int delta)
        {
            lastWheelTick = Environment.TickCount;
            SetScrollValue(scroll - Math.Sign(delta) * RowHeight * 2);
            Invalidate();
        }

        public bool HandledWheelRecently { get { return unchecked(Environment.TickCount - lastWheelTick) < 60; } }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollBy(e.Delta);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (MaxScroll > 0 && Theme.U(e.X) >= Theme.U(Width) - 14)
            {
                draggingThumb = true;
                dragStartY = e.Y;
                dragStartScroll = scroll;
                return;
            }
            int index = (Theme.U(e.Y) - 8) / RowHeight + FirstRow;
            if (index >= 0 && index < Items.Count) SelectedIndex = index;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!draggingThumb) return;
            if ((Control.MouseButtons & MouseButtons.Left) == 0) { draggingThumb = false; return; }
            int track = Math.Max(1, LogicalHeight - 24);
            double per = (double)MaxScroll / track;
            SetScrollValue(dragStartScroll + (int)(Theme.U(e.Y - dragStartY) * per));
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e) { draggingThumb = false; base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.SetClip(ClientRectangle);
            using (var back = new SolidBrush(Theme.ContainerLow)) g.FillRectangle(back, ClientRectangle);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            int w = Theme.U(Width), h = Theme.U(Height);

            if (Items.Count == 0)
            {
                Theme.Draw(g, "没有匹配的车", Theme.Small, Theme.Outline,
                    new Rectangle(16, 12, Math.Max(80, w - 32), 24), ContentAlignment.MiddleLeft);
                return;
            }

            // 只画整行：scroll 已对齐到行高，顶部和底部都不会出现被切一半的小车。
            int first = FirstRow;
            for (int k = 0; k < RowsVisible; k++)
            {
                int i = first + k;
                if (i >= Items.Count) break;
                var row = new Rectangle(2, 8 + k * RowHeight, Math.Max(40, w - 18), RowHeight - 4);
                bool isSelected = i == selected;
                if (isSelected) Theme.FillRound(g, row, Theme.RadiusMedium, Theme.SecondaryContainer);
                else if (i % 2 == 1) Theme.FillRound(g, row, Theme.RadiusMedium, Theme.Container);
                if (RowPainter != null) RowPainter(g, row, Items[i], isSelected, i);
            }

            if (MaxScroll > 0)
            {
                int trackH = h - 12;
                Theme.FillRound(g, new Rectangle(w - 8, 6, 4, trackH), 2, Theme.Container);
                int thumbH = Math.Max(24, (int)((double)trackH * h / ContentBottom));
                int thumbY = 6 + (int)((double)scroll / MaxScroll * Math.Max(0, trackH - thumbH));
                Theme.FillRound(g, new Rectangle(w - 8, thumbY, 4, thumbH), 2, Theme.Outline);
            }
        }
    }

    /// <summary>
    /// 无边框窗口的圆角。
    /// Windows 11 交给 DWM 自己的圆角偏好（DWMWA_WINDOW_CORNER_PREFERENCE），这样四角是抗锯齿的、
    /// 还带系统阴影；老系统或调用失败时退回 SetWindowRgn 硬裁形。用区域裁形会在角上留下黑方块，
    /// 这也是之前“圆角四周有黑角”的根因。
    /// </summary>
    static class M3Window
    {
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

        const int CornerPreference = 33;   // DWMWA_WINDOW_CORNER_PREFERENCE
        const int DoNotRound = 1;          // DWMWCP_DONOTROUND
        const int RoundCorner = 2;         // DWMWCP_ROUND

        /// <summary>最大化时贴满屏幕，不再要圆角。</summary>
        public static bool Enabled = true;

        public static void Round(Form form, int radius)
        {
            Apply(form, radius);
            form.HandleCreated += delegate { Apply(form, radius); };
            form.Resize += delegate { Apply(form, radius); };
        }

        static void Apply(Form form, int radius)
        {
            try
            {
                if (!form.IsHandleCreated) return;
                int pref = Enabled ? RoundCorner : DoNotRound;
                if (DwmSetWindowAttribute(form.Handle, CornerPreference, ref pref, sizeof(int)) == 0)
                {
                    // DWM 接管圆角，之前的区域裁形要撤掉，否则两套裁切会打架。
                    SetWindowRgn(form.Handle, IntPtr.Zero, true);
                    return;
                }
            }
            catch { }
            Cut(form, radius);
        }

        static void Cut(Form form, int radius)
        {
            try
            {
                if (!form.IsHandleCreated) return;
                if (!Enabled) { SetWindowRgn(form.Handle, IntPtr.Zero, true); return; }
                IntPtr rgn = CreateRoundRectRgn(0, 0, form.Width + 1, form.Height + 1, radius * 2, radius * 2);
                SetWindowRgn(form.Handle, rgn, true);
            }
            catch { }
        }
    }

    /// <summary>系统控件上色：Win10+ 的深色滚动条/边框，避免出现一块纯白的原生滚动条。</summary>
    static class DarkNative
    {
        /// <summary>当前界面是不是深色；切浅色时要把系统控件恢复成默认外观。</summary>
        public static bool Enabled = true;

        public static void Apply(Control control)
        {
            try
            {
                if (control.IsHandleCreated) Native.Theme(control.Handle, Enabled);
                control.HandleCreated += delegate { Native.Theme(control.Handle, Enabled); };
            }
            catch { }
        }

        /// <summary>换肤后重新贴一次主题（句柄已存在时立即生效）。</summary>
        public static void Refresh(Control control)
        {
            try { if (control != null && control.IsHandleCreated) Native.Theme(control.Handle, Enabled); } catch { }
        }
    }

    static class Native
    {
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string subAppName, string subIdList);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public static void Theme(IntPtr handle, bool dark)
        {
            try { SetWindowTheme(handle, dark ? "DarkMode_Explorer" : "", dark ? null : ""); } catch { }
        }

        public static void CueBanner(IntPtr handle, string text)
        {
            try { SendMessage(handle, 0x1501, (IntPtr)1, text); } catch { }
        }
    }

    /// <summary>
    /// M3 下拉选择：完全自绘，点开是一层圆角弹出菜单。
    /// 不用系统 ComboBox —— 它在深色主题下会露出白底和白色滚动条，跟卡片格格不入。
    /// </summary>
    class Dropdown : Control
    {
        readonly System.Collections.Generic.List<string> items = new System.Collections.Generic.List<string>();
        int selected = -1;
        bool open, hover;

        public event EventHandler SelectionChanged;

        public Dropdown()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Height = 44;
            Cursor = Cursors.Hand;
            Font = Theme.Body;
        }

        public void AddItems(params string[] values)
        {
            items.AddRange(values);
            if (selected < 0 && items.Count > 0) selected = 0;
            Invalidate();
        }

        public int SelectedIndex
        {
            get { return selected; }
            set { selected = value < 0 ? 0 : value; Invalidate(); }
        }

        public string SelectedItem { get { return selected >= 0 && selected < items.Count ? items[selected] : ""; } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); OpenMenu(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            g.SetClip(new Rectangle(0, 0, w, h));
            using (var pad = new SolidBrush(BackColor)) g.FillRectangle(pad, 0, 0, w, h);
            var rect = new Rectangle(0, 0, w - 1, h - 1);
            Theme.FillRound(g, rect, Theme.RadiusSmall, hover ? Theme.ContainerHighest : Theme.ContainerHigh);
            Theme.StrokeRound(g, rect, Theme.RadiusSmall, open ? Theme.Primary : Theme.OutlineVariant);
            Theme.Draw(g, SelectedItem, Theme.Body, Theme.OnSurface, new Rectangle(16, 0, w - 58, h), ContentAlignment.MiddleLeft);
            Icons.Draw(g, new Rectangle(w - 38, h / 2 - 9, 18, 18), Icons.ChevronDown, Theme.OnSurfaceVariant);
        }

        void OpenMenu()
        {
            if (open || items.Count == 0) return;
            open = true;
            Invalidate();

            int rowHeight = Theme.Px(40), pad = Theme.Px(8);
            var host = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                ShowInTaskbar = false,
                BackColor = Theme.Surface,
                Width = Math.Max(Width, Theme.Px(160)),
                Height = pad * 2 + rowHeight * items.Count,
                TopMost = true
            };
            host.Location = PointToScreen(new Point(0, Height + 4));
            bool armed = false;

            for (int i = 0; i < items.Count; i++)
            {
                int index = i;
                var row = new PopupRow(items[i], i == selected)
                {
                    Bounds = new Rectangle(pad, pad + i * rowHeight, host.Width - pad * 2, rowHeight)
                };
                row.MouseDown += delegate
                {
                    selected = index;
                    Invalidate();
                    host.Close();
                    var handler = SelectionChanged;
                    if (handler != null) handler(this, EventArgs.Empty);
                };
                host.Controls.Add(row);
            }

            host.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = Theme.U(host.Width), h = Theme.U(host.Height);
                if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
                var box = new Rectangle(0, 0, w - 1, h - 1);
                Theme.Shadow(g, new Rectangle(4, 8, w - 9, h - 12), Theme.RadiusMedium, 2);
                Theme.FillRound(g, box, Theme.RadiusMedium, Theme.ContainerHigh);
                Theme.StrokeRound(g, box, Theme.RadiusMedium, Theme.OutlineVariant);
            };
            host.Shown += delegate { armed = true; };
            host.Deactivate += delegate { if (armed) host.Close(); };
            host.KeyPreview = true;
            host.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) host.Close(); };
            host.FormClosed += delegate { open = false; Invalidate(); };
            M3Window.Round(host, Theme.Px(Theme.RadiusMedium));
            host.Show(this);
        }

        /// <summary>弹出菜单里的一行。</summary>
        class PopupRow : Control
        {
            readonly bool marked;
            bool hover;

            public PopupRow(string text, bool marked)
            {
                Text = text;
                this.marked = marked;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.ContainerHigh;
                Cursor = Cursors.Hand;
                Font = Theme.Body;
            }

            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = Theme.U(Width), h = Theme.U(Height);
                if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
                g.SetClip(new Rectangle(0, 0, w, h));
                using (var pad = new SolidBrush(BackColor)) g.FillRectangle(pad, 0, 0, w, h);
                if (hover || marked)
                    Theme.FillRound(g, new Rectangle(0, 1, w - 1, h - 3), Theme.RadiusSmall,
                        marked ? Theme.SecondaryContainer : Theme.StateLayer(Theme.ContainerHigh, Theme.OnSurface, 8));
                Theme.Draw(g, Text, Theme.Body, marked ? Theme.OnSecondaryContainer : Theme.OnSurface,
                    new Rectangle(12, 0, w - 44, h), ContentAlignment.MiddleLeft);
                if (marked) Icons.Draw(g, new Rectangle(w - 30, h / 2 - 9, 18, 18), Icons.Check, Theme.Primary);
            }
        }
    }

    /// <summary>M3 线性进度条：4 高、全圆角，track 用 surfaceContainerHighest。</summary>
    class Meter : Control
    {
        public double Value;
        public Color Tint = Theme.Primary;

        public Meter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 6;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            g.SetClip(new Rectangle(0, 0, w, h));
            var track = new Rectangle(0, 0, w, h);
            Theme.FillRound(g, track, h / 2, Theme.ContainerHighest);
            int fillW = (int)(w * Math.Max(0, Math.Min(1, Value)));
            if (fillW > 4) Theme.FillRound(g, new Rectangle(0, 0, fillW, h), h / 2, Tint);
        }
    }

    /// <summary>M3 扩展 FAB：主操作用，56 高，large 圆角，elevation 3。</summary>
    class Fab : Control
    {
        bool hover, press;
        public int Icon = 0;

        public Fab()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Theme.Label;
            Height = 56;
            Size = new Size(160, 56);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; press = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { press = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { press = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Theme.U(Width), h = Theme.U(Height);
            if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
            g.SetClip(new Rectangle(0, 0, w, h));
            var rect = new Rectangle(0, 0, w - 1, h - 1);
            Theme.Shadow(g, new Rectangle(4, 6, w - 8, h - 8), Theme.RadiusLarge, 2);
            Color fill = !Enabled ? Theme.ContainerHighest
                : press ? Theme.PrimaryPressed
                : hover ? Color.FromArgb(252, 202, 124) : Theme.Primary;
            Theme.FillRound(g, rect, Theme.RadiusLarge, fill);
            Color text = Enabled ? Theme.OnPrimary : Color.FromArgb(120, Theme.OnSurfaceVariant);
            Icons.Draw(g, new Rectangle(22, (h - 20) / 2, 20, 20), Icon, text);
            Theme.Draw(g, Text ?? "", Font, text, new Rectangle(52, 0, w - 66, h), ContentAlignment.MiddleLeft);
        }
    }

    /// <summary>线性图标集：统一 18~20px 画布、1.7px 线宽，不依赖字体图标。</summary>
    static class Icons
    {
        public const int Play = 0;
        public const int Car = 1;
        public const int Sliders = 2;
        public const int Doc = 3;
        public const int Folder = 4;
        public const int Refresh = 5;
        public const int Copy = 6;
        public const int Trash = 7;
        public const int Search = 8;
        public const int ChevronDown = 9;
        public const int Minimize = 10;
        public const int Close = 11;
        public const int Bolt = 12;
        public const int Check = 13;
        public const int Maximize = 14;
        public const int Restore = 15;

        public static void Draw(Graphics g, Rectangle r, int icon, Color color)
        {
            using (var pen = new Pen(color, 1.7f))
            using (var brush = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int x = r.X, y = r.Y, w = r.Width, h = r.Height;
                switch (icon)
                {
                    case Play:
                        g.FillPolygon(brush, new[] {
                            new Point(x + w / 4, y + h / 6), new Point(x + w - w / 4, y + h / 2), new Point(x + w / 4, y + h - h / 6) });
                        break;
                    case Car:
                        g.DrawArc(pen, x + 1, y + h / 2 - 3, w - 2, h - 4, 200, 140);
                        g.DrawLine(pen, x + 2, y + h / 2 + 2, x + w - 2, y + h / 2 + 2);
                        g.DrawEllipse(pen, x + w / 5, y + h / 2 + 1, 4, 4);
                        g.DrawEllipse(pen, x + w - w / 5 - 4, y + h / 2 + 1, 4, 4);
                        g.DrawLine(pen, x + w / 3, y + h / 2 - 1, x + w - w / 3, y + h / 2 - 1);
                        break;
                    case Sliders:
                        g.DrawLine(pen, x + 2, y + h / 4, x + w - 2, y + h / 4);
                        g.DrawLine(pen, x + 2, y + h * 3 / 4, x + w - 2, y + h * 3 / 4);
                        g.FillEllipse(brush, x + w / 4 - 3, y + h / 4 - 3, 6, 6);
                        g.FillEllipse(brush, x + w * 3 / 4 - 3, y + h * 3 / 4 - 3, 6, 6);
                        break;
                    case Doc:
                        g.DrawRectangle(pen, x + 3, y + 1, w - 6, h - 2);
                        g.DrawLine(pen, x + 6, y + 6, x + w - 6, y + 6);
                        g.DrawLine(pen, x + 6, y + 10, x + w - 6, y + 10);
                        g.DrawLine(pen, x + 6, y + 14, x + w - w / 3, y + 14);
                        break;
                    case Folder:
                        g.DrawLines(pen, new[] {
                            new Point(x + 2, y + h - 3), new Point(x + 2, y + 4), new Point(x + w / 2 - 1, y + 4),
                            new Point(x + w / 2 + 2, y + 7), new Point(x + w - 2, y + 7), new Point(x + w - 2, y + h - 3),
                            new Point(x + 2, y + h - 3) });
                        break;
                    case Refresh:
                        g.DrawArc(pen, x + 2, y + 2, w - 4, h - 4, 40, 280);
                        g.DrawLine(pen, x + w - 3, y + 3, x + w - 3, y + 8);
                        g.DrawLine(pen, x + w - 3, y + 3, x + w - 8, y + 3);
                        break;
                    case Copy:
                        g.DrawRectangle(pen, x + 2, y + 2, w - 7, h - 7);
                        g.DrawLines(pen, new[] {
                            new Point(x + 6, y + h - 3), new Point(x + w - 3, y + h - 3), new Point(x + w - 3, y + 6) });
                        break;
                    case Trash:
                        g.DrawLine(pen, x + 2, y + 5, x + w - 2, y + 5);
                        g.DrawRectangle(pen, x + 4, y + 5, w - 8, h - 7);
                        g.DrawLine(pen, x + w / 3, y + 2, x + w - w / 3, y + 2);
                        break;
                    case Search:
                        g.DrawEllipse(pen, x + 1, y + 1, w - 6, h - 6);
                        g.DrawLine(pen, x + w - 6, y + h - 6, x + w - 1, y + h - 1);
                        break;
                    case ChevronDown:
                        g.DrawLine(pen, x + 3, y + h / 2 - 2, x + w / 2, y + h / 2 + 3);
                        g.DrawLine(pen, x + w / 2, y + h / 2 + 3, x + w - 3, y + h / 2 - 2);
                        break;
                    case Minimize:
                        g.DrawLine(pen, x + 3, y + h / 2, x + w - 3, y + h / 2);
                        break;
                    case Close:
                        g.DrawLine(pen, x + 4, y + 4, x + w - 4, y + h - 4);
                        g.DrawLine(pen, x + w - 4, y + 4, x + 4, y + h - 4);
                        break;
                    case Bolt:
                        g.DrawLines(pen, new[] {
                            new Point(x + w / 2 + 2, y + 1), new Point(x + w / 4, y + h / 2 + 1),
                            new Point(x + w / 2 - 1, y + h / 2 + 1), new Point(x + w / 2 - 2, y + h - 1),
                            new Point(x + w - w / 4, y + h / 2 - 2), new Point(x + w / 2 + 1, y + h / 2 - 2) });
                        break;
                    case Check:
                        g.DrawLines(pen, new[] {
                            new Point(x + 2, y + h / 2), new Point(x + w / 2 - 1, y + h - 4), new Point(x + w - 2, y + 3) });
                        break;
                    case Maximize:
                        g.DrawRectangle(pen, x + 4, y + 4, w - 9, h - 9);
                        break;
                    case Restore:
                        // 两个叠起来的方框：前面大、右上一个小的顶边，表示“还原”。
                        g.DrawRectangle(pen, x + 2, y + 6, w - 9, h - 9);
                        g.DrawLines(pen, new[] {
                            new Point(x + 6, y + 6), new Point(x + 6, y + 3), new Point(x + w - 3, y + 3), new Point(x + w - 3, y + h - 6) });
                        break;
                }
            }
        }
    }

    /// <summary>M3 basic dialog：extraLarge 圆角、标题 + 正文 + 右对齐按钮，替换系统 MessageBox。</summary>
    static class M3Dialog
    {
        public static void Info(Form owner, string title, string body)
        {
            Show(owner, title, body, "知道了", false);
        }

        public static bool Confirm(Form owner, string title, string body, string okText)
        {
            return Show(owner, title, body, okText, true);
        }

        static bool Show(Form owner, string title, string body, string okText, bool cancel)
        {
            bool accepted = false;
            using (var dialog = new Form())
            {
                dialog.FormBorderStyle = FormBorderStyle.None;
                dialog.StartPosition = FormStartPosition.CenterParent;
                // 外层用页面底色，内层画圆角色块：方角部分和页面背景同色，视觉上就是 28 圆角。
                dialog.BackColor = Theme.Surface;
                dialog.ShowInTaskbar = false;
                dialog.Width = Theme.Px(460);
                dialog.Height = Theme.Px(240);
                dialog.Padding = new Padding(0);

                var titleLabel = new Label
                {
                    Text = title, Font = Theme.H1, ForeColor = Theme.OnSurface,
                    BackColor = Color.Transparent, Bounds = new Rectangle(Theme.Px(28), Theme.Px(26), Theme.Px(404), Theme.Px(32))
                };
                var bodyLabel = new Label
                {
                    Text = body, Font = Theme.Body, ForeColor = Theme.OnSurfaceVariant,
                    BackColor = Color.Transparent, Bounds = new Rectangle(Theme.Px(28), Theme.Px(64), Theme.Px(404), Theme.Px(96))
                };
                dialog.Controls.Add(titleLabel);
                dialog.Controls.Add(bodyLabel);

                var ok = new FlatButton { Text = okText, Base = Theme.ContainerHigh, Bounds = new Rectangle(Theme.Px(460 - 28 - 112), Theme.Px(240 - 28 - 40), Theme.Px(112), Theme.Px(40)) };
                ok.Click += delegate { accepted = true; dialog.Close(); };
                dialog.Controls.Add(ok);

                if (cancel)
                {
                    var no = new FlatButton { Text = "取消", Accent = false, TextOnly = true, Base = Theme.ContainerHigh, Bounds = new Rectangle(Theme.Px(460 - 28 - 112 - 8 - 96), Theme.Px(240 - 28 - 40), Theme.Px(96), Theme.Px(40)) };
                    no.Click += delegate { dialog.Close(); };
                    dialog.Controls.Add(no);
                }

                dialog.Paint += delegate(object s, PaintEventArgs e)
                {
                    var g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Theme.Surface);
                    int w = Theme.U(dialog.Width), h = Theme.U(dialog.Height);
                    if (Theme.Scale != 1f) g.ScaleTransform(Theme.Scale, Theme.Scale);
                    var box = new Rectangle(0, 0, w - 1, h - 1);
                    Theme.Shadow(g, new Rectangle(4, 8, w - 9, h - 12), Theme.RadiusExtraLarge, 2);
                    Theme.FillRound(g, box, Theme.RadiusExtraLarge, Theme.ContainerHigh);
                    Theme.StrokeRound(g, box, Theme.RadiusExtraLarge, Theme.OutlineVariant);
                };
                dialog.Shown += delegate { ok.Focus(); };
                M3Window.Round(dialog, Theme.Px(Theme.RadiusExtraLarge));
                dialog.ShowDialog(owner);
            }
            return accepted;
        }
    }
}