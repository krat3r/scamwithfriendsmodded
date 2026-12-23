using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using ScamWYF.Setup;
using ScamWYF.Setup.Patching;

namespace Hotline.Installer
{
    /// <summary>Install, update and uninstall steps against one game folder.</summary>
    internal sealed class Setup
    {
        /// <summary>The Unity version the vendored unstripped libraries come from (third_party/ScamWYF.Setup.Core).</summary>
        public const string BundledUnityVersion = "6000.3.10f1";
        private const string SetupLogName = "hotline-setup.log";

        public const string PluginFolderName = "Hotline";
        /// <summary>Folder names earlier versions used; removed on install so two copies never load.</summary>
        private static readonly string[] LegacyPluginFolders = { "ScamWithFriendsModded" };
        private const string InstalledVersionFile = "installed-version.txt";

        // Files BepInEx 5 puts next to the game exe (the loader DLL is handled separately).
        private static readonly string[] LoaderFiles = { "doorstop_config.ini", ".doorstop_version", "changelog.txt" };

        // BepInEx's loader (UnityDoorstop 4) works under either name. Windows loads it from the
        // game folder in place of the system DLL. Not every game loads winhttp.dll; almost all load version.dll.
        public const string DefaultLoader = "winhttp.dll";
        public const string AlternateLoader = "version.dll";
        // Records which name we put the loader under, so we never delete someone else's version.dll.
        private const string LoaderMarker = "hotline-loader.txt";
        // DLL names other mod loaders use; any of these next to the game can mean a conflict.
        private static readonly string[] OtherProxyNames = { "version.dll", "winmm.dll", "dinput8.dll", "dxgi.dll" };

        public readonly string GameDir;
        private readonly Payload payload;
        private readonly Action<string> log;

        public Setup(string gameDir, Payload payload, Action<string> log)
        {
            GameDir = gameDir;
            this.payload = payload;
            this.log = log ?? (_ => { });
        }

        public string BepInExDir => Path.Combine(GameDir, "BepInEx");
        public string PluginDir => Path.Combine(BepInExDir, "plugins", PluginFolderName);
        public string OverrideDir => Path.Combine(GameDir, "unstripped_corlib");
        public string ManagedDir => Path.Combine(GameDir, GameLocator.DataFolderName, "Managed");
        public string SetupLogPath => Path.Combine(BepInExDir, SetupLogName);

        /// <summary>BepInEx can start: loader, BepInEx itself, and the unstripped libraries it needs in this game.</summary>
        public bool BepInExInstalled =>
            File.Exists(Path.Combine(BepInExDir, "core", "BepInEx.dll")) && ActiveLoader != null
            && File.Exists(Path.Combine(OverrideDir, "mscorlib.dll")) && DoorstopUsesOverride;

        private bool DoorstopUsesOverride
        {
            get
            {
                var ini = Path.Combine(GameDir, "doorstop_config.ini");
                try
                {
                    return File.Exists(ini) && System.Text.RegularExpressions.Regex.IsMatch(
                        File.ReadAllText(ini), "dll_search_path_override\\s*=\\s*unstripped_corlib");
                }
                catch { return false; }
            }
        }

        /// <summary>
        /// Patched copies of game files in unstripped_corlib that are older than the game's own,
        /// i.e. the game was updated since setup ran. They'd shadow the new files, so setup must re-run.
        /// </summary>
        public List<string> StaleOverrides()
        {
            var stale = new List<string>();
            if (!Directory.Exists(OverrideDir) || !Directory.Exists(ManagedDir)) return stale;
            foreach (var copy in Directory.EnumerateFiles(OverrideDir, "*.dll"))
            {
                var name = Path.GetFileName(copy);
                if (Array.IndexOf(SetupPayload.CorlibAssemblyNames, name) >= 0) continue;
                var original = Path.Combine(ManagedDir, name);
                if (File.Exists(original) && File.GetLastWriteTimeUtc(original) > File.GetLastWriteTimeUtc(copy)) stale.Add(name);
            }
            return stale;
        }

        private string MarkerPath => Path.Combine(BepInExDir, LoaderMarker);

