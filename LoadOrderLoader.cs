using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Environments;

namespace StarfieldMutagenMultiTool
{
    // Shared load-order builder for the main patch run and the standalone utilities.
    // Full mode (no roots): every enabled plugins.txt entry whose masters exist, like a full xEdit load.
    // Slim mode (roots given): only the roots and their masters (followed recursively), like loading
    // just the target in xEdit and letting it pull in its masters. Official files the roots don't need stay out.
    public static class LoadOrderLoader
    {
        // Official base-game files the game always loads and that can't be disabled (Vortex's locked list).
        // Mutagen's built-in list (Implicits) has the same files but no reliable order; ours goes first and pins the game's order, as shown in Vortex.
        // Verified Creations (sfta*, sfbgs00a_*, sfbgs00b, sfbgs021, ...) are optional and come from plugins.txt. Files a player doesn't own are skipped.
        // Slim mode uses only the ones the roots need (Starfield.esm is often not in plugins.txt, so it is added here).
        public static readonly string[] EngineMasters = { "Starfield.esm", "Constellation.esm", "OldMars.esm", "ShatteredSpace.esm", "BlueprintShips-Starfield.esm", "BlueprintShips-SFBGS050.esm", "SFBGS003.esm", "SFBGS004.esm", "SFBGS006.esm", "SFBGS007.esm", "SFBGS008.esm", "SFBGS00D.esm", "SFBGS047.esm", "SFBGS050.esm" };

