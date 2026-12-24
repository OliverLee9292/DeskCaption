using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using DeskCaption.Config;
using DeskCaption.Platform;
using Timer = System.Windows.Forms.Timer;

namespace DeskCaption
{
    /// How the caption window looks. A layered window updated with UpdateLayeredWindow: only the background follows the opacity
    /// setting; text, buttons, the slider and the scroll bar stay fully opaque, and text has a dark outline so it stays readable
    /// over bright windows.
    sealed partial class CaptionForm
    {
        /// One wrapped line. After: what joins it to the next line when copied (" " where it wrapped at a space,
        /// "" inside a long word, a line break between original and translation and between sentences).
        struct Line
        {
            public string Text;
            public bool Src;
            public Color Color;
            public int Height;
            public string After;
        }

        /// Colours of the window; the system's own in high contrast.
        internal sealed class Palette
        {
            public Color Back,
                Header,
                Text,
                Translation,
                Live,
                Status,
                Button,
                ButtonHot,
                ButtonOn,
                ButtonOnHot,
                ButtonText,
                OnText,
                Border,
                Track,
                Thumb,
                ThumbHot,
                Selection,
                Outline,
                Focus,
                Good,
                Waiting;

            public static Palette Current() =>
                SystemInformation.HighContrast
                    ? Contrast()
                    : new Palette
                    {
                        Back = Color.FromArgb(24, 24, 24),
                        Header = Color.FromArgb(44, 44, 44),
                        Text = Color.White,
                        Translation = Color.FromArgb(190, 190, 190),
                        Live = Color.FromArgb(130, 185, 235),
                        Status = Color.FromArgb(215, 215, 215),
                        Button = Color.FromArgb(62, 62, 62),
                        ButtonHot = Color.FromArgb(86, 86, 86),
                        ButtonOn = Color.FromArgb(40, 95, 160),
                        ButtonOnHot = Color.FromArgb(55, 115, 190),
                        ButtonText = Color.FromArgb(235, 235, 235),
                        OnText = Color.White,
                        Border = Color.Empty,
                        Track = Color.FromArgb(70, 70, 70),
                        Thumb = Color.FromArgb(150, 150, 150),
                        ThumbHot = Color.FromArgb(190, 190, 190),
                        Selection = Color.FromArgb(38, 88, 160),
                        Outline = Color.FromArgb(6, 6, 6),
                        Focus = Color.White,
                        Good = Color.FromArgb(90, 200, 120),
                        Waiting = Color.FromArgb(230, 170, 60),
                    };

            static Palette Contrast() =>
                new Palette
                {
                    Back = SystemColors.Window,
                    Header = SystemColors.Window,
                    Text = SystemColors.WindowText,
                    Translation = SystemColors.WindowText,
                    Live = SystemColors.HotTrack,
                    Status = SystemColors.WindowText,
                    Button = SystemColors.Control,
                    ButtonHot = SystemColors.Highlight,
                    ButtonOn = SystemColors.Highlight,
                    ButtonOnHot = SystemColors.Highlight,
                    ButtonText = SystemColors.ControlText,
                    OnText = SystemColors.HighlightText,
                    Border = SystemColors.ControlText,
                    Track = SystemColors.Control,
                    Thumb = SystemColors.ControlText,
                    ThumbHot = SystemColors.Highlight,
                    Selection = SystemColors.Highlight,
                    Outline = SystemColors.Window,
                    Focus = SystemColors.WindowText,
                    Good = SystemColors.WindowText,
                    Waiting = SystemColors.WindowText,
                };
        }

        Palette c = Palette.Current();
        static readonly Color CloseHot = Color.FromArgb(196, 43, 28);
        int Opacity100 => SystemInformation.HighContrast ? 100 : cfg.Opacity;

        /// Grey on a see-through background is hard to read: below 80 % the translation is white too.
        Color TranslationColor => Opacity100 < 80 ? c.Text : c.Translation;

        Font srcFont,
            trFont,
            uiFont,
            iconFont;
        float fontsFor = -1;
        int fontsDpi;
        bool renderQueued,
            layeredFailed;
        internal int ForcedDpi; // self-test only: draw as on a display with this DPI
        internal bool KeepFrame;
        Bitmap lastFrame; // self-test only
        const TextFormatFlags TF =
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;

        // scrolling: pixels between the newest line and the bottom of the view (0 = following new captions)
        int scroll,
            lastTotal,
            maxScroll,
            viewTop,
            viewBottom,
            wheelStep = 60;
        Rectangle trackRect,
            thumbRect,
            latestRect;
        readonly List<(Entry E, int Line, int X, int Y, int H)> visLines = new List<(Entry, int, int, int, int)>();

        void InitWindow()
        {
            Text = T.AppName;
            using (var icon = System.Windows.Application.GetResourceStream(Ui.Theme.Inside("app.ico")).Stream)
                Icon = new Icon(icon); // Windows cannot take one from an exe on a network share
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false; // double-clicking the header must not turn it full screen
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            relayoutTimer.Tick += (s, e) => RelayoutSome();
            Resize += (s, e) => Redraw();
            ResizeEnd += (s, e) => SaveLayout(); // after a move or resize, so the next start opens in the same place
        }

