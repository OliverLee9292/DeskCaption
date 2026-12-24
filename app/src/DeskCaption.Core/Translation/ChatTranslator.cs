using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Services;
using DeskCaption.Speech;

namespace DeskCaption.Translation
{
    /// Translation by a chat model: OpenAI-style services, local servers (Ollama, LM Studio, llama-server) and Anthropic.
    public sealed class ChatTranslator : ITranslator
    {
        readonly ApiClient api;
        readonly ChatApi chat;
        readonly string model;
        readonly Language target;
        readonly Usage usage;

        // fields this server refused; learned once per run, so "other server" works without the user knowing about them
        readonly HashSet<string> refused = new HashSet<string>();
        string lengthField;
        bool answered;
        public TimeSpan FirstTimeout,
            Timeout = TimeSpan.FromSeconds(10);

        public ChatTranslator(ApiClient api, string model, Language target, Usage usage = null)
        {
            this.api = api;
            this.target = target;
            this.usage = usage;
            chat = api.Provider.Chat;
            this.model = string.IsNullOrWhiteSpace(model) ? chat.Model : model.Trim();
            lengthField = chat.LengthField;
            // a local server loads the model first
            FirstTimeout = TimeSpan.FromSeconds(api.Provider.OnThisPc || api.Provider.Id == Providers.Custom ? 90 : 15);
        }

        public bool Ready => answered || !api.Provider.OnThisPc;

        /// Local servers load the model on the first request; better now than at the first sentence.
        public async Task PrepareAsync(CancellationToken ct) =>
            await TranslateAsync(new TranslationRequest { Text = "Hello." }, ct).ConfigureAwait(false);

        public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
        {
            if (model.Length == 0)
                throw new ServiceException(ErrorCodes.ModelNotFound, "no model chosen");
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var d = await api.PostJsonAsync(chat.Path, Body(r), answered ? Timeout : FirstTimeout, ct).ConfigureAwait(false);
                    answered = true;
                    var u = d.Obj("usage");
                    usage?.AddTokens(
                        api.Provider,
                        model,
                        u.Int("prompt_tokens", u.Int("input_tokens")),
                        u.Int("completion_tokens", u.Int("output_tokens"))
                    );
                    return TranslationPrompt.Clean(Text(d), r.Text);
                }
                catch (ServiceException e) when (e.Code == ErrorCodes.Rejected && attempt < 5 && Adapt(e.Message)) { }
            }
        }

        Dictionary<string, object> Body(TranslationRequest r)
        {
            string system = TranslationPrompt.System(target),
                user = TranslationPrompt.User(r, target);
            var b = new Dictionary<string, object> { ["model"] = model };
            if (api.Provider.Kind == ApiKind.Anthropic)
            {
                b["system"] = system;
                b["messages"] = new[] { Message("user", user) };
            }
            else
                b["messages"] = new[] { Message("system", system), Message("user", user) };
            if (!refused.Contains(lengthField))
                b[lengthField] = chat.MaxTokens;
            if (chat.Temperature && !refused.Contains("temperature"))
                b["temperature"] = 0.2;
            foreach (var kv in chat.Extra)
                if (!refused.Contains(kv.Key))
                    b[kv.Key] = kv.Value;
            return b;
        }

        static Dictionary<string, object> Message(string role, string text) =>
            new Dictionary<string, object> { { "role", role }, { "content", text } };

        /// A 400 that names one of our optional fields: leave it out from now on. False when there is nothing left to change.
        bool Adapt(string message)
        {
            foreach (var f in chat.Extra.Keys.Concat(new[] { "temperature" }))
                if (message.Contains(f) && refused.Add(f))
                    return true;
            if (message.Contains("max_completion_tokens") && lengthField == "max_tokens" && !refused.Contains("max_completion_tokens"))
            {
                refused.Add("max_tokens");
                lengthField = "max_completion_tokens";
                return true;
            }
            if (message.Contains("max_tokens") && lengthField == "max_completion_tokens" && !refused.Contains("max_tokens"))
            {
                refused.Add("max_completion_tokens");
                lengthField = "max_tokens";
                return true;
            }
            if (api.Provider.Id != Providers.Custom)
                return false;
            return refused.Add("temperature"); // an unknown server that does not say what it dislikes: once with the bare minimum
        }

        internal static string Text(Dictionary<string, object> d)
        {
            string text,
                why;
            if (d.ContainsKey("choices"))
            {
                var c = d.List("choices").FirstOrDefault() as Dictionary<string, object>;
                var m = c.Obj("message");
                text = m.Str("content") ?? Join(m.List("content"));
                why = c.Str("finish_reason", "");
            }
            else
            {
                text = Join(d.List("content")); // Anthropic
                why = d.Str("stop_reason", "");
            }
            if (why == "refusal" || why == "content_filter")
                throw new ServiceException(ErrorCodes.Translate, "the service declined to translate this sentence");
            if (string.IsNullOrWhiteSpace(text))
                throw new ServiceException(
                    ErrorCodes.Translate,
                    why == "length" || why == "max_tokens" ? "the model used up its answer thinking" : "empty answer"
                );
            return text;
        }

        static string Join(object[] parts) =>
            string.Concat(
                parts.OfType<Dictionary<string, object>>().Where(p => p.Str("type", "text") == "text").Select(p => p.Str("text", ""))
            );

        public void Dispose() { }
    }

    public sealed class DeepLTranslator : ITranslator
    {
        readonly ApiClient api;
        readonly string target;
        readonly Usage usage;

        public DeepLTranslator(ApiClient api, Language target, Usage usage = null)
        {
            this.api = api;
            this.usage = usage;
            this.target =
                target.Code == "en" ? "EN-US"
                : target.Code == "pt" ? "PT-BR"
                : target.Code == "zh" ? "ZH-HANS"
                : target.Code.ToUpperInvariant();
        }

        public bool Ready => true;

        public Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() { }

        public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
        {
            var b = new Dictionary<string, object>
            {
                { "text", new[] { r.Text } },
                { "target_lang", target },
                { "model_type", "latency_optimized" },
            };
            if (!string.IsNullOrEmpty(r.Context))
                b["context"] = r.Context; // not billed
            var d = await api.PostJsonAsync("/v2/translate", b, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            usage?.AddCharacters(api.Provider, r.Text.Length);
            string text = (d.List("translations").FirstOrDefault() as Dictionary<string, object>).Str("text");
            if (string.IsNullOrWhiteSpace(text))
                throw new ServiceException(ErrorCodes.Translate, "empty answer");
            return text.Trim();
        }
    }
}
