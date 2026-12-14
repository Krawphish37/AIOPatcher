using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using System;
using System.Collections.Generic;
using System.Linq;
using static StarfieldMutagenMultiTool.Program; // For CPrint and helper methods

namespace StarfieldMutagenMultiTool.Patchers
{
    public static class SwapNSavePatcher
    {
        // A recipe with no perks, no components and no conditions: already free, so the standard-recipe branches change nothing.
        private static bool AlreadyFree(IConstructibleObjectGetter cobj) =>
            (cobj.RequiredPerks == null || cobj.RequiredPerks.Count == 0) &&
            (cobj.ConstructibleComponents == null || cobj.ConstructibleComponents.Count == 0) &&
            (cobj.Conditions == null || cobj.Conditions.Count == 0);

        public static void RunUnifiedPatcherLogic(AllInOneState state)
        {
            string choice = state.BaseLogicSelection!;
            IStarfieldModGetter targetMod = state.TargetMod!;
            StarfieldMod patchMod = state.PatchMod!;

            CPrint("  -> [Logic] Building Weapon Name Resolution Dictionary...");
            // A copy per run: the names learned from this mod must not leak into the next run in the same window session
            var weaponDict = new Dictionary<string, string>(WeaponDict, StringComparer.OrdinalIgnoreCase);

            CPrint("  -> [Logic] Scanning target mod for custom WEAP overrides...");
            var defaultTemplateOmods = new HashSet<FormKey>();
            foreach (var weap in targetMod.Weapons)
            {
                if (!UniversalItemFilter.IsValidWeapon(weap, state.Environment!.LinkCache)) continue;
                var weapEdid = weap.EditorID ?? string.Empty;
                var weapFullName = weap.Name?.String ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(weapEdid) && !string.IsNullOrWhiteSpace(weapFullName))
                {
                    string tag = weapEdid.ToLower();
                    if (tag.StartsWith("wep_")) tag = tag.Substring(4);
                    else if (tag.StartsWith("weapon_")) tag = tag.Substring(7);
                    weaponDict[tag.ToUpper()] = weapFullName;
                }

                if (weap.ObjectTemplates != null && weap.ObjectTemplates.Count > 0)
                {
                    var tmpl = weap.ObjectTemplates.FirstOrDefault(t => t.Default) ?? weap.ObjectTemplates.FirstOrDefault();
                    if (tmpl != null && tmpl.Includes != null)
                    {
                        foreach (var inc in tmpl.Includes)
                        {
                            if (!inc.Mod.IsNull) defaultTemplateOmods.Add(inc.Mod.FormKey);
                        }
                    }
                }
            }

            foreach (var armo in targetMod.Armors)
            {
                if (!UniversalItemFilter.IsValidArmor(armo)) continue;
                if (armo.ObjectTemplates != null && armo.ObjectTemplates.Count > 0)
                {
                    var tmpl = armo.ObjectTemplates.FirstOrDefault(t => t.Default) ?? armo.ObjectTemplates.FirstOrDefault();
                    if (tmpl != null && tmpl.Includes != null)
                    {
                        foreach (var inc in tmpl.Includes)
                        {
                            if (!inc.Mod.IsNull) defaultTemplateOmods.Add(inc.Mod.FormKey);
                        }
                    }
                }
            }

            string logicName = state.BaseLogicSelection == "None" ? "OMOD" : (state.BaseLogicSelection ?? "OMOD");
            CPrint($"  -> [Logic] Processing {logicName} OMODs natively...");
            var dontShowUiKeyword = ModKey.FromNameAndExtension("Starfield.esm").MakeFormKey(0x00374EFA);
            var omodToMiscMap = new Dictionary<FormKey, FormKey>();

            int patchedOmodCount = 0;
            int repairedCobjCount = 0;
            int generatedSwapCount = 0;