        /// The saved place, if enough of the header is on a screen to grab it; else the bottom of the main screen.
        void Place()
        {
            var b = cfg.Bounds.Length == 4 ? new Rectangle(cfg.Bounds[0], cfg.Bounds[1], cfg.Bounds[2], cfg.Bounds[3]) : Rectangle.Empty;
            bool ok = Screen.AllScreens.Any(s =>
            {
                var v = Rectangle.Intersect(s.WorkingArea, new Rectangle(b.X, b.Y, b.Width, 36));
                return v.Width >= 100 && v.Height >= 30;
            });
            var wa = Screen.PrimaryScreen.WorkingArea;
            monitorDpi = MonitorDpi(ok ? b : wa); // size everything for the monitor the window opens on
            MinimumSize = MinSize();
            Bounds = ok ? b : DefaultBounds(wa);
        }

        void ResetWindow()
        {
            WindowState = FormWindowState.Normal;
            cfg.Bounds = new int[0];
            Place();
            SaveLayout();
            Redraw();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED: per-pixel alpha through UpdateLayeredWindow
                cp.Style |= 0x00020000; // WS_MINIMIZEBOX: clicking the taskbar button minimizes a borderless window
                return cp;
            }
        }

        void OnPreference(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e) =>
            UI(() =>
            {
                c = Palette.Current();
                layout++; // the text may be drawn in another way now
                relayoutTimer.Start();
                Redraw();
            });

        [DllImport("user32.dll")]
        static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        /// Leaves the window out of screen sharing and recordings (Windows 10 2004 and later). False when Windows refuses.
        bool HideFromCapture(bool on) =>
            SetWindowDisplayAffinity(
                Handle,
                on
                    ? 0x11u /* WDA_EXCLUDEFROMCAPTURE */
                    : 0
            ) || !on;

        // ---------------- display scaling ----------------
        // WinForms' DeviceDpi is the main monitor's scaling; the window may be on another monitor with a different one,
        // so the DPI comes from Windows for the window itself and follows it when the window moves (WM_DPICHANGED).

        int monitorDpi;
        int Dpi =>
            ForcedDpi > 0 ? ForcedDpi
            : monitorDpi > 0 ? monitorDpi
            : DeviceDpi;
        float DpiScale => Dpi / 96f;

        internal int Px(float v) => (int)Math.Round(v * DpiScale);

