using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Services;

namespace DeskCaption.Ui
{
    /// The real requests behind "Check and continue" and "Apply": the key, then one short sentence of speech and of text.
    static class EngineCheck
    {
        /// Checks the services in the settings (not models on this PC). May complete an address in them (DeepL has two).
        public static Task<CheckResult> ServiceAsync(Backend backend, Settings s, bool speech, bool translation, CancellationToken ct) =>
            Task.Run(
                async () =>
                {
                    CheckResult r;
                    foreach (var c in new[] { speech ? s.Speech : null, translation ? s.Translation : null })
                    {
                        if (c == null || c.Provider == Providers.Local || c.Provider == Providers.None)
                            continue;
                        r = await ServiceCheck.KeyAsync(c, s.KeyFor(Providers.KeyName(c)), ct).ConfigureAwait(false);
                        if (!r.Ok)
                            return r;
                    }
                    if (speech && s.Speech.Provider != Providers.Local)
                        using (var asr = backend.Recognizer(s))
                        {
                            r = await ServiceCheck.SpeechAsync(asr, ct).ConfigureAwait(false);
                            if (!r.Ok)
                                return r;
                        }
                    if (translation && s.Translation.Provider != Providers.Local && s.Translation.Provider != Providers.None)
                        using (var mt = backend.Translator(s))
                        {
                            r = await ServiceCheck.TranslationAsync(mt, ct).ConfigureAwait(false);
                            if (!r.Ok)
                                return r;
                        }
                    return new CheckResult();
                },
                ct
            );
    }
}
