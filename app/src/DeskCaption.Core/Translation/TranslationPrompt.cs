using System;
using System.Text.RegularExpressions;
using DeskCaption.Config;

namespace DeskCaption.Translation
{
    /// Instructions for chat models, the same for local models and APIs (and for the team server, translation.py).
    public static class TranslationPrompt
    {
        public static string System(Language target) =>
            $"Translate the user's text, a live speech transcript, into natural {target.English}. "
            + (target.Style.Length > 0 ? target.Style + " " : "")
            + "Translate faithfully without adding or omitting content. Keep numbers, units, codes and product names as they are. "
            + $"Output only the {target.English} translation.";

        public static string User(TranslationRequest r, Language target) =>
            string.IsNullOrEmpty(r.Context)
                ? r.Text
                : $"Context, earlier sentences (do not translate):\n{r.Context}\n\nTranslate into {target.English}:\n{r.Text}";

        /// Hy-MT3 is trained on these two wordings; it takes no system message and no separate context. Without a style its Korean
        /// changes between polite and casual endings from one sentence to the next.
        public static string HyMt(TranslationRequest r, Language target) =>
            target.Code == "ko"
                ? $"Please translate the following text into Korean. Note that the translation style must strictly conform to [polite spoken Korean, sentences end in -습니다 or -요]:\n\n{r.Text}"
                : $"Translate the following text into {target.English}. Note that you should only output the translated result without any additional explanation:\n\n{r.Text}";

        static readonly Regex Thinking = new Regex(
            @"<think>.*?(</think>|$)",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );

        /// What models add around the translation although asked not to.
        public static string Clean(string answer, string original)
        {
            string s = Regex.Replace(Thinking.Replace(answer ?? "", ""), @"\s+", " ").Trim();
            bool Quoted(string x) => x.Length > 2 && (x[0] == '"' && x[x.Length - 1] == '"' || x[0] == '“' && x[x.Length - 1] == '”');
            if (Quoted(s) && !Quoted((original ?? "").Trim()))
                s = s.Substring(1, s.Length - 2).Trim();
            return s;
        }
    }
}
