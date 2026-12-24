using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DeskCaption.Engine
{
    /// One finished sentence as it is saved.
    public sealed class Sentence
    {
        public DateTime Began,
            Ended;
        public string Original = "";

        /// Null when there is none or the speech was in the target language already.
        public string Translation;
    }

    /// Saves captions: plain text for reading, SRT for video players and editors, Markdown for notes.
    public static class Transcript
    {
        public static readonly string[] Formats = { "txt", "srt", "md" };

        /// Writes the sentences and returns the path; never overwrites an earlier file.
        public static string Save(string folder, string name, string format, IReadOnlyList<Sentence> list, string title)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name + "." + format);
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(folder, $"{name} ({i}).{format}");
            Write(path, list, title);
            return path;
        }

        /// The format follows the extension.
        public static void Write(string path, IReadOnlyList<Sentence> list, string title)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string text =
                ext == ".srt" ? Srt(list)
                : ext == ".md" ? Markdown(list, title)
                : Text(list);
            File.WriteAllText(path, text, new UTF8Encoding(true)); // the mark lets Notepad and Excel show Korean
        }

        static string Clock(Sentence s) => s.Began.ToString("HH:mm:ss", CultureInfo.InvariantCulture); // some regions write 09.26.53

        public static string Text(IEnumerable<Sentence> list) =>
            string.Concat(
                list.Select(s => $"[{Clock(s)}] {s.Original}\r\n" + (s.Translation == null ? "" : "           " + s.Translation + "\r\n"))
            );

        public static string Srt(IReadOnlyList<Sentence> list)
        {
            var sb = new StringBuilder();
            if (list.Count == 0)
                return "";
            var zero = list[0].Began;
            string At(DateTime t)
            {
                var at = t < zero ? TimeSpan.Zero : t - zero;
                return ((int)at.TotalHours).ToString("00") + at.ToString(@"\:mm\:ss\,fff", CultureInfo.InvariantCulture); // "hh" would start again after a day
            }
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                // long enough to read, but never into the next sentence
                var end = s.Ended.AddSeconds(1);
                if (end < s.Began.AddSeconds(1))
                    end = s.Began.AddSeconds(1);
                if (i + 1 < list.Count && end > list[i + 1].Began && list[i + 1].Began > s.Began)
                    end = list[i + 1].Began;
                sb.Append(i + 1)
                    .Append("\r\n")
                    .Append(At(s.Began))
                    .Append(" --> ")
                    .Append(At(end))
                    .Append("\r\n")
                    .Append(s.Original)
                    .Append("\r\n");
                if (s.Translation != null)
                    sb.Append(s.Translation).Append("\r\n");
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        public static string Markdown(IReadOnlyList<Sentence> list, string title)
        {
            var sb = new StringBuilder("# " + title + "\r\n\r\n");
            foreach (var s in list)
            {
                sb.Append($"**{Clock(s)}** {Escape(s.Original)}\r\n");
                if (s.Translation != null)
                    sb.Append($"> {Escape(s.Translation)}\r\n");
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        static string Escape(string s) => string.Concat(s.Select(c => "\\`*_[]<>#|".IndexOf(c) >= 0 ? "\\" + c : c.ToString()));
    }
}