        /// <summary>The loader name we installed under, per our marker (defaults to winhttp.dll).</summary>
        private string ChosenLoader =>
            File.Exists(MarkerPath) && File.ReadAllText(MarkerPath).Trim() == AlternateLoader ? AlternateLoader : DefaultLoader;

        /// <summary>The BepInEx loader file actually next to the game, or null if it's missing (e.g. removed by antivirus).</summary>
        public string ActiveLoader => File.Exists(Path.Combine(GameDir, ChosenLoader)) ? ChosenLoader : null;

        /// <summary>
        /// Renames BepInEx's loader between winhttp.dll and version.dll. Refuses to overwrite a
        /// version.dll that isn't ours (another tool's loader).
        /// </summary>
        public void SwitchLoader(string target)
        {
            if (target != DefaultLoader && target != AlternateLoader) throw new ArgumentException("Unknown loader name: " + target);
            var current = ActiveLoader ?? throw new InvalidOperationException("BepInEx's loader file is missing. Pick Repair first (and check your antivirus).");
            if (current == target) { log($"Already using {target}."); return; }
            var targetPath = Path.Combine(GameDir, target);
            if (File.Exists(targetPath))
                throw new InvalidOperationException($"{target} already exists in the game folder and isn't from Hotline (another mod loader?). Remove it first.");
            File.Move(Path.Combine(GameDir, current), targetPath);
            File.WriteAllText(MarkerPath, target);
            log($"BepInEx's loader is now {target}. Start the game and check again.");
        }
        public bool ModInstalled => File.Exists(Path.Combine(PluginDir, PluginFolderName + ".dll"));

        public string InstalledVersion
        {
            get
            {
                var path = Path.Combine(PluginDir, InstalledVersionFile);
                if (!ModInstalled) return null;
                // Read metadata without loading game code. Manual installs may have no marker.
                Version assembly = null;
                try { assembly = System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(PluginDir, "Hotline.dll")).Version; }
                catch (BadImageFormatException) { }
                var marker = File.Exists(path) ? File.ReadAllText(path).Trim() : null;
                if (Version.TryParse(marker, out var recorded) && (assembly == null || recorded >= assembly)) return marker;
                return assembly?.ToString() ?? marker ?? "unknown";
            }
        }

        /// <summary>Other mods in BepInEx/plugins, which a full uninstall would also break.</summary>
        public List<string> OtherPlugins()
        {
            var result = new List<string>();
            var plugins = Path.Combine(BepInExDir, "plugins");
            if (!Directory.Exists(plugins)) return result;
            foreach (var entry in Directory.EnumerateFileSystemEntries(plugins))
            {
                var name = Path.GetFileName(entry);
                if (name != PluginFolderName && Array.IndexOf(LegacyPluginFolders, name) < 0) result.Add(name);
            }
            return result;
        }

        private void RemoveLegacyFolders()
        {
            foreach (var name in LegacyPluginFolders)
            {
                var dir = Path.Combine(BepInExDir, "plugins", name);
                if (!Directory.Exists(dir)) continue;
                Directory.Delete(dir, recursive: true);
                log($"Removed the old \"{name}\" version of the mod.");
            }
        }

        public string LogPath => Path.Combine(BepInExDir, "LogOutput.log");

        /// <summary>What BepInEx's last log says: did BepInEx run, did Hotline load, and what went wrong.</summary>
        public sealed class Health
        {
            public bool LogFound;
            public DateTime LogTime;
            public bool BepInExRan;
            public bool HotlineLoaded;
            public string HotlineLine;
            public readonly List<string> Problems = new List<string>();
        }

