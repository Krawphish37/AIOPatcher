using Mutagen.Bethesda;
using Mutagen.Bethesda.Environments;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Starfield;
using StarfieldMutagenMultiTool.Patchers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StarfieldMutagenMultiTool
{
    public enum PatchRunResult { Success, NoRecords, Cancelled, DsmMissing, DarkStarMissing, UnsupportedVersion, FileLocked, Error }

    // Everything the user picked, from the console menu, a CLI flag or the window.
    public class PatchChoices
    {
        public int BaseLogic { get; set; } // 0=None, 1=MR, 2=SnS, 3=SnSP
        public bool Dstgo { get; set; }
        public bool Dsm { get; set; }
        public int Mwh { get; set; } // 0=None, 1=P&M, 2=PO, 3=MO
        public bool OmodMerger { get; set; }

        public string DataDirectory { get; set; } = "";
        public string TargetInput { get; set; } = ""; // file name, as typed or picked
        public string TargetPath { get; set; } = "";  // full path to the target file
        public float MythicMultiplier { get; set; } = 1.0f;
        public bool TgoBaseHolsters { get; set; }
        public bool LongMeleeHolsters { get; set; } // polearms/staffs/spears get the melee holster (default No)

        // Melee holsters are in play: MWH Pistols & Melee, MWH Melee Only, or TGO (which always runs Pistols & Melee)
        public bool MeleeHolstersInPlay => EffectiveMwhSelection == 1 || EffectiveMwhSelection == 3;

        public string PatchPrefix => BaseLogic switch
        {
            1 => "mr_",
            2 => "sns_",
            3 => "snsp_",
            _ => "None"
        };

        public bool EnableTGO => Dstgo;
        public bool EnableDSM => Dsm && !Dstgo; // DSM and TGO lock each other out
        public int EffectiveMwhSelection => Dstgo ? 1 : Mwh; // only TGO includes MWH by default
        public bool EnableMWH => EffectiveMwhSelection > 0;

        public bool NothingSelected => PatchPrefix == "None" && !EnableTGO && !EnableDSM && !EnableMWH && !OmodMerger;
        public bool IsPureOmodMerger => OmodMerger && !EnableTGO && !EnableDSM && !EnableMWH && PatchPrefix == "None";
    }

    // The patch run itself: load, run the generators, write the .esm. It never asks a question;
    // the caller decides the overwrite answer and what to do with the result.
    public static class PatchRun
    {
        public static string GetOutputName(PatchChoices c)
        {
            if (c.IsPureOmodMerger) return "omod_merger_patch.esm";

            string targetNameWithoutExt = Path.GetFileNameWithoutExtension(c.TargetPath);
            string prefixString = "";

            if (c.Dstgo)
            {
                prefixString += "dstgo_"; // MWH is included in DSTGO, but only "dstgo_" is in the filename
            }
            else if (c.EnableDSM)
            {
                prefixString += "dsm_"; // DSM doesn't include MWH, so a selected MWH still adds "mwh_" below
            }

            if (c.PatchPrefix != "None")
            {
                prefixString += c.PatchPrefix; // patchPrefix already contains the trailing underscore (e.g., "sns_")
            }

            if (!c.Dstgo && c.Mwh > 0)
            {
                prefixString += "mwh_";
            }

            if (c.OmodMerger)
            {
                prefixString += "omod_merger_";
            }

            if (prefixString == "") prefixString = "patch_";

            return $"{prefixString}{targetNameWithoutExt}.esm";
        }

        public static string GetOutputPath(PatchChoices c)
        {
            string outputDirectory = Path.GetDirectoryName(c.TargetPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            // Default to Game directory for pure omod merger if targetPath was dummy
            if (c.IsPureOmodMerger) outputDirectory = c.DataDirectory;
            return Path.Combine(outputDirectory, GetOutputName(c));
        }

        // The generators are built for one version of each mod (your call, 2026-11-08, the same rule as Tools\DarkStarFix):
        // DarkStar - Total Gameplay Overhaul 2.1.0 and DarkStar Manufacturing 3.0.0. Their hardcoded records may be missing or
        // renumbered in any other version. The version is in the plugin header's description ("DarkStar 2.1.0 ...", "Version 3.0.0").
        public const string TgoVersion = "2.1.0";
        public const string DsmVersion = "3.0.0";

        // True when the plugin's header names the expected version; otherwise prints why and returns false.
        static bool IsSupportedVersion(IStarfieldModGetter mod, string modName, string expectedVersion)
        {
            string description = mod.ModHeader.Description ?? "";
            if (description.Contains(expectedVersion, StringComparison.Ordinal)) return true;
            string shown = description.Length == 0 ? "(no description)" : description.Replace("\r", " ").Replace("\n", " ");
            if (shown.Length > 120) shown = shown[..120] + "...";
            Program.CPrint($"\n[Error] This patcher is for {modName} {expectedVersion}. Your {mod.ModKey.FileName} says: '{shown}'.");
            Program.CPrint("No patch was written. A patcher update will support the new version once it's checked.");
            return false;
        }

        // Writes the patch to "<name>.esm.tmp" in the same folder, then moves it over the old file in one step. Closing the window
        // mid-run or a failed write never leaves a half-written .esm, and the old patch stays until the new one is complete.
        // The temporary name doesn't match the plugin's name, so Mutagen's name check is switched off for this write only
        // (the bytes written are the same).
        internal static PatchRunResult WritePatchSafely(StarfieldMod patchMod, string outputPath, Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryWriteParameters writeParams, string displayName)
        {
            string tempPath = outputPath + ".tmp";
            static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            try
            {
                patchMod.WriteToBinary(tempPath, writeParams with { ModKey = Mutagen.Bethesda.Plugins.Binary.Parameters.ModKeyOption.NoCheck });
            }
            catch (Exception ex)
            {
                TryDelete(tempPath);
                Program.DumpError(ex);
                return PatchRunResult.Error;
            }
            try
            {
                File.Move(tempPath, outputPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                TryDelete(tempPath);
                PrintFileLocked(displayName); // SF1Edit, Vortex or the game holds the old patch open
                return PatchRunResult.FileLocked;
            }
            return PatchRunResult.Success;
        }

        internal static void PrintFileLocked(string outputModName)
        {
            Program.CPrint($"\n[Fatal Error] FILE LOCK DETECTED! Windows blocked the script from overwriting '{outputModName}'.");
            Program.CPrint("Please close xEdit, Vortex, or any other tool that might be holding the file open, then try again.");
        }

        // The target can't be read (Mutagen refused it, or the file is broken): no patch is written, and the run ends with an error.
        static void PrintTargetRefused(string targetName, string reason, string whatFor = "patched")
        {
            Program.CPrint($"\n[Error] {targetName} can't be {whatFor}: {reason}");
            Program.CPrint("No patch was written.");
        }

        // darkstar.esm or DSM is in the Data folder, but the load order couldn't take it: says why (a plugin it needs, or the file itself).
        internal static PatchRunResult PrintNotLoaded(IGameEnvironment<IStarfieldMod, IStarfieldModGetter> env, string path, string dataDirectory)
        {
            string name = Path.GetFileName(path);
            if (MastersLoaded(env, path, name, dataDirectory, "used"))
            {
                PrintTargetRefused(name, env.LoadOrder.GetLoadErrors().FirstOrDefault(e => e.ModKey == ModKey.FromNameAndExtension(name))?.Reason ?? "the file could not be read.", "used");
            }
            return PatchRunResult.Error;
        }

        // False, with a message, when a master of the target isn't loaded: Mutagen would stop with a text for programmers, or give a
        // master it left out the wrong size and read the target's FormIDs wrong.
        static bool MastersLoaded(IGameEnvironment<IStarfieldMod, IStarfieldModGetter> env, string targetPath, string targetName, string dataDirectory, string whatFor = "patched")
        {
            var loadErrors = env.LoadOrder.GetLoadErrors();
            string Why(ModKey master) =>
                !File.Exists(Path.Combine(dataDirectory, master.FileName)) ? $"{master.FileName} isn't in the Data folder"
                : loadErrors.FirstOrDefault(e => e.ModKey == master) is { } error ? $"{master.FileName} couldn't be loaded ({error.Reason})"
                : $"{master.FileName} is in the Data folder, but it isn't enabled or a plugin it needs is missing";

            List<string> missing;
            try
            {
                missing = Mutagen.Bethesda.Plugins.Masters.MasterReferenceCollection.FromPath(targetPath, GameRelease.Starfield).Masters
                    .Select(m => m.Master)
                    .Where(m => env.LoadOrder.ListedOrder.FirstOrDefault(l => l.ModKey == m)?.Mod == null)
                    .Select(Why)
                    .ToList();
            }
            catch (Exception) { return true; } // not a readable plugin: the read that follows says what is wrong with it
            if (missing.Count == 0) return true;

            PrintTargetRefused(targetName, $"a plugin it needs isn't loaded: {string.Join("; ", missing)}.", whatFor);
            DataFolder.PrintMo2Hint();
            return false;
        }

        // Why a direct read failed, in the words Mutagen's load order uses for a dropped plugin (LoadOrderErrors).
        static string ReadFailureReason(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is DuplicateFormKeyException dup)
                    return $"refused: {dup.Pairs.Count} pair{(dup.Pairs.Count == 1 ? "" : "s")} of its records share a FormKey ({string.Join("; ", dup.Pairs)})";
            }
            string message = ex.Message;
            int lineEnd = message.IndexOfAny(new[] { '\r', '\n' });
            return $"could not be read: {(lineEnd < 0 ? message : message[..lineEnd])}";
        }

        public static PatchRunResult Execute(PatchChoices c, Func<string, bool> confirmOverwrite)
        {
            string targetInput = c.TargetInput;
            string targetPath = Path.GetFullPath(c.TargetPath); // the loader would look for a relative path inside Data
            string dataDirectory = c.DataDirectory;
            string patchPrefix = c.PatchPrefix;
            bool enableTGO = c.EnableTGO;
            bool enableDSM = c.EnableDSM;
            bool enableMWH = c.EnableMWH;
            int effectiveMwhSelection = c.EffectiveMwhSelection;
            bool isPureOmodMerger = c.IsPureOmodMerger;

            string outputModName = GetOutputName(c);
            var outputModKey = ModKey.FromNameAndExtension(outputModName);
            Program.TargetModKey = ModKey.FromNameAndExtension(targetInput);

            string outputPath = GetOutputPath(c);

            if (File.Exists(outputPath))
            {
                if (!confirmOverwrite(outputModName)) return PatchRunResult.Cancelled;

                // Find a lock (SF1Edit, Vortex) now, not after the whole patch has been built
                try { using (File.Open(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                catch (IOException)
                {
                    PrintFileLocked(outputModName);
                    return PatchRunResult.FileLocked;
                }
                catch (UnauthorizedAccessException) { } // read-only file etc.: not a lock; the write at the end reports it as before
            }

            Program.CPrint($"\n[System] All-in-One Patcher {Program.AppVersion}");
            Console.WriteLine($"\nTarget Mod Name: {targetInput}");
            Console.WriteLine($"Output Mod Name: {outputModName}");
            Console.WriteLine($"Data Folder: {dataDirectory}{(DataFolder.Note.Length > 0 ? $" ({DataFolder.Note})" : "")}");
            Console.WriteLine("\nSelections:");
            if (patchPrefix != "None") Console.WriteLine($"  - {patchPrefix}");
            if (enableTGO) Console.WriteLine("  - DarkStar - Total Gameplay Overhaul 2.1 (DSTGO)");
            if (enableDSM) Console.WriteLine("  - DarkStar Manufacturing 3.0 (DSM)");
            if (c.OmodMerger) Console.WriteLine("  - OMOD Merger (Merges conflicting OMOD overrides into single omod_merger_patch.esm)");

            if (enableMWH)
            {
                string mwhText = c.Mwh switch
                {
                    2 => "Pistols Only",
                    3 => "Melee Only",
                    _ => "Pistols & Melee"
                };
                Console.WriteLine($"  - Magnetic Weapon Holsters ({mwhText})");
            }
            if (c.NothingSelected) Console.WriteLine("  - None (Standalone)");
            Console.WriteLine();

            Program.CPrint($"\n[System] Target Mod: {Path.GetFileName(targetPath)}");
            Program.CPrint($"[System] Patch Output: {outputModName}");

            Program.CPrint($"  -> [System] Initializing Mutagen GameEnvironment for Starfield...");
            // The OMOD Merger compares mods across the whole load order. Every other mode only reads
            // the target, its masters and darkstar.esm, so only those are loaded (the "in-file" rule).
            List<string>? rootPlugins = null;
            if (!c.OmodMerger)
            {
                rootPlugins = new List<string> { targetPath };
                if (enableTGO) rootPlugins.Add("darkstar.esm");
                if (enableDSM) rootPlugins.Add(DsmPatchGenerator.DsmFileName);
            }
            // A target picked outside Data is read from the picked file, never from a plugin of the same name in Data.
            bool pickedOutsideData = !isPureOmodMerger && !DataFolder.Same(Path.GetDirectoryName(targetPath), dataDirectory);
            using var env = LoadOrderLoader.Build(dataDirectory, outputModName, rootPlugins, pickedOutsideData ? targetInput : null);

            // Mutagen (fixes.17) leaves out a plugin it can't read, such as one whose records share a FormID, and every
            // plugin that needs it as a master; the rest loads. Say which ones, and why.
            var loadErrors = env.LoadOrder.GetLoadErrors();
            var targetError = isPureOmodMerger ? null : loadErrors.FirstOrDefault(e => e.ModKey == Program.TargetModKey);
            foreach (var loadError in loadErrors)
            {
                if (loadError != targetError) Program.CPrint($"  -> [Warning] {loadError.ModKey.FileName} was not loaded: {loadError.Reason}");
            }

            if (!isPureOmodMerger)
            {
                // The masters first: when one isn't enabled, that is why the target couldn't be read, and it is said in plain words here
                if (!MastersLoaded(env, targetPath, targetInput, dataDirectory)) return PatchRunResult.Error;
                if (targetError != null)
                {
                    PrintTargetRefused(targetInput, targetError.Reason);
                    return PatchRunResult.Error;
                }
            }

            var targetMod = env.LoadOrder.ListedOrder.FirstOrDefault(m => m.ModKey == Program.TargetModKey)?.Mod;
            var readParams = new Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryReadParameters()
            {
                MasterFlagsLookup = new NativeMasterFlagCache(env.LoadOrder)
            };

            // A target picked outside Data is read as an overlay, as the load order reads its own plugins. A full import (CreateFromBinary)
            // must not be used here: on Mutagen fixes.31, records copied from one can be written with wrong bytes
            // (scxWeapon_Handcannon_Hawkmoon (000002:sfc3drifter.esm) became ..._Thorn (000003); notes/program/mo2_test.md).
            using var readFiles = new Noggog.DisposableBucket(); // an overlay holds its file open until the run ends
            if (targetMod == null && !isPureOmodMerger)
            {
                Program.CPrint($"  -> [System] Reading {targetPath}");
                try
                {
                    var overlay = StarfieldMod.CreateFromBinaryOverlay(targetPath, StarfieldRelease.Starfield, readParams);
                    readFiles.Add(overlay);
                    targetMod = overlay;
                }
                catch (Exception ex)
                {
                    // A refused plugin (DuplicateFormKeyException) or a file Mutagen can't read: no patch, no crash
                    PrintTargetRefused(targetInput, ReadFailureReason(ex));
                    return PatchRunResult.Error;
                }
            }

            var patchMod = new StarfieldMod(outputModKey, StarfieldRelease.Starfield);
            patchMod.ModHeader.Stats.NextFormID = 1; // Starfield light plugins can use 0x001-0xFFF (matches xEdit compaction); Mutagen defaults to 0x800

            var state = new AllInOneState
            {
                Environment = env,
                TargetMod = targetMod,
                PatchMod = patchMod,
                MythicMultiplier = c.MythicMultiplier,
                WeaponDict = Program.WeaponDict,
                TargetInputName = targetInput,
                OutputModName = outputModName,
                MwhSelection = effectiveMwhSelection,
                BaseLogicSelection = c.BaseLogic.ToString(),
                TgoBaseHolsters = c.TgoBaseHolsters,
                LongMeleeHolsters = c.LongMeleeHolsters && c.MeleeHolstersInPlay
            };

            try
            {
                if (enableTGO)
                {
                    var dsModKey = ModKey.FromNameAndExtension("darkstar.esm");
                    IStarfieldModGetter? dsMod = env.LoadOrder.ListedOrder.FirstOrDefault(m => m.ModKey == dsModKey)?.Mod;
                    if (dsMod == null) {
                        string dsPath = Path.Combine(dataDirectory, "darkstar.esm");
                        if (File.Exists(dsPath)) return PrintNotLoaded(env, dsPath, dataDirectory);
                        Program.CPrint("\n[Error] darkstar.esm was not found in the Data folder. Install DarkStar - Total Gameplay Overhaul 2.1 first.");
                        DataFolder.PrintMo2Hint();
                        return PatchRunResult.DarkStarMissing;
                    }
                    if (!IsSupportedVersion(dsMod, "DarkStar - Total Gameplay Overhaul", TgoVersion)) return PatchRunResult.UnsupportedVersion;
                    state.DarkstarMod = dsMod;
                    DarkstarPatchGenerator.GeneratePatch(state);
                    Console.WriteLine($"  -> [Success] Patched DSTGO records.");
                }
                else if (enableDSM)
                {
                    var dsmModKey = ModKey.FromNameAndExtension(DsmPatchGenerator.DsmFileName);
                    IStarfieldModGetter? dsmMod = env.LoadOrder.ListedOrder.FirstOrDefault(m => m.ModKey == dsmModKey)?.Mod;
                    if (dsmMod == null)
                    {
                        string dsmPath = Path.Combine(dataDirectory, DsmPatchGenerator.DsmFileName);
                        if (File.Exists(dsmPath)) return PrintNotLoaded(env, dsmPath, dataDirectory);
                        Program.CPrint($"\n[Error] {DsmPatchGenerator.DsmFileName} was not found in the Data folder. Install DarkStar Manufacturing 3.0 first.");
                        DataFolder.PrintMo2Hint();
                        return PatchRunResult.DsmMissing;
                    }
                    if (!IsSupportedVersion(dsmMod, "DarkStar Manufacturing", DsmVersion)) return PatchRunResult.UnsupportedVersion;
                    state.DsmMod = dsmMod;
                    DsmPatchGenerator.GeneratePatch(state);
                    Console.WriteLine($"  -> [Success] Patched DSM records.");
                }


                if (c.OmodMerger)
                {
                    OmodConflictPatcher.GeneratePatch(state);
                }

                if (enableMWH)
                {
                    enableMWH = MagneticHolstersPatcher.InjectHolsterKeywords(state);
                }

                if (c.BaseLogic > 0)
                {
                    SwapNSavePatcher.RunUnifiedPatcherLogic(state);
                }
                state.FinishMk3?.Invoke(); // last: its new records must not move any other record's FormID
            }
            catch (Exception ex)
            {
                Program.DumpError(ex);
                return PatchRunResult.Error;
            }

            if (!patchMod.EnumerateMajorRecords().Any())
            {
                Program.CPrint("\n[Notice] No records were modified or generated. Skipping .esm file creation.");
                return PatchRunResult.NoRecords;
            }

            Program.CPrint($"\n[System] Compiling and natively serializing Masters to:\n  {outputPath}");

            Program.CPrint($"  -> [System] Post-Processing: Resolving Masters via Native Environment Cache...");

            // Mutagen builds the master list from the patch's own references when it writes.
            // Only a target picked outside Data needs registering: everything else comes from the load order.
            var masterFlagCache = new NativeMasterFlagCache(env.LoadOrder);
            masterFlagCache.AddExtraMaster(targetMod);
            var writeParams = masterFlagCache.CreateWriteParameters();

            // 4. Save to Disk
            NativeMasterFlagCache.SetPatchMasterFlag(patchMod, msg => Program.CPrint($"  -> [Logic] {msg}"));
            var written = WritePatchSafely(patchMod, outputPath, writeParams, outputModName);
            if (written != PatchRunResult.Success) return written;

            Console.WriteLine("\n=================================================================================");
            Program.CPrint($" [SUCCESS] Created patch: {outputModName}");
            Console.WriteLine("---------------------------------------------------------------------------------");
            if (enableTGO) Program.CPrint(" - Added DarkStar - Total Gameplay Overhaul 2.1 (DSTGO) compatibility.");
            if (enableDSM) Program.CPrint(" - Added DarkStar Manufacturing 3.0 (DSM) compatibility.");
            if (enableMWH && !enableTGO)
            {
                string mwhText = effectiveMwhSelection switch { 1 => "Pistols and Melee", 2 => "Pistols Only", 3 => "Melee Only", _ => "" };
                string displayMwh = string.IsNullOrEmpty(mwhText) ? "" : $" ({mwhText})";
                Program.CPrint($" - Added Magnetic Weapon Holsters{displayMwh} compatibility.");
            }
            if (patchPrefix != "None")
            {
                string logicName = patchPrefix switch {
                    "sns_" => "SwapNSave",
                    "snsp_" => "SwapNSavePlus",
                    "mr_" => "ModRequired",
                    _ => patchPrefix.TrimEnd('_')
                };
                Program.CPrint($" - Added {logicName} compatibility.");
            }
            Console.WriteLine("=================================================================================");
            DataFolder.PrintMo2PatchNote(outputPath);

            return PatchRunResult.Success;
        }
    }
}
