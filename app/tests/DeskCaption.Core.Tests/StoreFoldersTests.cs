using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;
using Xunit;

namespace DeskCaption.Tests
{
    /// Where programs and models are kept, how models move to another folder, and what an update of the app does with them.
    public class StoreFoldersTests : IDisposable
    {
        readonly TempFolder models = new TempFolder(),
            app = new TempFolder(),
            other = new TempFolder();

        public void Dispose()
        {
            models.Dispose();
            app.Dispose();
            other.Dispose();
        }

        static Package Engine(string build) =>
            new Package
            {
                Id = "tool-x64",
                Name = "tool " + build,
                Kind = PackageKind.Engine,
                Files = new[]
                {
                    new ModelFile
                    {
                        Name = "tool.zip",
                        Size = 5,
                        Sha256 = build.PadRight(64, '0'),
                        Urls = new string[0],
                    },
                },
            };

        static Package Model(string id, params string[] files) =>
            new Package
            {
                Id = id,
                Name = id,
                Kind = PackageKind.Speech,
                Engine = "tool",
                Files = files
                    .Select(f => new ModelFile
                    {
                        Name = f,
                        Size = 3,
                        Sha256 = new string('0', 64),
                        Urls = new string[0],
                    })
                    .ToArray(),
            };

        Store New(string home = null) => new Store(home ?? models.Path, null, null, app.Path) { SpaceReserve = 0 };

        static void Put(Store s, Package p, string text = "abc")
        {
            Directory.CreateDirectory(s.Folder(p));
            if (p.Kind == PackageKind.Engine)
            {
                File.WriteAllText(Path.Combine(s.Folder(p), "tool.exe"), "x");
                File.WriteAllText(Path.Combine(s.Folder(p), "installed.txt"), "tool.exe");
            }
            else
                foreach (var f in p.Files)
                    File.WriteAllText(Path.Combine(s.Folder(p), f.Name), text);
        }

        [Fact]
        public void Programs_are_kept_in_the_users_own_folder_wherever_the_models_are()
        {
            var s = New();
            Assert.StartsWith(app.Path, s.Folder(Engine("aaaaaaaa")));
            Assert.StartsWith(app.Path, s.NoConfig);
            Assert.StartsWith(app.Path, s.ChecksFile);
            Assert.StartsWith(models.Path, s.Folder(Model("m", "a")));
        }

        [Fact]
        public void The_program_of_the_version_before_runs_until_the_new_one_has_arrived()
        {
            Package old = Engine("aaaaaaaa"),
                next = Engine("bbbbbbbb");
            var s = New();
            Assert.Null(s.EngineToRun(next));
            Put(s, old);
            Assert.False(s.Installed(next)); // still to download
            Assert.Equal(s.Folder(old), s.EngineToRun(next));
            var c = new Catalog { Packages = new[] { next } };
            Directory.CreateDirectory(s.NoConfig);
            Assert.Empty(s.Leftovers(c)); // neither the one in use nor the empty folder is offered for deletion
            s.RemoveOldEngines(next);
            Assert.True(s.Installed(old));
            Put(s, next);
            Assert.Equal(s.Folder(next), s.EngineToRun(next));
            s.RemoveOldEngines(next);
            Assert.False(Directory.Exists(s.Folder(old)));
            Assert.True(s.Installed(next));
        }

