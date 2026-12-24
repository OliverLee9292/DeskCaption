using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DeskCaption.Engine;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Xunit;

namespace DeskCaption.Tests
{
    /// The rules that drop or shorten what was recognized: what must go, and above all what must stay. The plain cases are
    /// next to the engine's tests.
    public class SpeechTextTests
    {
        const string Seed = "20261223,1234567891"; // the same cases in every run

        static string Clean(string text, double seconds = 5) => TextRules.Clean(text, seconds, false);

        [Theory]
        [InlineData("Subtitles by the Amara.org community")]
        [InlineData("SUBTITLES BY AMARA.ORG")]
        [InlineData("English subtitles by J. Smith")]
        [InlineData("Captions by CaptionCo")]
        [InlineData("Transcribed by https://otter.ai")]
        [InlineData("Transcription by CastingWords")]
        [InlineData("Translated by J. Smith")]
        [InlineData("한글자막 by 한효정")]
        [InlineData("한국어 자막 제공")]
        [InlineData("자막 제공 및 광고를 포함하고 있습니다.")]
        [InlineData("자막제작: 아무개")]
        [InlineData("字幕由Amara.org社区提供")]
        [InlineData("字幕by索兰娅")]
        [InlineData("中文字幕提供")]
        [InlineData("字幕製作 誰か")]
        public void Subtitle_credits_go_however_long_the_audio_was(string text)
        {
            Assert.Equal("", Clean(text, 1));
            Assert.Equal("", Clean(text, 11));
        }

        [Theory]
        [InlineData("The novel was translated by Kim.")]
        [InlineData("The gene is transcribed by an enzyme.")]
        [InlineData("We compared captions from three services.")]
        [InlineData("이 앱은 실시간 자막 제공 서비스입니다.")]
        [InlineData("저희 회사는 자막 제작 업무를 합니다.")]
        [InlineData("这个软件的字幕由人工智能生成。")]
        [InlineData("Subtitles by hand cost far more than subtitles by machine, which is why most broadcasters changed over.")]
        public void Talk_about_subtitles_stays(string text) => Assert.Equal(text, Clean(text));

        [Theory]
        [InlineData("[Music]")]
        [InlineData("[음악].")]
        [InlineData("(applause)")]
        [InlineData("（拍手）")]
        [InlineData("【音楽】")]
        [InlineData("*sighs*")]
        [InlineData("♫ la la")]
        [InlineData(" [ Silence ] ")]
        public void Sound_tags_go(string text) => Assert.Equal("", Clean(text, 9));

        [Theory]
        [InlineData("[Music] Welcome back.")]
        [InlineData("We grew (a little).")]
        [InlineData("(a) costs, (b) sales")]
        [InlineData("5 * 3 * 2")]
        public void Brackets_within_a_sentence_stay(string text) => Assert.Equal(text, Clean(text));

        [Theory]
        [InlineData("Thanks for watching!")]
        [InlineData("THANK YOU.")]
        [InlineData("you")]
        [InlineData("...")]
        [InlineData("MBC 뉴스 김철수입니다.")]
        [InlineData("ご視聴ありがとうございました")]
        public void Stock_phrases_go_only_from_short_audio(string text)
        {
            Assert.Equal("", Clean(text, 1.99));
            Assert.Equal(text, Clean(text, 2));
        }

        [Theory]
        [InlineData("Thank you for the report.")]
        [InlineData("Did you?")]
        [InlineData("감사합니다. 다음 질문 받겠습니다.")]
        public void A_sentence_that_only_contains_a_stock_phrase_stays(string text) => Assert.Equal(text, Clean(text, 1));

        [Fact]
        public void Nothing_is_kept_when_the_recognizer_heard_no_speech()
        {
            Assert.Equal("", TextRules.Clean("Perfectly good words.", 5, true));
            Assert.Equal("", Clean(null));
            Assert.Equal("", Clean(" \t\r\n　"));
        }

        [Theory]
        [InlineData("하하하하하하하하하하", "하하하")]
        [InlineData("그렇죠그렇죠그렇죠그렇죠그렇죠", "그렇죠")]
        [InlineData("そうですそうですそうですそうです", "そうです")]
        [InlineData("하하하하", "하하하하")]
        [InlineData("그렇죠그렇죠그렇죠", "그렇죠그렇죠그렇죠")]
        [InlineData("It was 1000000000 won.", "It was 1000000000 won.")]
        [InlineData("0.33333333333 percent", "0.33333333333 percent")]
        [InlineData("010-1212-1212", "010-1212-1212")]
        public void Loops_inside_a_word(string text, string expected) => Assert.Equal(expected, Clean(text));

        [Theory]
        [InlineData("very very very good", "very very very good")]
        [InlineData("very very very very good", "very good")]
        [InlineData("So, thank you. Thank you. thank you. THANK YOU. Next question.", "So, thank you. Next question.")]
        [InlineData("a b c d e f g h a b c d e f g h a b c d e f g h a b c d e f g h", "a b c d e f g h")]
        [InlineData("go on go on go on go on and stop now stop now stop now stop now", "go on and stop now")]
        public void Loops_of_words(string text, string expected) => Assert.Equal(expected, Clean(text));