        /// <param name="dataFolder">Starfield Data folder.</param>
        /// <param name="excludeFileName">The patch being written, so an old copy of it is never loaded.</param>
        /// <param name="rootPlugins">Slim mode roots: file names in the Data folder or full paths. Null = full mode. A root in Data that isn't enabled is loaded all the same, at its place in plugins.txt: the patch is then the one it gets when it's enabled.</param>
        /// <param name="pickedOutsideData">The target's file name when it was picked outside Data: a plugin of the same name in Data is left out, or it would be patched in its place.</param>
        public static IGameEnvironment<IStarfieldMod, IStarfieldModGetter> Build(string dataFolder, string excludeFileName, IEnumerable<string>? rootPlugins = null, string? pickedOutsideData = null)
        {
            var availableFiles = new HashSet<ModKey>();
            foreach (var file in Directory.GetFiles(dataFolder, "*.*"))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals(excludeFileName, StringComparison.OrdinalIgnoreCase) || fileName.Equals(pickedOutsideData, StringComparison.OrdinalIgnoreCase)) continue;
                if (file.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".esp", StringComparison.OrdinalIgnoreCase))
                {
                    availableFiles.Add(ModKey.FromNameAndExtension(fileName));
                }
            }

            HashSet<ModKey>? neededSet = rootPlugins == null ? null : CollectRootsAndMasters(dataFolder, rootPlugins);
            var roots = rootPlugins == null ? new List<ModKey>() : rootPlugins.Select(r => ModKey.FromNameAndExtension(Path.GetFileName(r))).ToList();
            var listed = new HashSet<ModKey>();
            var notEnabled = new List<ModKey>();
            int totalEnabled = 0;
            int keptCount = 0;

            var builder = GameEnvironment.Typical.Builder<IStarfieldMod, IStarfieldModGetter>(StarfieldRelease.Starfield.ToGameRelease())
                .WithTargetDataFolder(dataFolder) // without it Mutagen looks for the installed game again, whatever folder we were given
                .TransformLoadOrderListings(listings =>
                {
                    var validListings = new List<ILoadOrderListingGetter>();
                    var checkedCache = new HashSet<ModKey>();

                    bool ModAndMastersExist(ModKey modKey)
                    {
                        if (checkedCache.Contains(modKey)) return true;
                        if (!availableFiles.Contains(modKey)) return false;

                        var path = Path.Combine(dataFolder, modKey.FileName);
                        if (!File.Exists(path)) return false;

                        try
                        {
                            var masters = Mutagen.Bethesda.Plugins.Masters.MasterReferenceCollection.FromPath(path, GameRelease.Starfield);
                            checkedCache.Add(modKey);
                            foreach (var master in masters.Masters)
                            {
                                if (!ModAndMastersExist(master.Master)) return false;
                            }
                            return true;
                        }
                        catch { return false; }
                    }

                    foreach (var em in EngineMasters)
                    {
                        var mk = ModKey.FromNameAndExtension(em);
                        if (neededSet != null && !neededSet.Contains(mk)) continue; // slim mode: not a master of the roots
                        if (availableFiles.Contains(mk))
                        {
                            validListings.Add(new LoadOrderListing(mk, true));
                            checkedCache.Add(mk);
                        }
                    }

                    // Keep plugins.txt order so master sorting by load-order position is unchanged
                    foreach (var l in listings)
                    {
                        listed.Add(l.ModKey);
                        if (!l.Enabled && !roots.Contains(l.ModKey)) continue; // skip disabled mods
                        if (l.Enabled) totalEnabled++;
                        if (validListings.Any(v => v.ModKey == l.ModKey)) continue; // skip duplicates
                        if (neededSet != null && !neededSet.Contains(l.ModKey)) continue; // slim mode: not the target or one of its masters

                        if (ModAndMastersExist(l.ModKey))
                        {
                            validListings.Add(l.Enabled ? l : new LoadOrderListing(l.ModKey, true));
                            if (!l.Enabled) notEnabled.Add(l.ModKey);
                        }
                    }

                    // A root that plugins.txt doesn't list at all goes last, the target (the first root) after DarkStar
                    foreach (var root in Enumerable.Reverse(roots))
                    {
                        if (listed.Contains(root) || validListings.Any(v => v.ModKey == root) || !ModAndMastersExist(root)) continue;
                        validListings.Add(new LoadOrderListing(root, true));
                        notEnabled.Add(root);
                    }

                    keptCount = validListings.Count;
                    return validListings;
                });

            var env = builder.Build();

            // Mutagen (fixes.17) leaves out a plugin it can't read and the plugins that need it as a master; count only what loaded.
            // PatchRun prints a warning line for each one left out.
            var dropped = env.LoadOrder.GetLoadErrors().Select(e => e.ModKey).ToHashSet();
            int droppedCount = dropped.Count;
            int loadedCount = keptCount - droppedCount;
            string notLoaded = droppedCount > 0 ? $", {droppedCount} not loaded (see below)" : "";

            if (neededSet != null)
            {
                Console.WriteLine($"  -> [System] Slim load order: {loadedCount} plugins loaded (target + masters){notLoaded}, {totalEnabled} enabled in plugins.txt.");
            }
            else
            {
                Console.WriteLine($"  -> [System] Full load order: {loadedCount} plugins loaded{notLoaded}.");
            }
            foreach (var mod in notEnabled.Where(m => !dropped.Contains(m)))
            {
                Program.CPrint($"  -> [Notice] {mod.FileName} isn't enabled in your load order. The patch can be made anyway; enable it before you play.");
            }

            return env;
        }

        // The roots plus every master they need, read straight from each file's header.
        private static HashSet<ModKey> CollectRootsAndMasters(string dataFolder, IEnumerable<string> rootPlugins)
        {
            var needed = new HashSet<ModKey>();
            var pending = new Stack<(ModKey Key, string Path)>();

            foreach (var root in rootPlugins)
            {
                string path = Path.Combine(dataFolder, root); // a full path in "root" wins over dataFolder
                pending.Push((ModKey.FromNameAndExtension(Path.GetFileName(path)), path));
            }

            while (pending.Count > 0)
            {
                var (key, path) = pending.Pop();
                if (!needed.Add(key)) continue;
                if (!File.Exists(path)) continue;

                try
                {
                    var masters = Mutagen.Bethesda.Plugins.Masters.MasterReferenceCollection.FromPath(path, GameRelease.Starfield);
                    foreach (var master in masters.Masters)
                    {
                        pending.Push((master.Master, Path.Combine(dataFolder, master.Master.FileName)));
                    }
                }
                catch { }
            }

            return needed;
        }
    }
}