            CPrint("  -> [Logic] Processing OMODs...");
            foreach (var omodOverlay in targetMod.ObjectModifications)
            {
                var edid = omodOverlay.EditorID ?? string.Empty;
                var fullName = omodOverlay.Name?.String ?? string.Empty;

                if (IsNonsense(edid, fullName)) continue;
                bool isStd = IsStandard(edid, fullName) || defaultTemplateOmods.Contains(omodOverlay.FormKey);

                try
                {
                    // NATIVE GET OR ADD AS OVERRIDE
                    var omod = patchMod.ObjectModifications.GetOrAddAsOverride(omodOverlay);

                    if (isStd && (choice == "2" || choice == "3"))
                    {
                        if (omod is Mutagen.Bethesda.Starfield.WeaponModification wmod)
                        {
                            bool hasHideProp = false;
                            foreach (var prop in wmod.Properties) {
                                if (prop is Mutagen.Bethesda.Starfield.IObjectModFormLinkIntPropertyGetter<Mutagen.Bethesda.Starfield.Weapon.Property> intProp) {
                                    if (intProp.Record.FormKey == dontShowUiKeyword) {
                                        hasHideProp = true;
                                        break;
                                    }
                                }
                            }
                            
                            if (!hasHideProp) {
                                var newProp = new Mutagen.Bethesda.Starfield.ObjectModFormLinkIntProperty<Mutagen.Bethesda.Starfield.Weapon.Property>();
                                newProp.Property = Mutagen.Bethesda.Starfield.Weapon.Property.Keyword;
                                newProp.FunctionType = Mutagen.Bethesda.Starfield.ObjectModProperty.FormLinkFunctionType.Add;
                                newProp.Value = 1u;
                                newProp.Record.SetTo(dontShowUiKeyword);
                                
                                wmod.Properties.Add(newProp);
                            }
                        }
                        else if (omod is Mutagen.Bethesda.Starfield.ArmorModification amod)
                        {
                            bool hasHideProp = false;
                            foreach (var prop in amod.Properties) {
                                if (prop is Mutagen.Bethesda.Starfield.IObjectModFormLinkIntPropertyGetter<Mutagen.Bethesda.Starfield.Armor.Property> intProp) {
                                    if (intProp.Record.FormKey == dontShowUiKeyword) {
                                        hasHideProp = true;
                                        break;
                                    }
                                }
                            }

                            if (!hasHideProp) {
                                var newProp = new Mutagen.Bethesda.Starfield.ObjectModFormLinkIntProperty<Mutagen.Bethesda.Starfield.Armor.Property>();
                                newProp.Property = Mutagen.Bethesda.Starfield.Armor.Property.Keyword;
                                newProp.FunctionType = Mutagen.Bethesda.Starfield.ObjectModProperty.FormLinkFunctionType.Add;
                                newProp.Value = 1u;
                                newProp.Record.SetTo(dontShowUiKeyword);
                                
                                amod.Properties.Add(newProp);
                            }
                        }
                    }

                    string weaponName = GetWeaponNameFromOMOD(edid, weaponDict);
                    string modName = EnhanceGenericName(edid, fullName);

                    var miscItem = patchMod.MiscItems.AddNew("MiscMod_" + edid);
                    miscItem.Name = $"Mod - {weaponName} - {modName}";

                    // Loose mods have no base item, so ObjectBounds come from the vanilla record that uses the same model.
                    if (choice == "2") // SwapNSave
                    {
                        miscItem.Value = 100;
                        miscItem.Weight = 0.50f;
                        miscItem.Model = new Mutagen.Bethesda.Starfield.Model { File = @"SetDressing\OutfitContainer01.nif" };
                        // Loot_Storage_LC102_GuestOutfit (1809F3:Starfield.esm)
                        miscItem.ObjectBounds = new ObjectBounds
                        {
                            First = new P3Float(-0.26464844f, -0.20669045f, 0.0009460449f),
                            Second = new P3Float(0.26416016f, 0.20712791f, 0.23083496f)
                        };
                    }
                    else // ModRequired & SwapNSavePlus
                    {
                        miscItem.Value = 1;
                        miscItem.Weight = 0f;
                        miscItem.Model = new Mutagen.Bethesda.Starfield.Model { File = @"SetDressing\WeaponsCases\weaponscase_pistols01.nif" };
                        // Loot_Display_WeaponsCase_Pistols_Common (246226:Starfield.esm)
                        miscItem.ObjectBounds = new ObjectBounds
                        {
                            First = new P3Float(-0.35156372f, -0.22236176f, -0.00249134f),
                            Second = new P3Float(0.35399902f, 0.25249174f, 0.21258056f)
                        };
                    }

                    omod.LooseMod.SetTo(miscItem.FormKey);

                    omodToMiscMap[omodOverlay.FormKey] = miscItem.FormKey;
                    patchedOmodCount++;

                }
                catch (Exception ex)
                {
                    CPrint($"  -> [Warning] Failed to patch OMOD {edid}: {ex.Message}");
                }
            }

