using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using DeskCaption.Config;
using DeskCaption.Platform;
using Timer = System.Windows.Forms.Timer;

namespace DeskCaption
{
    /// How the caption window is operated. Mouse: drag over text to select it, drag the empty part of the header to move the
    /// window, drag an edge to resize, wheel or scroll bar for earlier sentences, right-click for everything else. Keyboard: Tab
    /// goes through the controls; Space, Ctrl+S, Ctrl+T, Ctrl+plus and minus, Ctrl+comma work anywhere in the window.
    sealed partial class CaptionForm
    {
        /// A header control. Drawn, not a Windows control: a window with per-pixel transparency cannot hold child windows.
        sealed class Part
        {
            public string Id,
                Text = "",
                Tip = "";
            public Action Click;
            public int Glyph,
                W;
            public bool On,
                Danger,
                Accent,
                Pill,
                Slider,
                Toggle,
                Visible = true;
            public Rectangle R;
        }

        struct Pos
        {
            public Entry E;
            public int Line,
                Char;
        }

        readonly List<Part> parts = new List<Part>(); // in tab order
        Part btnBadge,
            btnAction,
            btnRun,
            btnSave,
            btnSmaller,
            btnBigger,
            sliderOpacity,
            btnTr,
            btnSettings,
            btnMin,
            btnClose;
        object hot;
        Part pressed,
            focused;
        bool showFocus,
            opDrag,
            dragging;
        int dragOffset;
        readonly ToolTip tips = new ToolTip();
        readonly Timer tipTimer = new Timer { Interval = 600 };
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        Pos selA,
            selB;
        bool hasSel,
            selecting;

        Part Add(string id, Action click)
        {
            var p = new Part { Id = id, Click = click };
            parts.Add(p);
            return p;
        }

        void InitInput()
        {
            btnBadge = Add("place", () => OpenSettings("engine"));
            btnBadge.Pill = true;
            btnAction = Add("action", () => status.Do?.Invoke());
            btnAction.Accent = true;
            btnRun = Add("run", ToggleRun);
            btnSave = Add("save", () => SaveTranscript());
            btnSmaller = Add("smaller", () => SetFontSize(cfg.FontSize - 1));
            btnBigger = Add("bigger", () => SetFontSize(cfg.FontSize + 1));
            sliderOpacity = Add("opacity", null);
            sliderOpacity.Slider = true;
            btnTr = Add("translate", () => SetTranslate(!cfg.Translate));
            btnTr.Toggle = true;
            btnSettings = Add("settings", () => OpenSettings());
            btnSettings.Glyph = 3;
            btnMin = Add("minimize", () => WindowState = FormWindowState.Minimized);
            btnMin.Glyph = 1;
            btnClose = Add("close", Close);
            btnClose.Glyph = 2;
            btnClose.Danger = true;
            RefreshTexts();
            Place();
            tipTimer.Tick += (s, e) =>
            {
                tipTimer.Stop();
                var p = PointToClient(Cursor.Position);
                string tip =
                    hot is Part b ? b.Tip
                    : Equals(hot, "status") && statusRect.Contains(p) ? status.Text
                    : "";
                if (tip.Length > 0)
                    tips.Show(tip, this, p.X, p.Y + Px(22), hot is Part ? 4000 : 8000);
            };
        }

