using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace DemonsSoulsPC.App.Services
{
    // The bundled cheats for Demon's Souls 01.007.000 (Cheats\PPSA01341_01.007.000.json, an etaHEN-style game patch embedded
    // in the launcher). The engine's -Patch option (--game-patch) applies one such file; the engine has no in-game cheat keys,
    // so the player picks cheats in Advanced settings and Play writes a file with only those mods.
    public class CheatInfo
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public static class CheatService
    {
        public const string ResourceName = "DemonsSoulsPC.Cheats.PPSA01341_01.007.000.json";
        // The only game version the bundled offsets are for.
        public const string SupportedGameVersion = "01.007.000";
        public const string OutputFileName = "dspc-cheats.json";
        public const string ItemsResourceName = "DemonsSoulsPC.Cheats.PPSA01341_01.007.000.items.txt";
        public const string GiveResourceName = "DemonsSoulsPC.Cheats.give.txt";
        // The engine's switch for the F10 in-game cheat menu (jek's cheat-menu engine build); its name is a string in that exe.
        public const string MenuSwitch = "KYTY_CHEAT_MENU";

        // The give code (the F10 menu's "Give items"): never a toggle; on in the menu's file, left out otherwise.
        public static bool IsGiveCode(string name) => name.IndexOf("Give Items", StringComparison.OrdinalIgnoreCase) >= 0;

        public static bool IsSupportedVersion(string? gameVersion) => gameVersion == SupportedGameVersion;

        // The version of the game set up on the engine (Build\Engine\dspc-game.json), "" when unknown.
        public static string GameVersion(string rootDirectory) =>
            GameFeatures.Load(GameSetup.EngineDirectory(rootDirectory))?.Version ?? "";

        // Build\Engine\_cheats\dspc-cheats.json
        public static string OutputPath(string rootDirectory) =>
            Path.Combine(GameSetup.EngineDirectory(rootDirectory), "_cheats", OutputFileName);

        // The embedded file's text (UTF-8, a BOM tolerated), "" when the resource is missing.
        public static string LoadText() => LoadResource(ResourceName);

        private static string LoadResource(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) return "";
            using var reader = new StreamReader(stream, new UTF8Encoding(false), true);
            return reader.ReadToEnd().TrimStart('﻿');
        }

        private static IDictionary<string, object>? LoadRoot()
        {
            try
            {
                var text = LoadText();
                return text.Length == 0 ? null : Json.Object(Json.Parse(text));
            }
            catch { return null; }
        }

        private static List<IDictionary<string, object>> ModsOf(IDictionary<string, object>? root)
        {
            var mods = new List<IDictionary<string, object>>();
            if (root != null && root.TryGetValue("mods", out var list) && list is System.Collections.IEnumerable items && !(list is string))
                foreach (var item in items)
                    if (Json.Object(item) is IDictionary<string, object> mod && Json.Text(mod, "name").Length > 0) mods.Add(mod);
            return mods;
        }

        // The cheats of the bundled file (name and description), in file order; empty when the file cannot be read.
        public static List<CheatInfo> List() =>
            ModsOf(LoadRoot()).Where(m => !IsGiveCode(Json.Text(m, "name"))).Select(m => new CheatInfo { Name = Json.Text(m, "name"), Description = Json.Text(m, "description") }).ToList();

        // The chosen names that the file has (a name no longer in the file is ignored).
        public static List<string> Known(IEnumerable<string>? chosen)
        {
            var wanted = new HashSet<string>(chosen ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return List().Select(c => c.Name).Where(wanted.Contains).ToList();
        }

        // Writes the file for -Patch: the bundled file with only the chosen mods, each enabled, the other top-level fields
        // kept. Returns the full path and the names applied, or null when no chosen cheat is in the file.
        public static (string Path, List<string> Names)? WriteFiltered(string rootDirectory, IEnumerable<string>? chosen)
        {
            var root = LoadRoot();
            if (root == null) return null;
            var wanted = new HashSet<string>(chosen ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var picked = ModsOf(root).Where(m => wanted.Contains(Json.Text(m, "name")) && !IsGiveCode(Json.Text(m, "name"))).ToList();
            if (picked.Count == 0) return null;
            foreach (var mod in picked) mod["enabled"] = true;

            var output = new Dictionary<string, object>();
            foreach (var pair in root) if (pair.Key != "mods") output[pair.Key] = pair.Value;
            output["mods"] = picked.Cast<object>().ToArray();

            var path = OutputPath(rootDirectory);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Json.Serialize(output), new UTF8Encoding(false));
            return (path, picked.Select(m => Json.Text(m, "name")).ToList());
        }
    
        private static string _menuExe = "";
        private static long _menuSize = -1;
        private static DateTime _menuTime;
        private static bool _menuResult;

        // Whether Build\Engine\kyty_emulator.exe is the cheat-menu build (it holds the string KYTY_CHEAT_MENU; the stock
        // release does not). Remembered per file size and time.
        public static bool EngineHasMenu(string rootDirectory)
        {
            try
            {
                var exe = Path.Combine(GameSetup.EngineDirectory(rootDirectory), GameSetup.GameExe);
                if (!File.Exists(exe)) return false;
                var info = new FileInfo(exe);
                if (exe == _menuExe && info.Length == _menuSize && info.LastWriteTimeUtc == _menuTime) return _menuResult;
                var needle = Encoding.ASCII.GetBytes(MenuSwitch);
                var found = false;
                using (var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var buffer = new byte[1 << 20];
                    var carry = 0;
                    int read;
                    while (!found && (read = file.Read(buffer, carry, buffer.Length - carry)) > 0)
                    {
                        var length = carry + read;
                        for (var i = 0; i + needle.Length <= length && !found; i++)
                        {
                            if (buffer[i] != needle[0]) continue;
                            var j = 1;
                            while (j < needle.Length && buffer[i + j] == needle[j]) j++;
                            found = j == needle.Length;
                        }
                        carry = Math.Min(needle.Length - 1, length);
                        Buffer.BlockCopy(buffer, length - carry, buffer, 0, carry);
                    }
                }
                _menuExe = exe; _menuSize = info.Length; _menuTime = info.LastWriteTimeUtc; _menuResult = found;
                return found;
            }
            catch { return false; }
        }

        // Writes the file for the F10 menu: every mod of the bundled file, the chosen ones enabled (on at start) and the
        // give code enabled; next to it the item list (PPSA01341_01.007.000.items.txt, always rewritten) and give.txt (only
        // when missing: the player's own list is kept). Returns the full path, or null when the bundled file cannot be read.
        public static string? WriteForMenu(string rootDirectory, IEnumerable<string>? chosen)
        {
            var root = LoadRoot();
            if (root == null) return null;
            var wanted = new HashSet<string>(chosen ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var mods = ModsOf(root);
            foreach (var mod in mods)
            {
                var name = Json.Text(mod, "name");
                mod["enabled"] = IsGiveCode(name) || wanted.Contains(name);
            }
            var output = new Dictionary<string, object>();
            foreach (var pair in root) if (pair.Key != "mods") output[pair.Key] = pair.Value;
            output["mods"] = mods.Cast<object>().ToArray();

            var path = OutputPath(rootDirectory);
            var dir = System.IO.Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, Json.Serialize(output), new UTF8Encoding(false));
            var items = LoadResource(ItemsResourceName);
            if (items.Length > 0) File.WriteAllText(System.IO.Path.Combine(dir, "PPSA01341_01.007.000.items.txt"), items, new UTF8Encoding(false));
            var give = System.IO.Path.Combine(dir, "give.txt");
            var giveText = LoadResource(GiveResourceName);
            if (!File.Exists(give) && giveText.Length > 0) File.WriteAllText(give, giveText, new UTF8Encoding(false));
            return path;
        }
}
}
