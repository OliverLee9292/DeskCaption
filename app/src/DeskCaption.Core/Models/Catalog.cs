using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DeskCaption.Config;

namespace DeskCaption.Models
{
    /// One file to download: exact bytes from pinned addresses. The hash makes any source acceptable.
    public sealed class ModelFile
    {
        /// Plain ASCII name inside the package's folder: some engines cannot open other names.
        public string Name;
        public long Size;
        public string Sha256;

        /// Tried in this order.
        public string[] Urls = new string[0];
    }

    public enum PackageKind
    {
        Speech,
        Translation,
        Engine,
    }

    /// Something the app can install: a model or the program that runs models.
    public sealed class Package
    {
        public string Id,
            Name;
        public PackageKind Kind;
        public ModelFile[] Files = new ModelFile[0];

        /// For models: which engine runs it ("llama", "whisper").
        public string Engine = "";

        /// Zipped programs: files to take out of the archive, "*" allowed at the end or start; everything else stays out.
        public string[] Extract = new string[0];
        public long UnpackedSize;

        /// Memory it needs while running, processor or graphics.
        public long Memory;
        public string License,
            LicenseUrl,
            Publisher;

        /// Whisper codes the model understands; null = about 100.
        public string[] Languages;
        public long Size => Files.Sum(f => f.Size);

        public bool Understands(string language) => string.IsNullOrEmpty(language) || Languages == null || Languages.Contains(language);

        public override string ToString() => Id;
    }

    /// Everything the app may download, pinned by address, size and SHA-256 (models.json inside the program). New versions
    /// come with app updates, never by looking for "latest" on the user's PC.
    public sealed class Catalog
    {
        public Package[] Packages = new Package[0];

        public Package Get(string id) => Packages.FirstOrDefault(p => p.Id == id);

        public Package Require(string id) => Get(id) ?? throw new KeyNotFoundException("not in the catalog: " + id);

        public IEnumerable<Package> Speech => Packages.Where(p => p.Kind == PackageKind.Speech);
        public IEnumerable<Package> Translation => Packages.Where(p => p.Kind == PackageKind.Translation);

        public Package EngineFor(Package model, bool arm64) => Get(model.Engine + (arm64 ? "-arm64" : "-x64"));

        static Catalog builtIn;
        public static Catalog BuiltIn => builtIn ?? (builtIn = Load());

        static Catalog Load()
        {
            using (var r = new StreamReader(typeof(Catalog).Assembly.GetManifestResourceStream("models.json")))
                return Parse(r.ReadToEnd());
        }

        public static Catalog Parse(string json)
        {
            var list = new List<Package>();
            foreach (var o in Json.Object(json).List("packages").Cast<Dictionary<string, object>>())
            {
                var langs = o.List("languages").Cast<string>().ToArray();
                list.Add(
                    new Package
                    {
                        Id = o.Str("id"),
                        Name = o.Str("name"),
                        Kind = (PackageKind)Enum.Parse(typeof(PackageKind), o.Str("kind"), true),
                        Engine = o.Str("engine", ""),
                        Extract = o.List("extract").Cast<string>().ToArray(),
                        UnpackedSize = (long)o.Num("unpacked"),
                        Memory = (long)o.Num("memory"),
                        License = o.Str("license"),
                        LicenseUrl = o.Str("license_url"),
                        Publisher = o.Str("publisher"),
                        Languages = langs.Length == 0 ? null : langs,
                        Files = o.List("files")
                            .Cast<Dictionary<string, object>>()
                            .Select(f => new ModelFile
                            {
                                Name = f.Str("name"),
                                Size = (long)f.Num("size"),
                                Sha256 = f.Str("sha256"),
                                Urls = f.List("urls").Cast<string>().ToArray(),
                            })
                            .ToArray(),
                    }
                );
            }
            return new Catalog { Packages = list.ToArray() };
        }
    }
}