        /// Again after the language of the app changed.
        void RefreshTexts()
        {
            Text = T.AppName;
            btnRun.Text = running || !begun ? T.Pause : T.Resume;
            btnRun.Tip = T.PauseTip;
            btnSave.Text = T.Save;
            btnSave.Tip = T.SaveTip(cfg.SaveFolder.Length > 0 ? System.IO.Path.GetFileName(cfg.SaveFolder.TrimEnd('\\')) : "");
            btnSmaller.Text = T.Smaller;
            btnSmaller.Tip = T.SmallerTip;
            btnBigger.Text = T.Bigger;
            btnBigger.Tip = T.BiggerTip;
            sliderOpacity.Text = T.OpacityName;
            btnSettings.Text = T.Settings;
            btnSettings.Tip = T.SettingsTip;
            btnMin.Text = btnMin.Tip = T.Minimize;
            btnClose.Text = btnClose.Tip = T.Close;
            UpdateTranslateButton();

            menu.Items.Clear();
            void Item(string text, string keys, Action a, string name = null) =>
                menu.Items.Add(new ToolStripMenuItem(text, null, (s, e) => a()) { ShortcutKeyDisplayString = keys, Name = name ?? "" });
            Item(T.Copy, "Ctrl+C", CopySelection, "copy");
            Item(T.SelectAll, "Ctrl+A", () =>
            {
                SelectAll();
                Redraw();
            });
            menu.Items.Add(new ToolStripSeparator());
            Item(T.Save, "Ctrl+S", () => SaveTranscript());
            Item(T.SaveAs, "Ctrl+Shift+S", SaveAs);
            menu.Items.Add(new ToolStripSeparator());
            Item(T.Translation, "Ctrl+T", () => SetTranslate(!cfg.Translate), "translate");
            Item(T.LargerText, "Ctrl++", () => SetFontSize(cfg.FontSize + 1));
            Item(T.SmallerText, "Ctrl+−", () => SetFontSize(cfg.FontSize - 1));
            Item(T.Settings, "Ctrl+,", () => OpenSettings());
            menu.Opening -= OnMenu;
            menu.Opening += OnMenu;
        }

        void OnMenu(object sender, System.ComponentModel.CancelEventArgs e)
        {
            menu.Items["copy"].Enabled = hasSel;
            ((ToolStripMenuItem)menu.Items["translate"]).Checked = cfg.Translate;
        }

        void UpdateTranslateButton()
        {
            btnTr.Text = cfg.Translate ? T.TranslationHide : T.TranslationShow;
            btnTr.Tip = cfg.Translate ? T.TranslationHideTip : T.TranslationShowTip;
            btnTr.On = cfg.Translate;
        }

        string BadgeText() =>
            cfg.Mode == AppMode.Team ? T.BadgeTeam
            : cfg.Speech.Provider != Services.Providers.Local ? T.BadgeApi(T.ProviderName(cfg.Speech))
            : TranslationElsewhere ? T.BadgeMixed
            : T.BadgeLocal;

        bool TranslationElsewhere => cfg.Translate && Services.Providers.Leaves(cfg.Translation);

        /// Says where sound and text go.
        string BadgeTip() =>
            cfg.Mode == AppMode.Team ? T.BadgeTeamTip(T.ServerName(cfg.Team))
            : cfg.Speech.Provider != Services.Providers.Local
                ? T.BadgeApiTip(
                    T.ProviderName(cfg.Speech),
                    TranslationElsewhere && T.ProviderName(cfg.Translation) != T.ProviderName(cfg.Speech)
                        ? T.ProviderName(cfg.Translation)
                        : null
                )
            : TranslationElsewhere ? T.BadgeApiTextTip(T.ProviderName(cfg.Translation))
            : T.BadgeLocalTip;

        // ---------------- keyboard ----------------

