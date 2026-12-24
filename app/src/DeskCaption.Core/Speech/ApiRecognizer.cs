using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Services;

namespace DeskCaption.Speech
{
    /// Speech recognition through an OpenAI-style /audio/transcriptions address with the user's own key.
    public sealed class ApiRecognizer : ISpeechRecognizer
    {
        readonly ApiClient api;
        readonly string model;
        readonly Usage usage;
        string format;
        public TimeSpan FinalTimeout = TimeSpan.FromSeconds(15),
            LiveTimeout = TimeSpan.FromSeconds(4);

        public ApiRecognizer(ApiClient api, string model, Usage usage = null)
        {
            this.api = api;
            this.model = string.IsNullOrWhiteSpace(model) ? api.Provider.Speech.Model : model.Trim();
            this.usage = usage;
            format = api.Provider.Speech.Format;
        }

        public bool Ready => true;

        public Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() { }

        public async Task<SpeechResult> RecognizeAsync(float[] audio, string language, bool final, CancellationToken ct)
        {
            var wav = Wav.Encode(audio);
            while (true)
            {
                try
                {
                    var d = await api.SendAsync(
                            HttpMethod.Post,
                            "/audio/transcriptions",
                            Form(wav, language),
                            final ? FinalTimeout : LiveTimeout,
                            ct
                        )
                        .ConfigureAwait(false);
                    usage?.AddSpeech(api.Provider, model, audio.Length / (double)SileroVad.SampleRate);
                    return Read(d, language);
                }
                catch (ServiceException e) when (e.Code == ErrorCodes.Rejected && format == "verbose_json")
                {
                    format = "json"; // servers that only know the plain format; then the text itself has to tell the language
                }
            }
        }

        internal HttpContent Form(byte[] wav, string language)
        {
            var fields = new List<(string, string)> { ("model", model), ("response_format", format) };
            if (!string.IsNullOrEmpty(language))
                fields.Add((api.Provider.Speech.LanguageField, language));
            return Multipart(wav, fields.ToArray());
        }

        /// Text fields first and the file last: two providers insist on that order. Names are quoted and the boundary is not,
        /// as browsers write it (.NET Framework does it the other way round and some servers stumble over it).
        internal static HttpContent Multipart(byte[] wav, params (string Name, string Value)[] fields)
        {
            var form = new MultipartFormDataContent("----DeskCaption" + Guid.NewGuid().ToString("N"));
            var boundary = form.Headers.ContentType.Parameters.First(p => p.Name == "boundary");
            boundary.Value = boundary.Value.Trim('"');
            void Add(string name, string value)
            {
                var c = new StringContent(value, new UTF8Encoding(false));
                c.Headers.ContentType = null;
                c.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
                form.Add(c);
            }
            foreach (var f in fields)
                Add(f.Name, f.Value);
            var file = new ByteArrayContent(wav);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = "\"file\"",
                FileName = "\"audio.wav\"",
            };
            form.Add(file);
            return form;
        }

        internal static SpeechResult Read(Dictionary<string, object> d, string asked)
        {
            string text = d.Str("text", "");
            string detected = SpokenLanguages.Code(
                d.Str("language") ?? (d.List("languages").FirstOrDefault() as Dictionary<string, object>).Str("code")
            );
            var segments = d.List("segments").OfType<Dictionary<string, object>>().ToList();
            return new SpeechResult
            {
                Text = text,
                Language = asked ?? detected ?? TextRules.GuessLanguage(text),
                LikelySilence = segments.Count > 0 && segments.All(s => s.Num("no_speech_prob") > 0.6 && s.Num("avg_logprob") < -1),
            };
        }
    }

    public static class SpokenLanguages
    {
        /// "english", "en-US", "EN" -> "en"; null when it is not a language this app knows.
        public static string Code(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return null;
            s = s.Trim().ToLowerInvariant();
            var known = Languages.All.FirstOrDefault(l => l.Code == s || l.English.ToLowerInvariant().Split(' ')[0] == s);
            if (known != null)
                return known.Code;
            if (s == "mandarin" || s == "yue" || s == "cantonese")
                return "zh";
            int cut = s.IndexOfAny(new[] { '-', '_' });
            if (cut == 2 || s.Length == 2)
                return s.Substring(0, 2);
            try // the other languages Whisper names in English
            {
                return CultureInfo
                    .GetCultures(CultureTypes.NeutralCultures)
                    .FirstOrDefault(c =>
                        c.TwoLetterISOLanguageName.Length == 2 && string.Equals(c.EnglishName, s, StringComparison.OrdinalIgnoreCase)
                    )
                    ?.TwoLetterISOLanguageName;
            }
            catch (CultureNotFoundException)
            {
                return null;
            }
        }
    }

    public static class Wav
    {
        /// 16 kHz mono 16-bit, the format every service accepts.
        public static byte[] Encode(float[] x)
        {
            var b = new byte[44 + x.Length * 2];
            using (var w = new BinaryWriter(new MemoryStream(b)))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(b.Length - 8);
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write((short)1);
                w.Write(SileroVad.SampleRate);
                w.Write(SileroVad.SampleRate * 2);
                w.Write((short)2);
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(x.Length * 2);
                foreach (float v in x)
                    w.Write((short)Math.Round(Math.Max(-1f, Math.Min(1f, v)) * 32767));
            }
            return b;
        }
    }
}