        [Fact]
        public void An_old_program_that_lost_files_is_not_used()
        {
            var s = New();
            Put(s, Engine("aaaaaaaa"));
            File.Delete(Path.Combine(s.Folder(Engine("aaaaaaaa")), "tool.exe"));
            Assert.Null(s.EngineToRun(Engine("bbbbbbbb")));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // written with \\?\ it looks like another drive: copied, not moved
        public void Models_move_to_another_folder(bool copied)
        {
            Package a = Model("a", "1.gguf", "2.gguf"),
                b = Model("b", "3.gguf"),
                none = Model("c", "4.gguf");
            var c = new Catalog { Packages = new[] { a, b, none } };
            var s = New();
            Put(s, a);
            Put(s, b);
            Directory.CreateDirectory(Path.Combine(s.Folder(b), "public"));
            File.WriteAllText(Path.Combine(models.Path, "somebody's file.txt"), "");
            string to = (copied ? @"\\?\" : "") + other["새 폴더"];
            var percent = new List<int>();
            s.MoveModels(to, c, percent.Add, CancellationToken.None);
            var moved = New(to);
            Assert.True(moved.Installed(a) && moved.Installed(b));
            Assert.False(moved.Installed(none));
            Assert.Equal(100, percent.Last());
            Assert.Equal(percent.OrderBy(x => x), percent);
            Assert.False(Directory.Exists(Path.Combine(models.Path, "models")));
            Assert.True(File.Exists(models["somebody's file.txt"]));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool DefineDosDevice(int flags, string drive, string folder);

        [Fact]
        public void The_same_folder_under_another_name_is_nothing_to_move()
        {
            var a = Model("a", "1.gguf");
            var s = New();
            Put(s, a);
            string drive = Enumerable.Range('G', 17).Select(c => (char)c + ":").Last(d => !Directory.Exists(d + "\\"));
            Assert.True(DefineDosDevice(0, drive, models.Path)); // what subst does
            try
            {
                string same = drive + "\\";
                Assert.True(New(same).Installed(a));
                s.MoveModels(same, new Catalog { Packages = new[] { a } }, _ => { }, CancellationToken.None);
                Assert.True(s.Installed(a) && New(same).Installed(a));
                Assert.Single(Directory.GetFileSystemEntries(models.Path));
            }
            finally
            {
                DefineDosDevice(2 | 4, drive, models.Path);
            }
        }

        [Fact]
        public void Models_do_not_move_into_a_folder_that_is_deleted_with_them()
        {
            var a = Model("a", "1.gguf");
            var s = New();
            Put(s, a);
            var e = Assert.Throws<ServiceException>(() =>
                s.MoveModels(
                    Path.Combine(s.Folder(a), "DeskCaption"),
                    new Catalog { Packages = new[] { a } },
                    _ => { },
                    CancellationToken.None
                )
            );
            Assert.Equal(ErrorCodes.FolderNotWritable, e.Code);
            Assert.True(s.Installed(a));
            Assert.Empty(Directory.GetDirectories(s.Folder(a)));
            // next to it is fine
            s.MoveModels(models["models\\DeskCaption"], new Catalog { Packages = new[] { a } }, _ => { }, CancellationToken.None);
            Assert.True(New(models["models\\DeskCaption"]).Installed(a));
        }

        [Fact]
        public void Only_what_the_app_put_there_is_offered_for_deletion()
        {
            var s = New();
            string engines = Path.GetDirectoryName(s.NoConfig);
            foreach (var d in new[] { "somebody's", ".new-0123", "tool-x64-aaaaaaaa", "no-config" })
                Directory.CreateDirectory(Path.Combine(engines, d));
            File.WriteAllText(Path.Combine(engines, "tool-x64-aaaaaaaa", "installed.txt"), "gone.exe");
            Directory.CreateDirectory(models["models\\somebody's models"]);
            Assert.Equal(
                new[] { ".new-0123", "tool-x64-aaaaaaaa" },
                s.Leftovers(new Catalog { Packages = new[] { Engine("bbbbbbbb") } }).Select(Path.GetFileName).OrderBy(x => x)
            );
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_move_that_fails_leaves_every_model_where_it_was(bool copied)
        {
            Package a = Model("a", "1.gguf"),
                b = Model("b", "2.gguf");
            var c = new Catalog { Packages = new[] { a, b } };
            var s = New();
            Put(s, a);
            Put(s, b);
            string to = (copied ? @"\\?\" : "") + other.Path;
            using (new FileStream(s.PathOf(b), FileMode.Open, FileAccess.Read, FileShare.None)) // a model that is in use
                Assert.ThrowsAny<IOException>(() => s.MoveModels(to, c, _ => { }, CancellationToken.None));
            Assert.True(s.Installed(a) && s.Installed(b));
            Assert.Empty(Directory.GetFiles(other.Path, "*", SearchOption.AllDirectories));

            using (var stop = new CancellationTokenSource())
                Assert.ThrowsAny<OperationCanceledException>(() => s.MoveModels(to, c, p => stop.Cancel(), stop.Token));
            Assert.True(s.Installed(a) && s.Installed(b));
            Assert.Empty(Directory.GetFiles(other.Path, "*", SearchOption.AllDirectories));
        }

        [Fact]
        public void Models_that_are_in_the_new_folder_already_are_kept()
        {
            var a = Model("a", "1.gguf");
            var s = New();
            Put(s, a, "old");
            Put(New(other.Path), a, "new");
            s.MoveModels(other.Path, new Catalog { Packages = new[] { a } }, _ => { }, CancellationToken.None);
            Assert.Equal("new", File.ReadAllText(New(other.Path).PathOf(a)));
            Assert.False(s.Installed(a));
        }

        [Fact]
        public void A_change_of_folder_does_not_lose_the_download_reports()
        {
            using (var pc = new FakeModels())
            using (var b = new Backend(new Settings { ModelHome = pc.Home }, "2.0.0", pc.Hardware, pc.Catalog, _ => { }, pc.Home))
            {
                var told = new List<string>();
                b.DownloadChanged += j =>
                {
                    lock (told)
                        told.Add(b.Store.Home);
                };
                b.UseFolder(other.Path);
                b.Downloads.Add(pc.Catalog.Require("speech-nano"));
                b.Downloads.Pause();
                Assert.Equal(new[] { other.Path }, told);
            }
        }

        [Fact]
        public void A_model_that_runs_may_still_need_a_newer_program()
        {
            using (var pc = new FakeModels("speech-nano"))
            using (var b = new Backend(new Settings { ModelHome = pc.Home }, "2.0.0", pc.Hardware, pc.Catalog, _ => { }, pc.Home))
            {
                var nano = pc.Catalog.Require("speech-nano");
                Assert.True(b.Installed(nano));
                Assert.False(b.NeedsDownload(nano));
                pc.Catalog.Require("llama-x64").Files = Engine("cccccccc").Files; // the catalog of the next version
                Directory.Move(pc.Engine, pc.Engine + "-aaaaaaaa");
                Assert.True(b.Installed(nano));
                Assert.True(b.NeedsDownload(nano));
            }
        }

        [Theory]
        [InlineData("local", "", false)]
        [InlineData("none", "", false)]
        [InlineData("openai", "", true)]
        [InlineData("ollama", "", false)]
        [InlineData("ollama", "http://127.0.0.1:11434/v1", false)]
        [InlineData("ollama", "http://192.168.0.7:11434/v1", true)]
        [InlineData("custom", "http://[::1]:8000/v1", false)]
        [InlineData("custom", "https://example.com/v1", true)]
        public void What_leaves_the_PC_is_told_by_the_address(string provider, string address, bool leaves) =>
            Assert.Equal(leaves, Providers.Leaves(new ServiceChoice { Provider = provider, BaseUrl = address }));

        [Fact]
        public void The_name_in_an_invite_is_one_short_line()
        {
            var t = new TeamServer
            {
                Host = "192.0.2.10",
                Token = "t",
                CertSha256 = new string('A', 64),
                Name = "Team\r\n\u202Eevil\u200B " + new string('x', 200),
            };
            string name = InviteCode.Decode(InviteCode.Encode(t)).Name;
            Assert.StartsWith("Team evil x", name);
            Assert.Equal(60, name.Length);
        }
    }

    public class WhisperFolderTests
    {
        [Fact]
        public async System.Threading.Tasks.Task A_library_in_the_model_folder_keeps_the_program_from_starting()
        {
            using (var pc = new FakeModels())
            {
                var model = new Package
                {
                    Id = "whisper",
                    Name = "whisper",
                    Kind = PackageKind.Speech,
                    Engine = "whisper",
                    Files = new[]
                    {
                        new ModelFile { Name = "w.bin", Size = 1 },
                    },
                };
                var c = new Catalog
                {
                    Packages = pc
                        .Catalog.Packages.Concat(
                            new[]
                            {
                                new Package
                                {
                                    Id = "whisper-x64",
                                    Name = "whisper test",
                                    Kind = PackageKind.Engine,
                                },
                                model,
                            }
                        )
                        .ToArray(),
                };
                var store = pc.Store;
                foreach (var p in new[] { "whisper-x64" })
                {
                    Directory.CreateDirectory(store.Folder(c.Require(p)));
                    File.WriteAllText(Path.Combine(store.Folder(c.Require(p)), "installed.txt"), "");
                }
                Directory.CreateDirectory(store.Folder(model));
                File.WriteAllText(store.PathOf(model), "x");
                File.WriteAllText(Path.Combine(store.Folder(model), "ggml-cpu-planted.dll"), "x");
                using (var m = new LocalModel(model, store, Devices.Cpu, pc.Hardware, null, c))
                    Assert.Equal(
                        ErrorCodes.ModelMissing,
                        (await Assert.ThrowsAsync<ServiceException>(() => m.EnsureAsync(CancellationToken.None))).Code
                    );
            }
        }
    }
}
