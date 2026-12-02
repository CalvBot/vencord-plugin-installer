// Vencord Plugin Installer
// SPDX-License-Identifier: GPL-3.0-or-later
//
// Vencord has no way to load a plugin from a file: every plugin is compiled into Vencord itself.
// This program does that on the user's own PC, so nobody has to hand out a ready-made Vencord
// build. It downloads Node.js (to its own folder, nothing is installed), Vencord's source and the
// source of the chosen plugins, builds Vencord with them, and puts the result where an installed
// Vencord loads its files from.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VencordPluginInstaller
{
    /// <summary>One entry of plugins.json</summary>
    public class Plugin
    {
        /// <summary>The plugin's name in Vencord's settings</summary>
        public string name;
        /// <summary>Folder it gets under src/userplugins</summary>
        public string folder;
        /// <summary>GitHub "owner/repo" whose src folder is the plugin</summary>
        public string repo;
        public string branch;
        public string description;
        /// <summary>Names the plugin had before a rename, so it stays ticked for people who installed it under one</summary>
        public List<string> was;

        public bool IsValid() =>
            Regex.IsMatch(name ?? "", @"^[A-Za-z0-9_]{1,40}$") &&
            Regex.IsMatch(folder ?? "", @"^[A-Za-z0-9_-]{1,40}$") &&
            Regex.IsMatch(repo ?? "", @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") &&
            Regex.IsMatch(branch ?? "", @"^[A-Za-z0-9_./-]{1,60}$") && !branch.Contains("..");
    }

    /// <summary>A problem to show the user as it is, without a stack trace</summary>
    public class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    public class Installer
    {
        // The Node.js build that is downloaded, and the SHA-256 of its zip from nodejs.org's
        // SHASUMS256.txt. A download that doesn't match is refused.
        const string NodeVersion = "v22.23.5";
        const string NodeSha256 = "4a191082e9706866830379d577d2cc8a50c776fcd9436a8d061b063ed0d9a0e3";
        const string IndexUrl = "https://raw.githubusercontent.com/CalvBot/vencord-plugin-installer/main/plugins.json";
        /// <summary>The files Discord loads from Vencord's folder. The LEGAL ones are license notices.</summary>
        static readonly string[] DistFiles = { "patcher.js", "preload.js", "renderer.js", "renderer.css", "patcher.js.LEGAL.txt", "renderer.js.LEGAL.txt" };
        static readonly string[] DiscordNames = { "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment" };

        /// <summary>Where an installed Vencord loads its files from</summary>
        public string Dist = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vencord", "dist");
        public string Settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vencord", "settings", "settings.json");
        /// <summary>This program's own folder: Node.js, download cache, the build, backups, the log</summary>
        public string Work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VencordPluginInstaller");

        public Action<string> Log = _ => { };
        /// <summary>What is happening now, and how far along (0 to 100)</summary>
        public Action<string, int> Status = (_, __) => { };

        string NodeDir => Path.Combine(Work, "node", "node-" + NodeVersion + "-win-x64");
        string InstalledFile => Path.Combine(Work, "installed.json");

        public bool VencordInstalled => File.Exists(Path.Combine(Dist, "patcher.js"));

        /// <summary>The plugin list: the newest from GitHub, or the one built into this exe when offline.</summary>
        public List<Plugin> LoadIndex()
        {
            string json = null;
            try
            {
                var req = Request(IndexUrl);
                req.Timeout = 6000;
                using (var res = req.GetResponse())
                using (var reader = new StreamReader(res.GetResponseStream(), Encoding.UTF8)) json = reader.ReadToEnd();
            }
            catch (Exception e)
            {
                Log("Could not get the newest plugin list (" + e.Message + "), using the built-in one.");
            }
            List<Plugin> list = null;
            try { if (json != null) list = Parse(json); } catch (Exception) { }
            if (list == null || list.Count == 0)
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("plugins.json"))
                using (var reader = new StreamReader(s, Encoding.UTF8)) list = Parse(reader.ReadToEnd());
            }
            return list;
        }

        static List<Plugin> Parse(string json) =>
            new JavaScriptSerializer().Deserialize<List<Plugin>>(json).Where(p => p != null && p.IsValid()).ToList();

        /// <summary>Names of the plugins the last install put in</summary>
        public HashSet<string> LastInstalled()
        {
            try { return new HashSet<string>(new JavaScriptSerializer().Deserialize<List<string>>(File.ReadAllText(InstalledFile))); }
            catch (Exception) { return new HashSet<string>(); }
        }

        public bool DiscordRunning() => DiscordNames.Any(n => Process.GetProcessesByName(n).Length > 0);

        /// <summary>Builds Vencord with the given plugins and installs it. Returns what to tell the user.</summary>
        public string Run(List<Plugin> plugins, bool restartDiscord)
        {
            if (plugins.Count == 0) throw new UserError("Pick at least one plugin.");
            if (!VencordInstalled)
                throw new UserError("Vencord isn't installed yet.\n\nInstall it from https://vencord.dev/download first, open Discord once, then run this again.");
            Directory.CreateDirectory(Work);

            // 1. Node.js, kept between runs
            string node = Path.Combine(NodeDir, "node.exe");
            if (!File.Exists(node))
            {
                string zip = Path.Combine(Work, "node.zip");
                Download("https://nodejs.org/dist/" + NodeVersion + "/node-" + NodeVersion + "-win-x64.zip", zip, "Downloading Node.js", 0, 20);
                if (!string.Equals(Sha256(zip), NodeSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(zip);
                    throw new UserError("The Node.js download doesn't match the expected file, so it wasn't used. Try again.");
                }
                Status("Unpacking Node.js", 20);
                Remove(Path.Combine(Work, "node"));
                ZipFile.ExtractToDirectory(zip, Path.Combine(Work, "node"));
                File.Delete(zip);
            }

            // 2. Vencord's source, fresh every time
            string build = Path.Combine(Work, "build");
            Remove(build);
            Directory.CreateDirectory(build);
            string vencordZip = Path.Combine(build, "vencord.zip");
            Download("https://github.com/Vendicated/Vencord/archive/refs/heads/main.zip", vencordZip, "Downloading Vencord's source", 25, 35);
            ZipFile.ExtractToDirectory(vencordZip, build);
            File.Delete(vencordZip);
            string vencord = Directory.GetDirectories(build).Single();
            string userplugins = Path.Combine(vencord, "src", "userplugins");
            Directory.CreateDirectory(userplugins);

            // 3. The plugins: each repo's src folder becomes a folder under src/userplugins
            int n = 0;
            foreach (var p in plugins)
            {
                if (!p.IsValid()) throw new UserError("The plugin list has a broken entry: " + p.name);
                string zip = Path.Combine(build, "plugin.zip");
                string unpacked = Path.Combine(build, "plugin");
                Download("https://github.com/" + p.repo + "/archive/refs/heads/" + p.branch + ".zip", zip, "Downloading " + p.name, 35 + 10 * n / plugins.Count, 35 + 10 * (n + 1) / plugins.Count);
                ZipFile.ExtractToDirectory(zip, unpacked);
                string src = Path.Combine(Directory.GetDirectories(unpacked).Single(), "src");
                if (!Directory.Exists(src)) throw new UserError(p.name + " has no src folder in " + p.repo + ".");
                CopyDirectory(src, Path.Combine(userplugins, p.folder));
                File.Delete(zip);
                Remove(unpacked);
                n++;
            }

            // 4. Build. Only this copy of Node.js is on PATH, so the result doesn't depend on what the PC has.
            var env = new Dictionary<string, string>
            {
                ["PATH"] = NodeDir + ";" + Environment.SystemDirectory + ";" + Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                ["COREPACK_HOME"] = Path.Combine(Work, "corepack"),
                ["COREPACK_ENABLE_DOWNLOAD_PROMPT"] = "0",
                ["CI"] = "true",
                // Vencord asks git for these; its source came as a zip, so there is no git here
                ["VENCORD_HASH"] = VencordCommit(),
                ["VENCORD_REMOTE"] = "Vendicated/Vencord",
            };
            Status("Downloading what Vencord is built from", 45);
            string corepack = Path.Combine(NodeDir, "node_modules", "corepack", "dist", "corepack.js");
            Exec(node, Quote(corepack) + " pnpm install --frozen-lockfile --store-dir " + Quote(Path.Combine(Work, "store")), vencord, env, "Getting Vencord's parts failed.");
            Status("Building Vencord with your plugins", 80);
            // Vencord's own updater is off in this build: it would replace it with plain Vencord
            Exec(node, "--require=./scripts/suppressExperimentalWarnings.js scripts/build/build.mjs --disable-updater", vencord, env, "Building Vencord failed.");
            string built = Path.Combine(vencord, "dist");
            foreach (string f in DistFiles.Take(4))
                if (!File.Exists(Path.Combine(built, f))) throw new UserError("The build didn't produce " + f + ".");

            // 5. Install. Discord reads these files only when it starts.
            Status("Installing", 90);
            var closed = restartDiscord ? CloseDiscord() : new List<string>();
            string backup = Path.Combine(Work, "backup-dist");
            Remove(backup);
            CopyDirectory(Dist, backup);
            foreach (string f in DistFiles)
            {
                string from = Path.Combine(built, f);
                if (File.Exists(from)) File.Copy(from, Path.Combine(Dist, f), true);
            }
            File.WriteAllText(InstalledFile, new JavaScriptSerializer().Serialize(plugins.Select(p => p.name).ToList()));

            // A running Discord would write its own copy of the settings over ours
            bool enabled = !DiscordRunning() && Enable(plugins);
            foreach (string name in closed) StartDiscord(name);
            Remove(build);
            Status("Done", 100);

            string names = string.Join(", ", plugins.Select(p => p.name));
            if (closed.Count > 0 && enabled) return "Installed and switched on: " + names + ".\n\nDiscord is starting again.";
            if (enabled) return "Installed and switched on: " + names + ".\n\nOpen Discord to use them.";
            return "Installed: " + names + ".\n\nQuit Discord fully (right-click its icon next to the clock, Quit Discord) and open it again. Then switch the plugins on in Settings > Vencord > Plugins.";
        }

        /// <summary>The commit Vencord's source is at, shown in Vencord's settings. "custom" if GitHub won't say.</summary>
        string VencordCommit()
        {
            try
            {
                var req = Request("https://api.github.com/repos/Vendicated/Vencord/commits/main");
                req.Accept = "application/vnd.github.sha";
                req.Timeout = 6000;
                using (var res = req.GetResponse())
                using (var reader = new StreamReader(res.GetResponseStream()))
                {
                    string sha = reader.ReadToEnd().Trim();
                    if (Regex.IsMatch(sha, "^[0-9a-f]{40}$")) return sha.Substring(0, 7);
                }
            }
            catch (Exception) { }
            return "custom";
        }

        /// <summary>Switches the plugins on in Vencord's settings file, keeping a copy of the file first.</summary>
        bool Enable(List<Plugin> plugins)
        {
            try
            {
                if (!File.Exists(Settings)) return false;
                var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Settings, Encoding.UTF8));
                if (root == null) return false;
                if (!(root.TryGetValue("plugins", out object value) && value is Dictionary<string, object> all))
                    root["plugins"] = all = new Dictionary<string, object>();
                foreach (var p in plugins)
                {
                    if (!(all.TryGetValue(p.name, out object one) && one is Dictionary<string, object> entry))
                        all[p.name] = entry = new Dictionary<string, object>();
                    entry["enabled"] = true;
                }
                File.Copy(Settings, Path.Combine(Work, "settings-backup.json"), true);
                File.WriteAllText(Settings, json.Serialize(root), new UTF8Encoding(false));
                return true;
            }
            catch (Exception e)
            {
                Log("Could not switch the plugins on: " + e.Message);
                return false;
            }
        }

        /// <summary>Closes every running Discord and returns which ones were open.</summary>
        List<string> CloseDiscord()
        {
            var closed = new List<string>();
            foreach (string name in DiscordNames)
            {
                var running = Process.GetProcessesByName(name);
                if (running.Length == 0) continue;
                closed.Add(name);
                foreach (var p in running)
                {
                    try { p.Kill(); } catch (Exception) { }
                }
            }
            for (int i = 0; i < 50 && DiscordRunning(); i++) Thread.Sleep(200);
            return closed;
        }

        void StartDiscord(string name)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
                string update = Path.Combine(dir, "Update.exe");
                if (File.Exists(update))
                    Process.Start(new ProcessStartInfo(update, "--processStart " + name + ".exe") { UseShellExecute = false, WorkingDirectory = dir });
            }
            catch (Exception e)
            {
                Log("Could not start " + name + ": " + e.Message);
            }
        }

        static HttpWebRequest Request(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "VencordPluginInstaller";
            return req;
        }

        void Download(string url, string to, string what, int fromPercent, int toPercent)
        {
            Log(what + ": " + url);
            Status(what, fromPercent);
            try
            {
                using (var res = Request(url).GetResponse())
                using (var input = res.GetResponseStream())
                using (var output = File.Create(to))
                {
                    long total = res.ContentLength, done = 0;
                    var buffer = new byte[81920];
                    int read, last = -1;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        done += read;
                        int percent = total > 0 ? fromPercent + (int)((toPercent - fromPercent) * done / total) : fromPercent;
                        if (percent != last) Status(what, last = percent);
                    }
                }
            }
            catch (WebException e)
            {
                throw new UserError(what + " failed: " + e.Message + "\n\nCheck your internet connection and try again.");
            }
        }

        static string Sha256(string file)
        {
            using (var sha = SHA256.Create())
            using (var s = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        static string Quote(string s) => "\"" + s + "\"";

        void Exec(string file, string args, string cwd, Dictionary<string, string> env, string failure)
        {
            Log("> " + Path.GetFileName(file) + " " + args);
            var info = new ProcessStartInfo(file, args)
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var pair in env) info.EnvironmentVariables[pair.Key] = pair.Value;
            using (var p = new Process { StartInfo = info })
            {
                p.OutputDataReceived += (_, e) => { if (e.Data != null) Log(e.Data); };
                p.ErrorDataReceived += (_, e) => { if (e.Data != null) Log(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new UserError(failure + " The details are in the log:\n" + Path.Combine(Work, "install.log"));
            }
        }

        /// <summary>
        /// Deletes a folder through Windows' own rmdir. The build folder is full of links into the
        /// download cache, and rmdir removes a link without touching what it points to.
        /// </summary>
        static void Remove(string dir)
        {
            if (!Directory.Exists(dir)) return;
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c rmdir /s /q " + Quote(dir)) { UseShellExecute = false, CreateNoWindow = true }))
                p.WaitForExit();
            if (Directory.Exists(dir)) throw new UserError("Could not clear " + dir + ". Close anything using it and try again.");
        }

        static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(from)) CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
        }
    }

    public class MainForm : Form
    {
        readonly Installer installer = new Installer();
        readonly CheckedListBox list = new CheckedListBox();
        readonly CheckBox restart = new CheckBox();
        readonly Button install = new Button();
        readonly ProgressBar progress = new ProgressBar();
        readonly Label status = new Label();
        readonly TextBox log = new TextBox();
        readonly LinkLabel details = new LinkLabel();
        List<Plugin> plugins = new List<Plugin>();
        StreamWriter logFile;

        public MainForm()
        {
            Text = "Vencord Plugin Installer";
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(520, 400);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            var title = new Label { Text = "Add plugins to Vencord", Font = new Font("Segoe UI Semibold", 14f), AutoSize = true, Location = new Point(20, 16) };
            var intro = new Label
            {
                Text = "Vencord can't load plugin files, so this builds Vencord with the plugins you pick, here on your PC, and installs it. It takes a minute or two.",
                Location = new Point(22, 52), Size = new Size(476, 40),
            };
            list.Location = new Point(22, 100);
            list.Size = new Size(476, 110);
            list.CheckOnClick = true;
            list.IntegralHeight = false;
            restart.Text = "Close and reopen Discord when done, and switch the plugins on";
            restart.Checked = true;
            restart.AutoSize = true;
            restart.Location = new Point(22, 220);
            install.Text = "Install";
            install.Size = new Size(120, 34);
            install.Location = new Point(378, 250);
            install.Click += async (_, __) => await InstallClicked();
            status.Location = new Point(22, 258);
            status.Size = new Size(350, 20);
            progress.Location = new Point(22, 294);
            progress.Size = new Size(476, 14);
            details.Text = "Show details";
            details.AutoSize = true;
            details.Location = new Point(22, 316);
            details.LinkClicked += (_, __) => ToggleLog();
            var source = new LinkLabel { Text = "Source code", AutoSize = true, Location = new Point(420, 316) };
            source.LinkClicked += (_, __) => Process.Start("https://github.com/CalvBot/vencord-plugin-installer");
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Font = new Font("Consolas", 8.5f);
            log.Location = new Point(22, 342);
            log.Size = new Size(476, 180);
            log.Visible = false;
            ClientSize = new Size(520, 346);
            Controls.AddRange(new Control[] { title, intro, list, restart, install, status, progress, details, source, log });

            installer.Log = line => OnUi(() => AppendLog(line));
            installer.Status = (text, percent) => OnUi(() => { status.Text = text; progress.Value = Math.Max(0, Math.Min(100, percent)); });
            Load += async (_, __) => await LoadPlugins();
            FormClosing += (_, e) =>
            {
                if (!install.Enabled && list.Items.Count > 0 && MessageBox.Show(this, "The install is still running. Stop it?", Text, MessageBoxButtons.YesNo) == DialogResult.No) e.Cancel = true;
            };
        }

        void OnUi(Action action)
        {
            if (IsDisposed) return;
            try { if (InvokeRequired) BeginInvoke(action); else action(); } catch (Exception) { }
        }

        void AppendLog(string line)
        {
            try { logFile?.WriteLine(line); logFile?.Flush(); } catch (Exception) { }
            log.AppendText(line + Environment.NewLine);
        }

        void ToggleLog()
        {
            log.Visible = !log.Visible;
            details.Text = log.Visible ? "Hide details" : "Show details";
            ClientSize = new Size(520, log.Visible ? 536 : 346);
        }

        async Task LoadPlugins()
        {
            install.Enabled = false;
            status.Text = "Getting the plugin list";
            plugins = await Task.Run(() => installer.LoadIndex());
            var last = installer.LastInstalled();
            foreach (var p in plugins) list.Items.Add(p.name + "  -  " + p.description, last.Contains(p.name) || (p.was ?? new List<string>()).Any(last.Contains));
            status.Text = installer.VencordInstalled ? "" : "Vencord isn't installed yet.";
            install.Enabled = true;
        }

        async Task InstallClicked()
        {
            var chosen = plugins.Where((_, i) => list.GetItemChecked(i)).ToList();
            if (chosen.Count == 0)
            {
                MessageBox.Show(this, "Tick at least one plugin.\n\nTo go back to plain Vencord, run Vencord's own installer and choose Repair.", Text);
                return;
            }
            if (restart.Checked && installer.DiscordRunning() &&
                MessageBox.Show(this, "Discord will be closed and reopened at the end. If you're in a call, you'll drop out of it for a moment.\n\nContinue?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;

            install.Enabled = list.Enabled = restart.Enabled = false;
            try
            {
                Directory.CreateDirectory(installer.Work);
                logFile = new StreamWriter(Path.Combine(installer.Work, "install.log"), false, Encoding.UTF8);
                bool restartDiscord = restart.Checked;
                string result = await Task.Run(() => installer.Run(chosen, restartDiscord));
                MessageBox.Show(this, result, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (UserError e)
            {
                status.Text = "Not installed";
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception e)
            {
                AppendLog(e.ToString());
                status.Text = "Not installed";
                MessageBox.Show(this, "Something went wrong: " + e.Message + "\n\nNothing in Discord was changed unless the last step said \"Installing\". The details are in:\n" + Path.Combine(installer.Work, "install.log"), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                logFile?.Dispose();
                logFile = null;
                install.Enabled = list.Enabled = restart.Enabled = true;
            }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; // + TLS 1.3

            // For testing: --headless <plugin,plugin> [--dist <dir>] [--settings <file>] [--work <dir>]
            // runs an install without the window and without closing Discord.
            int headless = Array.IndexOf(args, "--headless");
            if (headless >= 0)
            {
                var installer = new Installer { Log = Console.WriteLine, Status = (text, percent) => Console.WriteLine("[" + percent + "%] " + text) };
                string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
                installer.Dist = Arg("--dist") ?? installer.Dist;
                installer.Settings = Arg("--settings") ?? installer.Settings;
                installer.Work = Arg("--work") ?? installer.Work;
                try
                {
                    var wanted = new HashSet<string>((headless + 1 < args.Length ? args[headless + 1] : "").Split(','), StringComparer.OrdinalIgnoreCase);
                    Console.WriteLine(installer.Run(installer.LoadIndex().Where(p => wanted.Contains(p.name)).ToList(), false));
                    return 0;
                }
                catch (Exception e)
                {
                    Console.WriteLine("FAILED: " + (e is UserError ? e.Message : e.ToString()));
                    return 1;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }
}