        // short alphabets make repetition likely, which arbitrary strings never have
        static Arbitrary<string> Repetitive =>
            Gen.Elements(
                    "a",
                    "b",
                    "ab",
                    "A",
                    " ",
                    "  ",
                    "하",
                    "그래",
                    "字幕",
                    "by",
                    ".",
                    "!",
                    "1",
                    "[",
                    "]",
                    "♪",
                    "\n",
                    "\u200B",
                    "\uD83D",
                    "\uDE00"
                )
                .ListOf()
                .Select(x => string.Concat(x))
                .ToArbitrary();

        [Property(MaxTest = 1000, Replay = Seed)]
        public void Never_throws_and_never_lengthens(string text) => Check(text);

        [Property(MaxTest = 2000, EndSize = 200, Replay = Seed)]
        public Property Never_throws_and_never_lengthens_repetitive_text() => Prop.ForAll(Repetitive, (Action<string>)Check);

        static void Check(string text)
        {
            foreach (double seconds in new[] { 0, 1.5, 30 })
            {
                string s = Clean(text, seconds);
                Assert.True(s.Length <= (text ?? "").Length);
                Assert.Equal(s, Regex.Replace(s, @"\s+", " ").Trim());
                Assert.All(s, c => Assert.True(c == ' ' || text.IndexOf(c) >= 0)); // nothing is made up
            }
            TextRules.EndsSentence(text);
            Assert.Contains(TextRules.GuessLanguage(text), Guesses);
        }

        static readonly string[] Words =
            "we met the board on Monday and agreed new targets for sales 매출 목표를 새로 정했습니다 会议 結果".Split(' ');

        [Property(MaxTest = 300, Replay = Seed)]
        public Property A_phrase_repeated_four_times_or_more_is_said_once() =>
            Prop.ForAll(
                (
                    from words in Gen.Shuffle(Words)
                    from n in Gen.Choose(1, 8)
                    from times in Gen.Choose(1, 40)
                    select (Phrase: string.Join(" ", words.Take(n)), Times: times)
                ).ToArbitrary(),
                x =>
                {
                    string said = string.Join(" ", Enumerable.Repeat(x.Phrase, x.Times));
                    Assert.Equal(x.Times < 4 ? said : x.Phrase, Clean(said));
                }
            );

        // ---------------- language ----------------

        static readonly string[] Guesses =
        {
            null,
            "ko",
            "ja",
            "zh",
            "th",
            "hi",
            "ar",
            "el",
            "en",
            "es",
            "fr",
            "de",
            "it",
            "pt",
            "nl",
            "pl",
            "vi",
            "tr",
            "id",
        };

        [Theory]
        [InlineData("สวัสดีครับ ยินดีต้อนรับ", "th")]
        [InlineData("नमस्ते, आप कैसे हैं", "hi")]
        [InlineData("مرحبا بكم في الاجتماع", "ar")]
        [InlineData("Bu toplantı için çok teşekkürler, ama daha işimiz var.", "tr")]
        [InlineData("Kami akan mulai rapat ini dengan laporan yang baru.", "id")]
        [InlineData("OpenAI와 NVIDIA가 발표", null)] // more Latin than Hangul and no common word: not sure, so not said
        [InlineData("NVIDIA 실적은 좋았습니다", "ko")]
        [InlineData("東京証券取引所の発表によると", "ja")]
        [InlineData("会议十点开始", "zh")]
        [InlineData("Καλημέρα σε όλους, ας αρχίσουμε τη συνάντηση", "el")]
        [InlineData("ἐν ἀρχῇ ἦν ὁ λόγος", "el")]
        [InlineData("Доброе утро, коллеги", null)] // Russian or Ukrainian: the letters alone do not tell
        [InlineData("la la la", null)]
        [InlineData("the", null)]
        [InlineData("2026 / 12 / 23", null)]
        [InlineData(null, null)]
        public void Language_of_a_sentence(string text, string expected) => Assert.Equal(expected, TextRules.GuessLanguage(text));

        [Theory]
        [InlineData("en", "OK, NVIDIA.", true)]
        [InlineData("vi", "Được, ngày mai", true)]
        [InlineData("en", "2026", true)]
        [InlineData("en", "", true)]
        [InlineData(null, "OK.", true)]
        [InlineData("ko", "OK, NVIDIA.", false)]
        [InlineData("el", "OK.", false)] // its own letters would have shown it
        [InlineData("en", "Доброе утро, коллеги", false)]
        [InlineData("en", "בוקר טוב", false)]
        public void A_sentence_without_a_known_language_can_be_in_the_one_before(string before, string text, bool can) =>
            Assert.Equal(can, TextRules.CanBe(before, text));
    }
}
