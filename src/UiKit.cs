using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace daydaystart
{
    /// <summary>深色主题配色与字体。</summary>
    public static class Theme
    {
        public static readonly Color Bg        = Color.FromArgb(13, 18, 28);
        public static readonly Color BgTop     = Color.FromArgb(19, 27, 43);
        public static readonly Color Card      = Color.FromArgb(23, 30, 46);
        public static readonly Color CardHi    = Color.FromArgb(28, 36, 55);
        public static readonly Color CardBorder= Color.FromArgb(40, 50, 74);
        public static readonly Color Input     = Color.FromArgb(14, 20, 33);
        public static readonly Color InputBorder = Color.FromArgb(46, 57, 84);
        public static readonly Color Accent    = Color.FromArgb(86, 144, 255);
        public static readonly Color Accent2   = Color.FromArgb(129, 106, 255);
        public static readonly Color Text      = Color.FromArgb(235, 239, 247);
        public static readonly Color Sub       = Color.FromArgb(148, 161, 186);
        public static readonly Color SubDim    = Color.FromArgb(104, 116, 140);
        public static readonly Color Ok        = Color.FromArgb(61, 214, 156);
        public static readonly Color Warn      = Color.FromArgb(250, 197, 74);
        public static readonly Color Err       = Color.FromArgb(248, 113, 113);
        public static readonly Color Running   = Color.FromArgb(255, 184, 92);

        private static Font _display, _body, _mono, _semibold;

        public static Font Display  => _display  ??= Pick("Segoe UI Variable Display", "Segoe UI", 15.75f, FontStyle.Bold);
        public static Font Body     => _body     ??= Pick("Segoe UI Variable Text", "Segoe UI", 9.5f, FontStyle.Regular);
        public static Font SemiBold => _semibold ??= Pick("Segoe UI Variable Display", "Segoe UI", 10.5f, FontStyle.Bold);
        public static Font Mono     => _mono     ??= Pick("Cascadia Mono", "Consolas", 9f, FontStyle.Regular);

        public static Font Pick(string preferred, string fallback, float size, FontStyle style)
        {
            try
            {
                bool has = new FontFamily(preferred).Name == preferred;
                if (has) return new Font(preferred, size, style);
            }
            catch { }
            return new Font(fallback, size, style);
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            if (d <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>日出小图标（应用标识）。</summary>
        public static void DrawSunrise(Graphics g, Rectangle rect, Color sky, bool withBadge)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
            float cx = x + w / 2f;

            if (withBadge)
            {
                using var badge = RoundRect(new RectangleF(x, y, w, h), w * 0.28f);
                using (var b = new LinearGradientBrush(new RectangleF(x, y, w, h),
                    Color.FromArgb(30, 42, 68), Color.FromArgb(22, 30, 50), 90f)) g.FillPath(b, badge);
                using var pen = new Pen(Color.FromArgb(60, 82, 118), 1f);
                g.DrawPath(pen, badge);
            }

            float pad = withBadge ? w * 0.2f : w * 0.08f;
            float sunR = (w - pad * 2) * 0.34f;
            float horizon = y + h * 0.72f;
            float sunCy = horizon - sunR * 0.28f;

            // 太阳（上半圆）
            using (var sunPath = new GraphicsPath())
            {
                sunPath.AddArc(cx - sunR, sunCy - sunR, sunR * 2, sunR * 2, 180, 180);
                sunPath.AddLine(cx + sunR, sunCy, cx - sunR, sunCy);
                using var clip = new Region(new RectangleF(x, y, w, horizon - y));
                g.Clip = clip;
                using var sun = new LinearGradientBrush(
                    new RectangleF(cx - sunR, sunCy - sunR, sunR * 2, sunR * 2),
                    Color.FromArgb(255, 200, 92), Color.FromArgb(247, 130, 62), 90f);
                g.FillPath(sun, sunPath);
                g.ResetClip();
            }

            // 光芒
            using (var rayPen = new Pen(Color.FromArgb(235, 168, 76), Math.Max(1.6f, w * 0.035f)))
            {
                rayPen.StartCap = LineCap.Round; rayPen.EndCap = LineCap.Round;
                float r1 = sunR * 1.55f, r2 = sunR * 1.95f;
                foreach (float ang in new[] { 210f, 240f, 270f, 300f, 330f })
                {
                    double rad = ang * Math.PI / 180.0;
                    float x1 = cx + (float)Math.Cos(rad) * r1, y1 = sunCy + (float)Math.Sin(rad) * r1;
                    float x2 = cx + (float)Math.Cos(rad) * r2, y2 = sunCy + (float)Math.Sin(rad) * r2;
                    g.DrawLine(rayPen, x1, y1, x2, y2);
                }
            }

            // 地平线
            using (var horizonPen = new Pen(Color.FromArgb(120, 148, 190), Math.Max(1.4f, w * 0.03f)))
            {
                horizonPen.StartCap = LineCap.Round; horizonPen.EndCap = LineCap.Round;
                float lw = (w - pad * 2) * 0.5f;
                g.DrawLine(horizonPen, cx - lw / 2, horizon, cx + lw / 2, horizon);
            }
        }
    }

    /// <summary>圆角卡片容器。</summary>
    public class Card : Panel
    {
        public int Radius = 16;
        public Color FillColor = Theme.Card;
        public Color BorderColor = Theme.CardBorder;
        public bool HoverGlow;
        public bool GradientBorder;

        public Card()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using var path = Theme.RoundRect(r, Radius);
            using (var b = new SolidBrush(FillColor)) g.FillPath(b, path);
            if (GradientBorder)
            {
                using var brush = new LinearGradientBrush(ClientRectangle, Theme.Accent, Theme.Accent2, 28f);
                using var p = new Pen(brush, 1.4f);
                g.DrawPath(p, path);
            }
            else
            {
                using var p = new Pen(HoverGlow ? Theme.Accent : BorderColor, 1f);
                g.DrawPath(p, path);
            }
            base.OnPaint(e);
        }
    }

    /// <summary>圆形进度环（距下次执行的时间进度）。</summary>
    public class ProgressRing : Control
    {
        private float _value;
        public string CenterTop = "剩余";
        public string CenterText = "--:--";

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float Value
        {
            get => _value;
            set { _value = Math.Clamp(value, 0f, 1f); Invalidate(); }
        }

        public ProgressRing()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(104, 104);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float stroke = 7f;
            float pad = stroke / 2f + 1f;
            var r = new RectangleF(pad, pad, Width - pad * 2, Height - pad * 2);

            using (var p = new Pen(Theme.InputBorder, stroke)) g.DrawArc(p, r, 0, 360);

            if (_value > 0.005f)
            {
                using var brush = new LinearGradientBrush(ClientRectangle, Theme.Accent, Theme.Accent2, 45f);
                using var p = new Pen(brush, stroke);
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, r, -90, 360f * _value);
            }

            TextRenderer.DrawText(g, CenterTop, Theme.Pick("Segoe UI Variable Text", "Segoe UI", 8.25f, FontStyle.Regular),
                new Rectangle(0, (int)(Height / 2f) - 22, Width, 18), Theme.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, CenterText, Theme.Pick("Segoe UI Variable Display", "Segoe UI", 12.5f, FontStyle.Bold),
                new Rectangle(0, (int)(Height / 2f) - 4, Width, 30), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>现代按钮。</summary>
    public class ModernButton : Control
    {
        public enum Kinds { Primary, Ghost, Danger }
        public Kinds Kind = Kinds.Primary;
        private bool _hover, _down;

        public ModernButton(string text, Kinds kind = Kinds.Primary)
        {
            Text = text;
            Kind = kind;
            Font = Theme.SemiBold;
            Size = new Size(120, 40);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using var path = Theme.RoundRect(r, 11);

            if (!Enabled)
            {
                using var b = new SolidBrush(Color.FromArgb(38, 48, 70));
                g.FillPath(b, path);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Theme.SubDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            if (Kind == Kinds.Primary)
            {
                using var b = new LinearGradientBrush(ClientRectangle, Theme.Accent, Theme.Accent2, 8f);
                if (_down) b.LinearColors = new[] { ControlPaint.Dark(Theme.Accent, 0.08f), ControlPaint.Dark(Theme.Accent2, 0.08f) };
                else if (_hover) { /* 稍微提亮 */ }
                g.FillPath(b, path);
                if (_hover && !_down)
                {
                    using var hl = new SolidBrush(Color.FromArgb(28, 255, 255, 255));
                    g.FillPath(hl, path);
                }
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                var fill = _hover ? Theme.CardHi : Color.FromArgb(30, 40, 62);
                var line = _hover ? Theme.Accent : Theme.CardBorder;
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var p = new Pen(line, 1f)) g.DrawPath(p, path);
                var tc = Kind == Kinds.Danger ? (_hover ? Theme.Err : Color.FromArgb(240, 145, 145)) : Theme.Text;
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, tc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    /// <summary>开关。</summary>
    public class Toggle : Control
    {
        private bool _checked;
        public event EventHandler CheckedChanged;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Checked
        {
            get => _checked;
            set { _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
        }

        public Toggle(string label, bool isChecked = false)
        {
            Text = label;
            Checked = isChecked;
            Font = Theme.Body;
            Height = 26;
            // 继承 Control 默认宽度为 0，需按文本测量（GDI 测量偏宽松，保证绘制不被截断）
            Width = 38 + 10 + TextRenderer.MeasureText(label, Font).Width + 8;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int pillH = 20, pillW = 38, py = (Height - pillH) / 2;
            var pill = new Rectangle(0, py, pillW, pillH);
            using (var path = Theme.RoundRect(pill, pillH / 2f))
            using (var b = new SolidBrush(Checked ? Theme.Accent : Theme.InputBorder)) g.FillPath(b, path);

            int knob = 14;
            int kx = Checked ? pillW - knob - 3 : 3;
            using (var b = new SolidBrush(Checked ? Color.White : Theme.Sub))
                g.FillEllipse(b, kx, py + (pillH - knob) / 2, knob, knob);

            var textSize = TextRenderer.MeasureText(Text, Font);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(pillW + 10, 0, Width - pillW - 10, Height),
                Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            var ts = TextRenderer.MeasureText(Text, Font);
            return new Size(48 + ts.Width + 10, 26);
        }
    }

    /// <summary>带标题的圆角输入框。</summary>
    public class InputField : Control
    {
        private readonly TextBox _box;
        private readonly Label _ph;
        private readonly string _caption;
        private bool _focused;

        public override string Text
        {
            get => _box.Text;
            set => _box.Text = value;
        }

        public TextBox Box => _box;

        public InputField(string caption, string placeholder = "", bool password = false)
        {
            _caption = caption;
            Font = Theme.Body;
            Height = 68;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;

            _box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
                Font = Theme.Pick("Segoe UI Variable Text", "Segoe UI", 10.5f, FontStyle.Regular),
                UseSystemPasswordChar = password
            };
            Controls.Add(_box);

            // 占位符浮层：覆盖在 TextBox 上方，仅在内容为空且未聚焦时可见
            _ph = new Label
            {
                Text = placeholder ?? "",
                ForeColor = Theme.SubDim,
                BackColor = Theme.Input,
                Font = Theme.Pick("Segoe UI Variable Text", "Segoe UI", 10.5f, FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false,
                Visible = false,
                Cursor = Cursors.IBeam
            };
            Controls.Add(_ph);
            _ph.BringToFront(); // 占位符浮层须在 TextBox 之上
            _ph.Click += (s, e) => _box.Focus();

            _box.GotFocus += (s, e) => { _focused = true; UpdatePh(); };
            _box.LostFocus += (s, e) => { _focused = false; UpdatePh(); };
            _box.TextChanged += (s, e) => UpdatePh();
            Click += (s, e) => _box.Focus();
            UpdatePh();
        }

        private void UpdatePh()
        {
            _ph.Visible = _box.Text.Length == 0 && !_focused && _ph.Text.Length > 0;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_box == null) return;
            _box.SetBounds(14, 36, Width - 28, 26);
            _ph.SetBounds(15, 30, Width - 30, 38);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 标题区留足 26px，超出省略号截断，避免与下方输入框互相遮挡
            TextRenderer.DrawText(g, _caption, Font, new Rectangle(2, 1, Width - 4, 24), Theme.Sub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            var fieldRect = new RectangleF(0.5f, 27f, Width - 1f, Height - 27.5f);
            using var path = Theme.RoundRect(fieldRect, 10);
            using (var b = new SolidBrush(Theme.Input)) g.FillPath(b, path);
            using (var p = new Pen(_focused ? Theme.Accent : Theme.InputBorder, _focused ? 1.4f : 1f))
                g.DrawPath(p, path);
        }
    }

    /// <summary>状态胶囊。</summary>
    public class StatusPill : Control
    {
        private Color _dot = Theme.Sub;
        private string _sub = "";

        public StatusPill() { Font = Theme.Body; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; }

        public void Set(string text, Color dot, string sub = "")
        {
            Text = text; _dot = dot; _sub = sub;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int dot = 8, pad = 12;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, Height / 2f))
            {
                using (var b = new SolidBrush(Color.FromArgb(34, 46, 68))) g.FillPath(b, path);
                using (var p = new Pen(Theme.CardBorder, 1f)) g.DrawPath(p, path);
            }
            g.FillEllipse(new SolidBrush(_dot), pad, (Height - dot) / 2, dot, dot);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(pad + dot + 8, 0, Width, Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}