        int HeaderHeight => Px(36);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT
        {
            public int L,
                T,
                R,
                B;
        }

        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref RECT rc, uint flags);

        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        static int MonitorDpi(Rectangle r)
        {
            try
            {
                var rc = new RECT
                {
                    L = r.Left,
                    T = r.Top,
                    R = r.Right,
                    B = r.Bottom,
                };
                IntPtr mon = MonitorFromRect(
                    ref rc,
                    2 /* MONITOR_DEFAULTTONEAREST */
                );
                if (
                    GetDpiForMonitor(
                        mon,
                        0 /* MDT_EFFECTIVE_DPI */
                        ,
                        out uint x,
                        out _
                    ) == 0
                    && x > 0
                )
                    return (int)x;
            }
            catch (Exception) { } // before Windows 8.1
            return 0;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int d = (int)GetDpiForWindow(Handle); // Windows 10 1607+
                if (d > 0 && d != monitorDpi)
                {
                    monitorDpi = d;
                    MinimumSize = MinSize();
                }
            }
            catch (Exception) { }
            if (cfg.HideFromCapture && !HideFromCapture(true))
                UI(() => Flash(T.HideFromCaptureFailed, 10));
            Log.Write($"display: window dpi {Dpi} (main monitor {DeviceDpi})");
        }

        /// The window moved to a monitor with another scaling: take the size Windows suggests and redraw at the new DPI.
        void OnDpiChanged(ref Message m)
        {
            int dpi = (int)(m.WParam.ToInt64() & 0xFFFF);
            var r = Marshal.PtrToStructure<RECT>(m.LParam);
            if (dpi > 0 && dpi != monitorDpi)
            {
                monitorDpi = dpi;
                MinimumSize = MinSize();
                Log.Write($"display: moved to a monitor at {dpi} dpi");
            }
            Bounds = new Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
            Redraw();
        }

        // ---------------- fonts and measuring ----------------
        // Text is drawn with GDI (TextRenderer, ClearType), like other Windows apps, so it has the same size and
        // sharpness; fonts are sized in pixels for this window's display.

        Font PxFont(float points) => new Font("Malgun Gothic", points * Dpi / 72f, GraphicsUnit.Pixel);

        // the original is one point larger than the translation (가−/가+ move both)
        Font NewSrcFont() => PxFont(cfg.FontSize + 1);

        Font NewTrFont() => PxFont(cfg.FontSize);

        void EnsureFonts()
        {
            if (fontsFor == cfg.FontSize && fontsDpi == Dpi && srcFont != null)
                return;
            srcFont?.Dispose();
            trFont?.Dispose();
            uiFont?.Dispose();
            iconFont?.Dispose();
            srcFont = NewSrcFont();
            trFont = NewTrFont();
            uiFont = PxFont(10f);
            iconFont = new Font("Segoe MDL2 Assets", 11f * Dpi / 72f, GraphicsUnit.Pixel);
            fontsFor = cfg.FontSize;
            fontsDpi = Dpi;
        }

        static int LineHeight(Font f) => TextRenderer.MeasureText("가Ag", f, Size.Empty, TF).Height;

        static int TextWidth(string s, Font f) => string.IsNullOrEmpty(s) ? 0 : TextRenderer.MeasureText(s, f, Size.Empty, TF).Width;

        // Height of the header plus `pairs` sentences of `srcLines` original and `koLines` translated lines, plus the live line.
        int ContentHeight(int pairs, int srcLines, int koLines)
        {
            using (var src = NewSrcFont())
            using (var ko = NewTrFont())
            {
                int ls = LineHeight(src),
                    lk = LineHeight(ko);
                int pair = srcLines * ls + koLines * lk + Px(2) + Px(10);
                return HeaderHeight + Px(8) + pairs * pair + ls + Px(6) + Px(14);
            }
        }

        /// Narrow windows drop header controls one by one (LayoutHeader); this is the width where the rest still fits.
        Size MinSize()
        {
            EnsureFonts();
            using (var f = NewSrcFont())
            using (var g = NewTrFont())
                return new Size(Px(420), HeaderHeight + Px(8) + LineHeight(f) * 2 + LineHeight(g) + Px(32));
        }

        /// After a change of the text size. A window that grows with it at the bottom of the screen moves up, not off the screen.
        void FitText()
        {
            int height = Height,
                bottom = Bottom;
            MinimumSize = MinSize();
            var wa = Screen.FromRectangle(Bounds).WorkingArea;
            if (Height > height && Bottom > wa.Bottom && bottom <= wa.Bottom)
                Top = Math.Max(wa.Top, wa.Bottom - Height);
        }

        Rectangle DefaultBounds(Rectangle wa)
        {
            int w = Math.Min(wa.Width - Px(40), Px(980)); // about 40 Korean or 80 English characters on a line
            int h = Math.Min(wa.Height - Px(40), ContentHeight(2, 1, 1));
            return new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Bottom - h - Px(16), w, h);
        }

        // ---------------- rendering ----------------

        void Redraw()
        {
            if (!IsHandleCreated || IsDisposed || renderQueued)
                return;
            renderQueued = true;
            BeginInvoke(
                new Action(() =>
                {
                    renderQueued = false;
                    Render();
                })
            );
        }

        void Render()
        {
            if (!IsHandleCreated || IsDisposed || WindowState == FormWindowState.Minimized)
                return;
            var size = ClientSize;
            if (size.Width < 1 || size.Height < 1)
                return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            EnsureSurface(size.Width, size.Height);
            using (var g = Graphics.FromHdc(surfaceDc))
                Draw(g, size);
            ApplyAlpha(size.Width, size.Height);
            Push(size.Width, size.Height);
            if (KeepFrame)
            {
                lastFrame?.Dispose();
                using (var view = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, surfaceBits))
                    lastFrame = view.Clone(new Rectangle(Point.Empty, size), PixelFormat.Format32bppPArgb);
            }
            RecordFrame(sw.Elapsed.TotalMilliseconds);
        }

        // One drawing surface (a 32-bit DIB in a memory DC) reused for every frame and handed to UpdateLayeredWindow as is:
        // no per-frame bitmaps, so no garbage-collection pauses while captions update.
        IntPtr surfaceDc,
            surfaceDib,
            surfaceOld,
            surfaceBits;
        int surfaceW,
            surfaceH;

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int Size,
                Width,
                Height;
            public short Planes,
                BitCount;
            public int Compression,
                SizeImage,
                XPels,
                YPels,
                ClrUsed,
                ClrImportant;
        }

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref BITMAPINFOHEADER bmi,
            uint usage,
            out IntPtr bits,
            IntPtr section,
            uint offset
        );

        void EnsureSurface(int w, int h)
        {
            if (surfaceDib != IntPtr.Zero && w == surfaceW && h == surfaceH)
                return;
            FreeSurface();
            IntPtr screen = GetDC(IntPtr.Zero);
            surfaceDc = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            var bmi = new BITMAPINFOHEADER
            {
                Size = 40,
                Width = w,
                Height =
                    -h /* top-down */
                ,
                Planes = 1,
                BitCount = 32,
            };
            surfaceDib = CreateDIBSection(surfaceDc, ref bmi, 0, out surfaceBits, IntPtr.Zero, 0);
            surfaceOld = SelectObject(surfaceDc, surfaceDib);
            surfaceW = w;
            surfaceH = h;
        }

        void FreeSurface()
        {
            if (surfaceDc == IntPtr.Zero)
                return;
            SelectObject(surfaceDc, surfaceOld);
            DeleteObject(surfaceDib);
            DeleteDC(surfaceDc);
            surfaceDc = surfaceDib = surfaceOld = surfaceBits = IntPtr.Zero;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            FreeSurface();
            base.OnHandleDestroyed(e);
        }

        // drawing cost, written to app.log once a minute while drawing happens (for "the app stutters" reports)
        int perfFrames,
            perfSlow;
        double perfTotal,
            perfMax;
        int perfGen2 = GC.CollectionCount(2);
        DateTime perfSince = DateTime.UtcNow;
        internal double LastFrameMs;

        void RecordFrame(double ms)
        {
            LastFrameMs = ms;
            perfFrames++;
            perfTotal += ms;
            perfMax = Math.Max(perfMax, ms);
            if (ms > 50)
                perfSlow++;
            if ((DateTime.UtcNow - perfSince).TotalSeconds < 60)
                return;
            int gen2 = GC.CollectionCount(2);
            Log.Write(
                $"render: {perfFrames} frames, avg {perfTotal / perfFrames:F1} ms, max {perfMax:F0} ms, over 50 ms {perfSlow}, "
                    + $"window {ClientSize.Width}x{ClientSize.Height} at {Dpi} dpi, {entries.Count} sentences, full GCs {gen2 - perfGen2}"
            );
            perfFrames = perfSlow = 0;
            perfTotal = perfMax = 0;
            perfGen2 = gen2;
            perfSince = DateTime.UtcNow;
        }

        /// Everything is drawn opaque first, so ClearType text looks as in any app; then only the pixels that still show the
        /// plain background colour become see-through. Text, its outline, buttons and bars stay opaque.
        /// UpdateLayeredWindow takes premultiplied pixels: the two background colours get their premultiplied see-through
        /// values, everything else alpha 255 (GDI leaves alpha 0 where it draws text).
        unsafe void ApplyAlpha(int w, int h)
        {
            uint a = (uint)Math.Round(Opacity100 * 2.55);
            uint Premul(Color x) => (a << 24) | ((x.R * a / 255) << 16) | ((x.G * a / 255) << 8) | (x.B * a / 255);
            uint rgbHeader = (uint)c.Header.ToArgb() & 0xFFFFFF,
                rgbBody = (uint)c.Back.ToArgb() & 0xFFFFFF;
            uint pmHeader = Premul(c.Header),
                pmBody = Premul(c.Back);
            uint* p = (uint*)surfaceBits,
                end = p + (long)w * h;
            for (; p < end; p++)
            {
                uint rgb = *p & 0xFFFFFF;
                *p =
                    rgb == rgbBody ? pmBody
                    : rgb == rgbHeader ? pmHeader
                    : rgb | 0xFF000000;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { } // everything is drawn into the layered bitmap

        protected override void OnPaint(PaintEventArgs e) { }

        int Gap => cfg.Translate ? Px(10) : Px(6); // space between sentences

        void Draw(Graphics g, Size size)
        {
            EnsureFonts();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int W = size.Width,
                H = size.Height,
                head = HeaderHeight,
                pad = Px(14);

            // plain backgrounds, drawn opaque here; ApplyAlpha makes them follow the opacity setting
            using (var b = new SolidBrush(c.Header))
                g.FillRectangle(b, 0, 0, W, head);
            using (var b = new SolidBrush(c.Back))
                g.FillRectangle(b, 0, head, W, H - head);

            DrawHeader(g, W, head);

            // resize grip, bottom-right corner
            using (var pen = new Pen(c.Thumb, Math.Max(1f, DpiScale)))
                for (int i = 1; i <= 3; i++)
                {
                    int o = Px(4 * i),
                        m = Px(4);
                    g.DrawLine(pen, W - m - o, H - m, W - m, H - m - o);
                }

            int barW = Px(8),
                barX = W - Px(12) - barW; // scroll bar sits just inside the right resize edge
            int width = barX - Px(10) - pad; // text stops before it, so wrapping does not change when it appears
            int ls = LineHeight(srcFont);
            int rowBottom = H - pad; // last row: the line being spoken now (and the Latest button when scrolled up)
            int bottom = rowBottom - ls - Px(6); // finished sentences end above that row, so they do not jump when it fills
            int top = head + Px(8);
            viewTop = top;
            viewBottom = bottom;
            int viewH = Math.Max(0, bottom - top);
            wheelStep = ls * 3;
            int gap = Gap,
                total = 0;
            if ((width, cfg.FontSize, Dpi, cfg.Translate) != layoutFor)
            {
                // new width, text size, scaling or mode: only what is on screen is wrapped now, the rest in the background
                // (wrapping two hours of captions at once froze the window for about a second per resize step)
                layoutFor = (width, cfg.FontSize, Dpi, cfg.Translate);
                layout++;
                lastTotal += (gap - gapFor) * Math.Max(0, entries.Count - 1); // other spaces are not new sentences
                if (scroll > 0 && lowest != null)
                    scroll += (gap - gapFor) * entries.Count(en => en.Id > lowest.Id);
                gapFor = gap;
                ClearSelection(); // character positions belong to the old line breaks
                relayoutTimer.Start();
            }
            foreach (var en in entries)
            {
                if (en.Lines == null)
                    LayoutEntry(en);
                total += en.Height;
            } // new or changed text only
            total += gap * Math.Max(0, entries.Count - 1);
            if (scroll > 0)
                scroll += total - lastTotal; // reading earlier sentences: new ones arriving below must not move the view
            lastTotal = total;
            maxScroll = Math.Max(0, total - viewH);
            scroll = Math.Max(0, Math.Min(maxScroll, scroll));

            // finished sentences, bottom-aligned, shifted by the scroll position
            visLines.Clear();
            var clip = g.Clip;
            g.SetClip(new Rectangle(0, top, W, viewH));
            Order(out var s0, out var s1);
            int y = bottom + scroll; // lower edge of the newest sentence
            Entry whole = null;
            for (int i = entries.Count - 1; i >= 0 && y > top; i--)
            {
                var en = entries[i];
                int yy = y - en.Height;
                if (yy < bottom && !IsCurrent(en))
                {
                    int was = scroll;
                    total += Relayout(en);
                    y += scroll - was;
                    yy = y - en.Height;
                } // on screen: wrap it now
                if (whole == null && y <= bottom)
                    whole = en;
                if (yy < bottom)
                    for (int li = 0; li < en.Lines.Count; li++)
                    {
                        var l = en.Lines[li];
                        if (yy < bottom && (scroll > 0 ? yy + l.Height > top : yy >= top)) // following the newest: no half lines at the top
                        {
                            visLines.Add((en, li, pad, yy, l.Height));
                            var font = l.Src ? srcFont : trFont;
                            if (hasSel)
                                DrawSelection(g, en, li, l, font, pad, yy, s0, s1);
                            DrawText(g, l.Text, font, l.Src ? c.Text : TranslationColor, pad, yy);
                        }
                        yy += l.Height;
                    }
                y -= en.Height + gap;
            }
            visLines.Sort((a, b) => a.Y.CompareTo(b.Y)); // top to bottom
            lowest = whole ?? (visLines.Count > 0 ? visLines[visLines.Count - 1].E : null);
            g.Clip = clip;
            lastTotal = total;
            maxScroll = Math.Max(0, total - viewH);

            // scroll bar
            trackRect = thumbRect = latestRect = Rectangle.Empty;
            if (maxScroll > 0)
            {
                trackRect = new Rectangle(barX, top, barW, viewH);
                int thumbH = Math.Max(Px(24), (int)((long)viewH * viewH / Math.Max(1, total)));
                int thumbY = top + (int)((long)(viewH - thumbH) * (maxScroll - scroll) / maxScroll);
                thumbRect = new Rectangle(barX, thumbY, barW, thumbH);
                using (var b = new SolidBrush(c.Track))
                    FillRound(g, b, trackRect, barW / 2);
                using (var b = new SolidBrush(dragging || Equals(hot, "thumb") ? c.ThumbHot : c.Thumb))
                    FillRound(g, b, thumbRect, barW / 2);
            }

            int liveWidth = width;
            if (scroll > 0) // reading earlier sentences: a button at the right of the last row jumps back to the newest
            {
                int bw = TextWidth(T.Latest, uiFont) + Px(18),
                    bh = Math.Min(ls + Px(2), LineHeight(uiFont) + Px(8));
                latestRect = new Rectangle(pad + width - bw, rowBottom - ls + (ls - bh) / 2, bw, bh);
                using (var b = new SolidBrush(Equals(hot, "latest") ? c.ButtonOnHot : c.ButtonOn))
                    FillRound(g, b, latestRect, Px(4));
                DrawCentered(g, T.Latest, uiFont, c.OnText, latestRect);
                liveWidth = width - bw - Px(12);
            }

            if (entries.Count == 0 && interim.Length == 0 && running && viewH > ls)
            {
                // what is wrong, in full: the header may have no room for it
                var hint = Wrap(Trouble ? status.Text : T.Empty, uiFont, Math.Min(width, Px(560)));
                int lh = LineHeight(uiFont) + Px(2),
                    hy = top + Math.Max(0, (H - top - hint.Count * lh) / 2 - Px(4));
                foreach (var (line, _) in hint)
                {
                    DrawText(g, line, uiFont, c.Status, pad + (width - TextWidth(line, uiFont)) / 2, hy);
                    hy += lh;
                }
            }

            // the line being spoken now
            if (running && interim.Length > 0 && liveWidth > Px(40))
                DrawText(g, Tail(interim, srcFont, liveWidth), srcFont, c.Live, pad, rowBottom - ls);
        }

        void DrawHeader(Graphics g, int W, int head)
        {
            using (var gb = new SolidBrush(c.Thumb)) // move grip
            {
                int d = Math.Max(2, Px(3)),
                    step = Px(5),
                    gx = Px(10),
                    gy = head / 2 - step - d / 2;
                for (int r = 0; r < 3; r++)
                for (int k = 0; k < 2; k++)
                    g.FillEllipse(gb, gx + k * step, gy + r * step, d, d);
            }
            LayoutHeader(W);
            using (var db = new SolidBrush(status.Good ? c.Good : c.Waiting))
                g.FillEllipse(db, dotRect);
            if (statusRect.Width > Px(20))
                DrawText(g, Ellipsize(status.Text, uiFont, statusRect.Width), uiFont, c.Status, statusRect.X, statusRect.Y);

            foreach (var b in parts.Where(p => p.Visible))
            {
                if (b.Slider)
                    DrawSlider(g, b);
                else
                    DrawButton(g, b);
                if (showFocus && focused == b && Focused)
                {
                    var r = Rectangle.Inflate(b.R, Px(2), Px(2));
                    using (var pen = new Pen(c.Focus, Math.Max(1f, 1.5f * DpiScale)))
                        g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
            }
        }

        void DrawButton(Graphics g, Part b)
        {
            bool isHot = hot == b,
                isDown = pressed == b;
            Color bg =
                b.Danger && isHot ? CloseHot
                : b.On || b.Accent ? (isHot ? c.ButtonOnHot : c.ButtonOn)
                : isDown || isHot ? c.ButtonHot
                : c.Button;
            Color fg =
                b.Danger && isHot ? Color.White
                : b.On || b.Accent || (SystemInformation.HighContrast && isHot) ? c.OnText
                : c.ButtonText;
            using (var br = new SolidBrush(bg))
                FillRound(g, br, b.R, Px(b.Pill ? 9 : 4));
            if (c.Border != Color.Empty)
                using (var pen = new Pen(c.Border))
                    g.DrawRectangle(pen, b.R.X, b.R.Y, b.R.Width - 1, b.R.Height - 1);
            if (b.Glyph == 0)
            {
                DrawCentered(g, b.Text, uiFont, fg, b.R);
                return;
            }
            if (b.Glyph == 3)
            {
                DrawCentered(g, "\uE713", iconFont, fg, b.R);
                return;
            } // gear
            using (var pen = new Pen(fg, Math.Max(1f, DpiScale)))
            {
                int cx = b.R.X + b.R.Width / 2,
                    cy = b.R.Y + b.R.Height / 2,
                    r = Px(5);
                if (b.Glyph == 1)
                    g.DrawLine(pen, cx - r, cy, cx + r, cy);
                else
                {
                    g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
                    g.DrawLine(pen, cx - r, cy + r, cx + r, cy - r);
                }
            }
        }

        /// Opacity: label and slider on one plate.
        void DrawSlider(Graphics g, Part b)
        {
            using (var br = new SolidBrush(c.Button))
                FillRound(g, br, b.R, Px(4));
            if (c.Border != Color.Empty)
                using (var pen = new Pen(c.Border))
                    g.DrawRectangle(pen, b.R.X, b.R.Y, b.R.Width - 1, b.R.Height - 1);
            DrawPlain(g, T.Opacity(cfg.Opacity), uiFont, c.ButtonText, b.R.X + Px(8), b.R.Y + (b.R.Height - LineHeight(uiFont)) / 2);
            int ty = opTrack.Y + opTrack.Height / 2,
                h = Math.Max(3, Px(3)),
                k = Px(12);
            using (var br = new SolidBrush(c.Border != Color.Empty ? c.Border : Color.FromArgb(100, 100, 100)))
                g.FillRectangle(br, opTrack.X, ty - h / 2, opTrack.Width, h);
            int kx = opTrack.X + (int)(opTrack.Width * (cfg.Opacity - Settings.MinOpacity) / (double)(100 - Settings.MinOpacity));
            using (var br = new SolidBrush(c.ButtonOnHot))
                g.FillRectangle(br, opTrack.X, ty - h / 2, kx - opTrack.X, h);
            using (var br = new SolidBrush(opDrag || hot == b ? c.OnText : c.ButtonText))
                g.FillEllipse(br, kx - k / 2, ty - k / 2, k, k);
        }

        Rectangle opTrack,
            dotRect,
            statusRect;
        bool statusCut; // the message is longer than its place: a tooltip shows all of it
        (string Text, bool Good, string ActionText, Action Do) status;

        /// Places the header: grip, badge, status with its action on the left, buttons from the right edge. When the window is
        /// narrow the less needed controls go, in this order; everything is also in the right-click menu.
        void LayoutHeader(int W)
        {
            EnsureFonts();
            status = CurrentStatus();
            int head = HeaderHeight,
                bh = Px(27),
                y = (head - bh) / 2;
            int ButtonWidth(Part b, string longest = null) => Math.Max(TextWidth(b.Text, uiFont), TextWidth(longest, uiFont)) + Px(20);
            btnClose.W = btnMin.W = btnSettings.W = Px(34);
            btnTr.W = ButtonWidth(btnTr, T.TranslationHide);
            btnRun.W = ButtonWidth(btnRun, T.Resume);
            btnBigger.W = ButtonWidth(btnBigger);
            btnSmaller.W = ButtonWidth(btnSmaller);
            btnSave.W = ButtonWidth(btnSave);
            int labelW = TextWidth(T.Opacity(100), uiFont);
            sliderOpacity.W = Px(8) + labelW + Px(10) + Px(90) + Px(12);
            btnBadge.Text = BadgeText();
            btnBadge.Tip = BadgeTip();
            btnBadge.W = TextWidth(btnBadge.Text, uiFont) + Px(18);
            btnAction.Text = status.ActionText ?? "";
            btnAction.Visible = status.ActionText != null;
            btnAction.W = btnAction.Visible ? ButtonWidth(btnAction) : 0;

            foreach (var p in parts)
                if (p != btnAction)
                    p.Visible = true;
            var right = new[] { btnClose, btnMin, btnSettings, btnTr, sliderOpacity, btnBigger, btnSmaller, btnSave, btnRun };
            var gapAfter = new[] { 2, 12, 4, 8, 8, 4, 4, 4, 0 };
            int Controls() => Px(6) + right.Select((p, i) => p.Visible ? p.W + Px(gapAfter[i]) : 0).Sum();
            int Left(int text) =>
                Px(28)
                + (btnBadge.Visible ? btnBadge.W + Px(8) : 0)
                + Px(9 + 7)
                + text
                + (btnAction.Visible ? btnAction.W + Px(8) : 0)
                + Px(12);
            int message = TextWidth(status.Text, uiFont);
            if (status.Good)
                message = Math.Min(message, Px(150)); // what is wrong and what to do is worth more room than "Listening"
            foreach (var p in new[] { sliderOpacity, btnSmaller, btnBigger, btnSave, btnBadge })
            {
                if (Controls() + Left(message) <= W)
                    break;
                p.Visible = false;
                if (p == btnSmaller)
                    btnBigger.Visible = false; // the pair goes together
            }
            foreach (var p in new[] { btnTr, btnAction })
                if (Controls() + Left(0) > W)
                    p.Visible = false; // two buttons never share a place
            if (focused?.Visible == false)
                focused = null; // Space pauses again

            int x = W - Px(6);
            for (int i = 0; i < right.Length; i++)
            {
                var p = right[i];
                if (!p.Visible)
                {
                    p.R = Rectangle.Empty;
                    continue;
                }
                x -= p.W;
                p.R = new Rectangle(x, y, p.W, bh);
                x -= Px(gapAfter[i]);
            }
            opTrack = sliderOpacity.Visible
                ? new Rectangle(sliderOpacity.R.Right - Px(12) - Px(90), y + Px(4), Px(90), bh - Px(8))
                : Rectangle.Empty;

            int left = Px(28),
                pill = Px(21);
            btnBadge.R = btnBadge.Visible ? new Rectangle(left, (head - pill) / 2, btnBadge.W, pill) : Rectangle.Empty;
            if (btnBadge.Visible)
                left += btnBadge.W + Px(8);
            int dot = Px(9);
            dotRect = new Rectangle(left, (head - dot) / 2, dot, dot);
            left += dot + Px(7);
            int room = x - Px(10) - left - (btnAction.Visible ? btnAction.W + Px(8) : 0);
            int full = TextWidth(status.Text, uiFont),
                w = Math.Max(0, Math.Min(room, full));
            statusCut = w < full;
            statusRect = new Rectangle(left, (head - LineHeight(uiFont)) / 2, w, LineHeight(uiFont));
            btnAction.R = btnAction.Visible ? new Rectangle(left + (w > 0 ? w + Px(8) : 0), y, btnAction.W, bh) : Rectangle.Empty;
        }

        /// Text with a near-black outline: on the dark background it is invisible, where the background is see-through it
        /// keeps the text readable (its pixels differ from the background colour, so ApplyAlpha keeps them opaque).
        void DrawText(Graphics g, string s, Font f, Color color, int x, int y)
        {
            if (string.IsNullOrEmpty(s))
                return;
            int o = Math.Max(1, Px(Opacity100 < 80 ? 1.6f : 1));
            foreach (var (dx, dy) in new[] { (-o, 0), (o, 0), (0, -o), (0, o) })
                TextRenderer.DrawText(g, s, f, new Point(x + dx, y + dy), c.Outline, TF);
            TextRenderer.DrawText(g, s, f, new Point(x, y), color, TF);
        }

        static void DrawPlain(Graphics g, string s, Font f, Color c, int x, int y) =>
            TextRenderer.DrawText(g, s, f, new Point(x, y), c, TF);

        static void DrawCentered(Graphics g, string s, Font f, Color c, Rectangle r) =>
            TextRenderer.DrawText(g, s, f, r, c, TF | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        static void FillRound(Graphics g, Brush b, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0)
                return;
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 2)
            {
                g.FillRectangle(b, r);
                return;
            }
            using (var p = new GraphicsPath())
            {
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                g.FillPath(b, p);
            }
        }

        // ---------------- layered window ----------------

        [StructLayout(LayoutKind.Sequential)]
        struct POINT
        {
            public int X,
                Y;

            public POINT(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE
        {
            public int W,
                H;

            public SIZE(int w, int h)
            {
                W = w;
                H = h;
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION
        {
            public byte Op,
                Flags,
                SourceConstantAlpha,
                AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            ref POINT pptDst,
            ref SIZE psize,
            IntPtr hdcSrc,
            ref POINT pptSrc,
            int crKey,
            ref BLENDFUNCTION pblend,
            int flags
        );

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);

        void Push(int w, int h)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            try
            {
                var size = new SIZE(w, h);
                var src = new POINT(0, 0);
                var dst = new POINT(Left, Top);
                var blend = new BLENDFUNCTION
                {
                    Op =
                        0 /* AC_SRC_OVER */
                    ,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1, /* AC_SRC_ALPHA */
                };
                if (
                    !UpdateLayeredWindow(
                        Handle,
                        screen,
                        ref dst,
                        ref size,
                        surfaceDc,
                        ref src,
                        0,
                        ref blend,
                        2 /* ULW_ALPHA */
                    ) && !layeredFailed
                )
                {
                    layeredFailed = true; // e.g. a session without a desktop; the self-test still gets its pictures
                    Log.Write("layered window update failed: " + Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ---------------- caption layout ----------------

        // what the lines are wrapped for, and its number; entries with another number are wrapped again (on screen at once, the
        // rest in chunks)
        (int Width, float Font, int Dpi, bool Translate) layoutFor;
        int layout,
            gapFor;
        int LineWidth => layoutFor.Width;
        readonly Timer relayoutTimer = new Timer { Interval = 15 };

        // the newest sentence that is wholly on screen; while somebody reads there, it stays in its place when others are wrapped again
        Entry lowest;

        bool IsCurrent(Entry en) => en.Lines != null && en.Layout == layout;

        /// Wrap an entry again for the current layout. Its change in height is not counted as new content, so the
        /// scroll position does not jump.
        int Relayout(Entry en)
        {
            int before = en.Height;
            LayoutEntry(en);
            int d = en.Height - before;
            lastTotal += d;
            if (scroll > 0 && en.Id > lowest?.Id)
                scroll += d;
            return d;
        }

        /// Background step: up to 40 entries per tick (under 20 ms), newest first, until all match the current layout.
        internal bool RelayoutSome()
        {
            int done = 0;
            for (int i = entries.Count - 1; i >= 0 && done < 40; i--)
                if (!IsCurrent(entries[i]))
                {
                    Relayout(entries[i]);
                    done++;
                }
            if (done == 0)
            {
                relayoutTimer.Stop();
                return false;
            }
            Redraw();
            return true;
        }

        void LayoutEntry(Entry en)
        {
            bool tr = layoutFor.Translate;
            int ls = LineHeight(srcFont),
                lk = LineHeight(trFont);
            var lines = new List<Line>();
            void Add(string text, bool src, Color color)
            {
                if (lines.Count > 0)
                {
                    var prev = lines[lines.Count - 1];
                    prev.After = Environment.NewLine;
                    if (src != prev.Src)
                        prev.Height += Px(2);
                    lines[lines.Count - 1] = prev;
                }
                foreach (var (s, after) in Wrap(text, src ? srcFont : trFont, layoutFor.Width))
                    lines.Add(
                        new Line
                        {
                            Text = s,
                            Src = src,
                            Color = color,
                            Height = src ? ls : lk,
                            After = after,
                        }
                    );
            }
            if (!tr || en.SameLanguage)
                // original only, or speech already in the target language
                Add(en.SameLanguage ? (en.Translated ?? en.Original) : en.Original, true, c.Text);
            else
            {
                Add(en.Original, true, c.Text);
                if (en.Translated != null)
                    Add(en.Translated, false, c.Translation);
            }
            if (lines.Count > 0)
            {
                var last = lines[lines.Count - 1];
                last.After = Environment.NewLine;
                lines[lines.Count - 1] = last;
            }
            en.Lines = lines;
            en.Height = lines.Sum(l => l.Height);
            en.Layout = layout;
        }

        // wrap at spaces (Hangul words stay whole); a single over-long word falls back to character breaks
        List<(string Text, string After)> Wrap(string text, Font font, int width)
        {
            var lines = new List<(string, string)>();
            if (width < 20)
                return lines;
            var cur = new StringBuilder();
            foreach (var word in text.Split(' '))
            {
                string trial = cur.Length == 0 ? word : cur + " " + word;
                if (TextWidth(trial, font) <= width)
                {
                    cur.Clear().Append(trial);
                    continue;
                }
                if (cur.Length > 0)
                {
                    lines.Add((cur.ToString(), " "));
                    cur.Clear();
                }
                string w = word;
                while (TextWidth(w, font) > width && w.Length > 1)
                {
                    int n = w.Length - 1;
                    while (n > 1 && TextWidth(w.Substring(0, n), font) > width)
                        n--;
                    lines.Add((w.Substring(0, n), ""));
                    w = w.Substring(n);
                }
                cur.Append(w);
            }
            if (cur.Length > 0 || lines.Count == 0)
                lines.Add((cur.ToString(), ""));
            return lines;
        }

        // one line showing the end of the text (what was said most recently)
        string Tail(string text, Font font, int width)
        {
            if (TextWidth(text, font) <= width)
                return text;
            int n = text.Length;
            while (n > 1 && TextWidth("…" + text.Substring(text.Length - n), font) > width)
                n -= 2;
            return "…" + text.Substring(text.Length - Math.Max(1, n));
        }

        string Ellipsize(string text, Font font, int width)
        {
            if (TextWidth(text, font) <= width)
                return text;
            int n = text.Length;
            while (n > 1 && TextWidth(text.Substring(0, n) + "…", font) > width)
                n--;
            return text.Substring(0, n) + "…";
        }
    }
}
