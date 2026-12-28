using Microsoft.Win32;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Installs;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace StarfieldMutagenMultiTool
{
    // Which Starfield Data folder the patcher works on:
    //  1. the one the user names: --data "<folder>", or Change... in the window;
    //  2. started from Mod Organizer 2: the game folder MO2 manages. MO2 shows its mods only there, and it can be a copy of
    //     the game outside Steam (a "Stock Game");
    //  3. the installed game's (registry, Steam or Game Pass, found by Mutagen).
    internal static class DataFolder
    {
        // The folder the user named. It counts until the program closes: the patcher keeps no settings file.
        public static string Named { get; set; } = "";

        // What Mod Organizer 2 has to do with the folder found last; shown beside it, in the window and in the run's log.
        public static string Note { get; private set; } = "";

        // "" when there is none.
        public static string Find()
        {
            Note = "";
            if (Named.Length > 0) return Check(Named);

            if (StartedByMo2)
            {
                string mo2 = Check(Mo2GameFolder());
                Note = mo2.Length > 0 ? "started from Mod Organizer 2" : "installed game; MO2's folder wasn't found";
                if (mo2.Length > 0) return mo2;
            }

            try
            {
                if (new GameLocator().TryGetDataDirectory(GameRelease.Starfield, out var found) && Directory.Exists(found.Path)) return found.Path;
            }
            catch (Exception) { } // a broken registry entry or unreadable folder counts as "not found"
            Note = "";
            return "";
        }

        // The Data folder of a game folder, or the folder itself when it is one. "" when neither holds Starfield.esm.
        public static string Check(string folder)
        {
            if (folder.Length == 0) return "";
            foreach (string f in new[] { folder, Path.Combine(folder, "Data") })
            {
                if (File.Exists(Path.Combine(f, "Starfield.esm"))) return Path.TrimEndingDirectorySeparator(Path.GetFullPath(f));
            }
            return "";
        }

        public static bool Same(string? folderA, string? folderB) => folderA != null && folderB != null &&
            string.Equals(Path.TrimEndingDirectorySeparator(folderA), Path.TrimEndingDirectorySeparator(folderB), StringComparison.OrdinalIgnoreCase);

        // ------------------------------------------------------------------------
        // MOD ORGANIZER 2
        // ------------------------------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint size);

        // MO2 loads this DLL into every program it starts; that is how it shows its mods to them.
        public static bool StartedByMo2 => GetModuleHandleW("usvfs_x64.dll") != IntPtr.Zero;

        // For "not found" messages: MO2's mods aren't in the real Data folder, so the player may well have the mod.
        public static void PrintMo2Hint()
        {
            Program.CPrint(StartedByMo2
                ? "In Mod Organizer 2, make sure the mod is enabled in the left list and its plugin in the right one."
                : "If you use Mod Organizer 2, start the patcher from MO2: it shows your mods only to programs it starts.");
        }

        // After a patch was written to the Data folder MO2 manages: it isn't really there. (Written anywhere else, the path in the log is right.)
        public static void PrintMo2PatchNote(string patchPath)
        {
            if (!StartedByMo2 || !Same(Path.GetDirectoryName(patchPath), Check(Mo2GameFolder()))) return;
            Program.CPrint("[Mod Organizer 2] A new patch is in MO2's Overwrite, at the bottom of its left list. An older one was replaced where it was.");
            Program.CPrint("Close the patcher, then enable the patch in MO2's Plugins tab, on the right.");
        }

        // The game folder of the MO2 that started us; "" when it can't be told.
        static string Mo2GameFolder()
        {
            if (!StartedByMo2) return "";
            try
            {
                var dll = new StringBuilder(1024);
                GetModuleFileNameW(GetModuleHandleW("usvfs_x64.dll"), dll, (uint)dll.Capacity);
                string mo2Folder = Path.GetDirectoryName(dll.ToString()) ?? "";
                string lastInstance = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Mod Organizer Team\Mod Organizer", "CurrentInstance", "") as string ?? "";
                string ini = Path.Combine(Mo2InstanceFolder(mo2Folder, lastInstance), "ModOrganizer.ini");
                string line = File.ReadLines(ini).FirstOrDefault(l => l.StartsWith("gamePath=", StringComparison.Ordinal)) ?? "";
                return ReadMo2Path(line["gamePath=".Length..]);
            }
            catch (Exception) { return ""; } // no ini, or not as expected: the installed game's folder it is
        }

        // MO2's own rules (instancemanager.cpp): portable.txt beside ModOrganizer.exe means the portable instance, else the instance
        // used last, else the portable one. Not seen here: another instance named by a desktop shortcut MO2 made, or by -i. MO2 keeps
        // that to itself; the folder is then named with Change... or --data.
        internal static string Mo2InstanceFolder(string mo2Folder, string lastInstance)
        {
            if (lastInstance.Length == 0 || File.Exists(Path.Combine(mo2Folder, "portable.txt"))) return mo2Folder;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModOrganizer", lastInstance);
        }

        // MO2 writes a path as @ByteArray(D:\\Stock Game): backslashes doubled, one character per UTF-8 byte, some bytes as \xNN.
        internal static string ReadMo2Path(string value)
        {
            value = value.Trim().Trim('"');
            if (value.StartsWith("@ByteArray(", StringComparison.Ordinal) && value.EndsWith(')')) value = value["@ByteArray(".Length..^1];
            var bytes = new List<byte>();
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length)
                {
                    i++;
                    if (value[i] == 'x' && i + 2 < value.Length)
                    {
                        bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
                        i += 2;
                        continue;
                    }
                }
                bytes.Add((byte)value[i]);
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
    }
}
