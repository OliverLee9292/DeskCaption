using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Ui;

namespace DeskCaption
{
    /// Pictures of every window with sample content, and the drawing speed: DeskCaption.exe --selftest <file prefix>
    /// [--language ko|en]. Needs no sound, network, model or desktop, so a build server can run it. Refuses to touch a real
    /// installation: DESKCAPTION_HOME has to point to a folder of its own.
    static class SelfTest
    {
        static string prefix;
        static readonly List<string> report = new List<string>();

        /// Else WPF leaves everything black where nobody is signed in. To be called before it starts.
        public static void DrawWithoutDesktop()
        {
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldNotRenderInNonInteractiveWindowStation", false);
        }

        public static int Run(string to, string[] args)
        {
            if (!Installer.RunsInPlace)
                return 2;
            prefix = to;
            try
            {
                Captions();
                foreach (bool dark in new[] { false, true })
                {
                    Theme.ForceDark = dark;
                    Windows(dark ? "dark" : "light");
                }
                Theme.ForceDark = null;
                // "Aquatic", the first contrast theme of Windows 11
                Theme.ForceContrast = new[] { "#202020", "#FFFFFF", "#8EE3F0", "#263B50", "#A6A6A6" }
                    .Select(c => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c))
                    .ToArray();
                Windows("contrast");
                Theme.ForceContrast = null;
                File.WriteAllLines(prefix + "report.txt", report);
                return 0;
            }
            catch (Exception e)
            {
                report.Add("FAILED " + e);
                File.WriteAllLines(prefix + "report.txt", report);
                return 1;
            }
        }

        /// A recognizer that plays a script instead of listening.
        internal sealed class Script : ICaptionSource
        {
            public event Action<CaptionEvent> Event;
            public event Action<SourceState> StateChanged;
            public bool Translate { get; set; }

            public void Start() => StateChanged?.Invoke(SourceState.Listening);

            public void Stop() { }

            public void Dispose() { }

            public void Say(CaptionEvent e) => Event?.Invoke(e);

            public void Be(SourceState s) => StateChanged?.Invoke(s);
        }

        static readonly string[,] Talk =
        {
            {
                "Good morning, everyone, and thank you for joining the call today.",
                "안녕하세요, 오늘 통화에 참석해 주셔서 감사합니다.",
                "en",
            },
            {
                "Before we get to the numbers, I would like to walk you through what changed in the product since our last meeting.",
                "숫자를 보기 전에, 지난 회의 이후 제품에서 달라진 점을 먼저 말씀드리겠습니다.",
                "en",
            },
            { "네, 좋습니다. 화면을 공유해 주시겠어요?", "네, 좋습니다. 화면을 공유해 주시겠어요?", "ko" },
            {
                "The first release went out in September, and about four thousand people have used it every week since then.",
                "첫 버전은 9월에 나왔고, 그 뒤로 매주 약 4천 명이 사용하고 있습니다.",
                "en",
            },
            { "私たちのチームでは、来月から新しい機能の試験を始めます。", "저희 팀에서는 다음 달부터 새 기능의 시험을 시작합니다.", "ja" },
        };

        static Settings Sample() =>
            new Settings
            {
                Mode = AppMode.ThisPc,
                Speech = new ServiceChoice { Provider = "local", Model = "speech-nano" },
                Translation = new ServiceChoice { Provider = "local", Model = "translate-small" },
                Translate = true,
                TargetLanguage = "ko",
                CheckForUpdates = false,
            };

        // ---------------- the caption window ----------------

        static void Captions()
        {
            var s = Sample();
            using (var backend = new Backend(s, App.Version.ToString()))
            {
                var script = new Script();
                using (var f = new CaptionForm(backend, s, null) { SourceForTest = () => script, KeepFrame = true })
                {
                    f.Show();
                    Wait(100);
                    f.SnapTo(prefix + "captions_empty.png");
                    for (int i = 0; i < Talk.GetLength(0); i++)
                    {
                        script.Say(CaptionEvent.Final(i + 1, Talk[i, 0], Talk[i, 2]));
                        script.Say(CaptionEvent.Translation(new[] { i + 1 }, Talk[i, 1], Talk[i, 2] == "ko", i + 1));
                    }
                    script.Say(CaptionEvent.Interim(6, "And if you look at the next page you can see"));
                    Wait(60);
                    foreach (int dpi in new[] { 96, 144, 192 })
                    {
                        f.SizeForTest(dpi, 980, 330);
                        f.SnapTo($"{prefix}captions_{dpi}.png");
                    }
                    f.SizeForTest(96, 0, 0);
                    f.SnapTo(prefix + "captions_smallest.png");
                    f.SizeForTest(96, 620, 330);
                    f.SnapTo(prefix + "captions_narrow.png");
                    f.SizeForTest(96, 980, 330);
                    f.OpacityForTest(45);
                    f.SnapTo(prefix + "captions_glass.png");
                    f.OpacityForTest(90);
                    f.KeyForTest(Keys.Tab);
                    f.KeyForTest(Keys.Tab);
                    f.SnapTo(prefix + "captions_focus.png");
                    f.KeyForTest(Keys.Control | Keys.A);
                    f.SnapTo(prefix + "captions_selected.png");
                    f.KeyForTest(Keys.Escape);
                    script.Say(CaptionEvent.Error(ErrorCodes.ModelMissing));
                    Wait(60);
                    f.SnapTo(prefix + "captions_error.png");
                    report.Add(f.SpeedForTest(script));
                    f.CloseForTest();
                }
            }
        }

