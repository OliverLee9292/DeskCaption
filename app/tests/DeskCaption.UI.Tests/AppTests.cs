using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using DeskCaption.Config;
using FlaUI.Core.AutomationElements;
using Shouldly;
using Xunit;
using static DeskCaption.Tests.Sample;

[assembly: AssemblyFixture(typeof(DeskCaption.Tests.OwnFolder))]

namespace DeskCaption.Tests
{
    /// The parts of the app that these tests call directly keep their files here, not in the folder of an installed app.
    public sealed class OwnFolder : IDisposable
    {
        readonly string home = RunningApp.NewHome();

        public OwnFolder()
        {
            Environment.SetEnvironmentVariable("DESKCAPTION_HOME", home);
            Check();
        }

        [MethodImpl(MethodImplOptions.NoInlining)] // else AppPaths is set up before the constructor runs
        void Check()
        {
            if (Platform.AppPaths.Home != home)
                throw new InvalidOperationException("the tests would use the folder of an installed app");
        }

        public void Dispose() => Directory.Delete(home, true);
    }

    // one class per test: classes run side by side, each with its own copy of the app
    static class Sample
    {
        public static readonly string Speech = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "speech_en_ko_en.wav");
        public static string Play => $"--language en --audio-file \"{Speech}\"";

        /// Speech and translation as an OpenAI-compatible service: numbers the sentences, translates by putting "KO: " in front.
        public static FakeService Service(Func<FakeService.Request, FakeService.Reply> first = null)
        {
            int n = 0;
            return new FakeService(r =>
                first?.Invoke(r)
                ?? (
                    r.Path.EndsWith("/audio/transcriptions")
                        ? FakeService.Reply.Json(
                            $"{{\"text\":\"This is spoken sentence number {Interlocked.Increment(ref n)}.\",\"language\":\"english\"}}"
                        )
                    : r.Path.EndsWith("/chat/completions")
                        ? FakeService.Reply.Json(
                            "{\"choices\":[{\"message\":{\"content\":\"KO: 번역한 문장입니다.\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5}}"
                        )
                    : FakeService.Reply.Json("{\"data\":[]}")
                )
            );
        }

