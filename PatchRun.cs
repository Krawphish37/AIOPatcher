using Mutagen.Bethesda;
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
        static void PrintTargetRefused(string targetName, string reason)
        {
            Program.CPrint($"\n[Error] {targetName} can't be patched: {reason}");
            Program.CPrint("No patch was written.");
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
            string targetPath = c.TargetPath;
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
            using var env = LoadOrderLoader.Build(dataDirectory, outputModName, rootPlugins);

            // Mutagen (fixes.17) leaves out a plugin it can't read, such as one whose records share a FormID, and every
            // plugin that needs it as a master; the rest loads. Say which ones, and why.
            var loadErrors = env.LoadOrder.GetLoadErrors();
            foreach (var loadError in loadErrors)
            {
                Program.CPrint($"  -> [Warning] {loadError.ModKey.FileName} was not loaded: {loadError.Reason}");
            }

            if (!isPureOmodMerger)
            {
                var targetError = loadErrors.FirstOrDefault(e => e.ModKey == Program.TargetModKey);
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

            if (targetMod == null && !isPureOmodMerger)
            {
                Program.CPrint($"  -> [Warning] {targetInput} not found in Load Order. Loading directly from binary...");
                try
                {
                    targetMod = StarfieldMod.CreateFromBinary(targetPath, StarfieldRelease.Starfield, readParams);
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
                        if (!File.Exists(dsPath))
                        {
                            Program.CPrint("\n[Error] darkstar.esm was not found in the Data folder. Install DarkStar - Total Gameplay Overhaul 2.1 first.");
                            return PatchRunResult.DarkStarMissing;
                        }
                        Console.WriteLine($"  -> [System] Target records loaded. Loading DarkStar master: {dsPath}");
                        dsMod = StarfieldMod.CreateFromBinary(dsPath, StarfieldRelease.Starfield, readParams, importMask: new GroupMask(true) { ResearchProjects = false });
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
                        if (!File.Exists(dsmPath))
                        {
                            Program.CPrint($"\n[Error] {DsmPatchGenerator.DsmFileName} was not found in the Data folder. Install DarkStar Manufacturing 3.0 first.");
                            return PatchRunResult.DsmMissing;
                        }
                        Console.WriteLine($"  -> [System] Target records loaded. Loading DarkStar Manufacturing master: {dsmPath}");
                        dsmMod = DsmPatchGenerator.LoadDsmFromFile(dsmPath, readParams);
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
            // The target or darkstar.esm only need registering if they were read from outside the load order.
            var masterFlagCache = new NativeMasterFlagCache(env.LoadOrder);
            masterFlagCache.AddExtraMaster(targetMod);
            masterFlagCache.AddExtraMaster(state.DarkstarMod);
            masterFlagCache.AddExtraMaster(state.DsmMod);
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

            return PatchRunResult.Success;
        }
    }
}