        internal static void Wait(int ms)
        {
            var t = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                Thread.Sleep(5);
            } while (t.ElapsedMilliseconds < ms);
        }

        // ---------------- setup and settings ----------------

        static void Windows(string look)
        {
            var s = Sample();
            using (var backend = new Backend(s, App.Version.ToString()))
            {
                foreach (SetupStep step in Enum.GetValues(typeof(SetupStep)))
                {
                    if (step == SetupStep.Download || step == SetupStep.Check)
                        continue; // they start work; Pages below shows them
                    var w = new SetupWindow(backend, new Settings { TargetLanguage = "ko", UiLanguage = s.UiLanguage }, null);
                    w.Go(step);
                    Picture(w, $"{prefix}setup_{step.ToString().ToLowerInvariant()}_{look}.png");
                }
                var d = new SetupWindow(backend, s, null);
                d.SampleDownload();
                Picture(d, $"{prefix}setup_download_{look}.png");

                foreach (var page in new[] { "general", "captions", "sound", "engine", "about" })
                {
                    var w = new SettingsWindow(
                        backend,
                        () => s,
                        x => s = x,
                        new SettingsActions
                        {
                            HideFromCapture = _ => true,
                            ResetWindow = () => { },
                            RunSetup = () => { },
                            ResetAll = () => { },
                        }
                    );
                    w.GoTo(page);
                    Picture(w, $"{prefix}settings_{page}_{look}.png");
                }
            }
        }

        static void Picture(System.Windows.Window w, string file)
        {
            w.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            w.Left = w.Top = -20000;
            w.ShowInTaskbar = w.ShowActivated = false;
            w.Show();
            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var root = (System.Windows.FrameworkElement)w.Content;
            const double scale = 1.5;
            var picture = new RenderTargetBitmap(
                (int)(root.ActualWidth * scale),
                (int)(root.ActualHeight * scale),
                96 * scale,
                96 * scale,
                System.Windows.Media.PixelFormats.Pbgra32
            );
            var back = new System.Windows.Media.DrawingVisual();
            using (var g = back.RenderOpen())
                g.DrawRectangle(w.Background, null, new System.Windows.Rect(0, 0, root.ActualWidth, root.ActualHeight));
            picture.Render(back);
            picture.Render(root);
            if (OneColor(picture))
                throw new InvalidOperationException(Path.GetFileName(file) + " is empty");
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using (var f = File.Create(file))
                png.Save(f);
            report.AddRange(
                Faint(root, ((System.Windows.Media.SolidColorBrush)w.Background).Color)
                    .Select(t => Path.GetFileName(file) + ": hard to read: " + t)
            );
            report.AddRange(Cut(root).Select(t => Path.GetFileName(file) + ": cut off: " + t));
            var heading = Texts(root).OrderByDescending(t => t.FontSize).First().Text;
            if (heading.Any(c => c >= '가' && c <= '힣') == T.IsEnglish)
                report.Add(Path.GetFileName(file) + ": wrong language: " + heading);
            w.Close();
        }

        static bool OneColor(BitmapSource picture)
        {
            var pixels = new int[picture.PixelWidth * picture.PixelHeight];
            picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
            return pixels.All(p => p == pixels[0]);
        }

        /// Text that is hard to read on what is behind it (WCAG 2.2: at least 4.5 to 1).
        static IEnumerable<string> Faint(System.Windows.DependencyObject at, System.Windows.Media.Color behind)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(at, i);
                if (c is System.Windows.UIElement u && (!u.IsVisible || u.Opacity < 1))
                    continue; // disabled controls may be faint
                if (c is System.Windows.Controls.Border p && p.Background is System.Windows.Media.GradientBrush)
                    continue; // the caption preview has its own colours
                var back =
                    c is System.Windows.Controls.Border b && b.Background is System.Windows.Media.SolidColorBrush s && s.Color.A == 255
                        ? s.Color
                        : behind;
                if (
                    c is System.Windows.Controls.TextBlock t
                    && t.Text.Length > 0
                    && t.Foreground is System.Windows.Media.SolidColorBrush f
                    && Contrast(f.Color, back) < 4.5
                )
                    yield return $"{t.Text} ({Contrast(f.Color, back):0.0})";
                foreach (var x in Faint(c, back))
                    yield return x;
            }
        }

        static double Contrast(System.Windows.Media.Color a, System.Windows.Media.Color b)
        {
            double Light(System.Windows.Media.Color c)
            {
                double L(byte v)
                {
                    double x = v / 255.0;
                    return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
                }
                return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
            }
            double x1 = Light(a),
                x2 = Light(b);
            return (Math.Max(x1, x2) + 0.05) / (Math.Min(x1, x2) + 0.05);
        }

        /// Text that does not fit where it is drawn.
        static IEnumerable<string> Cut(System.Windows.DependencyObject at) =>
            Texts(at).Where(t => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(t) != null).Select(t => t.Text);

        static IEnumerable<System.Windows.Controls.TextBlock> Texts(System.Windows.DependencyObject at)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(at, i);
                if (c is System.Windows.Controls.TextBlock t && t.IsVisible && t.Text.Length > 0)
                    yield return t;
                foreach (var x in Texts(c))
                    yield return x;
            }
        }
    }

    sealed partial class CaptionForm
    {
        internal Func<ICaptionSource> SourceForTest;

        internal void SizeForTest(int dpi, int width, int height)
        {
            ForcedDpi = dpi;
            MinimumSize = MinSize();
            Size = width == 0 ? MinimumSize : new Size(Px(width), Px(height));
            Render();
        }

        internal void OpacityForTest(int percent) => SetOpacity(percent, false);

        internal void KeyForTest(Keys k)
        {
            OnKeyDown(new KeyEventArgs(k));
            Render();
        }

        internal void CloseForTest()
        {
            unsaved = 0;
            resetting = true;
            Close();
        }

        internal void WheelForTest(int steps)
        {
            OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, Width / 2, Height / 2, 120 * steps));
            Render();
        }

        internal List<int> OnScreenForTest => visLines.Select(l => l.E.Id).Distinct().ToList();
        internal int LowestForTest => lowest.Id;
        internal string StatusForTest => CurrentStatus().Text;
        internal IEnumerable<string> ButtonsForTest => parts.Where(p => p.Visible).Select(p => p.Id);
        internal string FocusForTest => showFocus ? focused?.Id : null;
        internal bool PausedForTest => !running;

        internal Bitmap FrameForTest()
        {
            Render();
            return lastFrame;
        }

        /// What is on screen, over a light pattern: the hard case for a translucent window.
        internal void SnapTo(string file)
        {
            Render();
            int w = lastFrame.Width,
                h = lastFrame.Height,
                step = Px(12);
            using (var all = new Bitmap(w, h))
            using (var g = Graphics.FromImage(all))
            using (var light = new SolidBrush(Color.FromArgb(250, 250, 250)))
            using (var mid = new SolidBrush(Color.FromArgb(205, 215, 230)))
            {
                for (int y = 0; y < h; y += step)
                for (int x = 0; x < w; x += step)
                    g.FillRectangle((x / step + y / step) % 2 == 0 ? light : mid, x, y, step, step);
                g.DrawImage(lastFrame, new Rectangle(0, 0, w, h));
                all.Save(file, ImageFormat.Png);
            }
        }

        /// Three hours of captions: one resize, then frames as when the live line changes.
        internal string SpeedForTest(SelfTest.Script script)
        {
            const string en =
                "We will base it very, very carefully and we really want to understand it before, but it was our duty to look at it.";
            const string ko =
                "저희는 매우, 매우 신중하게 검토할 것이며, 그 전에 정말로 이해하고 싶었지만, 그것을 살펴볼 의무가 있었습니다.";
            for (int i = 0; i < MaxEntries; i++)
            {
                script.Say(CaptionEvent.Final(1000 + i, en, "en"));
                script.Say(CaptionEvent.Translation(new[] { 1000 + i }, ko, false, 1000 + i));
            }
            SelfTest.Wait(50);
            Size = new Size(MinimumSize.Width + 40, Math.Max(MinimumSize.Height, 500));
            Render();
            var clock = Stopwatch.StartNew();
            Width -= 30;
            Render();
            double resize = clock.Elapsed.TotalMilliseconds;
            while (RelayoutSome()) { }
            int full = GC.CollectionCount(2);
            var frames = new List<double>();
            for (int i = 0; i < 40; i++)
            {
                interim = "and the live line keeps changing " + i;
                Render();
                frames.Add(LastFrameMs);
            }
            frames.Sort();
            interim = "";
            return $"{entries.Count} sentences: resize {resize:0} ms, frame median {frames[20]:0.0} ms, slowest {frames[39]:0.0} ms, full collections {GC.CollectionCount(2) - full}";
        }
    }
}