        /// Tab and the arrows belong to the window; by default Windows Forms keeps them for moving between child controls.
        protected override bool IsInputKey(Keys k)
        {
            switch (k & Keys.KeyCode)
            {
                case Keys.Tab:
                case Keys.Up:
                case Keys.Down:
                case Keys.Left:
                case Keys.Right:
                    return true;
            }
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            e.Handled = true;
            if (e.Control)
                switch (e.KeyCode)
                {
                    case Keys.Left:
                    case Keys.Right:
                    case Keys.Up:
                    case Keys.Down:
                        MoveWindow(e.KeyCode, e.Shift);
                        return;
                    case Keys.C:
                        CopySelection();
                        return;
                    case Keys.A:
                        SelectAll();
                        Redraw();
                        return;
                    case Keys.S:
                        if (e.Shift)
                            SaveAs();
                        else
                            SaveTranscript();
                        return;
                    case Keys.T:
                        SetTranslate(!cfg.Translate);
                        return;
                    case Keys.Oemplus:
                    case Keys.Add:
                        SetFontSize(cfg.FontSize + 1);
                        return;
                    case Keys.OemMinus:
                    case Keys.Subtract:
                        SetFontSize(cfg.FontSize - 1);
                        return;
                    case Keys.Oemcomma:
                        OpenSettings();
                        return;
                }
            else if (!e.Alt)
                switch (e.KeyCode)
                {
                    case Keys.Tab:
                        MoveFocus(e.Shift ? -1 : 1);
                        return;
                    case Keys.Space:
                        if (showFocus && focused?.Click != null)
                            focused.Click();
                        else
                            ToggleRun();
                        return;
                    case Keys.Enter:
                        if (showFocus)
                            focused?.Click?.Invoke();
                        return;
                    case Keys.Left:
                    case Keys.Right:
                        if (showFocus && focused == sliderOpacity)
                            SetOpacity(cfg.Opacity + (e.KeyCode == Keys.Right ? 5 : -5), true);
                        return;
                    case Keys.Up:
                        scroll += wheelStep / 3;
                        Redraw();
                        return;
                    case Keys.Down:
                        scroll -= wheelStep / 3;
                        Redraw();
                        return;
                    case Keys.PageUp:
                        scroll += Math.Max(wheelStep, viewBottom - viewTop);
                        Redraw();
                        return;
                    case Keys.PageDown:
                        scroll -= Math.Max(wheelStep, viewBottom - viewTop);
                        Redraw();
                        return;
                    case Keys.Home:
                        scroll = maxScroll;
                        Redraw();
                        return;
                    case Keys.End:
                        scroll = 0;
                        Redraw();
                        return;
                    case Keys.Escape:
                        if (hasSel)
                            ClearSelection();
                        showFocus = false;
                        Redraw();
                        return;
                    case Keys.Apps:
                    case Keys.F10 when e.Shift:
                        menu.Show(this, new Point(Px(20), HeaderHeight + Px(8)));
                        return;
                }
            e.Handled = false;
        }

        /// The window has no title bar of Windows, whose menu would offer this: Ctrl and the arrows move it, with Shift they
        /// change its size. The header always stays on a screen.
        void MoveWindow(Keys k, bool resize)
        {
            int step = Px(24),
                dx = k == Keys.Left ? -step
                : k == Keys.Right ? step
                : 0,
                dy = k == Keys.Up ? -step
                : k == Keys.Down ? step
                : 0;
            var r = Bounds;
            if (resize)
            {
                r.Width = Math.Max(MinimumSize.Width, r.Width + dx);
                r.Height = Math.Max(MinimumSize.Height, r.Height + dy);
            }
            else
                r.Offset(dx, dy);
            var header = new Rectangle(r.X, r.Y, r.Width, HeaderHeight);
            var on = Rectangle.Intersect(Screen.FromRectangle(header).WorkingArea, header);
            if (on.Width < Px(120) || on.Height < HeaderHeight)
                return;
            Bounds = r;
            SaveLayout();
            Redraw();
        }

        void MoveFocus(int step)
        {
            var list = parts.Where(p => p.Visible).ToList();
            int at = list.IndexOf(focused);
            focused = list[!showFocus || at < 0 ? (step > 0 ? 0 : list.Count - 1) : (at + step + list.Count) % list.Count];
            showFocus = true;
            Redraw();
            FocusChanged();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Redraw();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Redraw();
        }

        // ---------------- mouse ----------------

        object HitControl(Point p)
        {
            foreach (var b in parts)
                if (b.Visible && b.R.Contains(p))
                    return b;
            if (!latestRect.IsEmpty && latestRect.Contains(p))
                return "latest";
            if (!thumbRect.IsEmpty && Rectangle.Inflate(thumbRect, Px(4), 0).Contains(p))
                return "thumb";
            if (!trackRect.IsEmpty && Rectangle.Inflate(trackRect, Px(4), 0).Contains(p))
                return "track";
            return null;
        }

