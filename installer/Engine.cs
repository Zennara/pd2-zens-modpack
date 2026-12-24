using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZensModpack
{
    public sealed class Options
    {
        public bool Hd = true, ReShade, KeepMods, FullCheck, ResetSettings, Wait;
    }

    public sealed class UserError : Exception { public UserError(string m) : base(m) { } }

    public sealed class Engine
    {
        public const string DefaultLatest = "https://raw.githubusercontent.com/Zennara/pd2-zens-modpack/main/latest.json";
        const string Dir = "zens_modpack", Saves = "mods/saves";
        static readonly string[] NotMods = { "saves", "logs", "downloads" };

        public readonly string Game;
        public string LatestUrl = DefaultLatest, Cache;
        public Action<string> Log = _ => { };
        public Action<string, double> Progress = (_, __) => { };
        public CancellationToken Cancel = CancellationToken.None;
        public J Latest, Manifest, State;
        public readonly List<string> Failed = new List<string>();
        public string BackupMade;

        static readonly HttpClient Http = MakeClient();
        string home, work, tools;

        static HttpClient MakeClient()
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            System.Net.ServicePointManager.DefaultConnectionLimit = 16;
            var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (ZensModpack)");
            return c;
        }

        public Engine(string game)
        {
            Game = Path.GetFullPath(game).TrimEnd('\\');
            home = P(Dir);
            work = Path.Combine(home, "work");
            LoadState();
            LatestUrl = State.Str("latest", DefaultLatest);
        }

        // ---- Paths. Some mods hold paths over 260 characters, so every path gets the long form.

        static string Long(string p) => p.StartsWith(@"\\") ? p : @"\\?\" + p;
        static string Safe(string rel)
        {
            if (Path.IsPathRooted(rel) || rel.Contains(":") || rel.Split('/', '\\').Contains(".."))
                throw new UserError("The pack holds a bad path: " + rel);
            return rel.Replace('/', '\\');
        }
        string P(string rel) => rel == "" ? Long(Game) : Path.Combine(Long(Game), Safe(rel));
        static string In(string dir, string rel) => rel == "" ? dir : Path.Combine(dir, Safe(rel));
        static string Rel(string dir, string file) => file.Substring(dir.TrimEnd('\\').Length + 1).Replace('\\', '/');
        static string Plain(string p) => p.StartsWith(@"\\?\") ? p.Substring(4) : p;

        // ---- Finding the game

        public static IEnumerable<string> FindGames()
        {
            var libs = new List<string>();
            foreach (var v in new[] {
                Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null),
                Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) })
                if (v is string s && Directory.Exists(s)) libs.Add(Path.GetFullPath(s));
            foreach (var steam in libs.ToArray())
            {
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                foreach (var line in File.ReadAllLines(vdf))
                {
                    var part = line.Split('"');
                    if (part.Length > 3 && part[1] == "path") libs.Add(part[3].Replace(@"\\", @"\"));
                }
            }
            return libs.Select(l => Path.Combine(l, "steamapps", "common", "PAYDAY 2")).Where(IsGame).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public static bool IsGame(string dir) => File.Exists(Path.Combine(dir, "PAYDAY2.exe")) && Directory.Exists(Path.Combine(dir, "assets"));
        public static bool IsOldGame(string dir) => !IsGame(dir) && File.Exists(Path.Combine(dir, "payday2_win32_release.exe"));

        public string GameBuild()
        {
            var acf = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Game)) ?? "", "appmanifest_218620.acf");
            if (!File.Exists(acf)) return "";
            foreach (var line in File.ReadAllLines(acf))
            {
                var part = line.Split('"');
                if (part.Length > 3 && part[1].ToLowerInvariant() == "buildid") return part[3];
            }
            return "";
        }

        public bool GameRunning()
        {
            foreach (var p in Process.GetProcessesByName("PAYDAY2").Concat(Process.GetProcessesByName("payday2_win32_release")))
                using (p)
                {
                    try { if (string.Equals(Path.GetDirectoryName(p.MainModule.FileName), Game, StringComparison.OrdinalIgnoreCase)) return true; }
                    catch { return true; }   // It cannot be read, so it may be this one.
                }
            return false;
        }

        // ---- State

        /// <summary>True as soon as anything was changed, so a half done install can be finished or undone.</summary>
        public bool Installed => State["items"].Keys.Count > 0 || State["settings"].Keys.Count > 0 || State.List("backup").Count > 0;
        /// <summary>True while files are being moved. Closing the program then would leave the job half done.</summary>
        public volatile bool Moving;
        string StateFile => Path.Combine(home, "state.json");

        void LoadState()
        {
            State = null;
            foreach (var f in new[] { StateFile, StateFile + ".bak" })
            {
                try { if (File.Exists(f)) { State = J.Parse(File.ReadAllText(f)); break; } }
                catch (FormatException) { }
            }
            State = State ?? J.Obj();
            foreach (var k in new[] { "items", "settings", "options" }) if (State[k] == null) State[k] = J.Obj();
            if (State["backup"] == null) State["backup"] = J.Arr();
        }

        void SaveState() => WriteSafely(StateFile, State.ToString(), true);

        static void WriteSafely(string path, string text, bool keepOld = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".new", text, new UTF8Encoding(false));
            for (int go = 0; ; go++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(path + ".new", path, keepOld ? path + ".bak" : null);
                    else File.Move(path + ".new", path);
                    return;
                }
                // Virus scanners hold on to new files for a moment.
                catch (Exception e) when (go < 20 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(50); }
            }
        }

        // ---- Downloads

        async Task<byte[]> Get(string url)
        {
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
            {
                stop.CancelAfter(30000);
                using (var r = await Http.GetAsync(url, stop.Token).ConfigureAwait(false))
                {
                    r.EnsureSuccessStatusCode();
                    return await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        static string Hash(byte[] data) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(data)); }
        static string Hex(byte[] b) => string.Concat(b.Select(x => x.ToString("x2")));
        public static string HashFile(string path)
        {
            using (var h = SHA256.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan))
                return Hex(h.ComputeHash(f));
        }

        string UrlOf(J src) => src["asset"] != null ? Latest.Str("base") + src.Str("asset") : src.Str("url");

        public async Task LoadLatest()
        {
            try { Latest = J.Parse(Encoding.UTF8.GetString(await Get(LatestUrl).ConfigureAwait(false))); }
            catch (Exception e) when (!(e is UserError) && !Cancel.IsCancellationRequested) { throw new UserError("Could not reach the modpack's page. Check your internet connection and try again.\n(" + Root(e) + ")"); }
        }

        async Task LoadManifest()
        {
            if (Latest == null) await LoadLatest().ConfigureAwait(false);
            var m = Latest["manifest"];
            var packed = await Get(UrlOf(m)).ConfigureAwait(false);
            if (Hash(packed) != m.Str("sha256")) throw new UserError("The modpack's file list did not arrive in one piece. Try again.");
            using (var z = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress))
            using (var r = new StreamReader(z, Encoding.UTF8))
                Manifest = J.Parse(r.ReadToEnd());
            if (Manifest.Num("format") != 1) throw new UserError("This installer is too old for the newest modpack. Download the installer again.");
        }

        long done, total;
        void AddDone(long n) => Progress(null, total == 0 ? 0 : Math.Min(1, (double)Interlocked.Add(ref done, n) / total));

        /// <summary>Tries each source in turn. A download only counts when its hash is right.</summary>
        async Task<string> Download(J item)
        {
            string why = "no download link";
            foreach (var src in item.List("src"))
            {
                string sha = src.Str("sha256"), path = Path.Combine(work, "dl", sha.Substring(0, 24));
                if (Cache != null && File.Exists(Path.Combine(Cache, sha))) { File.Copy(Path.Combine(Cache, sha), path, true); AddDone(src.Num("size")); return path; }
                if (File.Exists(path) && HashFile(path) == sha) { AddDone(src.Num("size")); return path; }
                for (int go = 1; go <= 3; go++)
                {
                    Cancel.ThrowIfCancellationRequested();
                    long got = 0;
                    try
                    {
                        got = await Fetch(UrlOf(src), path + ".part", src.Num("size")).ConfigureAwait(false);
                        if (HashFile(path + ".part") != sha)
                        {
                            File.Delete(path + ".part");
                            AddDone(-got);
                            why = "the link now gives a different file";
                            break;
                        }
                        if (File.Exists(path)) File.Delete(path);
                        File.Move(path + ".part", path);
                        return path;
                    }
                    catch (Exception e) when (!Cancel.IsCancellationRequested && (e is HttpRequestException || e is IOException || e is OperationCanceledException))
                    {
                        why = Root(e);
                        if (e is HttpRequestException && why.Contains("404")) break;
                        await Task.Delay(2000 * go, Cancel).ConfigureAwait(false);
                    }
                }
            }
            throw new UserError(why);
        }

        async Task<long> Fetch(string url, string part, long size)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have >= size) { File.Delete(part); have = 0; }
            var ask = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) ask.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            using (var slow = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
            {
                slow.CancelAfter(60000);
                using (var r = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, slow.Token).ConfigureAwait(false))
                {
                    slow.CancelAfter(Timeout.Infinite);
                    return await Receive(r, part, size, have).ConfigureAwait(false);
                }
            }
        }

        async Task<long> Receive(HttpResponseMessage r, string part, long size, long have)
        {
            {
                if (have > 0 && r.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0;
                r.EnsureSuccessStatusCode();
                long counted = 0;
                try
                {
                    using (var from = await r.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write))
                    {
                        var buf = new byte[1 << 17];
                        while (true)
                        {
                            // A link that stops sending for a minute counts as failed and is tried again.
                            var read = from.ReadAsync(buf, 0, buf.Length, Cancel);
                            if (await Task.WhenAny(read, Task.Delay(60000, Cancel)).ConfigureAwait(false) != read)
                            {
                                var _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                                Cancel.ThrowIfCancellationRequested();
                                throw new IOException("the download stopped");
                            }
                            int n = await read.ConfigureAwait(false);
                            if (n == 0) break;
                            to.Write(buf, 0, n);
                            have += n;
                            counted += n;
                            AddDone(n);
                            if (have > size) break;   // Not the file we want, no need to load the rest.
                        }
                    }
                }
                catch { AddDone(-counted); throw; }
                return counted;
            }
        }

        static string Root(Exception e) { while (e.InnerException != null) e = e.InnerException; return e.Message; }

        // ---- Making a mod folder from its download

        string SevenZip()
        {
            if (tools != null) return tools;
            var dir = Path.Combine(work, "7z");
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "7z.exe", "7z.dll" })
                using (var from = typeof(Engine).Assembly.GetManifestResourceStream(name))
                using (var to = File.Create(Path.Combine(dir, name)))
                    from.CopyTo(to);
            return tools = Plain(Path.Combine(dir, "7z.exe"));
        }

        void Unpack(string archive, string to)
        {
            var info = new ProcessStartInfo(SevenZip(), $"x -y -bd -bso0 -bsp0 -o\"{Plain(to)}\" \"{Plain(archive)}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var p = Process.Start(info))
            {
                var err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new UserError("could not unpack it: " + err.Trim());
            }
        }

        static readonly Encoding Latin = Encoding.GetEncoding(28591);

        string Prepare(J item, string archive)
        {
            var id = item.Str("id");
            string x = In(Path.Combine(work, "x"), id), ready = In(Path.Combine(work, "ready"), id);
            Wipe(x);
            Wipe(ready);
            Directory.CreateDirectory(x);
            Unpack(archive, x);
            var root = In(x, item.Str("inside"));
            if (item.Bool("only"))
            {
                // Only a few files of this archive are used.
                foreach (var op in item.List("ops")) MoveFile(In(root, op.Str("from")), In(root, op.Str("to")));
                foreach (var f in item.List("files")) MoveFile(In(root, f.Items[0].Text), In(ready, f.Items[0].Text));
            }
            else
            {
                foreach (var op in item.List("ops")) Apply(root, op);
                var keep = new HashSet<string>(item.List("files").Select(f => f.Items[0].Text), StringComparer.OrdinalIgnoreCase);
                foreach (var f in Files(root)) if (!keep.Contains(Rel(root, f))) Delete(f);
                Directory.CreateDirectory(Path.GetDirectoryName(ready));
                Directory.Move(root, ready);
            }
            Wipe(x);
            var bad = WrongFile(item, ready);
            if (bad != null) throw new UserError("a file came out wrong: " + bad);
            return ready;
        }

        static string WrongFile(J item, string dir) => item.List("files").FirstOrDefault(f =>
        {
            var p = In(dir, f.Items[0].Text);
            return !File.Exists(p) || HashFile(p) != f.Items[2].Text;
        })?.Items[0].Text;

        static void MoveFile(string from, string to)
        {
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (File.Exists(to)) Delete(to);
            File.Move(from, to);
        }

        static void Apply(string root, J op)
        {
            switch (op.Str("op"))
            {
                case "del": Delete(In(root, op.Str("path"))); break;
                case "move": MoveFile(In(root, op.Str("from")), In(root, op.Str("to"))); break;
                case "copy": File.Copy(In(root, op.Str("from")), In(root, op.Str("to")), true); break;
                case "edit":
                    var path = In(root, op.Str("path"));
                    var lines = (File.Exists(path) ? Latin.GetString(File.ReadAllBytes(path)) : "").Split('\n').ToList();
                    foreach (var e in op.List("lines"))
                    {
                        int at = int.Parse(e.Items[0].Text), count = int.Parse(e.Items[1].Text);
                        if (at + count > lines.Count) throw new UserError("an edit does not fit: " + op.Str("path"));
                        lines.RemoveRange(at, count);
                        lines.InsertRange(at, e.Items[2].Items.Select(l => l.Text));
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, Latin.GetBytes(string.Join("\n", lines)));
                    break;
                default: throw new UserError("This installer is too old for the newest modpack. Download the installer again.");
            }
        }

        static IEnumerable<string> Files(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories) : new string[0];

        static void Delete(string file)
        {
            if (!File.Exists(file)) return;
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        /// <summary>Deletes a folder the installer made. A link to another folder is removed, never followed.</summary>
        static void Wipe(string dir)
        {
            if (!Directory.Exists(dir)) return;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(dir, false); return; }
            foreach (var d in Directory.GetDirectories(dir)) Wipe(d);
            foreach (var f in Directory.GetFiles(dir)) Delete(f);
            File.SetAttributes(dir, FileAttributes.Directory);   // A read-only folder cannot be deleted.
            for (int go = 0; ; go++)
            {
                try { Directory.Delete(dir, false); return; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (go >= 20) throw new UserError("Windows says this folder is in use:\n" + Plain(dir) + "\n\nClose File Explorer and anything else that has it open, and try again. It carries on where it stopped.");
                    Thread.Sleep(150);
                }
            }
        }

        static void MoveDir(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            for (int go = 0; ; go++)
            {
                // Virus scanners hold on to new files for a moment.
                try { Directory.Move(from, to); return; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (go >= 20) throw new UserError("Windows says this folder is in use:\n" + Plain(from) + "\n\nClose File Explorer and anything else that has it open, and try again. It carries on where it stopped.");
                    Thread.Sleep(250);
                }
            }
        }

        // ---- Checking what is there

        static string Key(J item) => item["name"] != null ? item.Str("name") : item.Str("dir") + "/" + item.Str("folder");
        static string Where(J item) => (item.Str("dir") + "/" + item.Str("folder")).Trim('/');
        static string Title(J item) => item.Str("name", item.Str("folder"));

        /// <summary>True when every file is there and unchanged. The quick check trusts size and date.</summary>
        bool IsGood(J item, bool full)
        {
            var old = State["items"][Key(item)];
            if (old == null || old.Str("id") != item.Str("id")) return false;
            var dates = old["dates"];
            var dir = P(Where(item));
            foreach (var f in item.List("files"))
            {
                Cancel.ThrowIfCancellationRequested();
                var rel = f.Items[0].Text;
                var info = new FileInfo(In(dir, rel));
                if (!info.Exists || info.Length != long.Parse(f.Items[1].Text)) return false;
                if (!full && dates?[rel]?.Text == info.LastWriteTimeUtc.Ticks.ToString()) continue;
                if (HashFile(info.FullName) != f.Items[2].Text) return false;
            }
            return true;
        }

        bool Wanted(J item, Options o) => item.Str("group") == "core" || item.Str("group") == "hd" && o.Hd || item.Str("group") == "reshade" && o.ReShade;

        // ---- Install, update and repair are the same job: get from what is there to what the pack says.

        public async Task Install(Options o)
        {
            Directory.CreateDirectory(work);
            Progress("Checking for the newest version", 0);
            await LoadManifest().ConfigureAwait(false);
            var version = Manifest.Str("version");
            Log("Zen's Modpack " + version + (Installed ? ", you have " + State.Str("version") : ""));
            var build = GameBuild();
            if (build != "" && long.TryParse(build, out var b) && b < Manifest.Num("game_build"))
                Log("Your game looks older than the version this pack is made for. Let Steam update PAYDAY 2 before you play.");

            var items = Manifest.List("items").Where(i => Wanted(i, o)).ToList();
            var todo = new List<J>();
            for (int n = 0; n < items.Count; n++)
            {
                if (Installed) Progress("Checking " + Title(items[n]), (double)n / items.Count);
                if (!IsGood(items[n], o.FullCheck)) todo.Add(items[n]);
            }
            Log(todo.Count == 0 ? "All " + items.Count + " parts are up to date." : todo.Count + " of " + items.Count + " parts to install.");

            var ready = await PrepareAll(todo).ConfigureAwait(false);
            var needed = new[] { "SuperBLT loader", "mods/base", "mods/BeardLib" };
            if (todo.Count > 0 && ready.Count == 0 || State.Str("version") == "" && todo.Any(i => needed.Contains(Key(i)) && !ready.ContainsKey(Key(i))))
                throw new UserError("The most important downloads failed, so nothing was changed. Try again later.\n\nFailed: " + string.Join(", ", Failed.Take(8)));
            WaitForGame(o.Wait);
            Moving = true;
            State["latest"] = J.S(LatestUrl);
            State["options"]["hd"] = J.B(o.Hd);
            State["options"]["reshade"] = J.B(o.ReShade);
            Commit(items, todo, ready, o);
            ApplySettings(o);
            State["version"] = J.S(version);
            SaveState();
            var info = J.Obj();
            info["version"] = State["version"];
            info["latest"] = J.S(LatestUrl);
            info["failed"] = J.Arr(Failed.Select(J.S));
            info["folders"] = J.Arr(State["items"].Keys.Where(k => State["items"][k].Str("dir") != "").Select(J.S));
            WriteSafely(Path.Combine(home, "installed.json"), info.ToString());
            KeepSetup();
            Wipe(work);
            tools = null;
            Progress("Done", 1);
        }

        async Task<Dictionary<string, string>> PrepareAll(List<J> todo)
        {
            var ready = new ConcurrentDictionary<string, string>();
            Directory.CreateDirectory(Path.Combine(work, "dl"));
            if (todo.Count == 0) return new Dictionary<string, string>();
            SevenZip();
            total = todo.Sum(i => i.List("src")[0].Num("size"));
            done = 0;
            long files = todo.Sum(i => i.List("files").Sum(f => long.Parse(f.Items[1].Text)));
            long free = new DriveInfo(Path.GetPathRoot(Game)).AvailableFreeSpace, need = total + files + (1L << 30);
            Log($"Downloading {Size(total)}");
            if (free < need) throw new UserError($"Not enough space on {Path.GetPathRoot(Game)} This needs {Size(need)} free, there is {Size(free)}.");
            using (var gate = new SemaphoreSlim(5))
            using (var disk = new SemaphoreSlim(2))
                await Task.WhenAll(todo.OrderByDescending(i => i.List("src")[0].Num("size")).Select(async item =>
                {
                    try
                    {
                        // Left from an install that was stopped.
                        var before = In(Path.Combine(work, "ready"), item.Str("id"));
                        if (Directory.Exists(before) && await Task.Run(() => WrongFile(item, before)).ConfigureAwait(false) == null)
                        {
                            AddDone(item.List("src")[0].Num("size"));
                            ready[Key(item)] = before;
                            return;
                        }
                        string archive;
                        await gate.WaitAsync(Cancel).ConfigureAwait(false);
                        try { Progress("Downloading " + Title(item), -1); archive = await Download(item).ConfigureAwait(false); }
                        finally { gate.Release(); }
                        await disk.WaitAsync(Cancel).ConfigureAwait(false);
                        try { ready[Key(item)] = await Task.Run(() => Prepare(item, archive)).ConfigureAwait(false); }
                        finally { disk.Release(); }
                        Delete(archive);
                        Log("Ready: " + Title(item));
                    }
                    catch (Exception e) when (!Cancel.IsCancellationRequested && (e is UserError || e is IOException || e is UnauthorizedAccessException))
                    {
                        lock (Failed) Failed.Add(Title(item));
                        Log("FAILED: " + Title(item) + ": " + e.Message);
                    }
                })).ConfigureAwait(false);
            return new Dictionary<string, string>(ready);
        }

        static string Size(long n) => n >= 1L << 30 ? (n / (double)(1L << 30)).ToString("0.0") + " GB" : Math.Max(1, n >> 20) + " MB";

        void WaitForGame(bool wait)
        {
            if (!GameRunning()) return;
            if (!wait) throw new UserError("PAYDAY 2 is running. Close it and try again.");
            Log("Everything is ready. It installs when you close PAYDAY 2.");
            Progress("Waiting for you to close PAYDAY 2", 1);
            while (GameRunning()) { Cancel.ThrowIfCancellationRequested(); Thread.Sleep(1500); }
            Thread.Sleep(2000);
        }

        // ---- Backups. Written down before the move, so an interrupted install can still be undone.

        string backupDir;
        string BackupDir => backupDir ?? (backupDir = "backup/" + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));

        void Backup(string rel, bool copy = false, bool putBack = true)
        {
            string from = P(rel), store = BackupDir + "/" + rel, to = In(home, store);
            bool dir = Directory.Exists(from);
            if (!dir && !File.Exists(from)) return;
            if (putBack)
            {
                var e = J.Obj();
                e["from"] = J.S(rel);
                e["to"] = J.S(store);
                State["backup"].Items.Add(e);
                SaveState();
            }
            BackupMade = Plain(In(home, BackupDir));
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (dir) MoveDir(from, to);
            else if (copy)
            {
                // Under its final name only when complete, so half a copy never counts as a backup.
                File.Copy(from, to + ".part", true);
                if (File.Exists(to)) Delete(to);
                File.Move(to + ".part", to);
            }
            else File.Move(from, to);
        }

        bool Stored(J e) => File.Exists(In(home, e.Str("to"))) || Directory.Exists(In(home, e.Str("to")));
        J BackupOf(string rel) => State.List("backup").FirstOrDefault(e => string.Equals(e.Str("from"), rel, StringComparison.OrdinalIgnoreCase) && Stored(e));

        // Every step is written down before it happens. "id" stays empty until a part is completely in
        // place, so after a crash the next run knows which files are ours and does that part again.
        void Commit(List<J> items, List<J> todo, Dictionary<string, string> ready, Options o)
        {
            var managed = State["items"];
            if (!State.Bool("others_done"))
            {
                BackupOthers(o.KeepMods);
                State["others_done"] = J.B(true);
                SaveState();
            }
            Directory.CreateDirectory(P(Saves));
            int n = 0;
            foreach (var item in todo.Where(i => ready.ContainsKey(Key(i))))
            {
                Progress("Installing " + Title(item), (double)n++ / todo.Count);
                var old = managed[Key(item)];
                string from = ready[Key(item)], to = P(Where(item));
                var files = item.List("files").Select(f => f.Items[0].Text).ToList();
                if (item.Str("dir") == "")
                {
                    foreach (var f in files)
                    {
                        if (old?["dates"][f] != null || !File.Exists(P(f))) continue;
                        // Something new is where our file goes. The first copy ever kept is the one to put back.
                        Backup(f, false, BackupOf(f) == null);
                    }
                    Remember(item, old, from, false);
                    foreach (var f in files) MoveFile(In(from, f), P(f));
                }
                else
                {
                    if (Directory.Exists(to) && old == null) Backup(Where(item), false, BackupOf(Where(item)) == null);
                    if (Directory.Exists(to) && !IsLink(to))
                        // Files the mod made itself (caches, its own settings) come along.
                        foreach (var f in Files(to))
                        {
                            var rel = Rel(to, f);
                            if (old["dates"][rel] != null || File.Exists(In(from, rel))) continue;
                            Directory.CreateDirectory(Path.GetDirectoryName(In(from, rel)));
                            File.Copy(f, In(from, rel));
                        }
                    Remember(item, old, from, false);
                    Wipe(to);
                    MoveDir(from, to);
                }
                // Files of the old version that the new one no longer has.
                if (item.Str("dir") == "" && old != null)
                    foreach (var f in old["dates"].Keys.Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList()) RemoveLoose(managed[Key(item)], f);
                Remember(item, null, to, true);
            }
            // Parts that are no longer in the pack, or were switched off.
            var keep = new HashSet<string>(items.Select(Key));
            foreach (var key in managed.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                Log("Removed: " + key.Split('/').Last());
                RemoveItem(key);
            }
        }

        void Remember(J item, J old, string at, bool complete)
        {
            var s = J.Obj();
            s["id"] = complete ? item["id"] : J.S("");
            s["dir"] = item["dir"];
            s["where"] = J.S(Where(item));
            var dates = s["dates"] = J.Obj();
            if (old != null) foreach (var f in old["dates"].Keys) dates[f] = old["dates"][f];
            foreach (var f in item.List("files"))
                dates[f.Items[0].Text] = J.S(new FileInfo(In(at, f.Items[0].Text)).LastWriteTimeUtc.Ticks.ToString());
            State["items"][Key(item)] = s;
            SaveState();
        }

        static bool IsLink(string dir) => (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0;

        void RemoveItem(string key)
        {
            var managed = State["items"];
            var s = managed[key];
            var others = managed.Keys.Where(k => k != key).Select(k => managed[k]).ToList();
            if (s.Str("where") == "")
            {
                foreach (var f in s["dates"].Keys.ToList())
                {
                    if (others.Any(i => i.Str("where") == "" && i["dates"].Keys.Contains(f, StringComparer.OrdinalIgnoreCase))) continue;
                    RemoveLoose(s, f);
                }
            }
            else if (!others.Any(i => string.Equals(i.Str("where"), s.Str("where"), StringComparison.OrdinalIgnoreCase)))
            {
                var dir = P(s.Str("where"));
                if (Directory.Exists(dir) && !IsLink(dir))
                    // Files the player or the mod added are kept in the backup folder.
                    foreach (var f in Files(dir).Where(f => s["dates"][Rel(dir, f)] == null).ToList())
                        Backup(s.Str("where") + "/" + Rel(dir, f), false, false);
                Wipe(dir);
            }
            managed.Remove(key);
            SaveState();
        }

        /// <summary>Removes one of our files next to the game's exe and puts the player's own back.</summary>
        void RemoveLoose(J s, string f)
        {
            var path = P(f);
            Delete(path);
            s["dates"].Remove(f);
            SaveState();
            for (var d = Path.GetDirectoryName(path); d.Length > P("").Length && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d))
                Directory.Delete(d);
            PutBack(f);
        }

        void PutBack(string rel)
        {
            var e = BackupOf(rel);
            if (e != null)
            {
                string from = In(home, e.Str("to")), to = P(rel);
                if (File.Exists(to) || Directory.Exists(to)) Log("Left in the backup folder, something is in its place: " + rel);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    if (Directory.Exists(from)) MoveDir(from, to); else File.Move(from, to);
                }
            }
            State.List("backup").RemoveAll(b => string.Equals(b.Str("from"), rel, StringComparison.OrdinalIgnoreCase));
            SaveState();
        }

        void BackupOthers(bool keep)
        {
            var ours = new HashSet<string>(Manifest.List("items").Select(Where), StringComparer.OrdinalIgnoreCase);
            var clash = new HashSet<string>(Manifest.List("conflicts").Select(c => c.Text), StringComparer.OrdinalIgnoreCase);
            int moved = 0;
            foreach (var root in new[] { "mods", "assets/mod_overrides" })
            {
                if (!Directory.Exists(P(root))) continue;
                foreach (var path in Directory.GetDirectories(P(root)))
                {
                    var name = Path.GetFileName(path);
                    if (root == "mods" && NotMods.Contains(name.ToLowerInvariant())) continue;
                    var rel = root + "/" + name;
                    if (keep && !ours.Contains(rel) && !clash.Contains(name) && !SameMod(path)) continue;
                    Backup(rel);
                    moved++;
                }
            }
            // Other ways of loading SuperBLT would fight with ours.
            foreach (var f in new[] { "IPHLPAPI.dll" }) if (File.Exists(P(f))) { Backup(f); moved++; }
            if (moved > 0) Log("Your own mods moved to the backup folder: " + moved);
        }

        /// <summary>The same mod under another folder name would load twice.</summary>
        bool SameMod(string dir)
        {
            var txt = Path.Combine(dir, "mod.txt");
            if (!File.Exists(txt)) return false;
            if (modNames == null)
                modNames = new HashSet<string>(Manifest.List("names").Select(x => x.Text), StringComparer.OrdinalIgnoreCase);
            try { return modNames.Contains(J.Parse(File.ReadAllText(txt)).Str("name")); }
            catch (FormatException) { return false; }
        }
        HashSet<string> modNames;

        // ---- Settings

        static J Read(string kind, string text)
        {
            if (kind == "ini") return Settings.FromIni(text);
            if (kind == "file") return J.S(text);
            try { var d = J.Parse(text); return kind == "blt" ? Settings.FromBlt(d) : d; }
            catch (FormatException) { return null; }
        }

        void ApplySettings(Options o)
        {
            var known = State["settings"];
            int changed = 0;
            foreach (var s in Manifest.List("settings"))
            {
                string rel = s.Str("path"), kind = s.Str("kind"), path = P(rel);
                if (s.Str("group") == "reshade" && !o.ReShade)
                {
                    if (known[rel] != null) RemoveSetting(rel, true);
                    continue;
                }
                var next = Read(kind, s.Str("data"));
                var old = known[rel];
                var before = old == null || old.Text == "" ? null : Read(kind, old.Text);
                string now = File.Exists(path) ? File.ReadAllText(path) : null;
                var mine = now == null ? null : Read(kind, now);
                J result;
                if (old == null)
                {
                    if (now != null && BackupOf(rel) == null) Backup(rel, true);
                    // Empty: ours from here on, but not written yet.
                    known[rel] = J.S("");
                    SaveState();
                }
                if (before == null && mine != null && State.Str("version") != "" && s.Str("group") == "core" && !o.ResetSettings)
                    // New in the pack, but the player already had it: only fill in what is missing.
                    result = Settings.Merge(null, mine, next);
                else if (before == null || o.ResetSettings || mine == null)
                {
                    if (before != null && now != null) Backup(rel, true, false);
                    // SuperBLT's file also lists the player's own mods and keys, so those stay in it.
                    result = kind == "blt" ? Settings.Overlay(mine, next) : next;
                }
                else result = Settings.Merge(before, mine, next) ?? mine;
                if (mine == null || !J.Same(mine, result))
                {
                    WriteSafely(path, kind == "blt" ? Settings.ToBlt(result).ToString() : kind == "json" ? result.ToString() : kind == "ini" ? Settings.ToIni(result) : result.Text);
                    changed++;
                }
                known[rel] = s["data"];
                SaveState();
            }
            if (changed > 0) Log("Settings files written: " + changed);
        }

        void RemoveSetting(string rel, bool keepCopy)
        {
            if (keepCopy) Backup(rel, true, false);
            Delete(P(rel));
            State["settings"].Remove(rel);
            SaveState();
            PutBack(rel);
        }

        public async Task ResetSettings(Options o)
        {
            if (GameRunning()) throw new UserError("PAYDAY 2 is running. Close it and try again.");
            await LoadManifest().ConfigureAwait(false);
            o.ResetSettings = Moving = true;
            o.ReShade = State["options"].Bool("reshade");
            ApplySettings(o);
            Progress("Done", 1);
        }

        // ---- Uninstall

        public void Uninstall()
        {
            if (GameRunning()) throw new UserError("PAYDAY 2 is running. Close it and try again.");
            Moving = true;
            foreach (var key in State["items"].Keys.ToList())
            {
                Progress("Removing " + key.Split('/').Last(), 0.3);
                RemoveItem(key);
            }
            foreach (var rel in State["settings"].Keys.ToList()) RemoveSetting(rel, false);
            foreach (var rel in State.List("backup").Select(e => e.Str("from")).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                Progress("Putting back " + rel.Split('/').Last(), 0.7);
                PutBack(rel);
            }
            Wipe(work);
            foreach (var f in new[] { "installed.json", "state.json", "state.json.bak" }) Delete(Path.Combine(home, f));
            var left = Path.Combine(home, "backup");
            if (!Files(left).Any()) Wipe(left);
            else Log("Some copies of settings and files that mods made are still in " + Plain(left));
            Log("Zen's Modpack is removed and your old mods are back.");
            Progress("Done", 1);
        }

        // ---- The installer itself

        static string Me => typeof(Engine).Assembly.Location;
        string SetupFile => Path.Combine(home, "ZensModpackSetup.exe");

        /// <summary>Keeps a copy with the game, the in-game update button starts that one.</summary>
        void KeepSetup()
        {
            if (string.Equals(Long(Me), SetupFile, StringComparison.OrdinalIgnoreCase)) return;
            for (int go = 0; go < 10; go++)
            {
                try { File.Copy(Me, SetupFile, true); return; }
                catch (IOException) { Thread.Sleep(500); }
            }
        }

        /// <summary>Downloads a newer installer when there is one. Returns its path, or null.</summary>
        public async Task<string> NewerSetup()
        {
            var i = Latest["installer"];
            if (i == null || i.Str("sha256") == HashFile(Me)) return null;
            if (!Version.TryParse(i.Str("version"), out var v) || v <= typeof(Engine).Assembly.GetName().Version) return null;
            var data = await Get(UrlOf(i)).ConfigureAwait(false);
            if (Hash(data) != i.Str("sha256")) return null;
            Directory.CreateDirectory(home);
            var path = Path.Combine(home, "ZensModpackSetup.new.exe");
            File.WriteAllBytes(path, data);
            return Plain(path);
        }
    }
}
