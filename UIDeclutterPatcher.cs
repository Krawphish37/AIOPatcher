using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Environments;

namespace StarfieldMutagenMultiTool
{
    public static class UIDeclutterPatcher
    {
        public const string PatchName = "dstgo_ui_declutter.esm";

        // Success = patch written; NoRecords = nothing to hide; DarkStarMissing / FileLocked / Error = no patch (the reason is printed).
        public static PatchRunResult RunPatcher()
        {
            string patchName = PatchName;
            if (!Program.TryGetDataDirectory(out string dataFolder)) return PatchRunResult.Error;
            string patchPath = Path.Combine(dataFolder, patchName);

            try
            {
                Console.WriteLine($"[System] All-in-One Patcher {Program.AppVersion}");
                Console.WriteLine($"Data Folder: {dataFolder}{(DataFolder.Note.Length > 0 ? $" ({DataFolder.Note})" : "")}");
                Console.WriteLine("[UIDeclutter] Loading environment for darkstar.esm...");
                using var env = LoadOrderLoader.Build(dataFolder, patchName, new[] { "darkstar.esm" });

                var darkStarMod = env.LoadOrder.ListedOrder.FirstOrDefault(x => x.ModKey.FileName.String.Equals("darkstar.esm", StringComparison.OrdinalIgnoreCase))?.Mod;
                var starfieldMod = env.LoadOrder.ListedOrder.FirstOrDefault(x => x.ModKey.FileName.String.Equals("starfield.esm", StringComparison.OrdinalIgnoreCase))?.Mod;

                if (darkStarMod == null)
                {
                    string dsPath = Path.Combine(dataFolder, "darkstar.esm");
                    if (File.Exists(dsPath)) return PatchRun.PrintNotLoaded(env, dsPath, dataFolder);
                    Console.WriteLine("[Error] darkstar.esm was not found in the Data folder. Install DarkStar - Total Gameplay Overhaul 2.1 first.");
                    DataFolder.PrintMo2Hint();
                    return PatchRunResult.DarkStarMissing;
                }
                if (starfieldMod == null)
                {
                    Console.WriteLine("[Error] Starfield.esm was not found in the Data folder.");
                    return PatchRunResult.Error;
                }

                var patchMod = new StarfieldMod(ModKey.FromNameAndExtension(patchName), StarfieldRelease.Starfield);
                patchMod.ModHeader.Stats.NextFormID = 1; // Starfield light plugins can use 0x001-0xFFF (matches xEdit compaction); Mutagen defaults to 0x800
                int modifiedCount = 0;

                var dontShowInUiKeyword = new FormKey(starfieldMod.ModKey, 0x00374EFA);

                void ProcessOmod(IAObjectModificationGetter baseOmod, IGroup<AObjectModification> group)
                {
                    if (baseOmod.EditorID == null) return;
                    bool isTarget = (baseOmod.EditorID.Contains("Quality_", StringComparison.OrdinalIgnoreCase) || 
                                     baseOmod.EditorID.Contains("_Blank", StringComparison.OrdinalIgnoreCase) ||
                                     baseOmod.EditorID.Contains("Generic_Reticle_", StringComparison.OrdinalIgnoreCase) ||
                                     baseOmod.EditorID.Contains("_Projectile_", StringComparison.OrdinalIgnoreCase)) 
                                     && !baseOmod.EditorID.Contains("TiersAny", StringComparison.OrdinalIgnoreCase);

                    if (isTarget)
                    {
                        if (baseOmod is IWeaponModificationGetter baseWep)
                        {
                            if (baseWep.Properties != null && baseWep.Properties.OfType<IObjectModFormLinkIntPropertyGetter<Weapon.Property>>().Any(p => p.Property == Weapon.Property.Keyword && p.Record.FormKey == dontShowInUiKeyword))
                            {
                                return;
                            }
                            var wepMod = (WeaponModification)group.GetOrAddAsOverride(baseOmod);
                            var pDontShow = new Mutagen.Bethesda.Starfield.ObjectModFormLinkIntProperty<Mutagen.Bethesda.Starfield.Weapon.Property>
                            {
                                Property = Mutagen.Bethesda.Starfield.Weapon.Property.Keyword,
                                FunctionType = Mutagen.Bethesda.Starfield.ObjectModProperty.FormLinkFunctionType.Add,
                                Value = 0
                            };
                            pDontShow.Record.SetTo(dontShowInUiKeyword);

                            if (wepMod.Properties != null)
                            {
                                wepMod.Properties.Add(pDontShow);
                                modifiedCount++;
                            }
                        }
                        else if (baseOmod is IArmorModificationGetter baseArm)
                        {
                            if (baseArm.Properties != null && baseArm.Properties.OfType<IObjectModFormLinkIntPropertyGetter<Armor.Property>>().Any(p => p.Property == Armor.Property.Keyword && p.Record.FormKey == dontShowInUiKeyword))
                            {
                                return;
                            }
                            var armMod = (ArmorModification)group.GetOrAddAsOverride(baseOmod);
                            var pDontShow = new Mutagen.Bethesda.Starfield.ObjectModFormLinkIntProperty<Mutagen.Bethesda.Starfield.Armor.Property>
                            {
                                Property = Mutagen.Bethesda.Starfield.Armor.Property.Keyword,
                                FunctionType = Mutagen.Bethesda.Starfield.ObjectModProperty.FormLinkFunctionType.Add,
                                Value = 0
                            };
                            pDontShow.Record.SetTo(dontShowInUiKeyword);

                            if (armMod.Properties != null)
                            {
                                armMod.Properties.Add(pDontShow);
                                modifiedCount++;
                            }
                        }
                    }
                }

                foreach (var omod in darkStarMod.ObjectModifications)
                {
                    ProcessOmod(omod, patchMod.ObjectModifications);
                }

                if (modifiedCount > 0)
                {
                    Console.WriteLine($"[UIDeclutter] Added DontShowInUI to {modifiedCount} OMODs.");

                    var writeParams = new NativeMasterFlagCache(env.LoadOrder).CreateWriteParameters();

                    NativeMasterFlagCache.SetPatchMasterFlag(patchMod, msg => Console.WriteLine($"[UIDeclutter] {msg}"));
                    var written = PatchRun.WritePatchSafely(patchMod, patchPath, writeParams, patchName);
                    if (written != PatchRunResult.Success) return written;
                    Console.WriteLine($"[UIDeclutter] Copied {patchName} to Data folder.");
                    DataFolder.PrintMo2PatchNote(patchPath);
                    return PatchRunResult.Success;
                }
                else
                {
                    Console.WriteLine("[UIDeclutter] No matching OMODs found to patch.");
                    return PatchRunResult.NoRecords;
                }
            }
            catch (Exception ex)
            {
                Program.DumpError(ex);
                return PatchRunResult.Error;
            }
        }
    }
}
