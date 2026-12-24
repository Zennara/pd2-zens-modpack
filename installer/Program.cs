using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ZensModpack
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            if (args.Contains("--silent")) return Silent(args).GetAwaiter().GetResult();
            using (var one = new Mutex(true, "ZensModpackSetup", out bool first))
            {
                // A newer copy of the installer waits for the old one to close.
                if (!first && !(args.Contains("--after-update") && Wait(one)))
                {
                    MessageBox.Show("Zen's Modpack Setup is already open.", "Zen's Modpack");
                    return 1;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Window(args));
                return 0;
            }
        }

        static bool Wait(Mutex m)
        {
            try { return m.WaitOne(15000); }
            catch (AbandonedMutexException) { return true; }   // The old copy closed without letting go. It is ours now.
        }

        public static string Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        /// <summary>Runs without a window and writes to --log. Used by the tests.</summary>
        static async Task<int> Silent(string[] args)
        {
            using (var log = new StreamWriter(Value(args, "--log")) { AutoFlush = true })
            {
                try
                {
                    var e = new Engine(Value(args, "--game")) { Cache = Value(args, "--cache") };
                    e.LatestUrl = Value(args, "--latest") ?? e.LatestUrl;
                    e.Log = s => { lock (log) log.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + s); };
                    var o = new Options { Hd = !args.Contains("--no-hd"), ReShade = args.Contains("--reshade"), KeepMods = args.Contains("--keep-mods"), FullCheck = args.Contains("--repair"), Wait = args.Contains("--wait") };
                    if (args.Contains("--uninstall")) e.Uninstall();
                    else if (args.Contains("--reset")) await e.ResetSettings(o);
                    else await e.Install(o);
                    e.Log("END failed=" + e.Failed.Count);
                    return e.Failed.Count == 0 ? 0 : 2;
                }
                catch (Exception x) { log.WriteLine("ERROR " + x); return 1; }
            }
        }
    }

    sealed class Window : Form
    {
        static readonly Color Back = Color.FromArgb(24, 14, 34), Panel = Color.FromArgb(40, 24, 56), Pink = Color.FromArgb(255, 60, 160), Cyan = Color.FromArgb(102, 255, 255);
        readonly TextBox folder = new TextBox { ReadOnly = true, BorderStyle = BorderStyle.FixedSingle };
        readonly CheckBox hd = Check("HD textures (1.8 GB download)"), reshade = Check("ReShade color effects (needs a bit more graphics power)"), move = Check("Move the mods I already have to a backup folder (recommended)");
        readonly Button main = Make("Install", true), browse = Make("Change"), reset = Make("Reset to Zen's settings"), remove = Make("Uninstall");
        readonly ProgressBar bar = new ProgressBar { Maximum = 1000 };
        readonly Label title = new Label { Text = "ZEN'S MODPACK", AutoSize = true }, step = new Label { AutoEllipsis = true }, sub = new Label { AutoSize = true };
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None };
        readonly string[] args;
        Engine engine;
        CancellationTokenSource stop;
        string latest;

        static CheckBox Check(string t) => new CheckBox { Text = t, AutoSize = true };
        static Button Make(string t, bool strong = false)
        {
            var b = new Button { Text = t, FlatStyle = FlatStyle.Flat, BackColor = strong ? Pink : Panel, ForeColor = strong ? Color.Black : Color.White };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        public Window(string[] args)
        {
            this.args = args;
            latest = Program.Value(args, "--latest");
            Text = "Zen's Modpack Setup";
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.None;
            float k = CreateGraphics().DpiX / 96f;
            int S(int n) => (int)(n * k);
            ClientSize = new Size(S(620), S(560));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Back;
            ForeColor = Color.White;
            title.Font = new Font("Segoe UI Black", 22);
            title.ForeColor = Pink;
            sub.ForeColor = Cyan;
            foreach (var t in new[] { folder, log }) { t.BackColor = Panel; t.ForeColor = Color.White; }
            log.Font = new Font("Segoe UI", 9);
            void Put(Control c, int x, int y, int w = 0, int h = 0) { c.Location = new Point(S(x), S(y)); if (w > 0) c.Size = new Size(S(w), S(h)); Controls.Add(c); }
            Put(title, 18, 12);
            Put(sub, 24, 60);
            Put(new Label { Text = "PAYDAY 2 folder", AutoSize = true }, 24, 92);
            Put(folder, 24, 116, 470, 26);
            Put(browse, 504, 115, 92, 28);
            Put(hd, 24, 156);
            Put(reshade, 24, 184);
            Put(move, 24, 212);
            Put(main, 24, 252, 180, 42);
            Put(reset, 214, 252, 220, 42);
            Put(remove, 444, 252, 152, 42);
            Put(step, 24, 308, 572, 22);
            Put(bar, 24, 334, 572, 12);
            Put(log, 24, 358, 572, 184);
            main.Font = new Font(Font, FontStyle.Bold);
            hd.Checked = move.Checked = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            browse.Click += (_, __) => { if (Is(browse)) Browse(); };
            main.Click += async (_, __) => { if (!Is(main)) return; if (stop != null) Stop(); else await Install(engine.Installed, false); };
            reset.Click += async (_, __) =>
            {
                if (Is(reset) && Ask("Put every setting back to Zen's? Your current settings are saved in the backup folder.")) await Run(e => e.ResetSettings(Chosen()), "Settings are back to Zen's.");
            };
            remove.Click += async (_, __) =>
            {
                if (Is(remove) && Ask("Remove Zen's Modpack and put your old mods and settings back?")) await Run(e => Task.Run(() => e.Uninstall()), "Zen's Modpack is removed.");
            };
            Shown += async (_, __) => await Begin();
            FormClosing += (_, e) =>
            {
                if (stop == null) return;
                // It closes by itself once the work has stopped at a safe point.
                e.Cancel = true;
                if (!engine.Moving && Ask("Stop? You can carry on later, nothing breaks.")) closing = true;
                if (closing || engine.Moving) Stop();
            };
        }

        static bool Is(Control c) => c.Tag is bool on && on;
        bool Ask(string q) => MessageBox.Show(this, q, "Zen's Modpack", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        void Stop()
        {
            if (engine.Moving) MessageBox.Show(this, "It is putting files in place right now. That only takes a moment, please wait.", "Zen's Modpack");
            else stop?.Cancel();
        }

        async Task Begin()
        {
            // The copy inside the game folder belongs to that game.
            var mine = Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath));
            var game = Program.Value(args, "--game") ?? (mine != null && Engine.IsGame(mine) ? mine : Engine.FindGames().FirstOrDefault());
            Use(game);
            if (engine == null) return;
            if (args.Contains("--no-hd")) hd.Checked = false; else if (args.Contains("--hd")) hd.Checked = true;
            if (args.Contains("--no-reshade")) reshade.Checked = false; else if (args.Contains("--reshade")) reshade.Checked = true;
            if (args.Contains("--keep-mods")) move.Checked = false;
            if (args.Contains("--update") || args.Contains("--repair")) await Install(args.Contains("--repair"), true);
        }

        void Use(string game)
        {
            if (game == null) { engine = null; folder.Text = ""; step.Text = "PAYDAY 2 was not found. Click Change and pick its folder."; }
            else
            {
                engine = new Engine(game);
                engine.LatestUrl = latest ?? engine.LatestUrl;
                folder.Text = engine.Game;
                if (engine.Installed) { hd.Checked = engine.State["options"].Bool("hd", true); reshade.Checked = engine.State["options"].Bool("reshade"); }
                step.Text = "";
            }
            Buttons();
        }

        void Buttons()
        {
            bool busy = stop != null, have = engine != null && engine.Installed;
            main.Text = busy ? "Stop" : have ? "Update / Repair" : "Install";
            // Windows draws switched-off text almost black, unreadable on this background, so it is dimmed by hand.
            void On(Control c, bool on, Color color) { c.ForeColor = on ? color : Color.FromArgb(130, 115, 145); c.Tag = on; if (c is CheckBox b) b.AutoCheck = on; }
            On(main, engine != null, Color.Black);
            foreach (var b in new Control[] { reset, remove }) On(b, have && !busy, Color.White);
            foreach (var b in new Control[] { hd, reshade, move, browse }) On(b, !busy, Color.White);
            move.Visible = !have;
            sub.Text = have ? "Installed version " + engine.State.Str("version") : "Not installed yet";
        }

        void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick your PAYDAY 2 folder", SelectedPath = folder.Text })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (Engine.IsGame(d.SelectedPath)) Use(d.SelectedPath);
                else MessageBox.Show(this, Engine.IsOldGame(d.SelectedPath) ? "This is the old 32-bit version of PAYDAY 2. Let Steam update the game first." : "PAYDAY2.exe is not in that folder.", "Zen's Modpack");
            }
        }

        Options Chosen() => new Options { Hd = hd.Checked, ReShade = reshade.Checked, KeepMods = !move.Checked };

        async Task Install(bool full, bool fromGame)
        {
            var o = Chosen();
            // The button checks every file, an update started from the game only what changed.
            o.FullCheck = full;
            o.Wait = fromGame;
            await Run(async e =>
            {
                await e.LoadLatest();
                var newer = args.Contains("--after-update") ? null : await e.NewerSetup();
                if (newer != null)
                {
                    var rest = $"{(full ? "--repair" : "--update")} --after-update --game \"{e.Game}\" {(o.Hd ? "--hd" : "--no-hd")} {(o.ReShade ? "--reshade" : "--no-reshade")}"
                        + (o.KeepMods ? " --keep-mods" : "") + (latest != null ? $" --latest \"{latest}\"" : "");
                    Process.Start(new ProcessStartInfo(newer, rest) { UseShellExecute = false });
                    leaving = true;
                    return;
                }
                await e.Install(o);
            }, "Done. Start PAYDAY 2 from Steam like always.");
        }
        bool leaving, closing;

        async Task Run(Func<Engine, Task> job, string finished)
        {
            stop = new CancellationTokenSource();
            engine = new Engine(engine.Game) { LatestUrl = engine.LatestUrl, Cancel = stop.Token };
            engine.Log = s => Later(() => log.AppendText((log.TextLength > 0 ? "\r\n" : "") + s.Replace("\n", "\r\n")));
            engine.Progress = (s, p) => Later(() =>
            {
                if (s != null) step.Text = s;
                if (p >= 0) bar.Value = (int)(1000 * p);
            });
            Buttons();
            string message = finished;
            var icon = MessageBoxIcon.Information;
            try
            {
                CheckAccess();
                var e = engine;
                await Task.Run(() => job(e));
                if (e.Failed.Count > 0)
                {
                    message = "Everything is installed except:\n\n" + string.Join("\n", e.Failed) + "\n\nTry again later. If it keeps failing, tell Zen.";
                    icon = MessageBoxIcon.Warning;
                }
                if (e.BackupMade != null) message += "\n\nYour old files are saved in:\n" + e.BackupMade;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { message = null; step.Text = "Stopped."; }
            catch (UnauthorizedAccessException x)
            {
                message = "Windows does not allow changes in the game folder. Right-click the installer, pick \"Run as administrator\", and try again.\n\n" + x.Message;
                icon = MessageBoxIcon.Warning;
            }
            catch (Exception x) { message = x is UserError ? x.Message : "Something went wrong:\n\n" + x.Message + "\n\nTell Zen what it says here."; icon = MessageBoxIcon.Warning; }
            stop = null;
            if (IsDisposed) return;
            if (leaving || closing) { Close(); return; }
            Use(engine.Game);
            if (message == null) return;
            step.Text = message.Split('\n')[0];
            MessageBox.Show(this, message, "Zen's Modpack", MessageBoxButtons.OK, icon);
        }

        void CheckAccess()
        {
            var probe = Path.Combine(engine.Game, "zens_modpack_write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }

        void Later(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }
    }
}