        public static string Ready(FakeService service, string home, bool translate = true) =>
            new JavaScriptSerializer().Serialize(
                new Dictionary<string, object>
                {
                    ["mode"] = "this_pc",
                    ["ui_language"] = "en",
                    ["translate"] = translate,
                    ["target_language"] = "ko",
                    ["ask_to_save"] = false,
                    ["check_for_updates"] = false,
                    ["save_folder"] = home,
                    ["speech"] = new Dictionary<string, object>
                    {
                        ["provider"] = "custom",
                        ["base_url"] = service.Url + "/v1",
                        ["model"] = "test-speech",
                    },
                    ["translation"] = new Dictionary<string, object>
                    {
                        ["provider"] = "custom",
                        ["base_url"] = service.Url + "/v1",
                        ["model"] = "test-chat",
                    },
                }
            );
    }

    public class FirstStartTests
    {
        [Fact]
        public void First_start_with_an_own_service_leads_to_captions_and_a_saved_file()
        {
            using (var service = Service())
            {
                string home = RunningApp.NewHome();
                using (
                    var app = new RunningApp(
                        home,
                        "{\"save_folder\":"
                            + new JavaScriptSerializer().Serialize(home)
                            + ",\"ask_to_save\":false,\"target_language\":\"ko\"}",
                        Play
                    )
                )
                {
                    var setup = app.Setup;
                    app.Press(setup, "whereApi");
                    app.Press(setup, "next");
                    app.Choose(setup, "service", "Other (OpenAI compatible)");
                    app.Press(setup, "next"); // no address yet
                    app.WaitUntil(() => app.Get(setup, "problem").Name.Contains("not a valid address"), "the message about the address");
                    app.Type(setup, "serverAddress", service.Url + "/v1");
                    app.Type(setup, "modelName", "test-speech");
                    app.Type(setup, "translationModelName", "test-chat");
                    app.Press(setup, "next");

                    app.WaitUntil(() => app.Has("DeskCaption") && !app.Has("DeskCaption setup"), "the caption window");
                    app.WaitUntil(() => app.Sentences.Count(s => s.StartsWith("This is spoken sentence number")) >= 2, "two captions", 25);
                    app.WaitUntil(() => app.Sentences.Any(s => s.Contains("KO: 번역한 문장입니다.")), "a translation");
                    app.Get(app.Captions, "status").Name.ShouldBe("Listening");
                    app.Press(app.Captions, "save");
                    string file = app.WaitFor(() => Directory.GetFiles(home, "Captions_*.txt").FirstOrDefault(), "the saved file");
                    app.WaitUntil(() => app.Get(app.Captions, "status").Name.StartsWith("Saved: "), "the note about the file");
                    File.ReadAllText(file).ShouldContain("This is spoken sentence number");
                    app.Close().ShouldBe(0);
                    app.Log.ShouldNotContain("spoken sentence"); // the log never holds what was said
                    app.Log.ShouldNotContain("exception");
                    File.ReadAllText(Path.Combine(home, "settings.json")).ShouldContain("\"this_pc\"");
                }
            }
        }
    }

    public class WrongKeyTests
    {
        [Fact]
        public void A_wrong_key_is_named_and_the_page_stays()
        {
            using (
                var service = Service(r =>
                    FakeService.Reply.Json("{\"error\":{\"message\":\"Incorrect API key provided\",\"code\":\"invalid_api_key\"}}", 401)
                )
            )
            using (var app = new RunningApp(RunningApp.NewHome()))
            {
                var setup = app.Setup;
                app.Press(setup, "whereApi");
                app.Press(setup, "next");
                app.Press(setup, "next");
                app.WaitUntil(() => app.Get(setup, "problem").Name == "Enter your key", "the message about the missing key");
                app.Choose(setup, "service", "Other (OpenAI compatible)");
                app.Type(setup, "serverAddress", service.Url + "/v1");
                app.Press(setup, "showKey");
                app.Type(setup, "apiKeyShown", "sk-wrong-0123456789abcdef");
                app.Press(setup, "next");
                app.WaitUntil(() => app.Get(setup, "problem").Name.Contains("did not accept this API key"), "the message about the key");
                // nobody types it twice
                app.Get(setup, "apiKeyShown").Patterns.Value.Pattern.Value.Value.ShouldBe("sk-wrong-0123456789abcdef");
                app.Log.ShouldNotContain("sk-wrong");
            }
        }
    }

    public class LeavingAPageTests
    {
        [Fact]
        public void What_was_entered_stays_and_a_check_that_was_left_does_not_finish_setup()
        {
            var answer = new ManualResetEventSlim();
            using (
                var service = Service(r =>
                {
                    if (r.Path.EndsWith("/audio/transcriptions"))
                        answer.Wait(20_000);
                    return null;
                })
            )
            using (var app = new RunningApp(RunningApp.NewHome()))
            {
                var setup = app.Setup;
                void Entered(string window)
                {
                    app.Get(setup, "serverAddress").Patterns.Value.Pattern.Value.Value.ShouldBe(service.Url + "/v1", window);
                    app.Get(setup, "modelName").Patterns.Value.Pattern.Value.Value.ShouldBe("test-speech", window);
                    app.Get(setup, "translationModelName").Patterns.Value.Pattern.Value.Value.ShouldBe("test-chat", window);
                }
                app.Press(setup, "whereApi");
                app.Press(setup, "next");
                app.Choose(setup, "service", "Other (OpenAI compatible)");
                app.Type(setup, "serverAddress", service.Url + "/v1");
                app.Type(setup, "modelName", "test-speech");
                app.Type(setup, "translationModelName", "test-chat");
                app.Press(setup, "back");
                app.Press(setup, "next");
                Entered("after Back");
                app.Choose(setup, "appLanguage", "한국어");
                setup = app.Window("모두의 자막 설정");
                Entered("in another language");

                app.Press(setup, "next");
                app.WaitUntil(() => !app.Get(setup, "modelName").IsEnabled, "a page that cannot be changed during the check");
                app.WaitUntil(() => service.Requests.Any(r => r.Path.EndsWith("/audio/transcriptions")), "the check");
                app.Press(setup, "back");
                app.Get(setup, "whereLocal");
                answer.Set(); // the answer comes now
                Thread.Sleep(2000);
                app.Get(setup, "whereLocal");
                app.Has("모두의 자막").ShouldBeFalse(); // no captions: the user went back
                app.Log.ShouldNotContain("exception");
            }
        }

        [Fact]
        public void A_second_start_brings_setup_forward()
        {
            string home = RunningApp.NewHome();
            using (var app = new RunningApp(home))
            {
                app.Get(app.Setup, "next");
                var window = app.Setup.Patterns.Window.Pattern;
                window.SetWindowVisualState(FlaUI.Core.Definitions.WindowVisualState.Minimized);
                app.WaitUntil(
                    () => window.WindowVisualState.Value == FlaUI.Core.Definitions.WindowVisualState.Minimized,
                    "the minimized window"
                );
                using (var second = RunningApp.Start(home, "--language en"))
                {
                    second.WaitForExit(12000).ShouldBeTrue();
                    second.ExitCode.ShouldBe(0);
                }
                app.WaitUntil(
                    () => window.WindowVisualState.Value == FlaUI.Core.Definitions.WindowVisualState.Normal,
                    "the window in front"
                );
            }
        }
    }

    public class SetupAccessibilityTests
    {
        [Fact]
        public void Every_setup_page_is_accessible()
        {
            using (var app = new RunningApp(RunningApp.NewHome()))
            {
                var setup = app.Setup;
                app.ShouldBeAccessible(setup, 9);
                // who may use the program for free is said before anything else happens, and the license can be read there
                app.Get(setup, "licenseNotice").Name.ShouldContain("Use for a business needs a commercial license");
                app.Press(setup, "readLicense");
                var license = app.Window("Licenses");
                app.Get(license, "licenseText").Patterns.Value.Pattern.Value.Value.ShouldContain("PolyForm Noncommercial License 1.0.0");
                license.Close();
                app.Press(setup, "whereLocal");
                app.Press(setup, "next");
                app.Get(setup, "modelsRecommended");
                app.ShouldBeAccessible(setup, 12);
                app.Press(setup, "back");
                app.Press(setup, "whereApi");
                app.Press(setup, "next");
                app.Get(setup, "apiKey");
                app.ShouldBeAccessible(setup, 10);
                app.Press(setup, "back");
                app.Press(setup, "whereTeam");
                app.Get(setup, "inviteCode");
                app.ShouldBeAccessible(setup, 6);
            }
        }
    }

    public class CaptionWindowTests
    {
        [Fact]
        public void The_caption_window_can_be_used_without_seeing_it()
        {
            using (var service = Service())
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home), Play))
                {
                    var w = app.Captions;
                    app.WaitUntil(() => app.Sentences.Count >= 2, "two captions", 25);
                    app.ShouldBeAccessible(w, 11);

                    var translate = app.Get(w, "translate");
                    translate.Patterns.Toggle.Pattern.ToggleState.Value.ShouldBe(FlaUI.Core.Definitions.ToggleState.On);
                    translate.Patterns.Toggle.Pattern.Toggle();
                    app.WaitUntil(() => app.Sentences.All(s => !s.Contains("KO:")), "captions without translation");

                    var opacity = app.Get(w, "opacity").Patterns.RangeValue.Pattern;
                    opacity.SetValue(55);
                    app.WaitUntil(() => app.Get(w, "opacity").Patterns.RangeValue.Pattern.Value.Value == 55, "the new opacity");

                    app.Press(w, "run");
                    app.WaitUntil(() => app.Get(w, "status").Name == "Paused", "the pause");
                    int sent = service.Requests.Count;
                    Thread.Sleep(1500);
                    service.Requests.Count.ShouldBeLessThanOrEqualTo(sent + 1); // nothing is sent while paused
                    app.Press(w, "run");
                    app.WaitUntil(() => app.Get(w, "status").Name == "Listening", "captions again");

                    app.Press(w, "close");
                    app.Process.WaitForExit(15000).ShouldBeTrue();
                    File.ReadAllText(Path.Combine(home, "settings.json")).ShouldContain("\"opacity\": 55");
                }
            }
        }
    }

    public class SettingsTests
    {
        [Fact]
        public void Every_settings_page_is_accessible_and_changes_apply_at_once()
        {
            using (var service = Service())
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home), Play))
                {
                    app.Press(app.Captions, "settings");
                    var w = app.Settings;
                    foreach (
                        var (page, mark) in new[]
                        {
                            ("general", "uiLanguage"),
                            ("captions", "textSize"),
                            ("sound", "soundDevice"),
                            ("engine", "apply"),
                            ("about", "whatLeaves"),
                        }
                    )
                    {
                        app.Press(w, "page_" + page);
                        app.Get(w, mark);
                        app.ShouldBeAccessible(w, 9);
                    }
                    app.Get(w, "licenseNotice").Name.ShouldContain("Use for a business needs a commercial license");
                    app.Get(w, "whatLeaves").Name.ShouldStartWith("No sound and no captions."); // the service is on this PC
                    app.Press(w, "page_captions");
                    app.Get(w, "textSize").Patterns.RangeValue.Pattern.SetValue(24);
                    app.WaitUntil(
                        () => File.ReadAllText(Path.Combine(home, "settings.json")).Contains("\"font_size\": 24"),
                        "the saved size"
                    );
                    app.IsHiddenFromCapture.ShouldBeFalse();
                    app.Press(w, "page_general");
                    app.Press(w, "hideFromCapture");
                    app.WaitUntil(
                        () => app.IsHiddenFromCapture || app.Get(w, "hideFailed").Name.Length > 0,
                        "a hidden window or a warning"
                    );
                    app.WaitUntil(
                        () =>
                            File.ReadAllText(Path.Combine(home, "settings.json"))
                                .Contains("\"hide_from_capture\": " + (app.IsHiddenFromCapture ? "true" : "false")),
                        "the saved choice"
                    );
                    app.Choose(w, "uiLanguage", "한국어");
                    app.WaitUntil(() => app.Has("설정") && app.Has("모두의 자막"), "the Korean windows");
                }
            }
        }
    }

    public class EngineSettingsTests
    {
        static string With(string settings, string more) => settings.Substring(0, settings.Length - 1) + "," + more + "}";

        [Fact]
        public void A_key_stays_with_its_server_and_a_device_that_is_gone_is_shown_as_such()
        {
            using (var service = Service())
            {
                string home = RunningApp.NewHome();
                using (
                    var app = new RunningApp(
                        home,
                        With(Ready(service, home, translate: false), "\"sound_device\":\"{0.0.0.00000000}.{gone}\""),
                        Play
                    )
                )
                {
                    app.Press(app.Captions, "settings");
                    var w = app.Settings;
                    app.Press(w, "page_sound");
                    app.Get(w, "soundDevice").AsComboBox().SelectedItem.Name.ShouldBe("The device you chose, not found");

                    app.Press(w, "page_engine");
                    string Key() => app.Get(w, "apiKeyShown").Patterns.Value.Pattern.Value.Value;
                    app.Press(w, "showKey");
                    app.Type(w, "apiKeyShown", "sk-for-this-server");
                    app.Press(w, "apply");
                    app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Applied"), "the note that it was applied");
                    app.Get(app.Captions, "translate")
                        // a new key does not switch translation on
                        .Patterns.Toggle.Pattern.ToggleState.Value.ShouldBe(FlaUI.Core.Definitions.ToggleState.Off);

                    app.Press(w, "showKey");
                    Key().ShouldBe("sk-for-this-server");
                    app.Type(w, "speechAddress", "http://127.0.0.1:9/v1");
                    app.Press(w, "showKey");
                    Key().ShouldBe("");
                    app.Type(w, "speechAddress", service.Url + "/v1");
                    app.Press(w, "showKey");
                    Key().ShouldBe("sk-for-this-server");
                }
            }
        }
    }

    public class KeyOfAnotherAddressTests
    {
        [Fact]
        public void A_key_typed_for_an_address_that_was_given_up_is_neither_sent_nor_saved()
        {
            var keys = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using (
                var a = Service(r =>
                {
                    r.Headers.TryGetValue("Authorization", out var k);
                    keys.Enqueue(k);
                    return null;
                })
            )
            using (var b = Service())
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(a, home), Play))
                {
                    app.Press(app.Captions, "settings");
                    var w = app.Settings;
                    app.Press(w, "page_engine");
                    app.Press(w, "showKey");
                    app.Type(w, "apiKeyShown", "sk-key-of-a");
                    app.Press(w, "apply");
                    app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Applied"), "the note that it was applied");

                    List<AutomationElement> All(string id) => w.FindAllDescendants(c => c.ByAutomationId(id)).ToList();
                    app.Type(w, "translationAddress", b.Url + "/v1");
                    app.WaitUntil(() => All("showKey").Count == 2, "a key for the other server");
                    All("showKey")[1].Patterns.Toggle.Pattern.Toggle();
                    app.WaitFor(() => All("apiKeyShown").LastOrDefault(), "the key").Patterns.Value.Pattern.SetValue("sk-key-of-b");
                    app.Type(w, "translationAddress", a.Url + "/v1"); // no, the first one after all
                    app.WaitUntil(() => All("showKey").Count == 1, "one key for both");
                    app.Get(w, "apply").IsEnabled.ShouldBeFalse(); // nothing is different

                    while (keys.TryDequeue(out _)) { }
                    app.Type(w, "translationModelName", "other-chat");
                    app.Press(w, "apply");
                    app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Applied"), "the second note");
                    keys.Distinct().ShouldBe(new[] { "Bearer sk-key-of-a" });
                    app.Press(w, "showKey");
                    app.Get(w, "apiKeyShown").Patterns.Value.Pattern.Value.Value.ShouldBe("sk-key-of-a");
                }
            }
        }
    }

    public class ChangeOfMindTests
    {
        [Theory]
        [InlineData("another page", true)]
        [InlineData("close", true)]
        [InlineData("another page", false)]
        public void A_change_that_is_being_checked_waits_for_the_answer(string how, bool discard)
        {
            using (var go = new ManualResetEventSlim())
            using (
                var service = Service(r =>
                {
                    if (r.Path.EndsWith("/audio/transcriptions") && r.Text.Contains("other-speech"))
                        go.Wait(20_000);
                    return null;
                })
            )
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home, translate: false), Play))
                {
                    string Saved() => File.ReadAllText(Path.Combine(home, "settings.json"));
                    app.Press(app.Captions, "settings");
                    var w = app.Settings;
                    app.Press(w, "page_engine");
                    app.Type(w, "speechModelName", "other-speech");
                    app.Press(w, "apply");
                    app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Checking"), "the check");
                    new Thread(() =>
                    {
                        try
                        {
                            if (how == "close")
                                w.Close();
                            else
                                app.Press(w, "page_general");
                        }
                        catch (Exception x)
                            when (x is System.Runtime.InteropServices.COMException || x is TimeoutException || x is ShouldAssertException)
                        { }
                    })
                    {
                        IsBackground = true,
                    }.Start();
                    app.WaitForQuestion("not applied yet");
                    go.Set();
                    Thread.Sleep(1500); // the check ends while the question is open
                    Saved().ShouldNotContain("other-speech");
                    app.Answer("not applied yet", discard ? 1 : 2);
                    if (discard)
                    {
                        if (how == "close")
                            app.WaitUntil(() => !app.Has("Settings"), "the end of the settings");
                        else
                            app.Get(w, "uiLanguage");
                        Thread.Sleep(1000);
                        Saved().ShouldNotContain("other-speech");
                    }
                    else
                    {
                        app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Applied"), "the note that it was applied");
                        Saved().ShouldContain("other-speech");
                    }
                }
            }
        }
    }

    public class SetupAgainTests
    {
        [Fact]
        public void Captions_go_on_after_setup_with_the_same_entries()
        {
            bool broken = false;
            using (
                var service = Service(r =>
                    broken && r.Path.EndsWith("/audio/transcriptions")
                        ? FakeService.Reply.Json(
                            "{\"error\":{\"message\":\"Incorrect API key provided\",\"code\":\"invalid_api_key\"}}",
                            401
                        )
                        : null
                )
            )
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home, translate: false), Play))
                {
                    app.Press(app.Captions, "settings");
                    var w = app.Settings;
                    app.Press(w, "page_engine");
                    app.Press(w, "showKey");
                    app.Type(w, "apiKeyShown", "sk-key");
                    app.Press(w, "apply");
                    app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Applied"), "the note that it was applied");
                    broken = true;
                    app.WaitUntil(
                        () => app.Get(app.Captions, "status").Name.StartsWith("The service did not accept this API key"),
                        "the cause",
                        30
                    );
                    broken = false; // repaired at the service, nothing to change here
                    app.PressWithoutWaiting(w, "runSetup");
                    var setup = app.Setup;
                    app.Press(setup, "next");
                    app.Get(setup, "serverAddress");
                    app.Press(setup, "next");
                    app.WaitUntil(() => !app.Has("DeskCaption setup"), "the end of setup", 25);
                    app.WaitUntil(() => app.Get(app.Captions, "status").Name == "Listening", "captions again", 25);
                    int n = app.Sentences.Count;
                    app.WaitUntil(() => app.Sentences.Count > n, "a new caption", 25);
                }
            }
        }
    }

    public class PredecessorTests
    {
        [Fact]
        public void The_first_start_takes_over_what_LAN_Caption_1_had_and_removes_it()
        {
            string home = RunningApp.NewHome(),
                old = Path.Combine(home, "LanCaption");
            Directory.CreateDirectory(old);
            File.WriteAllLines(Path.Combine(old, "settings.txt"), new[] { "v=3", "font=17", "tr=0", "op=75", "bounds=0,0,0,0" });
            foreach (var f in new[] { "LanCaption.exe", "LanCaption.exe.old", "app.log" })
                File.WriteAllText(Path.Combine(old, f), "1.x");
            File.WriteAllText(Path.Combine(old, "my notes.txt"), "not the app's");
            using (var app = new RunningApp(home))
            {
                app.Get(app.Setup, "whereLocal");
                app.WaitUntil(() => Directory.GetFiles(old).Length == 1, "the end of the old files");
                app.WaitUntil(() => app.Log.Contains("1.x taken over"), "the note in the log");
                File.Exists(Path.Combine(old, "my notes.txt")).ShouldBeTrue();
                var s = Settings.Load(Path.Combine(home, "settings.json"));
                (s.FontSize, s.Opacity, s.Translate).ShouldBe((17f, 75, false));
            }
        }
    }

    public class UninstallTests
    {
        [Fact]
        public void The_model_program_of_an_earlier_version_is_removed_too()
        {
            string home = RunningApp.NewHome(),
                program = Path.Combine(home, "engines", "llama-x64-0123abcd"),
                model = Path.Combine(home, "models", "speech-nano");
            Directory.CreateDirectory(program);
            Directory.CreateDirectory(model);
            File.WriteAllText(Path.Combine(program, "llama-server.exe"), "not a program");
            File.WriteAllText(Path.Combine(program, "installed.txt"), "llama-server.exe");
            File.WriteAllText(Path.Combine(home, "my notes.txt"), "not the app's");
            using (var p = RunningApp.Start(home, "/uninstall /S"))
            {
                p.WaitForExit(30000).ShouldBeTrue();
                p.ExitCode.ShouldBe(0);
            }
            Directory
                .GetFileSystemEntries(home, "*", SearchOption.AllDirectories)
                .Select(Path.GetFileName)
                .ShouldNotContain("llama-x64-0123abcd");
            File.Exists(Path.Combine(home, "my notes.txt")).ShouldBeTrue();
            Directory.Delete(home, true);
        }
    }

    public class BrokenServiceTests
    {
        [Fact]
        public void A_broken_service_is_explained_with_one_action()
        {
            bool broken = false;
            using (
                var service = Service(r =>
                    broken && r.Path.EndsWith("/audio/transcriptions")
                        ? FakeService.Reply.Json("{\"error\":{\"message\":\"no such model\",\"code\":\"model_not_found\"}}", 404)
                        : null
                )
            )
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home, translate: false), Play))
                {
                    app.WaitUntil(() => app.Sentences.Count >= 1, "a caption", 25);
                    broken = true;
                    app.WaitUntil(() => app.Get(app.Captions, "status").Name == "The service does not have this model", "the cause", 25);
                    app.Press(app.Captions, "action");
                    app.Get(app.Settings, "speechModelName"); // the page where it can be fixed
                    broken = false;
                    app.Press(app.Settings, "apply"); // nothing changed here: the service works again
                    app.WaitUntil(() => app.Get(app.Captions, "status").Name == "Listening", "recovery without a restart", 25);
                }
            }
        }
    }

    public class SecondStartTests
    {
        [Fact]
        public void A_second_start_shows_the_first_window()
        {
            using (var service = Service())
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home), Play))
                {
                    app.Get(app.Captions, "status");
                    using (var second = RunningApp.Start(home, Play))
                    {
                        second.WaitForExit(12000).ShouldBeTrue();
                        second.ExitCode.ShouldBe(0);
                    }
                    app.Process.HasExited.ShouldBeFalse();
                }
            }
        }
    }

    public class InviteTests
    {
        [Fact]
        public void An_invite_file_is_proposed_not_used_silently()
        {
            string home = RunningApp.NewHome();
            var team = new TeamServer
            {
                Host = "127.0.0.1",
                Port = 9,
                Token = "0123456789abcdef0123456789abcdef",
                CertSha256 = new string('A', 64),
                Name = "Test team",
            };
            File.WriteAllText(Path.Combine(home, "pending.invite"), "Your code:\r\n" + InviteCode.Encode(team));
            using (var app = new RunningApp(home))
            {
                var setup = app.Setup;
                app.Get(setup, "teamServer").Name.ShouldContain("Test team (127.0.0.1)");
                app.Press(setup, "next");
                app.WaitUntil(() => app.Get(setup, "problem", 1).Name.Contains("does not answer"), "the message that nobody answers", 30);
                app.Press(setup, "teamAnyway"); // set up at home, used at work
                app.WaitUntil(() => app.Has("DeskCaption") && !app.Has("DeskCaption setup"), "the caption window");
                File.Exists(Path.Combine(home, "pending.invite")).ShouldBeFalse();
                app.Close().ShouldBe(0);
            }
        }
    }

    public class PictureTests
    {
        [Fact]
        public void Pictures_of_all_windows_have_readable_uncut_text()
        {
            string home = RunningApp.NewHome();
            try
            {
                foreach (string language in new[] { "ko", "en" })
                    using (var p = RunningApp.Start(home, $"--selftest \"{home}\\{language}_\" --language {language}"))
                    {
                        p.WaitForExit(60000).ShouldBeTrue();
                        p.ExitCode.ShouldBe(0);
                        File.ReadAllLines(Path.Combine(home, language + "_report.txt"))
                            .Where(l =>
                                l.Contains("cut off") || l.Contains("hard to read") || l.Contains("wrong language") || l.Contains("FAILED")
                            )
                            .ShouldBeEmpty();
                    }
            }
            finally
            {
                Directory.Delete(home, true);
            }
        }
    }

    /// The whole way on this PC with the real models. They are too large for a build server, so it runs where DESKCAPTION_TEST_STORE
    /// names a folder that has them (see CONTRIBUTING.md).
    public class LocalModelTests
    {
        [Fact]
        public void Models_that_are_already_here_are_tested_and_make_captions()
        {
            string store = Environment.GetEnvironmentVariable("DESKCAPTION_TEST_STORE");
            Assert.SkipWhen(string.IsNullOrEmpty(store), "DESKCAPTION_TEST_STORE is not set");
            string home = RunningApp.NewHome();
            // the programs belong to the app, only the models can be elsewhere
            RunningApp.CopyFolder(Path.Combine(store, "engines"), Path.Combine(home, "engines"));
            string settings = new JavaScriptSerializer().Serialize(
                new Dictionary<string, object>
                {
                    ["model_home"] = store,
                    ["target_language"] = "ko",
                    ["save_folder"] = home,
                    ["ask_to_save"] = false,
                    ["check_for_updates"] = false,
                }
            );
            using (var app = new RunningApp(home, settings, Play))
            {
                var setup = app.Setup;
                app.Press(setup, "whereLocal");
                app.Press(setup, "next");
                app.WaitUntil(
                    () => app.Get(setup, "downloadSize").Name == "Everything needed is already here",
                    "the note that nothing has to be downloaded"
                );
                app.Press(setup, "next");
                app.Get(setup, "checkStatus", 60);
                app.Get(setup, "translationResult", 150);
                app.ShouldBeAccessible(setup, 6);
                app.Get(setup, "speechResult").Name.ShouldContain("s");
                app.Press(setup, "next", 30);

                app.WaitUntil(() => app.Has("DeskCaption") && !app.Has("DeskCaption setup"), "the caption window");
                app.WaitUntil(() => app.Sentences.Count >= 3, "three captions", 90);
                app.WaitUntil(() => app.Sentences.Count(s => s.Any(c => c >= '가' && c <= '힣')) >= 2, "Korean translations", 60);
                TestContext.Current.TestOutputHelper.WriteLine(string.Join("\n", app.Sentences));
                app.Close().ShouldBe(0);
                TestContext.Current.TestOutputHelper.WriteLine(app.Log);
            }
            System
                .Diagnostics.Process.GetProcessesByName("llama-server")
                .Where(p =>
                {
                    try
                    {
                        return p.MainModule.FileName.StartsWith(Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                })
                .ShouldBeEmpty("a model program was left behind");
        }
    }

    /// Changes with models of this PC while captions run. Need the models, like the test above.
    public class LocalModelChangeTests
    {
        /// The small speech model in a folder of its own, and settings that make captions with it.
        static string Prepare(string home, string models)
        {
            string store = Environment.GetEnvironmentVariable("DESKCAPTION_TEST_STORE");
            Assert.SkipWhen(string.IsNullOrEmpty(store), "DESKCAPTION_TEST_STORE is not set");
            RunningApp.CopyFolder(Path.Combine(store, "engines"), Path.Combine(home, "engines"));
            RunningApp.CopyFolder(Path.Combine(store, "models", "speech-nano"), Path.Combine(models, "models", "speech-nano"));
            return new JavaScriptSerializer().Serialize(
                new Dictionary<string, object>
                {
                    ["mode"] = "this_pc",
                    ["ui_language"] = "en",
                    ["target_language"] = "ko",
                    ["ask_to_save"] = false,
                    ["check_for_updates"] = false,
                    ["save_folder"] = home,
                    ["model_home"] = models,
                    ["speech"] = new Dictionary<string, object> { ["provider"] = "local", ["model"] = "speech-nano" },
                    ["translation"] = new Dictionary<string, object> { ["provider"] = "none" },
                }
            );
        }

        [Fact]
        public void Models_move_to_another_folder_while_captions_run()
        {
            string home = RunningApp.NewHome(),
                before = Path.Combine(home, "before"),
                after = Path.Combine(home, "새 폴더");
            Directory.CreateDirectory(after);
            using (var app = new RunningApp(home, Prepare(home, before), Play))
            {
                app.WaitUntil(() => app.Sentences.Count >= 1, "a caption", 60);
                app.Press(app.Captions, "settings");
                var w = app.Settings;
                app.Press(w, "page_engine");
                app.PressWithoutWaiting(w, "changeModelFolder");
                app.ChooseFolder(after);
                app.Answer("새 폴더\\DeskCaption", 1); // move them?
                app.WaitUntil(() => app.Get(w, "engineStatus").Name.Contains("Applied"), "the end of the move", 60);
                string now = Path.Combine(after, "DeskCaption");
                app.Get(w, "modelFolder").Name.ShouldBe(now);
                Directory.GetFiles(Path.Combine(now, "models", "speech-nano"), "*.gguf").Length.ShouldBe(2);
                Directory.Exists(Path.Combine(before, "models")).ShouldBeFalse();
                int n = app.Sentences.Count;
                app.WaitUntil(() => app.Sentences.Count > n, "captions from the new place", 60);
                app.Close().ShouldBe(0);
            }
        }

        [Fact]
        public void A_move_that_fails_is_told_in_the_caption_window_when_the_settings_are_closed()
        {
            string home = RunningApp.NewHome(),
                before = Path.Combine(home, "before"),
                after = Path.Combine(home, "after");
            Directory.CreateDirectory(after);
            using (var app = new RunningApp(home, Prepare(home, before), Play))
            {
                app.WaitUntil(() => app.Sentences.Count >= 1, "a caption", 60);
                app.Press(app.Captions, "settings");
                app.Press(app.Settings, "page_engine");
                using (
                    File.Open(
                        Directory.GetFiles(Path.Combine(before, "models"), "*.gguf", SearchOption.AllDirectories).Last(),
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite
                    )
                ) // another program reads it
                {
                    app.PressWithoutWaiting(app.Settings, "changeModelFolder");
                    app.ChooseFolder(after);
                    app.Answer("after\\DeskCaption", 1);
                    app.Settings.Close();
                    app.WaitUntil(
                        () =>
                            app.Get(app.Captions, "status").Name is string said
                            && said.Length > 0
                            && app.Log.Contains("models not moved: " + said),
                        "the reason",
                        30
                    ); // Windows' own words
                }
                int n = app.Sentences.Count;
                app.WaitUntil(() => app.Sentences.Count > n, "captions from the old place", 60);
            }
        }

        [Fact]
        public void Files_from_another_PC_are_copied_while_the_page_is_locked()
        {
            string store = Environment.GetEnvironmentVariable("DESKCAPTION_TEST_STORE");
            Assert.SkipWhen(string.IsNullOrEmpty(store), "DESKCAPTION_TEST_STORE is not set");
            string home = RunningApp.NewHome();
            RunningApp.CopyFolder(Path.Combine(store, "engines"), Path.Combine(home, "engines"));
            var files = Directory
                .GetFiles(Path.Combine(store, "models", "speech-nano"), "*.gguf")
                .Concat(Directory.GetFiles(Path.Combine(store, "models", "translate-small"), "*.gguf"))
                .ToList();
            using (var app = new RunningApp(home))
            {
                Window Copying()
                {
                    var w = app.Setup;
                    app.Press(w, "whereLocal");
                    app.Press(w, "next");
                    app.PressWithoutWaiting(w, "useMyFiles");
                    app.ChooseFiles(files);
                    app.WaitUntil(() => app.Get(w, "problem").Name == "Checking and copying the files", "the note");
                    return w;
                }
                string[] Arrived(string kind) => Directory.GetFiles(Path.Combine(home, "models"), kind, SearchOption.AllDirectories);
                var given = Copying();
                IntPtr window = given.Properties.NativeWindowHandle.Value;
                string last = Path.Combine(home, "models", "translate-small", Path.GetFileName(files.Last()) + ".copy");
                SpinWait.SpinUntil(() => File.Exists(last), 60000).ShouldBeTrue();
                RunningApp.TellToClose(window); // no, not now; at once, because a fast PC copies a gigabyte in half a second
                app.Process.WaitForExit(15000).ShouldBeTrue();
                Arrived("*.copy").ShouldBeEmpty();
                Arrived("*").Length.ShouldBe(files.Count - 1);

                app.StartAgain();
                var setup = Copying();
                app.Get(setup, "next").IsEnabled.ShouldBeFalse();
                app.Get(setup, "translateToo").IsEnabled.ShouldBeFalse();
                app.WaitUntil(() => app.Get(setup, "downloadSize").Name == "Everything needed is already here", "all files", 120);
                app.Get(setup, "next").IsEnabled.ShouldBeTrue();
                Arrived("*").Length.ShouldBe(files.Count);
                app.PressWithoutWaiting(setup, "useMyFiles"); // once more, to be sure
                app.ChooseFiles(files);
                Thread.Sleep(1000);
                app.WaitUntil(() => app.Get(setup, "next").IsEnabled, "the end of it");
                (setup.FindFirstDescendant("problem")?.Name ?? "").ShouldBe(""); // it is there only when it says something
            }
        }

        [Fact]
        public void A_damaged_program_is_downloaded_again_and_the_model_stays()
        {
            Assert.SkipWhen(Environment.GetEnvironmentVariable("DESKCAPTION_TEST_DOWNLOAD") != "1", "DESKCAPTION_TEST_DOWNLOAD is not 1");
            string home = RunningApp.NewHome(),
                settings = Prepare(home, home);
            string program = Directory.GetFiles(Path.Combine(home, "engines"), "llama-server.exe", SearchOption.AllDirectories).Single();
            File.WriteAllBytes(program, new byte[new FileInfo(program).Length]); // as after a power failure
            var model = Directory
                .GetFiles(Path.Combine(home, "models"), "*.gguf", SearchOption.AllDirectories)
                .ToDictionary(f => f, File.GetLastWriteTimeUtc);
            using (var app = new RunningApp(home, settings, Play))
            {
                app.WaitUntil(
                    () => app.Get(app.Captions, "status").Name.StartsWith("Program files of the model are missing or damaged"),
                    "the cause",
                    60
                );
                app.Press(app.Captions, "action");
                app.WaitUntil(() => app.Sentences.Count >= 1, "a caption", 240);
                model.Keys.ShouldAllBe(f => File.GetLastWriteTimeUtc(f) == model[f]);
                app.Close().ShouldBe(0);
            }
        }
    }

    /// What an invite in the program file changes. Works on the settings alone, in the folder of this test program.
    public class ProgramInviteTests
    {
        static TeamServer Server(string host, string token = "0123456789abcdef0123456789abcdef") =>
            new TeamServer
            {
                Host = host,
                Port = 18443,
                Token = token,
                CertSha256 = new string('A', 64),
                Name = host,
            };

        [Fact]
        public void A_team_copy_connects_a_new_user_and_later_a_changed_token()
        {
            var s = new Settings();
            App.TakeInvite(s, Server("a.test")).ShouldBeNull();
            (s.Mode, s.Team.Host).ShouldBe((AppMode.Team, "a.test"));
            App.TakeInvite(s, Server("a.test", "ffffffffffffffffffffffffffffffff")).ShouldBeNull(); // the next version of the team's copy
            s.Team.Token.ShouldBe("ffffffffffffffffffffffffffffffff");
            App.TakeInvite(s, Server("a.test")).ShouldBeNull(); // somebody starts the older copy once more
            s.Team.Token.ShouldBe("ffffffffffffffffffffffffffffffff");
        }

        [Fact]
        public void After_everything_was_reset_the_team_is_proposed_again()
        {
            var s = new Settings();
            App.TakeInvite(s, Server("a.test"));
            var reset = new Settings { InvitesUsed = s.InvitesUsed };
            App.TakeInvite(reset, Server("a.test")).Host.ShouldBe("a.test");
            reset.Mode.ShouldBe(AppMode.NotSetUp); // proposed, not applied
            reset.SetupStep = "download"; // models for this PC are on their way: the user has decided
            App.TakeInvite(reset, Server("a.test")).ShouldBeNull();
        }

        [Fact]
        public void A_team_copy_does_not_undo_what_the_user_chose()
        {
            var own = new Settings { Mode = AppMode.ThisPc };
            App.TakeInvite(own, Server("a.test")).Host.ShouldBe("a.test"); // proposed, not applied
            own.Mode.ShouldBe(AppMode.ThisPc);
            App.TakeInvite(own, Server("a.test")).ShouldBeNull(); // asked once

            var personal = new Settings { Mode = AppMode.Team, Team = Server("a.test", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee") };
            App.TakeInvite(personal, Server("a.test")).ShouldBeNull(); // the same server: the personal code stays
            personal.Team.Token.ShouldBe("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee");
            App.TakeInvite(personal, Server("b.test")).Host.ShouldBe("b.test");
            personal.Team.Host.ShouldBe("a.test");
        }

        [Fact]
        public void The_connection_in_use_is_not_proposed_again()
        {
            var s = new Settings { Mode = AppMode.Team, Team = Server("a.test") };
            string file = Path.Combine(Platform.AppPaths.Home, "pending.invite");
            File.WriteAllText(file, InviteCode.Encode(Server("b.test")));
            Installer.NewInvite(s).Host.ShouldBe("b.test");
            File.WriteAllText(file, InviteCode.Encode(Server("a.test")));
            Installer.NewInvite(s).ShouldBeNull();
            File.Exists(file).ShouldBeFalse();
        }
    }

    /// The app with the server of this repository. Needs a server that "deskcaption-server setup" has made for tests.
    public class TeamServerTests
    {
        static string Command(string program, string settings, string arguments)
        {
            using (
                var p = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(program, $"--config \"{settings}\" {arguments}")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    }
                )
            )
            {
                var problems = p.StandardError.ReadToEndAsync();
                string answer = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                p.ExitCode.ShouldBe(0, problems.Result);
                return answer.Trim();
            }
        }

        [Fact]
        public void An_invite_leads_to_captions_an_update_and_an_end()
        {
            string settings = Environment.GetEnvironmentVariable("DESKCAPTION_TEST_SERVER");
            Assert.SkipWhen(string.IsNullOrEmpty(settings), "DESKCAPTION_TEST_SERVER is not set");
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "server", ".venv", "Scripts", "deskcaption-server.exe")))
                root = root.Parent;
            string program = Path.Combine(
                root.ShouldNotBeNull("server\\.venv is missing: scripts\\install_server.ps1 makes it").FullName,
                "server",
                ".venv",
                "Scripts",
                "deskcaption-server.exe"
            );
            string name = "test " + Guid.NewGuid().ToString("N").Substring(0, 8),
                invite = Command(program, settings, $"invite --name \"{name}\"");
            string home = RunningApp.NewHome(),
                exe = Path.Combine(home, "program", "DeskCaption.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(exe));
            File.Copy(RunningApp.Built, exe);
            using (
                var server = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(program, $"--config \"{settings}\" run")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    }
                )
            )
                try
                {
                    using (
                        var app = new RunningApp(
                            home,
                            new JavaScriptSerializer().Serialize(
                                new Dictionary<string, object>
                                {
                                    ["save_folder"] = home,
                                    ["ask_to_save"] = false,
                                    ["ui_language"] = "en",
                                }
                            ),
                            Play,
                            exe
                        )
                    )
                    {
                        var setup = app.Setup;
                        app.Press(setup, "whereTeam");
                        app.Type(setup, "inviteCode", "Your code:\r\n" + invite);
                        app.WaitUntil(
                            () => // the server may still be loading its models
                            {
                                if (app.Has("DeskCaption"))
                                    return true;
                                if (setup.FindFirstDescendant("next") is AutomationElement next && next.IsEnabled)
                                    next.Patterns.Invoke.Pattern.Invoke(); // gone when it worked
                                Thread.Sleep(1000);
                                return false;
                            },
                            "a connection",
                            120
                        );
                        app.WaitUntil(() => app.Sentences.Count >= 2, "two captions", 60);
                        app.Press(app.Captions, "translate");
                        app.WaitUntil(
                            () => app.Sentences.Count(s => s.Contains("\n") && s.Any(c => c >= '가' && c <= '힣')) >= 2,
                            "Korean translations",
                            60
                        );

                        app.Press(app.Captions, "settings"); // another language, for this PC only
                        app.Press(app.Settings, "page_engine");
                        app.Choose(app.Settings, "targetLanguage", "日本語");
                        app.WaitUntil(() => app.Sentences.Any(s => s.Any(c => c >= 'ぁ' && c <= 'ヿ')), "Japanese translations", 120);
                        TestContext.Current.TestOutputHelper.WriteLine(string.Join("\n", app.Sentences));

                        // the administrator offers a new version; here it is the same program under a higher number
                        Command(program, settings, $"publish-app \"{RunningApp.Built}\" --version 99.0.0");
                        app.Close().ShouldBe(0);
                        app.StartAgain();
                        app.WaitUntil(
                            () => app.Get(app.Captions, "status").Name.StartsWith("New version available: 99.0.0 (from 127.0.0.1)"),
                            "the offer",
                            60
                        );
                        app.Press(app.Captions, "action");
                        app.FollowRestart();
                        app.Log.ShouldContain("-> 99.0.0");
                        app.WaitUntil(
                            () =>
                                new[] { "Listening", "This PC is muted, so there is nothing to caption" }.Contains(
                                    app.Get(app.Captions, "status").Name
                                ) // now it listens to this PC
                                || app.Get(app.Captions, "status").Name.StartsWith("New version"),
                            "a connection after the update",
                            60
                        );
                        Command(program, settings, $"revoke \"{name}\"");
                        app.WaitUntil(
                            () => app.Get(app.Captions, "status").Name.StartsWith("The server did not accept this invite code"),
                            "the end of the access",
                            30
                        );
                        app.Close().ShouldBe(0);
                        TestContext.Current.TestOutputHelper.WriteLine(app.Log);
                    }
                }
                finally
                {
                    if (!server.HasExited)
                        server.Kill();
                }
        }
    }

    /// The real addresses in models.json: runs where DESKCAPTION_TEST_DOWNLOAD is set, before a release.
    public class DownloadPageTests
    {
        [Fact]
        public void The_engine_comes_from_its_real_address()
        {
            string store = Environment.GetEnvironmentVariable("DESKCAPTION_TEST_STORE");
            Assert.SkipWhen(
                string.IsNullOrEmpty(store) || Environment.GetEnvironmentVariable("DESKCAPTION_TEST_DOWNLOAD") != "1",
                "DESKCAPTION_TEST_DOWNLOAD is not 1"
            );
            string home = RunningApp.NewHome(),
                models = Path.Combine(home, "models here");
            RunningApp.CopyFolder(Path.Combine(store, "models"), Path.Combine(models, "models")); // everything but the programs
            string settings = new JavaScriptSerializer().Serialize(
                new Dictionary<string, object>
                {
                    ["model_home"] = models,
                    ["target_language"] = "ko",
                    ["save_folder"] = home,
                    ["ask_to_save"] = false,
                    ["check_for_updates"] = false,
                }
            );
            using (var app = new RunningApp(home, settings, Play))
            {
                var setup = app.Setup;
                app.Press(setup, "whereLocal");
                app.Press(setup, "next");
                app.WaitUntil(() => app.Get(setup, "downloadSize").Name.Contains(" to download"), "the size");
                TestContext.Current.TestOutputHelper.WriteLine(app.Get(setup, "downloadSize").Name);
                app.Press(setup, "next");
                app.Get(setup, "speechProgress");
                app.ShouldBeAccessible(setup, 6);
                app.Get(setup, "checkStatus", 240);
                TestContext.Current.TestOutputHelper.WriteLine(app.Log);
                Directory.GetFiles(home, "*.part", SearchOption.AllDirectories).ShouldBeEmpty();
                Directory.GetFiles(Path.Combine(home, "engines"), "llama-server.exe", SearchOption.AllDirectories).Length.ShouldBe(1);
                Directory.Exists(Path.Combine(models, "engines")).ShouldBeFalse();
            }
        }
    }

    /// Needs a PC with sound and a signed-in user: runs where DESKCAPTION_TEST_SOUND is 1.
    public class SoundTests
    {
        [Fact]
        public void The_sound_of_this_PC_is_captured_and_the_window_can_be_hidden()
        {
            Assert.SkipWhen(Environment.GetEnvironmentVariable("DESKCAPTION_TEST_SOUND") != "1", "DESKCAPTION_TEST_SOUND is not 1");
            using (var service = Service())
            {
                string home = RunningApp.NewHome();
                using (var app = new RunningApp(home, Ready(service, home)))
                {
                    app.WaitUntil(() => app.Get(app.Captions, "status").Name == "Listening", "an open sound device");
                    app.Press(app.Captions, "settings");
                    app.Press(app.Settings, "page_general");
                    app.Press(app.Settings, "hideFromCapture");
                    app.WaitUntil(() => app.IsHiddenFromCapture, "a hidden window");
                    app.Press(app.Settings, "page_sound");
                    Thread.Sleep(3000);
                    new[] { "Listening", "This PC is muted, so there is nothing to caption" }.ShouldContain(
                        app.Get(app.Captions, "status").Name
                    );
                    TestContext.Current.TestOutputHelper.WriteLine(app.Log + "\n" + service.Requests.Count + " requests");
                    app.Close().ShouldBe(0);
                }
            }
        }
    }

    public class FilesBesideTheProgramTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("notes.dll")] // of another program, never loaded by this one
        [InlineData("DeskCaption.Core.dll", true)]
        [InlineData("naudio.core.exe", true)]
        [InlineData(@"NAudio.Core\NAudio.Core.dll", true)]
        [InlineData(@"ko\DeskCaption.resources.dll", true)]
        [InlineData("dwmapi.dll", true)]
        public void Only_a_file_that_would_run_in_place_of_the_app_s_own_stops_the_start(string name, bool stops = false)
        {
            string folder = RunningApp.NewHome();
            try
            {
                if (name != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name)));
                    File.WriteAllText(Path.Combine(folder, name), "");
                }
                Program.Planted(folder).ShouldBe(stops ? Path.Combine(folder, name) : null, StringCompareShould.IgnoreCase);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }

    public class OpenedInsideAZipFileTests
    {
        [Theory]
        [InlineData(@"C:\Users\name\AppData\Local\Temp\0f8c_DeskCaption-Server-en.zip.3f1\DeskCaption-Server\DeskCaption.exe", true)] // Windows 11
        [InlineData(@"C:\Users\name\AppData\Local\Temp\Temp1_Anna.zip\Anna\DeskCaption.exe", true)] // Windows 10
        [InlineData(@"C:\Users\name\AppData\Local\Temp\7zO4A2B\DeskCaption.exe", true)]
        [InlineData(@"C:\Users\name\AppData\Local\Temp\Rar$EXa1234.5678\DeskCaption.exe", true)]
        [InlineData(@"C:\Users\name\Downloads\DeskCaption-Personal-en.exe")]
        [InlineData(@"D:\Anna.zip\DeskCaption.exe")] // a folder somebody named like that
        [InlineData(@"C:\Users\name\AppData\Local\Temp\DeskCaption.exe")]
        public void Is_recognized_by_the_folder(string exe, bool inside = false) => Installer.InsideArchive(exe).ShouldBe(inside);
    }

    public class DiagnosticsTests
    {
        [Fact]
        public void The_text_for_a_bug_report_names_nobody()
        {
            var s = new Settings
            {
                Mode = AppMode.Team,
                Team = new TeamServer
                {
                    Host = "captions.example-company.test",
                    Port = 1,
                    Token = "0123456789abcdef0123456789abcdef",
                    CertSha256 = new string('A', 64),
                    Name = "Treasury desk",
                },
            };
            Platform.Log.Write(
                $@"cannot open {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\AppData\x.gguf, server CAPTIONS.example-company.test (Treasury desk) said no, PC {Environment.MachineName}, token 0123456789abcdef0123456789abcdef"
            );
            using (var b = new Engine.Backend(s, "2.0.0"))
            {
                string text = Ui.Diagnostics.Text(s, b);
                text.ShouldContain(@"%USERPROFILE%\AppData\x.gguf");
                foreach (
                    string secret in new[]
                    {
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "example-company",
                        "Treasury desk",
                        Environment.MachineName,
                        "0123456789abcdef",
                    }
                )
                    text.ShouldNotContain(secret, Case.Insensitive);
            }
        }
    }
}