        public Health CheckHealth()
        {
            var health = new Health();
            var currentLog = LogPath;
            // A failed preloader never replaces LogOutput.log. Do not report an old
            // successful launch when a newer preloader crash exists.
            foreach (var candidate in Directory.GetFiles(GameDir, "preloader_*.log"))
                if (!File.Exists(currentLog) || File.GetLastWriteTimeUtc(candidate) > File.GetLastWriteTimeUtc(currentLog))
                    currentLog = candidate;
            if (!File.Exists(currentLog)) return health;
            health.LogFound = true;
            health.LogTime = File.GetLastWriteTime(currentLog);

            string[] lines;
            // The game keeps the log open while running, so allow shared access.
            using (var stream = new FileStream(currentLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                lines = reader.ReadToEnd().Split('\n');

            foreach (var raw in lines)
            {
                var line = raw.TrimEnd('\r');
                if (line.Contains("Chainloader") || line.Contains("BepInEx 5.")) health.BepInExRan = true;
                bool aboutUs = line.Contains("Hotline");
                if (aboutUs && line.Contains(" loaded")) { health.HotlineLoaded = true; health.HotlineLine = line.Trim(); }
                bool bad = line.StartsWith("[Error") || line.StartsWith("[Fatal")
                    || line.Contains("Could not load") || line.Contains("Skipping [");
                if (bad && (aboutUs || line.Contains("Could not load") || currentLog != LogPath) && health.Problems.Count < 8) health.Problems.Add(line.Trim());
            }
            if (health.HotlineLoaded && ModInstalled)
            {
                var match = System.Text.RegularExpressions.Regex.Match(health.HotlineLine, @"Hotline\s+(\d+\.\d+\.\d+(?:\.\d+)?)\s+loaded");
                bool sameVersion = Version.TryParse(InstalledVersion, out var installed)
                    && match.Success && Version.TryParse(match.Groups[1].Value, out var reported)
                    && NormalizeVersion(installed) == NormalizeVersion(reported);
                var marker = Path.Combine(PluginDir, InstalledVersionFile);
                var installedAt = File.Exists(marker) ? File.GetLastWriteTimeUtc(marker)
                    : File.GetLastWriteTimeUtc(Path.Combine(PluginDir, "Hotline.dll"));
                if (!sameVersion || File.GetLastWriteTimeUtc(currentLog) < installedAt)
                {
                    health.HotlineLoaded = false;
                    health.Problems.Add("This log is from an earlier install or a different Hotline version. Start the game to verify the installed version.");
                }
            }
            return health;
        }

        private static Version NormalizeVersion(Version version) =>
            new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

        /// <summary>One check on BepInEx's loader setup, for when BepInEx never starts.</summary>
        public sealed class LoaderCheck
        {
            public bool Ok;
            public string Message;
            /// <summary>A failure the player can't fix from their side (e.g. an unsupported game build).</summary>
            public bool Blocker;
            public LoaderCheck(bool ok, string message, bool blocker = false) { Ok = ok; Message = message; Blocker = blocker; }
        }

        /// <summary>
        /// Why BepInEx might not be starting: loader file missing, loader disabled, wrong
        /// architecture, or another mod loader in the way.
        /// </summary>
        public List<LoaderCheck> CheckLoader()
        {
            var checks = new List<LoaderCheck>();

            // Blockers BepInEx 5 can't work around, checked first because they explain everything else.
            bool il2cpp = File.Exists(Path.Combine(GameDir, "GameAssembly.dll"));
            bool mono = File.Exists(Path.Combine(GameDir, GameLocator.DataFolderName, "Managed", "Assembly-CSharp.dll"));
            if (il2cpp)
                checks.Add(new LoaderCheck(false, "This game version is built with IL2CPP (GameAssembly.dll). This Hotline version only supports Mono builds, so it can't load.", blocker: true));
            else if (mono)
                checks.Add(new LoaderCheck(true, "Game is a Mono build (Managed/Assembly-CSharp.dll), which BepInEx 5 supports."));

            foreach (var (path, name) in new[]
            {
                ("EasyAntiCheat", "Easy Anti-Cheat"), ("start_protected_game.exe", "Easy Anti-Cheat"),
                ("BattlEye", "BattlEye"), ("BEService.exe", "BattlEye"),
            })
            {
                if (File.Exists(Path.Combine(GameDir, path)) || Directory.Exists(Path.Combine(GameDir, path)))
                {
                    checks.Add(new LoaderCheck(false, $"The game ships {name}, which blocks mod loaders. Hotline can't run while it's active.", blocker: true));
                    break;
                }
            }

            var sac = SmartAppControl();
            if (sac == 1)
                checks.Add(new LoaderCheck(false, "Windows Smart App Control is on. It blocks unsigned DLLs, including BepInEx's loader."));

            var loader = ActiveLoader;
            checks.Add(loader != null
                ? new LoaderCheck(true, $"Loader file present: {loader}")
                : new LoaderCheck(false, $"Loader file {ChosenLoader} is missing. Antivirus often removes it: allow it, then pick Repair."));

            // This game strips its .NET libraries; without the override BepInEx crashes before it can log anything.
            checks.Add(File.Exists(Path.Combine(OverrideDir, "mscorlib.dll"))
                ? new LoaderCheck(true, "Full .NET libraries present (unstripped_corlib).")
                : new LoaderCheck(false, "The full .NET libraries BepInEx needs are missing (unstripped_corlib). Pick Repair."));
            checks.Add(DoorstopUsesOverride
                ? new LoaderCheck(true, "Loader is set to use them.")
                : new LoaderCheck(false, "The loader isn't set to use the full .NET libraries. Pick Repair."));
            var stale = StaleOverrides();
            if (stale.Count > 0)
                checks.Add(new LoaderCheck(false, $"The game was updated since setup ran ({string.Join(", ", stale)} changed). Pick Repair."));

            var ini = Path.Combine(GameDir, "doorstop_config.ini");
            if (!File.Exists(ini)) checks.Add(new LoaderCheck(false, "doorstop_config.ini is missing. Pick Repair."));
            else
            {
                string enabled = null, target = null;
                foreach (var raw in File.ReadAllLines(ini))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    var value = line.Substring(eq + 1).Trim();
                    if (key == "enabled") enabled = value.ToLowerInvariant();
                    if (key == "target_assembly" || key == "targetassembly") target = value;
                }
                checks.Add(enabled == "false"
                    ? new LoaderCheck(false, "The loader is switched off (enabled = false in doorstop_config.ini). Pick Repair.")
                    : new LoaderCheck(true, "Loader is enabled in doorstop_config.ini."));
                if (target != null)
                {
                    var targetPath = Path.Combine(GameDir, target.Replace('\\', Path.DirectorySeparatorChar));
                    checks.Add(File.Exists(targetPath)
                        ? new LoaderCheck(true, "BepInEx preloader found.")
                        : new LoaderCheck(false, $"BepInEx preloader missing ({target}). Pick Repair."));
                }
            }

            var arch = GameArchitecture();
            if (arch == "x86") checks.Add(new LoaderCheck(false, "The game is 32-bit, but the BepInEx bundled with this Hotline version is 64-bit.", blocker: true));
            else if (arch == "x64") checks.Add(new LoaderCheck(true, "Game is 64-bit, matching BepInEx."));

            foreach (var name in OtherProxyNames)
            {
                if (name == loader) continue;
                if (File.Exists(Path.Combine(GameDir, name)))
                    checks.Add(new LoaderCheck(false, $"Found {name} next to the game, probably another mod loader. Two loaders can block each other."));
            }
            if (Directory.Exists(Path.Combine(GameDir, "MelonLoader")))
                checks.Add(new LoaderCheck(false, "MelonLoader is installed. It and BepInEx usually can't run together."));

            checks.Add(File.Exists(Path.Combine(BepInExDir, "config", "BepInEx.cfg"))
                ? new LoaderCheck(true, "BepInEx has started at least once before (its config exists).")
                : new LoaderCheck(false, "BepInEx has never started in this folder (no BepInEx.cfg yet)."));
            return checks;
        }

        /// <summary>Windows 11 Smart App Control: 0 off, 1 on (blocks unsigned DLLs), 2 evaluation, -1 unknown.</summary>
        public static int SmartAppControl()
        {
            if (!OperatingSystem.IsWindows()) return -1;
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Policy");
                return key?.GetValue("VerifiedAndReputablePolicyState") is int state ? state : -1;
            }
            catch { return -1; }
        }

