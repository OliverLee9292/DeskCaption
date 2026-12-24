using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeskCaption.Engine
{
    /// Text rules shared by recognition and translation. The team server has its own copy of most of them
    /// (server/deskcaption_server/speech.py).
    public static class TextRules
    {
        static readonly Regex Terminal = new Regex(@"[.?!。？！…]\s*$", RegexOptions.Compiled);

        public static bool EndsSentence(string text) => Terminal.IsMatch(text ?? "");

        // What Whisper writes over silence or music. Dropped only for short audio: people do say "thank you".
        static readonly Regex Ghost = new Regex(
            @"^(\.+|…|you|bye\.|thank you( so much)?\.|thanks for watching[.!]|thank you for watching[.!]|"
                + @"시청해 ?주셔서 감사합니다\.?|구독과 좋아요.*|MBC 뉴스 \S+입니다\.?|ご視聴ありがとうございました。?|字幕by\S+|请不吝点赞.*)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        ); // else a Turkish Windows does not match "I" with "i"

        // Credits that subtitle files carry: dropped at any length. Most count only at the start, because people do say "the book
        // was translated by Kim" and "실시간 자막 제공 서비스".
        static readonly Regex Credit = new Regex(
            @"amara\.org|(자막|字幕)\s*by|^((\w+ )?(subtitles?|captions?|transcription)|transcribed|translated) by\b.{0,40}$|"
                + @"^(한글|한국어|영어)?\s*자막\s*(제공|제작|협찬)|^(中文|日本語)?\s*字幕\s*(由|提供|製作|制作)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );

        // the whole text is one sound tag: "[Music]", "(applause)", "♪ la la ♪"
        static readonly Regex SoundTag = new Regex(
            @"^(\[[^\]]*\]|\([^)]*\)|（[^）]*）|【[^】]*】|\*[^*]*\*|[♪♫].*)\s*\.?$",
            RegexOptions.Compiled
        );

        /// Removes what is not speech: sound tags like "[Music]", known ghost sentences on short audio, endless repetition.
        public static string Clean(string text, double seconds, bool likelySilence)
        {
            text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (text.Length == 0 || likelySilence)
                return "";
            if (SoundTag.IsMatch(text) || (text.Length < 80 && Credit.IsMatch(text)))
                return "";
            if (seconds < 2 && Ghost.IsMatch(text))
                return "";
            // loops inside one word, which is how they look in languages without spaces; numbers may repeat
            text = Regex.Replace(text, @"([^\d\s.])\1{7,}", "$1$1$1");
            text = Regex.Replace(text, @"([^\d\s]{2,12}?)\1{3,}", "$1");
            return CollapseRepeats(text);
        }

        /// Text in this language is always recognized, by its letters.
        public static bool HasOwnLetters(string language) =>
            language == "ko"
            || language == "ja"
            || language == "zh"
            || language == "th"
            || language == "hi"
            || language == "ar"
            || language == "el";

        /// Whether a sentence of which nobody knows the language can still be in this one. Not when its own letters would have shown
        /// it, and not when the sentence is in letters like Cyrillic, which would have to be named too.
        public static bool CanBe(string language, string text)
        {
            var letters = (text ?? "").Where(char.IsLetter).ToList();
            // Latin, with all accents
            return !HasOwnLetters(language) && letters.Count(c => c <= 0x024F || c >= 0x1E00 && c <= 0x1EFF) * 2 >= letters.Count;
        }

        /// The language when its script or its commonest words give it away, else null. For services that do not say what they heard.
        public static string GuessLanguage(string text)
        {
            int hangul = 0,
                kana = 0,
                han = 0,
                letters = 0,
                thai = 0,
                arabic = 0,
                devanagari = 0,
                greek = 0;
            foreach (char c in text ?? "")
            {
                if (!char.IsLetter(c))
                    continue;
                letters++;
                if (c >= 0xAC00 && c <= 0xD7A3)
                    hangul++;
                else if (c >= 0x3040 && c <= 0x30FF)
                    kana++;
                else if (c >= 0x4E00 && c <= 0x9FFF)
                    han++;
                else if (c >= 0x0E00 && c <= 0x0E7F)
                    thai++;
                else if (c >= 0x0600 && c <= 0x06FF)
                    arabic++;
                else if (c >= 0x0900 && c <= 0x097F)
                    devanagari++;
                else if (c >= 0x0370 && c <= 0x03FF || c >= 0x1F00 && c <= 0x1FFF)
                    greek++;
            }
            if (letters == 0)
                return null;
            if (hangul * 3 >= letters)
                return "ko"; // Korean speech is full of English names and terms
            if (kana * 5 >= letters)
                return "ja";
            if (han * 2 >= letters)
                return "zh";
            if (thai * 2 >= letters)
                return "th";
            if (devanagari * 2 >= letters)
                return "hi";
            if (greek * 2 >= letters)
                return "el";
            return arabic * 2 >= letters ? "ar" : ByCommonWords(text);
        }

        // short words that every other sentence contains; words shared by several languages are left out or counted for each
        static readonly Dictionary<string, HashSet<string>> CommonWords = new Dictionary<string, string>
        {
            ["en"] = "the and of to is in that it you for on with this are was be have we they from at not what",
            ["es"] = "el la los las que de y en un una es por con para no se lo su del está pero como más",
            ["fr"] = "le la les des et est que de un une dans pour pas qui vous nous sur avec ce il elle je au du",
            ["de"] = "der die das und ist ich nicht ein eine zu den mit auf für von es sie wir auch dem im",
            ["it"] = "il che di e la un una è per non sono con del della gli anche come più questo si le",
            ["pt"] = "o que de e do da em um uma para com não os as se por mais como mas foi é no na",
            ["nl"] = "de het een en van is dat niet ik te zijn op voor met die er maar we aan ook",
            ["pl"] = "i w nie na się z to jest że do o jak ale za co po tak od przez są",
            ["vi"] = "và là của không có được cho một những này người trong các đã với để tôi",
            ["tr"] = "ve bir bu için ile da de çok ne ama gibi daha var olarak değil ben",
            ["id"] = "yang dan di ini itu dengan untuk tidak dari pada adalah ke saya akan ada",
        }.ToDictionary(k => k.Key, k => new HashSet<string>(k.Value.Split(' ')));

        static string ByCommonWords(string text)
        {
            var words = Regex.Matches(text.ToLowerInvariant(), @"\p{L}+").Cast<Match>().Select(m => m.Value).ToList();
            var best = CommonWords
                .Select(l => (Language: l.Key, Count: words.Count(l.Value.Contains)))
                .OrderByDescending(l => l.Count)
                .Take(2)
                .ToArray();
            return best[0].Count >= 2 && best[0].Count > best[1].Count ? best[0].Language : null;
        }

        /// "I see I see I see I see I see" (a decoder loop) -> "I see". Up to three repeats are left alone.
        internal static string CollapseRepeats(string text)
        {
            var words = text.Split(' ');
            for (int n = 1; n <= 8; n++)
            {
                if (words.Length < n * 4)
                    break;
                for (int start = 0; start + n * 4 <= words.Length; start++)
                {
                    int repeats = 1;
                    while (start + (repeats + 1) * n <= words.Length && Same(words, start, start + repeats * n, n))
                        repeats++;
                    if (repeats < 4)
                        continue;
                    var rest = words.Take(start + n).Concat(words.Skip(start + repeats * n));
                    return CollapseRepeats(string.Join(" ", rest));
                }
            }
            return text;
        }

        static bool Same(string[] w, int a, int b, int n)
        {
            for (int i = 0; i < n; i++)
                if (!string.Equals(w[a + i], w[b + i], StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }
    }
}
