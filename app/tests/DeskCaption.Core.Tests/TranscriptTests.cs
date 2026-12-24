using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using DeskCaption.Engine;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Xunit;

namespace DeskCaption.Tests
{
    /// Runs a piece of code as if Windows were set to another language and region.
    static class Region
    {
        public static T In<T>(string culture, Func<T> f)
        {
            var before = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
            try
            {
                return f();
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = before;
            }
        }
    }

    public class TranscriptTests
    {
        const string Seed = "20261223,1234567891";
        static readonly DateTime Nine = new DateTime(2026, 3, 14, 9, 26, 53, 589);

        static Sentence Said(double at, double seconds, string text, string translation = null) =>
            new Sentence
            {
                Began = Nine.AddSeconds(at),
                Ended = Nine.AddSeconds(at + seconds),
                Original = text,
                Translation = translation,
            };

        static readonly Sentence[] Talk = { Said(0, 2.5, "Good morning.", "안녕하세요."), Said(4, 1.25, "네, 시작하죠.") };

        [Fact]
        public void Plain_text() =>
            Assert.Equal("[09:26:53] Good morning.\r\n           안녕하세요.\r\n[09:26:57] 네, 시작하죠.\r\n", Transcript.Text(Talk));

        [Fact]
        public void Subtitles_start_at_zero() =>
            Assert.Equal(
                "1\r\n00:00:00,000 --> 00:00:03,500\r\nGood morning.\r\n안녕하세요.\r\n\r\n2\r\n00:00:04,000 --> 00:00:06,250\r\n네, 시작하죠.\r\n\r\n",
                Transcript.Srt(Talk)
            );

        [Fact]
        public void Markdown() =>
            Assert.Equal(
                "# Captions\r\n\r\n**09:26:53** Good morning.\r\n> 안녕하세요.\r\n\r\n**09:26:57** 네, 시작하죠.\r\n\r\n",
                Transcript.Markdown(Talk, "Captions")
            );

        [Theory]
        [InlineData("ar-SA")]
        [InlineData("fi-FI")]
        [InlineData("th-TH")]
        [InlineData("fa-IR")]
        [InlineData("tr-TR")]
        public void The_region_of_the_PC_does_not_change_the_file(string culture)
        {
            Assert.StartsWith("[09:26:53] ", Region.In(culture, () => Transcript.Text(Talk)));
            Assert.Contains("**09:26:53** ", Region.In(culture, () => Transcript.Markdown(Talk, "")));
            Assert.Contains("00:00:04,000 --> 00:00:06,250", Region.In(culture, () => Transcript.Srt(Talk)));
        }

        [Fact]
        public void A_subtitle_is_readable_but_never_runs_into_the_next()
        {
            string Times(params Sentence[] s) =>
                string.Join(
                    " ",
                    Regex
                        .Matches(Transcript.Srt(s), @"\d\d:\d\d:(\d\d,\d{3}) --> \d\d:\d\d:(\d\d,\d{3})")
                        .Cast<Match>()
                        .Select(m => m.Groups[1].Value + "-" + m.Groups[2].Value)
                );
            Assert.Equal("00,000-02,200 02,200-04,200", Times(Said(0, 2, "a"), Said(2.2, 1, "b")));
            Assert.Equal("00,000-01,000", Times(Said(0, -3, "the clock was set back")));
            Assert.Equal("00,000-02,000 00,000-02,000", Times(Said(0, 1, "a"), Said(0, 1, "b"))); // at the same moment: both are shown
        }

        [Fact]
        public void Subtitles_go_on_counting_after_a_day()
        {
            string s = Transcript.Srt(new[] { Said(0, 1, "a"), Said(25 * 3600 + 61, 2, "b") });
            Assert.Contains("25:01:01,000 --> 25:01:04,000", s);
        }