            CPrint("  -> [Logic] Processing COBJs: Extracting Native Overrides and translating Condition schemas...");
            // Built once, instead of a full search of the mod's OMODs for every recipe (same first-match results)
            var omodByKey = new Dictionary<FormKey, IAObjectModificationGetter>();
            var omodByEdid = new Dictionary<string, IAObjectModificationGetter>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in targetMod.ObjectModifications)
            {
                omodByKey.TryAdd(m.FormKey, m);
                if (m.EditorID != null) omodByEdid.TryAdd(m.EditorID, m);
            }
            foreach (var cobjOverlay in targetMod.ConstructibleObjects)
            {
                var edid = cobjOverlay.EditorID ?? string.Empty;
                var fullName = string.Empty;

                if (IsNonsense(edid, fullName)) continue;
                if (!edid.ToUpper().Contains("CO_GUN") && !edid.ToUpper().Contains("CO_MELEE")) continue;
                if (edid.ToUpper().Contains("_SWAP")) continue;

                FormKey? targetCreatedObjKey = cobjOverlay.CreatedObject?.FormKey;
                bool bWasRepaired = false;

                if (targetCreatedObjKey == null || targetCreatedObjKey.Value.IsNull)
                {
                    string targetEdid = string.Empty;
                    string lowerEdid = edid.ToLower();
                    int p = lowerEdid.IndexOf("co_gun_");

                    if (p >= 0) targetEdid = edid.Substring(0, p) + edid.Substring(p + 7);
                    else
                    {
                        p = lowerEdid.IndexOf("co_melee_");
                        if (p >= 0) targetEdid = edid.Substring(0, p) + edid.Substring(p + 9);
                    }

                    if (!string.IsNullOrWhiteSpace(targetEdid))
                    {
                        targetEdid = targetEdid.Replace("RussianHR", "RussianHuntingRifle", StringComparison.OrdinalIgnoreCase)
                                               .Replace("OldEarthAR", "OldEarthAssaultRifle", StringComparison.OrdinalIgnoreCase)
                                               .Replace("RussianAR", "OldEarthAssaultRifle", StringComparison.OrdinalIgnoreCase);

                        if (omodByEdid.TryGetValue(targetEdid, out var repairedMod))
                        {
                            targetCreatedObjKey = repairedMod.FormKey;
                            bWasRepaired = true;
                        }
                    }
                }

                if (targetCreatedObjKey == null || targetCreatedObjKey.Value.IsNull) continue;

                IAObjectModificationGetter? createdOmod = omodByKey.TryGetValue(targetCreatedObjKey.Value, out var ownOmod) ? ownOmod
                    : patchMod.ObjectModifications.TryGetValue(targetCreatedObjKey.Value, out var madeOmod) ? madeOmod : null;

                bool isStd = IsStandard(edid, fullName);
                if (createdOmod != null)
                {
                    string cEdid = createdOmod.EditorID ?? "";
                    string cName = createdOmod.Name?.String ?? "";
                    if (IsStandard(cEdid, cName) || defaultTemplateOmods.Contains(createdOmod.FormKey)) isStd = true;
                }

                bool hasMisc = omodToMiscMap.TryGetValue(targetCreatedObjKey.Value, out FormKey miscKey);

                try
                {
                    if (choice == "2") // SwapNSave
                    {
                        if (bWasRepaired)
                        {
                            var overrideCobj = patchMod.ConstructibleObjects.GetOrAddAsOverride(cobjOverlay);
                            overrideCobj.CreatedObject.SetTo(targetCreatedObjKey.Value);
                            repairedCobjCount++;
                        }
                    }
                    else if (choice == "3") // SwapNSavePlus
                    {
                        if (isStd)
                        {
                            // Already free and nothing to repair: an override would change nothing (no ITM records)
                            if (bWasRepaired || !AlreadyFree(cobjOverlay))
                            {
                                var overrideCobj = patchMod.ConstructibleObjects.GetOrAddAsOverride(cobjOverlay);
                                if (bWasRepaired) overrideCobj.CreatedObject.SetTo(targetCreatedObjKey.Value);

                                overrideCobj.RequiredPerks?.Clear();
                                overrideCobj.ConstructibleComponents?.Clear();
                                overrideCobj.Conditions?.Clear();
                            }
                        }
                        else if (hasMisc)
                        {
                            var overrideCobj = patchMod.ConstructibleObjects.GetOrAddAsOverride(cobjOverlay);
                            if (bWasRepaired) overrideCobj.CreatedObject.SetTo(targetCreatedObjKey.Value);

                            // Preserves original research conditions and safely appends!
                            var cond = new Mutagen.Bethesda.Starfield.ConditionFloat();
                            var data = new Mutagen.Bethesda.Starfield.GetItemCountConditionData();
                            data.FirstParameter.SetTo(miscKey);
                            cond.Data = data;
                            cond.CompareOperator = Mutagen.Bethesda.Starfield.CompareOperator.EqualTo;
                            cond.ComparisonValue = 0f;
                            // Appended (AND) as before; but if the recipe's last condition has the OR flag, the new one would join that
                            // OR group and the research gate could be skipped, so it goes first instead: "has none" AND (the original conditions).
                            if (overrideCobj.Conditions.Count > 0 && overrideCobj.Conditions[^1].Flags.HasFlag(Mutagen.Bethesda.Starfield.Condition.Flag.OR))
                                overrideCobj.Conditions.Insert(0, cond);
                            else
                                overrideCobj.Conditions.Add(cond);



                            var swapCobj = patchMod.ConstructibleObjects.DuplicateInAsNewRecord(cobjOverlay);
                            swapCobj.EditorID = edid + "_Swap";
                            swapCobj.CreatedObject.SetTo(targetCreatedObjKey.Value);
                            if (cobjOverlay.WorkbenchKeyword != null) swapCobj.WorkbenchKeyword.SetTo(cobjOverlay.WorkbenchKeyword.FormKey);
                            swapCobj.RequiredPerks?.Clear();

                            if (swapCobj.ConstructibleComponents == null) swapCobj.ConstructibleComponents = new Noggog.ExtendedList<Mutagen.Bethesda.Starfield.ConstructibleObjectComponent>();
                            else swapCobj.ConstructibleComponents.Clear();
                            var comp = new Mutagen.Bethesda.Starfield.ConstructibleObjectComponent();
                            comp.Component.SetTo(miscKey);
                            comp.RequiredCount = 1;
                            swapCobj.ConstructibleComponents.Add(comp);
                            
                            swapCobj.Conditions.Clear();
                            var swapCond = new Mutagen.Bethesda.Starfield.ConditionFloat();
                            var swapData = new Mutagen.Bethesda.Starfield.GetItemCountConditionData();
                            swapData.FirstParameter.SetTo(miscKey);
                            swapCond.Data = swapData;
                            swapCond.CompareOperator = Mutagen.Bethesda.Starfield.CompareOperator.GreaterThanOrEqualTo;
                            swapCond.ComparisonValue = 1f;
                            swapCobj.Conditions.Add(swapCond);

                            generatedSwapCount++;
                        }
                    }
                    else if (choice == "1") // ModRequired
                    {
                        if (isStd)
                        {
                            // Already free and nothing to repair: an override would change nothing (no ITM records)
                            if (bWasRepaired || !AlreadyFree(cobjOverlay))
                            {
                                var overrideCobj = patchMod.ConstructibleObjects.GetOrAddAsOverride(cobjOverlay);
                                if (bWasRepaired) overrideCobj.CreatedObject.SetTo(targetCreatedObjKey.Value);

                                overrideCobj.RequiredPerks?.Clear();
                                overrideCobj.ConstructibleComponents?.Clear();
                                overrideCobj.Conditions.Clear();
                            }
                        }
                        else if (hasMisc)
                        {
                            var overrideCobj = patchMod.ConstructibleObjects.GetOrAddAsOverride(cobjOverlay);
                            if (bWasRepaired) overrideCobj.CreatedObject.SetTo(targetCreatedObjKey.Value);

                            overrideCobj.RequiredPerks?.Clear();
                            overrideCobj.Conditions.Clear();

                            if (overrideCobj.ConstructibleComponents == null) 
                                overrideCobj.ConstructibleComponents = new Noggog.ExtendedList<Mutagen.Bethesda.Starfield.ConstructibleObjectComponent>();
                            else 
                                overrideCobj.ConstructibleComponents.Clear();

                            var comp = new Mutagen.Bethesda.Starfield.ConstructibleObjectComponent();
                            comp.Component.SetTo(miscKey);
                            comp.RequiredCount = 1;
                            overrideCobj.ConstructibleComponents.Add(comp);
                            
                            var cond = new Mutagen.Bethesda.Starfield.ConditionFloat();
                            var data = new Mutagen.Bethesda.Starfield.GetItemCountConditionData();
                            data.FirstParameter.SetTo(miscKey);
                            cond.Data = data;
                            cond.CompareOperator = Mutagen.Bethesda.Starfield.CompareOperator.GreaterThanOrEqualTo;
                            cond.ComparisonValue = 1f;
                            overrideCobj.Conditions.Add(cond);
                        }
                    }
                }
                catch (Exception ex)
                {
                    CPrint($"  -> [Warning] Failed to patch COBJ {edid}: {ex.Message}");
                }
            }

            if (choice == "3")
            {
                CPrint($"  -> [Success] Patched {patchedOmodCount} OMODs, Repaired {repairedCobjCount} COBJs, Generated {generatedSwapCount} Swaps.");
            }
            else
            {
                CPrint($"  -> [Success] Patched {patchedOmodCount} OMODs, Repaired {repairedCobjCount} COBJs.");
            }
        }

        
    }
}

