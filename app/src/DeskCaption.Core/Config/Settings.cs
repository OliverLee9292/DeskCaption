using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace DeskCaption.Config
{
    public enum AppMode
    {
        NotSetUp,
        Team,
        ThisPc,
    }

    /// Who does one of the two jobs (speech, translation) when captions run on this PC.
    public sealed class ServiceChoice
    {
        /// "local", "none" (translation only) or a provider id from Providers.
        public string Provider;

        /// Catalog id of a local model, or the provider's model name.
        public string Model = "";

        /// Only for the "custom" provider: an OpenAI-compatible address such as http://localhost:11434/v1.
        public string BaseUrl = "";

        public ServiceChoice Clone() => (ServiceChoice)MemberwiseClone();
    }

    /// Everything the app remembers, in %LOCALAPPDATA%\DeskCaption\settings.json. Keys and the team token are encrypted for
    /// the Windows user (Secrets). Unknown fields from a newer version survive a save by an older one.
    public sealed class Settings
    {
        public const int MinOpacity = 30,
            MinFont = 8,
            MaxFont = 40;

        public AppMode Mode = AppMode.NotSetUp;
        public TeamServer Team;
        public ServiceChoice Speech = new ServiceChoice { Provider = "local" };
        public ServiceChoice Translation = new ServiceChoice { Provider = "local" };

        /// Provider id -> key. Shared by speech and translation, kept when the user switches providers.
        public Dictionary<string, string> Keys = new Dictionary<string, string>();

        /// Whisper code, or "" to detect.
        public string SpokenLanguage = "";
        public string TargetLanguage = DefaultTarget();

        /// Show text while the sentence is still being spoken. With an API this multiplies the audio sent, so it is off there.
        public bool LiveTextWithApi;

        /// Folder for models; "" = next to the settings.
        public string ModelHome = "";

        /// Processor or graphics device picked by the setup check; "" = let the check decide.
        public string Device = "";

        /// Speaker to listen to; "" = the one that is playing.
        public string SoundDevice = "";

        public string UiLanguage = ""; // "", "ko", "en"
        public float FontSize = 18;
        public bool Translate;
        public int Opacity = 90;
        public int[] Bounds = new int[0]; // x, y, width, height
        public bool HideFromCapture;
        public bool StartWithWindows;
        public bool CheckForUpdates = true;

        /// Day of the last check for a new version, so GitHub is asked once a day at most.
        public string UpdateChecked = "";

        /// Folder and format for saved captions; "" = Documents.
        public string SaveFolder = "",
            SaveFormat = "txt";

        /// Fingerprints of the invites that came in a program file, so that none is applied again after the user chose something
        /// else.
        public List<string> InvitesUsed = new List<string>();

        /// Ask before closing with many unsaved captions.
        public bool AskToSave = true;

        /// "download" while the first-time setup waits for its models: the next start goes on there.
        public string SetupStep = "";

        Dictionary<string, object> raw = new Dictionary<string, object>();

        /// The language to suggest for translation; null = the one of Windows.
        public static string UsualTarget;

        static string DefaultTarget()
        {
            string ui = UsualTarget ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Languages.All.Any(l => l.Code == ui) ? ui : "en";
        }

        public string KeyFor(string provider) => Keys.TryGetValue(provider ?? "", out var k) ? k : "";

        public Settings Clone()
        {
            var c = (Settings)MemberwiseClone();
            c.Team = Team?.Clone();
            c.Speech = Speech.Clone();
            c.Translation = Translation.Clone();
            c.Keys = new Dictionary<string, string>(Keys);
            c.Bounds = (int[])Bounds.Clone();
            c.InvitesUsed = new List<string>(InvitesUsed);
            return c;
        }

        // ---------------- file ----------------

        /// A damaged file is put aside and gives new settings. One that cannot be read throws after two seconds: a backup or a virus
        /// scanner may have it open, and saving new settings would destroy it.
        public static Settings Load(string path, string legacyPath = null)
        {
            string text = null;
            for (int i = 0; text == null && File.Exists(path); i++)
                try
                {
                    text = File.ReadAllText(path, Encoding.UTF8);
                }
                catch (Exception e) when (i < 20 && (e is IOException || e is UnauthorizedAccessException))
                {
                    Thread.Sleep(100);
                }
            try
            {
                if (text != null)
                    return FromJson(text);
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException || e is InvalidOperationException)
            {
                // never lose what may be a hand-repairable file
                try
                {
                    File.Copy(path, path + ".damaged", true);
                }
                catch (Exception) { }
            }
            return legacyPath != null && File.Exists(legacyPath) ? FromLegacy(legacyPath) : new Settings();
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, ToJson(), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path); // a crash leaves the old file, not half of one
        }

        /// 1.x: window, text size, opacity and the translation switch. The server came with the exe then.
        static Settings FromLegacy(string path)
        {
            var s = new Settings { FontSize = 11 };
            try
            {
                var kv = File.ReadAllLines(path)
                    .Select(l => l.Split(new[] { '=' }, 2))
                    .Where(p => p.Length == 2)
                    .ToDictionary(p => p[0], p => p[1]);
                if (kv.TryGetValue("font", out var f) && float.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
                    s.FontSize = size;
                if (kv.TryGetValue("tr", out var tr))
                    s.Translate = tr == "1";
                if (kv.TryGetValue("op", out var op) && int.TryParse(op, out var o))
                    s.Opacity = o;
                if (kv.TryGetValue("bounds", out var b))
                    s.Bounds = b.Split(',').Select(v => int.TryParse(v, out var n) ? n : 0).ToArray();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { }
            return s.Normalize();
        }

        public static Settings FromJson(string text)
        {
            var d = Json.Object(text);
            var s = new Settings { raw = d };
            s.Mode =
                d.Str("mode") == "team" ? AppMode.Team
                : d.Str("mode") == "this_pc" ? AppMode.ThisPc
                : AppMode.NotSetUp;
            var t = d.Obj("team");
            if (t != null)
            {
                s.Team = new TeamServer
                {
                    Host = t.Str("host"),
                    Port = t.Int("port", 18443),
                    Token = Secrets.Unprotect(t.Str("token")),
                    CertSha256 = t.Str("cert_sha256"),
                    Name = t.Str("name", ""),
                };
                if (string.IsNullOrEmpty(s.Team.Host) || s.Team.Token.Length == 0)
                    s.Team = null; // copied from another PC
            }
            s.Speech = Choice(d.Obj("speech"), s.Speech);
            s.Translation = Choice(d.Obj("translation"), s.Translation);
            var keys = d.Obj("keys");
            if (keys != null)
                foreach (var kv in keys)
                {
                    string k = Secrets.Unprotect(kv.Value as string);
                    if (k.Length > 0)
                        s.Keys[kv.Key] = k;
                }
            s.SpokenLanguage = d.Str("spoken_language", "");
            s.TargetLanguage = d.Str("target_language", s.TargetLanguage);
            s.LiveTextWithApi = d.Bool("live_text_with_api");
            s.ModelHome = d.Str("model_home", "");
            s.Device = d.Str("device", "");
            s.SoundDevice = d.Str("sound_device", "");
            s.UiLanguage = d.Str("ui_language", "");
            s.FontSize = (float)d.Num("font_size", s.FontSize);
            s.Translate = d.Bool("translate");
            s.Opacity = d.Int("opacity", s.Opacity);
            s.Bounds = d.List("bounds").Select(v => v is int i ? i : 0).ToArray();
            s.HideFromCapture = d.Bool("hide_from_capture");
            s.StartWithWindows = d.Bool("start_with_windows");
            s.CheckForUpdates = d.Bool("check_for_updates", true);
            s.UpdateChecked = d.Str("update_checked", "");
            s.SaveFolder = d.Str("save_folder", "");
            s.SaveFormat = d.Str("save_format", "txt");
            s.InvitesUsed = d.List("invites_used").OfType<string>().ToList();
            s.AskToSave = d.Bool("ask_to_save", true);
            s.SetupStep = d.Str("setup_step", "");
            return s.Normalize();
        }

        static ServiceChoice Choice(Dictionary<string, object> d, ServiceChoice fallback) =>
            d == null
                ? fallback
                : new ServiceChoice
                {
                    Provider = d.Str("provider", fallback.Provider),
                    Model = d.Str("model", ""),
                    BaseUrl = d.Str("base_url", ""),
                };

        /// Values a hand-edited or old file may hold are brought into range instead of failing later.
        Settings Normalize()
        {
            FontSize = float.IsNaN(FontSize) ? 18 : Math.Max(MinFont, Math.Min(MaxFont, FontSize));
            Opacity = Math.Max(MinOpacity, Math.Min(100, Opacity));
            if (Bounds.Length != 4 || Bounds[2] <= 0 || Bounds[3] <= 0)
                Bounds = new int[0];
            if (Languages.All.All(l => l.Code != TargetLanguage))
                TargetLanguage = DefaultTarget();
            if (UiLanguage != "ko" && UiLanguage != "en")
                UiLanguage = "";
            if (SaveFormat != "srt" && SaveFormat != "md")
                SaveFormat = "txt";
            if (Mode == AppMode.Team && Team == null)
                Mode = AppMode.NotSetUp;
            return this;
        }

        public string ToJson()
        {
            var d = new Dictionary<string, object>(raw)
            {
                ["version"] = 2,
                ["mode"] =
                    Mode == AppMode.Team ? "team"
                    : Mode == AppMode.ThisPc ? "this_pc"
                    : "",
                ["speech"] = Choice(Speech),
                ["translation"] = Choice(Translation),
                ["keys"] = Keys.Where(k => !string.IsNullOrEmpty(k.Value)).ToDictionary(k => k.Key, k => (object)Secrets.Protect(k.Value)),
                ["spoken_language"] = SpokenLanguage,
                ["target_language"] = TargetLanguage,
                ["live_text_with_api"] = LiveTextWithApi,
                ["model_home"] = ModelHome,
                ["device"] = Device,
                ["sound_device"] = SoundDevice,
                ["ui_language"] = UiLanguage,
                ["font_size"] = Math.Round(FontSize, 1),
                ["translate"] = Translate,
                ["opacity"] = Opacity,
                ["bounds"] = Bounds,
                ["hide_from_capture"] = HideFromCapture,
                ["start_with_windows"] = StartWithWindows,
                ["check_for_updates"] = CheckForUpdates,
                ["update_checked"] = UpdateChecked,
                ["save_folder"] = SaveFolder,
                ["save_format"] = SaveFormat,
                ["invites_used"] = InvitesUsed,
                ["ask_to_save"] = AskToSave,
                ["setup_step"] = SetupStep,
            };
            d.Remove("team");
            if (Team != null)
                d["team"] = new Dictionary<string, object>
                {
                    { "host", Team.Host },
                    { "port", Team.Port },
                    { "token", Secrets.Protect(Team.Token) },
                    { "cert_sha256", Team.CertSha256 },
                    { "name", Team.Name ?? "" },
                };
            return Json.Pretty(d);
        }

        static Dictionary<string, object> Choice(ServiceChoice c) =>
            new Dictionary<string, object>
            {
                { "provider", c.Provider },
                { "model", c.Model ?? "" },
                { "base_url", c.BaseUrl ?? "" },
            };
    }

    public sealed class Language
    {
        public string Code,
            English,
            Native;

        /// Extra instruction for the translator, where the language has a register to choose.
        public string Style = "";
    }

    /// Languages offered in the settings. Whisper recognizes about 100; these are the ones worth a menu entry.
    public static class Languages
    {
        public static readonly Language[] All =
        {
            new Language
            {
                Code = "ko",
                English = "Korean",
                Native = "한국어",
                Style = "Use polite formal style (합니다체).",
            },
            new Language
            {
                Code = "en",
                English = "English",
                Native = "English",
            },
            new Language
            {
                Code = "ja",
                English = "Japanese",
                Native = "日本語",
                Style = "Use polite style (です/ます).",
            },
            new Language
            {
                Code = "zh",
                English = "Chinese (Simplified)",
                Native = "中文",
            },
            new Language
            {
                Code = "es",
                English = "Spanish",
                Native = "Español",
            },
            new Language
            {
                Code = "fr",
                English = "French",
                Native = "Français",
            },
            new Language
            {
                Code = "de",
                English = "German",
                Native = "Deutsch",
            },
            new Language
            {
                Code = "it",
                English = "Italian",
                Native = "Italiano",
            },
            new Language
            {
                Code = "pt",
                English = "Portuguese",
                Native = "Português",
            },
            new Language
            {
                Code = "ru",
                English = "Russian",
                Native = "Русский",
            },
            new Language
            {
                Code = "vi",
                English = "Vietnamese",
                Native = "Tiếng Việt",
            },
            new Language
            {
                Code = "th",
                English = "Thai",
                Native = "ไทย",
            },
            new Language
            {
                Code = "id",
                English = "Indonesian",
                Native = "Bahasa Indonesia",
            },
            new Language
            {
                Code = "hi",
                English = "Hindi",
                Native = "हिन्दी",
            },
            new Language
            {
                Code = "ar",
                English = "Arabic",
                Native = "العربية",
            },
            new Language
            {
                Code = "tr",
                English = "Turkish",
                Native = "Türkçe",
            },
            new Language
            {
                Code = "pl",
                English = "Polish",
                Native = "Polski",
            },
            new Language
            {
                Code = "nl",
                English = "Dutch",
                Native = "Nederlands",
            },
            new Language
            {
                Code = "uk",
                English = "Ukrainian",
                Native = "Українська",
            },
        };

        public static Language Get(string code) => All.FirstOrDefault(l => l.Code == code);
    }
}
