using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Platform;
using DeskCaption.Speech;

namespace DeskCaption.Models
{
    public sealed class InstallProgress
    {
        public Package Package;
        public DownloadState State;
        public bool Unpacking;

        /// Over all files of the package.
        public long Done,
            Total;
    }

    /// Models: {model folder}\models\{id}\{file}. Programs that run them: {app folder}\engines\{id}-{build}, always in the user's
    /// own profile, because other users of the PC may write to a model folder on another drive. A package counts as installed
    /// when its files are there with the right sizes; contents were verified when they arrived.
    public sealed class Store
    {
        public string Home { get; }
        readonly string engines;
        readonly Downloader downloader;
        readonly Action<string> log;
        public long SpaceReserve = 1L << 30; // left free for Windows

        /// <param name="engineHome">The app's own folder; null = the model folder.</param>
        public Store(string home, Downloader downloader = null, Action<string> log = null, string engineHome = null)
        {
            Home = string.IsNullOrEmpty(home) ? AppPaths.DefaultModelHome : home;
            try
            {
                Home = Path.GetFullPath(Home);
            }
            // CheckTarget explains it
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { }
            engines = Path.Combine(engineHome ?? Home, "engines");
            this.log = log ?? (_ => { });
            this.downloader = downloader ?? new Downloader(this.log);
        }

        public string Folder(Package p) =>
            p.Kind == PackageKind.Engine
                ? Path.Combine(engines, p.Id + (p.Files?.Length > 0 ? "-" + p.Files[0].Sha256.Substring(0, 8) : ""))
                : Path.Combine(Home, "models", p.Id);

        /// An empty folder, shown to the programs in place of the one where users keep their own settings.
        public string NoConfig => Path.Combine(engines, "no-config");

        /// What the tests on this PC found (CheckResults).
        public string ChecksFile => Path.Combine(Path.GetDirectoryName(engines), "checks.json");

