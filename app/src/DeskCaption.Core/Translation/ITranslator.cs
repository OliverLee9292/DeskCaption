using System;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCaption.Translation
{
    public sealed class TranslationRequest
    {
        public string Text;

        /// Earlier sentences in the original language, for names and pronouns; may be empty.
        public string Context = "";

        /// Whisper code of the speech, or null.
        public string SourceLanguage;
    }

    public interface ITranslator : IDisposable
    {
        Task PrepareAsync(CancellationToken ct);
        bool Ready { get; }

        /// Throws <see cref="Speech.ServiceException"/>.
        Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct);
    }
}
