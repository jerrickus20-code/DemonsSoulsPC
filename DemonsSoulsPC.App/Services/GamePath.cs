using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace DemonsSoulsPC.App.Services
{
    // The game the launcher runs: a dump FOLDER (with eboot.bin) or a ZArchive FILE (.zar, the whole app0 folder at its root).
    // The engine takes both as -Game <path>. Inside a .zar nothing can be read directly, so the title id and the version
    // come from sce_sys/param.json extracted with kyty_shader_precompile.exe --game <zar> --param <json> (cached by path+size+mtime).
    public static class GamePath
    {
        public const string ZarFilter = "ZArchive (*.zar)|*.zar";
        private const string ToolName = "kyty_shader_precompile.exe";
        private const int ToolTimeoutMs = 20000;
        private static readonly object Gate = new object();

        // The install root (the folder with Build\Engine). Set by GameSetup; else looked up from the program's folder.
        public static string? RootDirectory { get; set; }

        public static bool IsZar(string? path) =>
            !string.IsNullOrWhiteSpace(path) && string.Equals(Path.GetExtension(path!.Trim()), ".zar", StringComparison.OrdinalIgnoreCase);

        // A usable game path: a .zar file that exists, or a folder with eboot.bin.
        public static bool IsGame(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { return IsZar(path) ? File.Exists(path) : File.Exists(Path.Combine(path!, "eboot.bin")); }
            catch { return false; }
        }

        private static string Root()
        {
            if (!string.IsNullOrEmpty(RootDirectory)) return RootDirectory!;
            var dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "Build", "Engine", ToolName))) return d.FullName;
            return dir;
        }

        public static string ToolPath() => Path.Combine(GameSetup.EngineDirectory(Root()), ToolName);

        // The text of sce_sys/param.json of the game: a folder's file, or the one extracted from the .zar (cached).
        // Null when there is none. Throws InvalidOperationException (readable message) when a .zar cannot be read.
        public static string? ReadParamJson(string path)
        {
            if (!IsZar(path))
            {
                var file = Path.Combine(path, "sce_sys", "param.json");
                return File.Exists(file) ? File.ReadAllText(file) : null;
            }
            if (!File.Exists(path)) throw new FileNotFoundException(Loc.T("The .zar file does not exist."), path);

            var info = new FileInfo(path);
            var key = info.FullName.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
            lock (Gate)
            {
                var cacheFile = Path.Combine(Root(), "Build", "zar-param-cache.json");
                var cache = LoadCache(cacheFile);
                if (cache.TryGetValue(key, out var cached) && !string.IsNullOrEmpty(cached)) return cached;

                var text = Extract(info.FullName);
                cache = new Dictionary<string, string> { [key] = text }; // one game at a time: the cache stays tiny
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                    File.WriteAllText(cacheFile, Json.Serialize(cache));
                }
                catch { }
                return text;
            }
        }

        private static Dictionary<string, string> LoadCache(string file)
        {
            var result = new Dictionary<string, string>();
            try
            {
                if (File.Exists(file) && Json.Object(Json.Parse(File.ReadAllText(file))) is { } obj)
                    foreach (var pair in obj)
                        if (pair.Value is string s) result[pair.Key] = s;
            }
            catch { }
            return result;
        }

        private static string Extract(string zar)
        {
            var tool = ToolPath();
            if (!File.Exists(tool))
                throw new InvalidOperationException(Loc.T("{0} is missing (Build\\Engine): install the runtime again, then choose the .zar file again.", ToolName));
            var tmp = Path.Combine(Path.GetTempPath(), "dspc-param-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var psi = new ProcessStartInfo(tool)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(tool)!
                };
                psi.Arguments = "--game \"" + zar + "\" --param \"" + tmp + "\"";
                using var process = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("Could not start {0}.", ToolName));
                // Drain the pipes so the tool never blocks on a full buffer.
                process.OutputDataReceived += (_, __) => { };
                process.ErrorDataReceived += (_, __) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(ToolTimeoutMs))
                {
                    try { process.Kill(); } catch { }
                    throw new InvalidOperationException(Loc.T("Reading the .zar file took too long (more than 20 seconds)."));
                }
                process.WaitForExit();
                // As the engine's Read-GameParam: only a run that ended with 0 wrote the whole file (else it is not cached either).
                if (process.ExitCode != 0 || !File.Exists(tmp))
                    throw new InvalidOperationException(Loc.T("This .zar file has no sce_sys/param.json: it is not a Demon’s Souls game archive."));
                return File.ReadAllText(tmp);
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }
}
