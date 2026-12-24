using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace DeskCaption.Services
{
    public enum KeyUse
    {
        Required,
        Optional,
        None,
    }

    /// Speech recognition at a provider, in the shape of OpenAI's /audio/transcriptions.
    public sealed class SpeechApi
    {
        public string Model = "";

        /// "json" or "verbose_json" (adds the detected language and how sure the recognizer is).
        public string Format = "verbose_json";

        /// Form field that carries the spoken language, when the user fixed it.
        public string LanguageField = "language";

        /// List price per hour of audio, and the shortest clip that is billed. 0 = not known.
        public double UsdPerHour,
            MinBilledSeconds;
    }

    /// Chat models used as translators. Providers accept different fields for the same thing.
    public sealed class ChatApi
    {
        public string Path = "/chat/completions";
        public string Model = "";
        public string LengthField = "max_tokens";
        public int MaxTokens = 500;
        public bool Temperature = true;

        /// Sent as is, mostly to switch "thinking" off: it only delays captions.
        public Dictionary<string, object> Extra = new Dictionary<string, object>();
        public double UsdPerMillionIn,
            UsdPerMillionOut;
    }

    public enum ApiKind
    {
        OpenAi,
        Anthropic,
        DeepL,
    }

    /// A service the user can bring a key for. Facts read from the providers' own pages on Checked.
    public sealed class Provider
    {
        public string Id,
            Name,
            BaseUrl = "";
        public ApiKind Kind = ApiKind.OpenAi;
        public KeyUse Key = KeyUse.Required;
        public SpeechApi Speech; // null: translation only
        public ChatApi Chat; // null: not a chat service (DeepL)

        /// Free request that only a valid key passes.
        public string KeyTestPath = "/models";
        public string KeyPage = "",
            BillingPage = "";

        /// Text id of something the user must know before choosing it (Strings.ProviderNote).
        public string Note = "";
        public bool OnThisPc;
        public bool Translates => Chat != null || Kind == ApiKind.DeepL;

        public override string ToString() => Name;
    }

    public static class Providers
    {
        /// When prices and model names below were last compared with the providers' pages.
        public const string Checked = "2026-12-23";
        public const string Local = "local",
            None = "none",
            Custom = "custom";

        static Dictionary<string, object> With(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i < kv.Length; i += 2)
                d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        public static readonly Provider[] All =
        {
            new Provider
            {
                Id = "openai",
                Name = "OpenAI",
                BaseUrl = "https://api.openai.com/v1",
                KeyPage = "https://platform.openai.com/api-keys",
                BillingPage = "https://platform.openai.com/settings/organization/billing",
                Speech = new SpeechApi
                {
                    Model = "gpt-transcribe",
                    Format = "json",
                    LanguageField = "languages[]",
                    UsdPerHour = 0.27,
                },
                Chat = new ChatApi
                {
                    Model = "gpt-6-luna",
                    LengthField = "max_completion_tokens",
                    Temperature = false,
                    Extra = With("reasoning_effort", "none"),
                    UsdPerMillionIn = 0.10,
                    UsdPerMillionOut = 0.50,
                },
            },
            new Provider
            {
                Id = "openrouter",
                Name = "OpenRouter",
                BaseUrl = "https://openrouter.ai/api/v1",
                KeyTestPath = "/key", // its /models answers without a key
                KeyPage = "https://openrouter.ai/settings/keys",
                BillingPage = "https://openrouter.ai/settings/credits",
                Speech = new SpeechApi { Model = "openai/whisper-large-v3-turbo", UsdPerHour = 0.04 },
                Chat = new ChatApi
                {
                    Model = "openai/gpt-6-luna",
                    Temperature = false,
                    Extra = With("reasoning_effort", "none"),
                    UsdPerMillionIn = 0.10,
                    UsdPerMillionOut = 0.50,
                },
            },
            new Provider
            {
                Id = "groq",
                Name = "Groq",
                BaseUrl = "https://api.groq.com/openai/v1",
                Note = "groq_free",
                KeyPage = "https://console.groq.com/keys",
                BillingPage = "https://console.groq.com/settings/billing",
                Speech = new SpeechApi
                {
                    Model = "whisper-large-v3-turbo",
                    UsdPerHour = 0.04,
                    MinBilledSeconds = 10,
                },
                Chat = new ChatApi
                {
                    Model = "openai/gpt-oss-20b",
                    LengthField = "max_completion_tokens",
                    MaxTokens = 1500,
                    Extra = With("reasoning_effort", "low", "include_reasoning", false),
                    UsdPerMillionIn = 0.17,
                    UsdPerMillionOut = 0.36,
                },
            },
            new Provider
            {
                Id = "anthropic",
                Name = "Anthropic",
                BaseUrl = "https://api.anthropic.com/v1",
                Kind = ApiKind.Anthropic,
                KeyPage = "https://platform.claude.com/settings/keys",
                BillingPage = "https://platform.claude.com/settings/billing",
                Chat = new ChatApi
                {
                    Path = "/messages",
                    Model = "claude-haiku-5-5",
                    Temperature = false,
                    Extra = With("thinking", With("type", "disabled")),
                    UsdPerMillionIn = 0.10,
                    UsdPerMillionOut = 0.50,
                },
            },
            new Provider
            {
                Id = "deepl",
                Name = "DeepL",
                BaseUrl = "https://api.deepl.com",
                Kind = ApiKind.DeepL,
                KeyTestPath = "/v2/usage",
                KeyPage = "https://www.deepl.com/your-account/keys",
                BillingPage = "https://www.deepl.com/your-account/subscription",
            },
            new Provider
            {
                Id = "gemini",
                Name = "Google Gemini",
                BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                Note = "gemini_free",
                KeyPage = "https://aistudio.google.com/apikey",
                BillingPage = "https://aistudio.google.com/usage",
                Chat = new ChatApi
                {
                    Model = "gemini-3.5-flash-lite",
                    MaxTokens = 1500,
                    Extra = With("reasoning_effort", "minimal"),
                    UsdPerMillionIn = 0.30,
                    UsdPerMillionOut = 2.50,
                },
            },
            new Provider
            {
                Id = "ollama",
                Name = "Ollama",
                BaseUrl = "http://localhost:11434/v1",
                Key = KeyUse.None,
                OnThisPc = true,
                Chat = new ChatApi { Extra = With("reasoning_effort", "none") },
            },
            new Provider
            {
                Id = "lmstudio",
                Name = "LM Studio",
                BaseUrl = "http://localhost:1234/v1",
                Key = KeyUse.Optional,
                OnThisPc = true,
                Chat = new ChatApi(),
            },
            new Provider
            {
                Id = Custom,
                Name = "",
                Key = KeyUse.Optional, // named in Strings
                Speech = new SpeechApi(),
                Chat = new ChatApi(),
            },
        };

        public static Provider Get(string id) => All.FirstOrDefault(p => p.Id == id);

        public static IEnumerable<Provider> ForSpeech => All.Where(p => p.Speech != null);
        public static IEnumerable<Provider> ForTranslation => All.Where(p => p.Translates);

        /// Under which name a key is stored. A key typed for one custom server is never sent to another.
        public static string KeyName(Config.ServiceChoice c)
        {
            if (c.Provider != Custom)
                return c.Provider ?? "";
            return Uri.TryCreate(c.BaseUrl, UriKind.Absolute, out var u) ? Custom + "@" + u.Authority.ToLowerInvariant() : Custom;
        }

        /// Null when the address may be used. Plain http would show keys and speech to the network, so it is accepted only
        /// for this PC and private networks.
        public static string AddressProblem(string baseUrl)
        {
            if (
                !Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var u)
                || (u.Scheme != "https" && u.Scheme != "http")
                || u.Host.Length == 0
            )
                return "address_invalid";
            if (u.UserInfo.Length > 0)
                return "address_invalid";
            return u.Scheme == "https" || IsLoopback(u) || IsPrivate(u) ? null : "address_not_secure";
        }

        public static bool IsLoopback(Uri u) => u.IsLoopback;

        /// What this service gets leaves the PC. By the address, not by the name: Ollama may run on another PC.
        public static bool Leaves(Config.ServiceChoice c) =>
            Get(c.Provider) is Provider p
            && !(Uri.TryCreate(string.IsNullOrEmpty(c.BaseUrl) ? p.BaseUrl : c.BaseUrl, UriKind.Absolute, out var u) && IsLoopback(u));

        static bool IsPrivate(Uri u)
        {
            if (!IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip))
                // a PC name on the local network
                return u.Host.IndexOf('.') < 0 || u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
            var b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }
    }
}