        [Property(MaxTest = 300, Replay = Seed)]
        public Property Subtitles_are_numbered_in_order_and_do_not_overlap() =>
            Prop.ForAll(
                (from gap in Gen.Choose(0, 5000) from length in Gen.Choose(0, 15000) select (gap, length))
                    .ListOf()
                    .ToArbitrary(),
                talk =>
                {
                    double at = 0;
                    var said = new List<Sentence>();
                    foreach (var (gap, length) in talk)
                    {
                        at += gap / 1000.0;
                        said.Add(Said(at, length / 1000.0, "x"));
                        at += length / 1000.0;
                    }
                    var cues = Regex
                        .Matches(Transcript.Srt(said), @"(\d+)\r\n(\S+) --> (\S+)\r\nx\r\n\r\n")
                        .Cast<Match>()
                        .Select(m => (No: int.Parse(m.Groups[1].Value), From: Time(m.Groups[2].Value), To: Time(m.Groups[3].Value)))
                        .ToList();
                    Assert.Equal(Enumerable.Range(1, said.Count), cues.Select(c => c.No));
                    Assert.All(cues, c => Assert.True(c.From <= c.To));
                    foreach (var (a, b) in cues.Zip(cues.Skip(1), (a, b) => (a, b)))
                        Assert.True(a.To <= b.From || a.From == b.From);
                }
            );

        static TimeSpan Time(string s) => TimeSpan.ParseExact(s, @"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture);

        [Property(MaxTest = 300, Replay = Seed)]
        public Property Markdown_shows_the_words_as_they_are() =>
            Prop.ForAll(
                Gen.Elements("a", "하", " ", "\\", "`", "*", "**", "_", "[x](y)", "<b>", "#", "|", ">")
                    .ListOf()
                    .Select(x => string.Concat(x))
                    .ToArbitrary(),
                text =>
                {
                    string line = Transcript
                        .Markdown(new[] { Said(0, 1, text) }, "t")
                        .Split(new[] { "\r\n" }, StringSplitOptions.None)[2]
                        .Substring("**09:26:53** ".Length);
                    Assert.Equal(text, Regex.Replace(line, @"\\(.)", "$1"));
                    Assert.DoesNotMatch(@"(?<!\\)(\\\\)*[`*_\[\]<>#|]", line);
                }
            );

        // ---------------- files ----------------

        [Fact]
        public void Saving_never_overwrites()
        {
            using (var t = new TempFolder())
            {
                string folder = t["새 폴더\\transcripts"]; // made when it is missing
                var paths = Enumerable
                    .Range(0, 3)
                    .Select(i => Transcript.Save(folder, "Captions_20260314_0926", "txt", new[] { Said(0, 1, "no. " + i) }, ""))
                    .ToList();
                Assert.Equal(
                    new[] { "Captions_20260314_0926.txt", "Captions_20260314_0926 (2).txt", "Captions_20260314_0926 (3).txt" },
                    paths.Select(Path.GetFileName)
                );
                for (int i = 0; i < 3; i++)
                    Assert.Contains("no. " + i, File.ReadAllText(paths[i]));
            }
        }

        [Fact]
        public void The_name_of_the_file_decides_the_format()
        {
            using (var t = new TempFolder())
            {
                string Written(string name)
                {
                    Transcript.Write(t[name], Talk, "Title");
                    return File.ReadAllText(t[name]);
                }
                Assert.Equal(Transcript.Text(Talk), Written("a.txt"));
                Assert.Equal(Transcript.Srt(Talk), Written("a.SRT"));
                Assert.Equal(Transcript.Markdown(Talk, "Title"), Written("a.md"));
                Assert.Equal(Transcript.Text(Talk), Written("no extension"));
                Assert.Equal(new UTF8Encoding(true).GetPreamble(), File.ReadAllBytes(t["a.txt"]).Take(3));
                foreach (var f in Transcript.Formats)
                    Assert.EndsWith("." + f, Transcript.Save(t.Path, "b", f, Talk, "Title"));
            }
        }

        [Fact]
        public void Nothing_said_gives_an_empty_file_rather_than_an_error()
        {
            Assert.Equal("", Transcript.Srt(new Sentence[0]));
            Assert.Equal("", Transcript.Text(new Sentence[0]));
            Assert.Equal("# T\r\n\r\n", Transcript.Markdown(new Sentence[0], "T"));
        }
    }
}