        void SetOpacityFromX(int x)
        {
            double f = (x - opTrack.X) / (double)Math.Max(1, opTrack.Width);
            int v = Settings.MinOpacity + (int)Math.Round(Math.Max(0, Math.Min(1, f)) * (100 - Settings.MinOpacity) / 5.0) * 5;
            if (v != cfg.Opacity)
                SetOpacity(v, save: false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (opDrag)
            {
                SetOpacityFromX(e.X);
                return;
            }
            if (dragging)
            {
                int room = trackRect.Height - thumbRect.Height;
                if (room > 0)
                {
                    double frac = Math.Max(0, Math.Min(1, (e.Y - dragOffset - trackRect.Y) / (double)room));
                    scroll = maxScroll - (int)Math.Round(frac * maxScroll);
                    Redraw();
                }
                return;
            }
            if (selecting)
            {
                if (e.Y < viewTop)
                    scroll += Px(12); // drag above or below the text: scroll along
                else if (e.Y > viewBottom)
                    scroll -= Px(12);
                selB = HitText(e.Location); // against the last frame's layout; the next frame follows
                Redraw();
                return;
            }
            var h = HitControl(e.Location);
            Cursor =
                h != null ? Cursors.Hand
                : OverText(e.Location) ? Cursors.IBeam
                : Cursors.Default;
            if (!Equals(h, hot))
            {
                hot = h;
                tips.Hide(this);
                tipTimer.Stop();
                if (h is Part)
                    tipTimer.Start();
                Redraw();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != null && !opDrag && !dragging)
            {
                hot = null;
                tipTimer.Stop();
                tips.Hide(this);
                Redraw();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var h = HitControl(e.Location);
            if (e.Button == MouseButtons.Right)
            {
                if (OverText(e.Location) || hasSel)
                    menu.Show(this, e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left)
                return;
            tips.Hide(this);
            showFocus = false;
            if (h == sliderOpacity)
            {
                opDrag = true;
                SetOpacityFromX(e.X);
                return;
            }
            if (h is Part b)
            {
                pressed = b;
                Redraw();
                return;
            }
            if (Equals(h, "latest"))
            {
                scroll = 0;
                Redraw();
                return;
            }
            if (Equals(h, "thumb"))
            {
                dragging = true;
                dragOffset = e.Y - thumbRect.Y;
                Redraw();
                return;
            }
            if (Equals(h, "track"))
            {
                scroll += e.Y < thumbRect.Y ? (viewBottom - viewTop) * 9 / 10 : -(viewBottom - viewTop) * 9 / 10;
                Redraw();
                return;
            }
            if (OverText(e.Location) && visLines.Count > 0)
            {
                selA = selB = HitText(e.Location);
                hasSel = true;
                selecting = true;
                Redraw();
            }
            else if (hasSel)
            {
                ClearSelection();
                Redraw();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pressed != null)
            {
                var b = pressed;
                pressed = null;
                Redraw();
                if (b.R.Contains(e.Location))
                    b.Click?.Invoke();
                return;
            }
            if (opDrag)
            {
                opDrag = false;
                SaveLayout();
                Redraw();
                return;
            }
            if (dragging)
            {
                dragging = false;
                Redraw();
                return;
            }
            if (selecting)
            {
                selecting = false;
                if (Compare(selA, selB) == 0)
                    ClearSelection(); // a click, not a drag
                Redraw();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || !OverText(e.Location) || visLines.Count == 0)
                return;
            SelectEntry(HitText(e.Location).E); // a whole sentence with its translation
            selecting = false;
            Redraw();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (sliderOpacity.Visible && sliderOpacity.R.Contains(e.Location))
            {
                SetOpacity(cfg.Opacity + Math.Sign(e.Delta) * 5, save: true);
                return;
            }
            scroll += e.Delta / 120 * wheelStep; // wheel up = earlier sentences
            Redraw();
        }

        // edges resize, the empty part of the header moves the window, everything else is ours
        protected override void WndProc(ref Message m)
        {
            const int WM_GETOBJECT = 0x3D,
                WM_NCHITTEST = 0x84,
                WM_NCMOUSEMOVE = 0xA0,
                WM_NCLBUTTONDBLCLK = 0xA3,
                WM_NCRBUTTONUP = 0xA5,
                WM_DPICHANGED = 0x02E0;
            const int HTCLIENT = 1,
                HTCAPTION = 2,
                HTLEFT = 10,
                HTRIGHT = 11,
                HTTOP = 12,
                HTTOPLEFT = 13,
                HTTOPRIGHT = 14,
                HTBOTTOM = 15,
                HTBOTTOMLEFT = 16,
                HTBOTTOMRIGHT = 17;
            if (m.Msg == WM_NCLBUTTONDBLCLK)
                return; // no maximize on double-click
            if (m.Msg == WM_NCRBUTTONUP && (int)m.WParam == HTCAPTION)
            {
                menu.Show(Cursor.Position);
                return;
            }
            if (m.Msg == WM_NCMOUSEMOVE && !Equals(hot, "status") && statusCut && statusRect.Contains(PointToClient(Cursor.Position)))
            {
                hot = "status";
                tipTimer.Stop();
                tipTimer.Start();
            }
            if (m.Msg == WM_GETOBJECT && Accessibility(ref m))
                return;
            if (m.Msg == WM_DPICHANGED && ForcedDpi == 0)
            {
                OnDpiChanged(ref m);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg != WM_NCHITTEST || (int)m.Result != HTCLIENT)
                return;
            long lp = m.LParam.ToInt64();
            // signed: monitors left of/above the primary
            var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            int b = Px(8),
                corner = Px(18),
                W = ClientSize.Width,
                H = ClientSize.Height;
            if (p.X >= W - corner && p.Y >= H - corner)
            {
                m.Result = (IntPtr)HTBOTTOMRIGHT;
                return;
            }
            if (HitControl(p) != null || opDrag || dragging || selecting || pressed != null)
                return; // HTCLIENT
            bool l = p.X < b,
                r = p.X >= W - b,
                t = p.Y < Px(4),
                bo = p.Y >= H - b;
            if (t && l)
                m.Result = (IntPtr)HTTOPLEFT;
            else if (t && r)
                m.Result = (IntPtr)HTTOPRIGHT;
            else if (bo && l)
                m.Result = (IntPtr)HTBOTTOMLEFT;
            else if (bo && r)
                m.Result = (IntPtr)HTBOTTOMRIGHT;
            else if (l)
                m.Result = (IntPtr)HTLEFT;
            else if (r)
                m.Result = (IntPtr)HTRIGHT;
            else if (t)
                m.Result = (IntPtr)HTTOP;
            else if (bo)
                m.Result = (IntPtr)HTBOTTOM;
            else if (p.Y < HeaderHeight)
                m.Result = (IntPtr)HTCAPTION;
        }

        // ---------------- selection and copy ----------------

        int Compare(Pos a, Pos b)
        {
            int ia = entries.IndexOf(a.E),
                ib = entries.IndexOf(b.E);
            if (ia != ib)
                return ia.CompareTo(ib);
            if (a.Line != b.Line)
                return a.Line.CompareTo(b.Line);
            return a.Char.CompareTo(b.Char);
        }

        void Order(out Pos s0, out Pos s1)
        {
            if (!hasSel)
            {
                s0 = s1 = default;
                return;
            }
            if (Compare(selA, selB) <= 0)
            {
                s0 = selA;
                s1 = selB;
            }
            else
            {
                s0 = selB;
                s1 = selA;
            }
        }

        void ClearSelection()
        {
            hasSel = false;
            selecting = false;
        }

        /// Selected character range of one line, or false when the line is outside the selection.
        bool LineRange(Entry e, int li, Line l, Pos s0, Pos s1, out int from, out int to)
        {
            from = to = 0;
            var here = new Pos
            {
                E = e,
                Line = li,
                Char = 0,
            };
            var end = new Pos
            {
                E = e,
                Line = li,
                Char = l.Text.Length,
            };
            if (Compare(end, s0) < 0 || Compare(here, s1) > 0)
                return false;
            from = (s0.E == e && s0.Line == li) ? Math.Min(s0.Char, l.Text.Length) : 0;
            to = (s1.E == e && s1.Line == li) ? Math.Min(s1.Char, l.Text.Length) : l.Text.Length;
            return to > from || (to == from && !(s1.E == e && s1.Line == li));
        }

        void DrawSelection(Graphics g, Entry e, int li, Line l, Font f, int x, int y, Pos s0, Pos s1)
        {
            if (!LineRange(e, li, l, s0, s1, out int from, out int to))
                return;
            float x0 = x + TextWidth(l.Text.Substring(0, from), f),
                x1 = x + TextWidth(l.Text.Substring(0, to), f);
            if (to == l.Text.Length && !(s1.E == e && s1.Line == li))
                x1 += Px(4); // the selection continues past the line end
            using (var b = new SolidBrush(c.Selection))
                g.FillRectangle(b, x0, y, Math.Max(1, x1 - x0), l.Height - Px(1));
        }

        /// Text position under a point; above or below the visible lines snaps to their first or last character.
        Pos HitText(Point p)
        {
            if (visLines.Count == 0)
                return default;
            var v = visLines[0];
            if (p.Y < v.Y)
                return new Pos
                {
                    E = v.E,
                    Line = v.Line,
                    Char = 0,
                };
            foreach (var vl in visLines)
            {
                v = vl;
                if (p.Y < vl.Y + vl.H)
                    break;
            }
            var line = v.E.Lines[v.Line];
            if (p.Y >= v.Y + v.H)
                return new Pos
                {
                    E = v.E,
                    Line = v.Line,
                    Char = line.Text.Length,
                };
            var f = line.Src ? srcFont : trFont;
            int lo = 0,
                hi = line.Text.Length;
            while (lo < hi) // first character whose middle is right of the point
            {
                int mid = (lo + hi) / 2;
                float mx = v.X + (TextWidth(line.Text.Substring(0, mid), f) + TextWidth(line.Text.Substring(0, mid + 1), f)) / 2f;
                if (p.X > mx)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return new Pos
            {
                E = v.E,
                Line = v.Line,
                Char = lo,
            };
        }

        bool OverText(Point p) =>
            p.Y >= viewTop
            && p.Y < viewBottom
            && p.X < (trackRect.IsEmpty ? ClientSize.Width - Px(10) : trackRect.Left - Px(4))
            && p.X >= Px(8);

        void SelectAll()
        {
            if (entries.Count == 0)
                return;
            foreach (var en in entries)
                if (en.Lines == null)
                    LayoutEntry(en);
            var last = entries[entries.Count - 1];
            selA = new Pos
            {
                E = entries[0],
                Line = 0,
                Char = 0,
            };
            selB = new Pos
            {
                E = last,
                Line = last.Lines.Count - 1,
                Char = last.Lines[last.Lines.Count - 1].Text.Length,
            };
            hasSel = true;
        }

        void SelectEntry(Entry e)
        {
            if (e?.Lines == null || e.Lines.Count == 0)
                return;
            selA = new Pos
            {
                E = e,
                Line = 0,
                Char = 0,
            };
            selB = new Pos
            {
                E = e,
                Line = e.Lines.Count - 1,
                Char = e.Lines[e.Lines.Count - 1].Text.Length,
            };
            hasSel = true;
        }

        internal string SelectedText()
        {
            if (!hasSel)
                return "";
            Order(out var s0, out var s1);
            int i0 = entries.IndexOf(s0.E),
                i1 = entries.IndexOf(s1.E);
            if (i0 < 0 || i1 < 0)
                return "";
            var sb = new StringBuilder();
            for (int i = i0; i <= i1; i++)
            {
                var e = entries[i];
                if (e.Lines == null)
                    continue;
                for (int li = 0; li < e.Lines.Count; li++)
                {
                    var l = e.Lines[li];
                    if (!LineRange(e, li, l, s0, s1, out int from, out int to))
                        continue;
                    sb.Append(l.Text, from, to - from);
                    bool lastLine = e == s1.E && li == s1.Line;
                    if (!lastLine && to == l.Text.Length)
                        sb.Append(l.After);
                }
            }
            return sb.ToString().TrimEnd('\r', '\n');
        }

        void CopySelection()
        {
            string text = SelectedText();
            if (text.Length == 0)
                return;
            try
            {
                Clipboard.SetText(text);
                Flash(T.Copied);
            }
            catch (Exception e)
            {
                Log.Write("copy failed: " + e.Message);
            }
        }
    }
}