        /// <summary>What Unity's own Player.log says about the game build, or null if there's no log.</summary>
        public sealed class UnityInfo
        {
            public string LogPath;
            public string EngineVersion;
            public string Backend; // "Mono", "IL2CPP" or null
        }

        public UnityInfo ReadUnityLog()
        {
            // %USERPROFILE%\AppData\LocalLow\<Company>\<Product>\Player.log
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) return null;
            var localLow = Path.Combine(Path.GetDirectoryName(local.TrimEnd('\\', '/')) ?? "", "LocalLow");
            if (!Directory.Exists(localLow)) return null;
            string found = null;
            try
            {
                foreach (var company in Directory.EnumerateDirectories(localLow))
                {
                    var candidate = Path.Combine(company, GameLocator.GameFolderName, "Player.log");
                    if (File.Exists(candidate)) { found = candidate; break; }
                }
            }
            catch { return null; }
            if (found == null) return null;

            var info = new UnityInfo { LogPath = found };
            try
            {
                using var stream = new FileStream(found, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                for (int i = 0; i < 400; i++)
                {
                    var line = reader.ReadLine();
                    if (line == null) break;
                    if (line.StartsWith("Initialize engine version:")) info.EngineVersion = line.Substring("Initialize engine version:".Length).Trim();
                    if (line.StartsWith("Mono path[")) info.Backend = "Mono";
                    if (info.Backend == null && line.IndexOf("il2cpp", StringComparison.OrdinalIgnoreCase) >= 0) info.Backend = "IL2CPP";
                }
            }
            catch { }
            return info;
        }