        /// The program to run now: this version, or after an update of the app the one before it, until the new one has arrived.
        /// Null when there is none.
        public string EngineToRun(Package p)
        {
            if (Installed(p))
                return Folder(p);
            try
            {
                return Directory.Exists(engines)
                    ? Directory.GetDirectories(engines, p.Id + "-*").FirstOrDefault(d => Missing(d).Count == 0)
                    : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// Older versions of a program that is here in the present one. One that still runs stays until the next time.
        public void RemoveOldEngines(Package p)
        {
            if (!Installed(p))
                return;
            RemoveArchives(p);
            foreach (
                var d in Directory
                    .GetDirectories(engines, p.Id + "-*")
                    .Where(d => !string.Equals(d, Folder(p), StringComparison.OrdinalIgnoreCase))
            )
                try
                {
                    File.Delete(Marker(d));
                    Directory.Delete(d, true);
                    log("removed " + Path.GetFileName(d));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        public string PathOf(Package p, int file = 0) => Path.Combine(Folder(p), p.Files[file].Name);

        static string Marker(string folder) => Path.Combine(folder, "installed.txt");

        public bool Installed(Package p)
        {
            if (p.Kind == PackageKind.Engine)
                return File.Exists(Marker(Folder(p))) && MissingEngineFiles(p).Count == 0;
            return p.Files.All(f => Complete(Path.Combine(Folder(p), f.Name), f.Size));
        }

        static bool Complete(string path, long size)
        {
            var i = new FileInfo(path);
            return i.Exists && i.Length == size;
        }

        /// Program files that were there after unpacking and are gone now: removed by a virus scanner.
        public List<string> MissingEngineFiles(Package p) => Missing(Folder(p));

        static List<string> Missing(string folder)
        {
            try
            {
                return File.ReadAllLines(Marker(folder)).Where(n => n.Length > 0 && !File.Exists(Path.Combine(folder, n))).ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return new List<string> { "installed.txt" };
            } // gone or damaged
        }

        /// Bytes still to download, counting what earlier attempts left.
        public long Remaining(Package p) => Installed(p) ? 0 : p.Files.Sum(f => f.Size - Have(p, f));

        long Have(Package p, ModelFile f)
        {
            string path = Path.Combine(Folder(p), f.Name);
            if (p.Kind == PackageKind.Engine)
                path = ArchivePath(p, f);
            if (Complete(path, f.Size))
                return f.Size;
            var part = new FileInfo(path + ".part");
            return part.Exists ? Math.Min(part.Length, f.Size) : 0;
        }

        string ArchivePath(Package p, ModelFile f) => Path.Combine(engines, f.Name);

        // ---------------- checks before a download ----------------

        /// Throws when a folder cannot take these packages: no space, no write access, or a file system without large files.
        public void CheckTarget(IEnumerable<Package> packages)
        {
            foreach (
                var g in packages
                    .Where(p => !Installed(p))
                    .GroupBy(p => p.Kind == PackageKind.Engine ? Path.GetDirectoryName(engines) : Home, StringComparer.OrdinalIgnoreCase)
            )
                CheckFolder(g.Key, g.Sum(p => Remaining(p) + p.UnpackedSize), g.SelectMany(p => p.Files).Max(f => f.Size));
        }

        void CheckFolder(string folder, long need, long largest)
        {
            try
            {
                Directory.CreateDirectory(folder);
                string probe = Path.Combine(folder, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            catch (Exception e)
                when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                throw new ServiceException(ErrorCodes.FolderNotWritable, e.Message, inner: e);
            }
            long free = FreeSpace(folder);
            if (free >= 0 && free < need + SpaceReserve)
                throw new ServiceException(ErrorCodes.DiskFull, $"needed {need + SpaceReserve}, free {free}");
            if (largest >= 1L << 32 && FileSystem(folder).StartsWith("FAT", StringComparison.OrdinalIgnoreCase))
                throw new ServiceException(ErrorCodes.DiskFat32, "FAT32 cannot hold files over 4 GB");
        }

        public static long FreeSpace(string folder)
        {
            string at = folder;
            while (!Directory.Exists(at) && Path.GetDirectoryName(at) is string up)
                at = up;
            return GetDiskFreeSpaceEx(at, out ulong free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : -1;
        }

        static string FileSystem(string folder)
        {
            try
            {
                return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))).DriveFormat;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException)
            {
                return "";
            } // a network share
        }

        /// The folder is copied to the cloud: gigabytes of models would be uploaded.
        public static bool IsSynced(string folder)
        {
            string full = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            return new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
                .Select(Environment.GetEnvironmentVariable)
                .Any(d => !string.IsNullOrEmpty(d) && full.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetDiskFreeSpaceEx(string folder, out ulong freeToUser, out ulong total, out ulong free);

        // ---------------- install ----------------

        public async Task InstallAsync(Package p, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            if (Installed(p))
                return;
            CheckTarget(new[] { p });
            long before = 0;
            foreach (var f in p.Files)
            {
                string path = p.Kind == PackageKind.Engine ? ArchivePath(p, f) : Path.Combine(Folder(p), f.Name);
                if (!Complete(path, f.Size))
                {
                    long start = before;
                    var relay = new Relay(d =>
                        progress?.Report(
                            new InstallProgress
                            {
                                Package = p,
                                State = d.State,
                                Done = start + d.Done,
                                Total = p.Size,
                            }
                        )
                    );
                    await downloader.FetchAsync(f, path, relay, ct).ConfigureAwait(false);
                }
                before += f.Size;
            }
            if (p.Kind != PackageKind.Engine)
                return;
            progress?.Report(
                new InstallProgress
                {
                    Package = p,
                    Unpacking = true,
                    Done = p.Size,
                    Total = p.Size,
                }
            );
            await Task.Run(() => Unpack(p, ct), ct).ConfigureAwait(false);
        }

        sealed class Relay : IProgress<DownloadProgress>
        {
            readonly Action<DownloadProgress> a;

            public Relay(Action<DownloadProgress> a)
            {
                this.a = a;
            }

            public void Report(DownloadProgress v) => a(v);
        }

        /// Takes only the listed files out of verified archives, into a new folder that gets its final name when complete.
        void Unpack(Package p, CancellationToken ct)
        {
            string tmp = Path.Combine(engines, ".new-" + Guid.NewGuid().ToString("N")),
                folder = Folder(p);
            Directory.CreateDirectory(tmp);
            try
            {
                var names = new List<string>();
                foreach (var f in p.Files)
                    using (var zip = ZipFile.OpenRead(ArchivePath(p, f)))
                        foreach (var e in zip.Entries)
                        {
                            ct.ThrowIfCancellationRequested();
                            // e.Name has no folders, so nothing can be written outside tmp
                            if (
                                e.Name.Length == 0
                                || e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                                || !p.Extract.Any(x => Matches(e.Name, x))
                                || names.Contains(e.Name)
                            )
                                continue;
                            using (var from = e.Open())
                                Save(Path.Combine(tmp, e.Name), from);
                            names.Add(e.Name);
                        }
                foreach (var x in p.Extract.Where(x => !x.Contains("*") && !names.Contains(x)))
                    throw new ServiceException(ErrorCodes.DownloadDamaged, x + " is not in the archive");
                Save(Marker(tmp), new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\r\n", names))));
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
                for (int i = 0; ; i++)
                    try
                    {
                        Directory.Move(tmp, folder);
                        break;
                    }
                    catch (IOException) when (i < 20)
                    {
                        Thread.Sleep(500);
                    } // a virus scanner reading the new files
                RemoveArchives(p);
                log($"unpacked {p.Id}: {names.Count} files");
            }
            catch (IOException e) when (Downloader.DiskFull(e))
            {
                throw new ServiceException(ErrorCodes.DiskFull, e.Message, inner: e);
            }
            catch (InvalidDataException e)
            {
                foreach (var f in p.Files)
                    File.Delete(ArchivePath(p, f)); // otherwise every start would fail on the same file
                throw new ServiceException(ErrorCodes.DownloadDamaged, e.Message, inner: e);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tmp))
                        Directory.Delete(tmp, true);
                }
                catch (IOException) { }
            }
        }

        /// On the disk before anything says that it is there, in case the power fails.
        static void Save(string path, Stream from)
        {
            using (var to = File.Create(path))
            {
                from.CopyTo(to);
                to.Flush(true);
            }
        }

        /// Not needed any more. One that a virus scanner still reads stays until the next start.
        void RemoveArchives(Package p)
        {
            foreach (var f in p.Files)
                try
                {
                    File.Delete(ArchivePath(p, f));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    log($"{f.Name} not deleted: {e.Message}");
                }
        }

        static bool Matches(string name, string pattern) =>
            pattern.EndsWith("*", StringComparison.Ordinal)
                ? name.StartsWith(pattern.TrimEnd('*'), StringComparison.OrdinalIgnoreCase)
                : string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase);

        // ---------------- files the user already has ----------------

        /// Takes files that match the catalog from a folder or a list of files (another PC, a USB stick). Returns the packages
        /// that became complete; names do not matter, contents do.
        public async Task<List<Package>> ImportAsync(
            IEnumerable<string> paths,
            IEnumerable<Package> wanted,
            IProgress<InstallProgress> progress,
            CancellationToken ct
        )
        {
            var files = paths
                .SelectMany(x => Directory.Exists(x) ? Directory.EnumerateFiles(x, "*", SearchOption.AllDirectories) : new[] { x })
                .Where(File.Exists)
                .ToList();
            var bySize = files.GroupBy(x => new FileInfo(x).Length).ToDictionary(g => g.Key, g => g.ToList());
            var done = new List<Package>();
            foreach (var p in wanted.Where(p => !Installed(p)))
            {
                CheckTarget(new[] { p });
                bool all = true;
                foreach (var f in p.Files)
                {
                    string to = p.Kind == PackageKind.Engine ? ArchivePath(p, f) : Path.Combine(Folder(p), f.Name);
                    if (Complete(to, f.Size))
                        continue;
                    bool found = false;
                    if (bySize.TryGetValue(f.Size, out var candidates))
                        foreach (var c in candidates)
                            if (
                                await Task.Run(
                                        () =>
                                            CopyVerified(
                                                c,
                                                to,
                                                f,
                                                d =>
                                                    progress?.Report(
                                                        new InstallProgress
                                                        {
                                                            Package = p,
                                                            State = DownloadState.Verifying,
                                                            Done = d,
                                                            Total = f.Size,
                                                        }
                                                    ),
                                                ct
                                            ),
                                        ct
                                    )
                                    .ConfigureAwait(false)
                            )
                            {
                                found = true;
                                break;
                            }
                    all &= found;
                }
                if (!all)
                    continue;
                if (p.Kind == PackageKind.Engine)
                    await Task.Run(() => Unpack(p, ct), ct).ConfigureAwait(false);
                done.Add(p);
            }
            return done;
        }

        /// Copies by content, so a "downloaded from the internet" mark stays behind once the hash proves the file.
        static bool CopyVerified(string from, string to, ModelFile f, Action<long> report, CancellationToken ct)
        {
            using (var s = File.OpenRead(from))
                if (Downloader.Hash(s, ct) != f.Sha256.ToLowerInvariant())
                    return false;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            try
            {
                Copy(from, to, report, ct);
            }
            catch (IOException e) when (Downloader.DiskFull(e))
            {
                throw new ServiceException(ErrorCodes.DiskFull, e.Message, inner: e);
            }
            if (File.Exists(to + ".part"))
                File.Delete(to + ".part");
            return true;
        }

        // ---------------- another folder ----------------

        /// Takes the downloaded models to another folder. Whatever goes wrong, they are complete in the old place until all of
        /// them are in the new one.
        public void MoveModels(string folder, Catalog c, Action<int> percent, CancellationToken ct)
        {
            var next = new Store(folder);
            if (string.Equals(next.Home, Home, StringComparison.OrdinalIgnoreCase))
                return;
            var models = c.Packages.Where(p => p.Kind != PackageKind.Engine && Directory.Exists(Folder(p))).ToList();
            var files = models
                .SelectMany(p =>
                    new DirectoryInfo(Folder(p))
                        .GetFiles()
                        .Select(f => (From: f.FullName, To: Path.Combine(next.Folder(p), f.Name), Size: f.Length))
                )
                .Where(f => !Complete(f.To, f.Size))
                .ToList();
            bool sameDrive = string.Equals(Path.GetPathRoot(Home), Path.GetPathRoot(next.Home), StringComparison.OrdinalIgnoreCase);
            long total = files.Sum(f => f.Size),
                done = 0;
            next.SpaceReserve = SpaceReserve;
            bool ours = !Directory.Exists(next.Home);
            next.CheckFolder(next.Home, sameDrive ? 0 : total, files.Count == 0 ? 0 : files.Max(f => f.Size));
            // one folder can have several names (subst, network drives, links): look for a file instead of comparing names
            string mark = ".here-" + Guid.NewGuid().ToString("N"),
                there = Path.Combine(next.Home, "models");
            Directory.CreateDirectory(there);
            File.WriteAllText(Path.Combine(there, mark), "");
            try
            {
                if (File.Exists(Path.Combine(Home, "models", mark)))
                    return; // the same folder: everything is there
                if (models.Any(p => Directory.EnumerateFiles(Folder(p), mark, SearchOption.AllDirectories).Any()))
                    // that one is deleted at the end
                    throw new ServiceException(ErrorCodes.FolderNotWritable, "the new folder is in the folder of a model");
            }
            finally
            {
                File.Delete(Path.Combine(there, mark));
                next.DropEmptyFolders(ours);
            }
            var arrived = new List<(string From, string To)>();
            try
            {
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(Path.GetDirectoryName(f.To));
                    if (File.Exists(f.To))
                        File.Delete(f.To); // a part of the same file from an earlier time
                    if (sameDrive)
                        File.Move(f.From, f.To);
                    else
                        Copy(f.From, f.To, n => percent((int)(100 * (done + n) / Math.Max(1, total))), ct);
                    arrived.Add((f.From, f.To));
                    done += f.Size;
                    percent((int)(100 * done / Math.Max(1, total)));
                }
            }
            catch (Exception e)
            {
                foreach (var (from, to) in arrived)
                    try
                    {
                        if (File.Exists(from))
                            File.Delete(to);
                        else
                            File.Move(to, from);
                    }
                    catch (Exception x) when (x is IOException || x is UnauthorizedAccessException)
                    {
                        log($"not moved back: {to}: {x.Message}");
                    }
                next.DropEmptyFolders(ours);
                if (e is IOException io && Downloader.DiskFull(io))
                    throw new ServiceException(ErrorCodes.DiskFull, e.Message, inner: e);
                throw;
            }
            foreach (var p in models)
                try
                {
                    Directory.Delete(Folder(p), true);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    log("old copy not deleted: " + e.Message);
                }
            DropEmptyFolders(true);
            log($"moved {models.Count} models to another folder");
        }

        void DropEmptyFolders(bool alsoHome)
        {
            var models = new DirectoryInfo(Path.Combine(Home, "models"));
            foreach (
                var d in (models.Exists ? models.GetDirectories() : new DirectoryInfo[0])
                    .Concat(new[] { models })
                    .Concat(alsoHome ? new[] { new DirectoryInfo(Home) } : new DirectoryInfo[0])
            )
                try
                {
                    if (d.Exists && !d.EnumerateFileSystemInfos().Any())
                        d.Delete();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        static void Copy(string from, string to, Action<long> report, CancellationToken ct)
        {
            string tmp = to + ".copy";
            try
            {
                using (var a = File.OpenRead(from))
                using (var b = File.Create(tmp))
                {
                    var buf = new byte[1 << 20];
                    long done = 0;
                    int n;
                    while ((n = a.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        b.Write(buf, 0, n);
                        report(done += n);
                    }
                    b.Flush(true);
                }
                if (File.Exists(to))
                    File.Delete(to);
                File.Move(tmp, to);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }

        // ---------------- removal ----------------

        public void Remove(Package p)
        {
            if (Directory.Exists(Folder(p)))
            {
                File.Delete(Marker(Folder(p))); // first: what is left after an error does not count as installed
                Directory.Delete(Folder(p), true);
            }
            if (p.Kind == PackageKind.Engine)
                foreach (var f in p.Files)
                foreach (var x in new[] { ArchivePath(p, f), ArchivePath(p, f) + ".part" })
                    if (File.Exists(x))
                        File.Delete(x);
            log("removed " + p.Id);
        }

        /// Ids of models that were in models.json once. Whoever takes one out adds it here, so that its files can still be deleted.
        static readonly string[] FormerModels = { };

        /// What the app put here and the catalog does not use any more, to offer for deletion. A folder it does not recognize as
        /// its own is somebody else's.
        public List<string> Leftovers(Catalog c)
        {
            var inUse = new HashSet<string>(
                c.Packages.Where(p => p.Kind == PackageKind.Engine).SelectMany(p => new[] { Folder(p), EngineToRun(p) }),
                StringComparer.OrdinalIgnoreCase
            );
            var programs = Directory.Exists(engines)
                ? Directory
                    .GetDirectories(engines)
                    .Where(d =>
                        !inUse.Contains(d) && (File.Exists(Marker(d)) || Path.GetFileName(d).StartsWith(".new-", StringComparison.Ordinal))
                    )
                : new string[0];
            return FormerModels.Select(id => Path.Combine(Home, "models", id)).Where(Directory.Exists).Concat(programs).ToList();
        }
    }
}
