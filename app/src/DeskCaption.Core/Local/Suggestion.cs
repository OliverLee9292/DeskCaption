using System;
using System.Collections.Generic;
using System.Linq;
using DeskCaption.Models;
using DeskCaption.Platform;

namespace DeskCaption.Local
{
    public enum Fit
    {
        Good,
        Slow,
        No,
    }

    /// A set of models the setup offers, and how well this PC suits it.
    public sealed class Suggestion
    {
        public Package Speech,
            Translation;
        public Fit Fit;

        /// Text id of the reason when Fit is not Good: "memory", "processor", "graphics".
        public string Why;

        public IEnumerable<Package> Packages(Catalog c, bool arm64, bool translate)
        {
            var models = new[] { Speech, translate ? Translation : null }.Where(p => p != null).ToList();
            return models.Select(m => c.EngineFor(m, arm64)).Distinct().Concat(models); // programs first: small, and the test needs them
        }

        public long DownloadSize(Store store, Catalog c, bool arm64, bool translate) => Packages(c, arm64, translate).Sum(store.Remaining);
    }

    /// Which models to offer, from what the PC has. Only a starting point: the test after the download decides whether they
    /// are fast enough and on which device they run.
    public static class Suggestions
    {
        const long GB = 1L << 30;

        /// The small set runs on nearly every PC, so it is always the first offer.
        public static Suggestion Standard(Hardware h, Catalog c, string spoken)
        {
            var s = new Suggestion { Speech = SpeechFor(c, spoken), Translation = c.Require("translate-small") };
            if (h.Memory > 0 && h.Memory < 5 * GB)
            {
                s.Fit = Fit.No;
                s.Why = "memory";
            } // Windows itself needs most of 4 GB
            else if (Discrete(h, 4) == null && h.Memory < 11 * GB)
            {
                s.Fit = Fit.Slow;
                s.Why = "memory";
            }
            else if (Discrete(h, 4) == null && h.Cores < 4)
            {
                s.Fit = Fit.Slow;
                s.Why = "processor";
            }
            return s;
        }

        /// Larger models: fewer errors, but only a graphics card with enough memory of its own keeps up with speech.
        public static Suggestion Accurate(Hardware h, Catalog c, string spoken)
        {
            var speech = SpeechFor(c, spoken);
            var s = new Suggestion
            {
                Speech = speech.Engine == "llama" ? c.Require("speech-large") : speech,
                Translation = c.Require("translate-large"),
            };
            if (Discrete(h, 11) == null)
            {
                s.Fit = Discrete(h, 10) != null ? Fit.Slow : Fit.No;
                s.Why = "graphics";
            } // both together take nearly 9 GB
            return s;
        }

        public static Package SpeechFor(Catalog c, string spoken) =>
            c.Require("speech-nano").Understands(spoken) ? c.Require("speech-nano") : c.Require("speech-whisper");

        static Gpu Discrete(Hardware h, int gigabytes) =>
            h.Vulkan ? h.Gpus.FirstOrDefault(g => !g.IsIntegrated && g.DedicatedMemory >= gigabytes * GB - GB / 4) : null;

        /// Devices worth testing for a model, best guess first: graphics cards, the processor, then a chip that shares the
        /// PC's memory, which is rarely faster than the processor and brings a driver that may fail.
        public static List<string> DevicesToTry(Package model, IEnumerable<Device> devices)
        {
            var fit =
                model.Engine == "llama"
                    ? devices.Where(d => d.Memory > model.Memory).OrderByDescending(d => d.Memory).ToList()
                    : new List<Device>();
            return fit.Where(d => !d.Integrated)
                .Select(d => d.Name)
                .Concat(new[] { Devices.Cpu })
                .Concat(fit.Where(d => d.Integrated).Select(d => d.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
