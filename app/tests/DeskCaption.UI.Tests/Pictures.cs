using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using DeskCaption.Config;
using DeskCaption.Engine;
using Xunit;

namespace DeskCaption.Tests
{
    /// The caption window sentence by sentence, for the moving picture in the README. scripts\make_pictures.py turns it into one.
    /// Text and translation take as long as in the measurement on a processor (docs\benchmarks.md).
    /// Runs only when DESKCAPTION_PICTURES names a folder.
    public class Pictures
    {
        static readonly string To = Environment.GetEnvironmentVariable("DESKCAPTION_PICTURES") ?? "";
        public static bool Wanted => To.Length > 0;

        // milliseconds from the last word to the text, and from the text to the translation: the medians, 0.7 s and 1.8 s after the last word
        const int UntilText = 720,
            UntilTranslation = 1070;

        // language of the speech, what is said ("|" where the live line grows), translation
        static readonly Dictionary<string, string[][]> Talks = new Dictionary<string, string[][]>
        {
            ["en"] = new[]
            {
                new[]
                {
                    "es",
                    "Buenos días a todos |y gracias por |acompañarnos hoy.",
                    "Good morning, everyone, and thank you for joining us today.",
                },
                new[]
                {
                    "ja",
                    "私たちのチームでは、|来月から新しい機能の|試験を始めます。",
                    "Our team will start testing the new features next month.",
                },
                new[] { "en", "Great. Could you |share your screen |and walk us through it?", "" },
                new[]
                {
                    "ko",
                    "네, 지금 화면을 |공유하겠습니다. |첫 장부터 보시죠.",
                    "Yes, I'll share my screen now. Let's start with the first slide.",
                },
            },
            ["ko"] = new[]
            {
                new[]
                {
                    "en",
                    "Good morning, everyone, |and thank you for |joining the meeting today.",
                    "안녕하세요, 오늘 회의에 참석해 주셔서 감사합니다.",
                },
                new[]
                {
                    "ja",
                    "私たちのチームでは、|来月から新しい機能の|試験を始めます。",
                    "저희 팀은 다음 달부터 새 기능 테스트를 시작합니다.",
                },
                new[] { "ko", "네, 좋습니다. |화면을 공유해 |주시겠어요?", "" },
                new[]
                {
                    "en",
                    "Sure. Let me start |with what changed |since our last meeting.",
                    "네. 지난 회의 이후 달라진 점부터 말씀드리겠습니다.",
                },
            },
        };

        [Theory(Skip = "only for the README", SkipUnless = nameof(Wanted))]
        [InlineData("en")]
        [InlineData("ko")]
        public void Of_a_conversation(string language) =>
            InsideTests.OnWindowThread(() =>
            {
                T.Language = language;
                var folder = Directory.CreateDirectory(Path.Combine(To, language)).FullName;
                var s = new Settings
                {
                    Mode = AppMode.ThisPc,
                    Speech = new ServiceChoice { Provider = "local", Model = "speech-nano" },
                    Translation = new ServiceChoice { Provider = "local", Model = "translate-small" },
                    Translate = true,
                    TargetLanguage = language,
                    CheckForUpdates = false,
                };
                int n = 0;
                using (var backend = new Backend(s, App.Version.ToString()))
                {
                    var script = new SelfTest.Script();
                    using (var f = new CaptionForm(backend, s, null) { SourceForTest = () => script, KeepFrame = true })
                    {
                        void Keep(int ms)
                        {
                            SelfTest.Wait(40);
                            f.FrameForTest().Save(Path.Combine(folder, $"{n++:000}_{ms}.png"), ImageFormat.Png);
                        }
                        f.Show();
                        SelfTest.Wait(100);
                        f.SizeForTest(120, 832, 262);
                        Keep(900);
                        int id = 0;
                        foreach (var line in Talks[language])
                        {
                            id++;
                            var parts = line[1].Split('|');
                            for (int i = 1; i <= parts.Length; i++)
                            {
                                script.Say(CaptionEvent.Interim(id, string.Concat(parts.Take(i)).Trim()));
                                Keep(i < parts.Length ? 650 : UntilText);
                            }
                            script.Say(CaptionEvent.Final(id, string.Concat(parts), line[0]));
                            Keep(line[2].Length > 0 ? UntilTranslation : 1200);
                            if (line[2].Length == 0)
                                continue;
                            script.Say(CaptionEvent.Translation(new[] { id }, line[2], false, id));
                            Keep(id == Talks[language].Length ? 3200 : 1700);
                        }
                        f.CloseForTest();
                    }
                }
            });
    }
}
