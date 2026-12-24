using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DeskCaption.Config;
using DeskCaption.Platform;

namespace DeskCaption.Services
{
    /// What was sent to paid services this month and roughly what it costs at list prices. Counted on this PC only, saved in
    /// usage.json; the provider's own page has the real bill.
    public sealed class Usage : IDisposable
    {
        public sealed class Month
        {
            public double SpeechSeconds,
                Usd;
            public long Characters;
            public int Requests; /* some model without a known price was used */
            public bool Incomplete;
        }

        readonly string path;
        readonly object gate = new object();
        readonly Dictionary<string, Month> months = new Dictionary<string, Month>(); // "2026-12/openai"
        DateTime saved = DateTime.UtcNow;
        bool changed;

        public Usage(string path = null)
        {
            this.path = path ?? Path.Combine(AppPaths.Home, "usage.json");
            try
            {
                if (!File.Exists(this.path))
                    return;
                foreach (var kv in Json.Object(File.ReadAllText(this.path)))
                    if (kv.Value is Dictionary<string, object> d)
                        months[kv.Key] = new Month
                        {
                            SpeechSeconds = d.Num("speech_seconds"),
                            Usd = d.Num("usd"),
                            Characters = (long)d.Num("characters"),
                            Requests = d.Int("requests"),
                            Incomplete = d.Bool("incomplete"),
                        };
            }
            catch (Exception e)
                when (e is IOException
                    || e is UnauthorizedAccessException
                    || e is ArgumentException
                    || e is FormatException
                    || e is InvalidOperationException
                )
            {
                Log.Write("usage file not read: " + e.Message);
            }
        }

        // the calendar of the bill, not of the region
        static string Key(string provider) => DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "/" + provider;

        public Month ThisMonth(string provider)
        {
            lock (gate)
                return months.TryGetValue(Key(provider), out var m) ? m : new Month();
        }

        public void AddSpeech(Provider p, string model, double seconds)
        {
            var s = p.Speech;
            bool priced = s.UsdPerHour > 0 && model == s.Model;
            Add(p.Id, m =>
            {
                m.SpeechSeconds += seconds;
                m.Usd += priced ? Math.Max(seconds, s.MinBilledSeconds) / 3600 * s.UsdPerHour : 0;
                m.Incomplete |= !priced;
            });
        }

        public void AddTokens(Provider p, string model, int input, int output)
        {
            if (p.OnThisPc)
                return;
            var c = p.Chat;
            bool priced = c.UsdPerMillionIn > 0 && model == c.Model;
            Add(p.Id, m =>
            {
                m.Usd += priced ? (input * c.UsdPerMillionIn + output * c.UsdPerMillionOut) / 1e6 : 0;
                m.Incomplete |= !priced;
            });
        }

        public void AddCharacters(Provider p, int n) => Add(p.Id, m =>
            {
                m.Characters += n;
                m.Incomplete = true;
            });

        void Add(string provider, Action<Month> change)
        {
            lock (gate)
            {
                string k = Key(provider);
                if (!months.TryGetValue(k, out var m))
                    months[k] = m = new Month();
                m.Requests++;
                change(m);
                changed = true;
                if ((DateTime.UtcNow - saved).TotalSeconds > 60)
                    Save();
            }
        }

        public void Save()
        {
            lock (gate)
            {
                if (!changed)
                    return;
                saved = DateTime.UtcNow;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var d = months
                        .OrderByDescending(m => m.Key)
                        .Take(60)
                        .ToDictionary(
                            m => m.Key,
                            m =>
                                (object)
                                    new Dictionary<string, object>
                                    {
                                        { "speech_seconds", Math.Round(m.Value.SpeechSeconds, 1) },
                                        { "usd", Math.Round(m.Value.Usd, 5) },
                                        { "characters", m.Value.Characters },
                                        { "requests", m.Value.Requests },
                                        { "incomplete", m.Value.Incomplete },
                                    }
                        );
                    File.WriteAllText(path, Json.Pretty(d), new UTF8Encoding(false));
                    changed = false; // not when it failed: the next save has it all
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Write("usage file not saved: " + e.Message);
                }
            }
        }

        public void Dispose() => Save();
    }
}
