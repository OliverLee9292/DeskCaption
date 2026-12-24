using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Speech;
using DeskCaption.Translation;
using NAudio.Wave;

namespace DeskCaption.Services
{
    public sealed class CheckResult
    {
        public bool Ok => ErrorCode == null;
        public string ErrorCode,
            Detail = "",
            Text = "";
        public double Seconds;
    }

    /// The "Check" buttons: a free request that proves the key, then one short real request, because a valid key says nothing
    /// about credit or access to the model. Costs well under a tenth of a cent.
    public static class ServiceCheck
    {
        /// One English sentence, 5.7 s (FLEURS, CC BY 4.0): also the test sound of the setup.
        public static Stream SampleSpeech() => typeof(ServiceCheck).Assembly.GetManifestResourceStream("check_speech.wav");

        public const string SampleText = "The Internet combines elements of both mass and interpersonal communication.";

        public static float[] SampleAudio()
        {
            using (var r = new WaveFileReader(SampleSpeech()))
            {
                var b = new byte[r.Length];
                int n = r.Read(b, 0, b.Length);
                var x = new float[n / 2];
                for (int i = 0; i < x.Length; i++)
                    x[i] = BitConverter.ToInt16(b, i * 2) / 32768f;
                return x;
            }
        }

        public static async Task<CheckResult> KeyAsync(ServiceChoice choice, string key, CancellationToken ct)
        {
            return await Run(async result =>
                {
                    var api = new ApiClient(choice, key);
                    try
                    {
                        await api.GetAsync(api.Provider.KeyTestPath, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                    }
                    catch (ServiceException) when (api.Provider.Kind == ApiKind.DeepL && string.IsNullOrEmpty(choice.BaseUrl))
                    {
                        // DeepL has two addresses and the plan decides which one knows the key
                        string other = api.BaseUrl.Contains("api-free") ? "https://api.deepl.com" : "https://api-free.deepl.com";
                        await new ApiClient(new ServiceChoice { Provider = choice.Provider, BaseUrl = other }, key)
                            .GetAsync(api.Provider.KeyTestPath, TimeSpan.FromSeconds(15), ct)
                            .ConfigureAwait(false);
                        choice.BaseUrl = other;
                    }
                    // a server that has no model list can still work; the real request decides. So can a key limited to some requests.
                    catch (ServiceException e)
                        when (e.Code == ErrorCodes.NotAllowed || e.Code == ErrorCodes.AddressWrong && choice.Provider == Providers.Custom)
                    { }
                })
                .ConfigureAwait(false);
        }

        public static Task<CheckResult> SpeechAsync(ISpeechRecognizer asr, CancellationToken ct) =>
            Run(async result =>
            {
                await asr.PrepareAsync(ct).ConfigureAwait(false);
                var clock = Stopwatch.StartNew();
                result.Text = (await asr.RecognizeAsync(SampleAudio(), null, true, ct).ConfigureAwait(false)).Text;
                result.Seconds = clock.Elapsed.TotalSeconds;
            });

        public static Task<CheckResult> TranslationAsync(ITranslator mt, CancellationToken ct) =>
            Run(async result =>
            {
                await mt.PrepareAsync(ct).ConfigureAwait(false);
                var clock = Stopwatch.StartNew();
                result.Text = await mt.TranslateAsync(
                        new TranslationRequest { Text = "Good morning, everyone.", SourceLanguage = "en" },
                        ct
                    )
                    .ConfigureAwait(false);
                result.Seconds = clock.Elapsed.TotalSeconds;
            });

        static async Task<CheckResult> Run(Func<CheckResult, Task> work)
        {
            var r = new CheckResult();
            try
            {
                await work(r).ConfigureAwait(false);
            }
            catch (ServiceException e)
            {
                r.ErrorCode = e.Code;
                r.Detail = e.Message;
            }
            return r;
        }
    }
}
