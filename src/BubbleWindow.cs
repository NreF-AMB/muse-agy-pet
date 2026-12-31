using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MusePet
{
    internal class PetTheme
    {
        public static bool IsPurple { get; set; }
    }

    internal class PetColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return PetTheme.IsPurple ? Color.FromArgb(246, 241, 255) : Color.FromArgb(255, 249, 238); } }
        public override Color ImageMarginGradientBegin { get { return PetTheme.IsPurple ? Color.FromArgb(236, 227, 255) : Color.FromArgb(255, 244, 224); } }
        public override Color ImageMarginGradientMiddle { get { return PetTheme.IsPurple ? Color.FromArgb(236, 227, 255) : Color.FromArgb(255, 244, 224); } }
        public override Color ImageMarginGradientEnd { get { return PetTheme.IsPurple ? Color.FromArgb(236, 227, 255) : Color.FromArgb(255, 244, 224); } }
        public override Color MenuBorder { get { return PetTheme.IsPurple ? Color.FromArgb(142, 110, 214) : Color.FromArgb(196, 154, 108); } }
        public override Color MenuItemBorder { get { return PetTheme.IsPurple ? Color.FromArgb(148, 112, 230) : Color.FromArgb(218, 165, 92); } }
        public override Color MenuItemSelected { get { return PetTheme.IsPurple ? Color.FromArgb(223, 209, 255) : Color.FromArgb(250, 232, 198); } }
        public override Color MenuItemSelectedGradientBegin { get { return PetTheme.IsPurple ? Color.FromArgb(230, 218, 255) : Color.FromArgb(252, 236, 204); } }
        public override Color MenuItemSelectedGradientEnd { get { return PetTheme.IsPurple ? Color.FromArgb(214, 196, 255) : Color.FromArgb(245, 220, 178); } }
        public override Color SeparatorDark { get { return PetTheme.IsPurple ? Color.FromArgb(202, 184, 238) : Color.FromArgb(224, 198, 164); } }
        public override Color SeparatorLight { get { return PetTheme.IsPurple ? Color.FromArgb(250, 247, 255) : Color.FromArgb(255, 250, 240); } }
        public override Color CheckBackground { get { return PetTheme.IsPurple ? Color.FromArgb(198, 172, 252) : Color.FromArgb(245, 209, 146); } }
        public override Color CheckSelectedBackground { get { return PetTheme.IsPurple ? Color.FromArgb(182, 150, 248) : Color.FromArgb(238, 190, 112); } }
        public override Color CheckPressedBackground { get { return PetTheme.IsPurple ? Color.FromArgb(166, 130, 244) : Color.FromArgb(230, 178, 96); } }
    }

    internal class PetMenuRenderer : ToolStripProfessionalRenderer
    {
        public PetMenuRenderer() : base(new PetColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (PetTheme.IsPurple)
                e.TextColor = e.Item.Enabled ? Color.FromArgb(45, 31, 79) : Color.FromArgb(148, 134, 178);
            else
                e.TextColor = e.Item.Enabled ? Color.FromArgb(74, 46, 29) : Color.FromArgb(165, 138, 116);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = new Rectangle(e.ImageRectangle.Left - 1, e.ImageRectangle.Top - 1, e.ImageRectangle.Width + 2, e.ImageRectangle.Height + 2);
            Color bgC = PetTheme.IsPurple ? Color.FromArgb(182, 150, 248) : Color.FromArgb(244, 198, 120);
            Color bdC = PetTheme.IsPurple ? Color.FromArgb(118, 82, 198) : Color.FromArgb(196, 132, 58);
            Color ckC = PetTheme.IsPurple ? Color.FromArgb(45, 31, 79) : Color.FromArgb(92, 52, 24);
            using (SolidBrush bg = new SolidBrush(bgC))
            using (Pen border = new Pen(bdC, 1f))
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath gp = BubbleWindow.RoundedRect(r, 4))
                {
                    e.Graphics.FillPath(bg, gp);
                    e.Graphics.DrawPath(border, gp);
                }
            }
            using (Pen check = new Pen(ckC, 2f))
            {
                check.StartCap = LineCap.Round;
                check.EndCap = LineCap.Round;
                e.Graphics.DrawLines(check, new Point[] {
                    new Point(r.Left + 4, r.Top + r.Height / 2),
                    new Point(r.Left + r.Width / 2 - 1, r.Bottom - 5),
                    new Point(r.Right - 4, r.Top + 5)
                });
            }
        }
    }

    internal class BubbleWindow : Form
    {
        private string _text = "";
        private double _life = 0;
        private double _maxLife = 2.8;
        private bool _active = false;
        private Point _anchorCenterTop;
        private int _petBottomY;
        private Font _font;
        private bool _tailOnBottom = true;
        private int _tailOffsetX = 0;
        private Bitmap _cachedBmp;
        private string _cachedText = null;
        private SizeF _cachedTextSize;
        private bool _cachedTailOnBottom = true;
        private int _cachedTailOffsetX = 0;
        private bool _cachedPurple = false;
        private int _lastWinX = int.MinValue;
        private int _lastWinY = int.MinValue;
        private byte _lastAlpha = 0;

        public bool IsActive { get { return _active; } }

        public BubbleWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            _font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_NOACTIVATE;
                cp.Style = NativeMethods.WS_POPUP;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public void ShowMessage(string text, double durationSeconds, Point anchorHeadCenter, int petBottomY, bool topMost)
        {
            if (string.IsNullOrEmpty(text)) return;
            _text = text;
            _life = 0;
            _maxLife = durationSeconds;
            _active = true;
            _anchorCenterTop = anchorHeadCenter;
            _petBottomY = petBottomY;
            TopMost = topMost;

            _tailOnBottom = true;
            _cachedText = null;
            _lastWinX = int.MinValue;
            if (!Visible) Show();
            NativeMethods.SetWindowPos(Handle,
                topMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            RenderFrame();
        }

        public void UpdateAnchor(Point anchorHeadCenter, int petBottomY)
        {
            // Store only; Tick() renders at most once per animation frame (no 1000Hz WM_MOUSEMOVE redraw churn!)
            _anchorCenterTop = anchorHeadCenter;
            _petBottomY = petBottomY;
        }

        public void HideBubble()
        {
            _active = false;
            _life = 0;
            if (Visible) Hide();
        }

        public void Tick(double dt)
        {
            if (!_active) return;
            _life += dt;
            if (_life >= _maxLife)
            {
                HideBubble();
                return;
            }
            RenderFrame();
        }

        private void RenderFrame()
        {
            if (!_active || string.IsNullOrEmpty(_text) || !IsHandleCreated) return;

            double alphaFactor = 1.0;
            double popOffsetY = 0.0;
            if (_life < 0.16)
            {
                double t = _life / 0.16;
                double ease = 1.0 - Math.Pow(1.0 - t, 3);
                alphaFactor = ease;
                popOffsetY = (1.0 - ease) * 8.0;
            }
            else if (_life > _maxLife - 0.35)
            {
                double t = (_maxLife - _life) / 0.35;
                alphaFactor = Math.Max(0.0, t);
                popOffsetY = -(1.0 - alphaFactor) * 6.0;
            }

            if (_cachedText != _text)
            {
                using (Bitmap tmp = new Bitmap(1, 1))
                using (Graphics gt = Graphics.FromImage(tmp))
                {
                    gt.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    _cachedTextSize = gt.MeasureString(_text, _font, 230);
                }
                _cachedText = _text;
                if (_cachedBmp != null) { _cachedBmp.Dispose(); _cachedBmp = null; }
            }
            SizeF textSize = _cachedTextSize;

            int padX = 14;
            int padY = 9;
            int tailH = 9;
            int shadow = 5;
            int bodyW = (int)Math.Ceiling(textSize.Width) + padX * 2;
            int bodyH = (int)Math.Ceiling(textSize.Height) + padY * 2;
            if (bodyW < 56) bodyW = 56;
            int bmpW = bodyW + shadow * 2;
            int bmpH = bodyH + tailH + shadow * 2;

            Screen sc = Screen.FromPoint(_anchorCenterTop);
            Rectangle work = sc.WorkingArea;

            int winX = _anchorCenterTop.X - bmpW / 2;
            int winY = _anchorCenterTop.Y - bmpH + 4 + (int)Math.Round(popOffsetY);
            _tailOnBottom = true;

            if (winY < work.Top + 4)
            {
                _tailOnBottom = false;
                winY = _petBottomY - 6 - (int)Math.Round(popOffsetY);
            }

            int desiredCenterX = _anchorCenterTop.X;
            if (winX < work.Left + 4) winX = work.Left + 4;
            if (winX + bmpW > work.Right - 4) winX = work.Right - 4 - bmpW;
            _tailOffsetX = desiredCenterX - (winX + bmpW / 2);
            int maxTailShift = bodyW / 2 - 18;
            if (_tailOffsetX < -maxTailShift) _tailOffsetX = -maxTailShift;
            if (_tailOffsetX > maxTailShift) _tailOffsetX = maxTailShift;

            byte alpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(alphaFactor * 255)));

            bool isPurple = PetTheme.IsPurple;
            bool needRedraw = (_cachedBmp == null || _cachedTailOnBottom != _tailOnBottom || _cachedTailOffsetX != _tailOffsetX || _cachedPurple != isPurple);
            if (!needRedraw && winX == _lastWinX && winY == _lastWinY && alpha == _lastAlpha)
            {
                return;
            }

            if (needRedraw)
            {
                if (_cachedBmp != null) { _cachedBmp.Dispose(); _cachedBmp = null; }
                _cachedBmp = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(_cachedBmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    int bx = shadow;
                    int by = _tailOnBottom ? shadow : shadow + tailH;
                    Rectangle bodyRect = new Rectangle(bx, by, bodyW, bodyH);
                    int radius = Math.Min(14, bodyH / 2);

                    int tailCenterX = bx + bodyW / 2 + _tailOffsetX;
                    using (GraphicsPath bubblePath = BuildBubblePath(bodyRect, radius, tailCenterX, tailH, _tailOnBottom))
                    {
                        // Soft shadow
                        using (Matrix m = new Matrix())
                        {
                            m.Translate(0, 2);
                            using (GraphicsPath shPath = (GraphicsPath)bubblePath.Clone())
                            {
                                shPath.Transform(m);
                                Color shCol = isPurple ? Color.FromArgb(52, 46, 26, 92) : Color.FromArgb(46, 72, 42, 20);
                                using (SolidBrush shBrush = new SolidBrush(shCol))
                                {
                                    g.FillPath(shBrush, shPath);
                                }
                            }
                        }

                        Color topBg = isPurple ? Color.FromArgb(252, 251, 248, 255) : Color.FromArgb(252, 255, 251, 243);
                        Color botBg = isPurple ? Color.FromArgb(252, 236, 227, 255) : Color.FromArgb(252, 253, 242, 222);
                        using (LinearGradientBrush bg = new LinearGradientBrush(bodyRect, topBg, botBg, LinearGradientMode.Vertical))
                        {
                            g.FillPath(bg, bubblePath);
                        }

                        Color bdCol = isPurple ? Color.FromArgb(235, 110, 78, 192) : Color.FromArgb(235, 118, 72, 42);
                        using (Pen border = new Pen(bdCol, 2.0f))
                        {
                            border.LineJoin = LineJoin.Round;
                            g.DrawPath(border, bubblePath);
                        }
                    }

                    // Small accent dot top-left inside corner
                    Color dotCol = isPurple ? Color.FromArgb(180, 162, 112, 255) : Color.FromArgb(160, 232, 168, 72);
                    using (SolidBrush dot = new SolidBrush(dotCol))
                    {
                        g.FillEllipse(dot, bx + 7, by + 6, 4, 4);
                    }

                    RectangleF textRect = new RectangleF(bx + padX, by + padY, textSize.Width + 4, textSize.Height + 2);
                    Color txtCol = isPurple ? Color.FromArgb(45, 31, 79) : Color.FromArgb(74, 46, 29);
                    using (SolidBrush textBrush = new SolidBrush(txtCol))
                    {
                        g.DrawString(_text, _font, textBrush, textRect);
                    }
                }
                _cachedTailOnBottom = _tailOnBottom;
                _cachedTailOffsetX = _tailOffsetX;
                _cachedPurple = isPurple;
            }

            if (needRedraw || alpha != _lastAlpha)
            {
                PresentBitmap(_cachedBmp, winX, winY, alpha);
            }
            else
            {
                // Pure position change while dragging: ultra-fast SetWindowPos with zero bitmap/GDI churn!
                NativeMethods.SetWindowPos(
                    Handle,
                    IntPtr.Zero,
                    winX, winY, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
            _lastWinX = winX;
            _lastWinY = winY;
            _lastAlpha = alpha;
        }

        private static GraphicsPath BuildBubblePath(Rectangle r, int rad, int tailX, int tailH, bool tailBottom)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            int halfTail = 7;

            if (tailBottom)
            {
                p.AddArc(r.Left, r.Top, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddLine(tailX + halfTail, r.Bottom, tailX, r.Bottom + tailH);
                p.AddLine(tailX, r.Bottom + tailH, tailX - halfTail, r.Bottom);
                p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            }
            else
            {
                p.AddArc(r.Left, r.Top, d, d, 180, 90);
                p.AddLine(tailX - halfTail, r.Top, tailX, r.Top - tailH);
                p.AddLine(tailX, r.Top - tailH, tailX + halfTail, r.Top);
                p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            }
            p.CloseFigure();
            return p;
        }

        public static GraphicsPath RoundedRect(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private void PresentBitmap(Bitmap bmp, int x, int y, byte alpha)
        {
            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                NativeMethods.SIZE size = new NativeMethods.SIZE(bmp.Width, bmp.Height);
                NativeMethods.POINT pointSource = new NativeMethods.POINT(0, 0);
                NativeMethods.POINT topPos = new NativeMethods.POINT(x, y);
                NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
                blend.BlendOp = NativeMethods.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = alpha;
                blend.AlphaFormat = NativeMethods.AC_SRC_ALPHA;

                NativeMethods.UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, NativeMethods.ULW_ALPHA);
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(memDc, oldBitmap);
                    NativeMethods.DeleteObject(hBitmap);
                }
                NativeMethods.DeleteDC(memDc);
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_cachedBmp != null) { _cachedBmp.Dispose(); _cachedBmp = null; }
                if (_font != null) { _font.Dispose(); _font = null; }
            }
            base.Dispose(disposing);
        }
    }
}