        /// <summary>"x64", "x86", or null if the game exe can't be read.</summary>
        public string GameArchitecture()
        {
            var exe = Path.Combine(GameDir, GameLocator.ExeName);
            if (!File.Exists(exe)) return null;
            try
            {
                using var reader = new BinaryReader(File.OpenRead(exe));
                reader.BaseStream.Seek(0x3C, SeekOrigin.Begin);
                reader.BaseStream.Seek(reader.ReadInt32() + 4, SeekOrigin.Begin);
                ushort machine = reader.ReadUInt16();
                return machine == 0x8664 ? "x64" : machine == 0x14C ? "x86" : null;
            }
            catch { return null; }
        }

        public static bool GameRunning()
        {
            try { return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameLocator.ExeName)).Length > 0; }
            catch { return false; }
        }

        /// <summary>
        /// Sets up BepInEx for this game from scratch, then installs or replaces the mod. Always
        /// redoes the BepInEx part: it takes seconds, and it's what makes Install also the fix
        /// after a game update. Returns problems the final verification found (empty when ready).
        /// </summary>
        public List<string> Install()
        {
            // Refuse before changing the loader or removing any existing plugin files.
            if (ModInstalled && Version.TryParse(InstalledVersion, out var installed)
                && Version.TryParse(payload.Version, out var incoming)
                && NormalizeVersion(installed) > NormalizeVersion(incoming))
                throw new InvalidOperationException($"Hotline {InstalledVersion} is already installed. This installer contains older version {payload.Version}; nothing was changed. Download the latest installer from https://github.com/krat3r/scamwithfriendsmodded/releases.");
            if (!payload.Has(Payload.ModZip)) throw new InvalidOperationException("This installer has no mod files in it. Download the release .exe again.");
            if (!payload.Has(Payload.BepInExZip)) throw new InvalidOperationException("This installer doesn't include BepInEx. Download the release .exe again.");
            if (!File.Exists(Path.Combine(ManagedDir, "mscorlib.dll")))
                throw new InvalidOperationException(
                    "This game version doesn't have the Mono files BepInEx 5 needs (" + GameLocator.DataFolderName + "/Managed). " +
                    "Hotline can't run on it yet; check for a newer Hotline release.");

            var problems = SetUpBepInEx();

            log("Installing Hotline...");
            RemoveLegacyFolders();
            if (Directory.Exists(PluginDir)) Directory.Delete(PluginDir, recursive: true);
            Directory.CreateDirectory(PluginDir);
            Extract(Payload.ModZip, PluginDir);
            File.WriteAllText(Path.Combine(PluginDir, InstalledVersionFile), payload.Version);
            log($"Installed Hotline {payload.Version}.");
            return problems;
        }

        /// <summary>
        /// The game strips its .NET libraries, so plain BepInEx crashes on start. This runs the
        /// community setup (third_party/ScamWYF.Setup.Core): loader pointed at an override folder,
        /// unstripped libraries in it, and patched copies of the game files that clash with them.
        /// The game's own Managed folder is never written to.
        /// </summary>
        private List<string> SetUpBepInEx()
        {
            Directory.CreateDirectory(BepInExDir);
            using var writer = new StreamWriter(SetupLogPath, append: false);
            var detail = new DelegateSetupLog((level, message) => writer.WriteLine($"[{level}] {message}"));
            var game = GameInstall.Resolve(GameDir);

            // The community loader is winhttp.dll; put it back under version.dll afterwards if the player switched.
            bool useAlternate = ChosenLoader == AlternateLoader;
            if (useAlternate && File.Exists(Path.Combine(GameDir, AlternateLoader))) File.Delete(Path.Combine(GameDir, AlternateLoader));

            // Start clean so patched copies always match the game's current files (stale ones break the game after updates).
            if (Directory.Exists(OverrideDir)) Directory.Delete(OverrideDir, recursive: true);

            var bepInExZip = Path.Combine(Path.GetTempPath(), "hotline-bepinex-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (var source = payload.Open(Payload.BepInExZip))
                using (var file = File.Create(bepInExZip))
                    source.CopyTo(file);

                log($"Installing the loader and BepInEx {GameInstall.BepInExVersion}...");
                new LoaderInstaller().Install(game, SetupPayload.Embedded(),
                    new InstallOptions { BepInExZip = bepInExZip, Force = true, BepInExVersion = GameInstall.BepInExVersion }, detail);
            }
            finally
            {
                try { File.Delete(bepInExZip); } catch { }
            }

            log("Adding the full .NET libraries BepInEx needs (the game ships trimmed ones)...");
            new CorlibSeeder().Seed(game, SetupPayload.Embedded(), detail);
            // Cecil resolves the patched Unity modules through the override folder.
            // Current game builds reference this facade even though it remains in Managed.
            var facade = Path.Combine(ManagedDir, "netstandard.dll");
            if (File.Exists(facade)) File.Copy(facade, Path.Combine(OverrideDir, "netstandard.dll"), overwrite: true);

            log("Patching copies of game files to match them (the game's own files aren't touched)...");
            new AwaiterUnstripper().Run(game, AwaiterUnstripper.DefaultAssemblies, null, detail);
            new VtableBreakFixer().Run(game, fix: true, assemblies: null, unstripped: null, log: detail);

            if (useAlternate)
            {
                File.Move(Path.Combine(GameDir, DefaultLoader), Path.Combine(GameDir, AlternateLoader), overwrite: true);
                File.WriteAllText(MarkerPath, AlternateLoader);
            }

            log("Checking the setup...");
            var problems = new List<string>(new SetupVerifier().Verify(game, detail));
            writer.WriteLine(problems.Count == 0 ? "[Verify] ok" : "[Verify] " + string.Join("; ", problems));
            return problems;
        }

        /// <summary>Removes only this mod. BepInEx, other mods and your config stay.</summary>
        public void UninstallMod()
        {
            RemoveLegacyFolders();
            if (Directory.Exists(PluginDir))
            {
                Directory.Delete(PluginDir, recursive: true);
                log("Removed the mod.");
            }
            else log("The mod wasn't installed.");
        }

        /// <summary>Removes the mod, BepInEx and its loader files, returning the game to stock.</summary>
        public void UninstallEverything()
        {
            UninstallMod();
            // Only the loader name we used; a version.dll from another tool stays.
            var loader = Path.Combine(GameDir, ChosenLoader);
            if (File.Exists(loader)) File.Delete(loader);
            foreach (var file in LoaderFiles)
            {
                var path = Path.Combine(GameDir, file);
                if (File.Exists(path)) File.Delete(path);
            }
            if (Directory.Exists(BepInExDir)) Directory.Delete(BepInExDir, recursive: true);
            if (Directory.Exists(OverrideDir)) Directory.Delete(OverrideDir, recursive: true);
            log("Removed BepInEx. The game is back to stock.");
        }

        private void Extract(string payloadName, string destination)
        {
            var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
            using var stream = payload.Open(payloadName);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
                // Refuse entries that would land outside the destination folder.
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Unsafe path in {payloadName}: {entry.FullName}");
                if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target, overwrite: true);
            }
        }
    }
}
