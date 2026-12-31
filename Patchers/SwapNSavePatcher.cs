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
            }

            // Parts and recipes are picked by their records, not their names (1.0.2)
            var parts = new WeaponParts(targetMod, state.Environment!.LinkCache);

            string logicName = state.BaseLogicSelection == "None" ? "OMOD" : (state.BaseLogicSelection ?? "OMOD");
            CPrint($"  -> [Logic] Processing {logicName} OMODs natively...");
            var dontShowUiKeyword = ModKey.FromNameAndExtension("Starfield.esm").MakeFormKey(0x00374EFA);
            var omodToMiscMap = new Dictionary<FormKey, FormKey>(); // part -> its loose mod

            int patchedOmodCount = 0;
            int repairedCobjCount = 0;
            int generatedSwapCount = 0;

            CPrint("  -> [Logic] Processing OMODs...");
            foreach (var omodOverlay in targetMod.ObjectModifications)
            {
                if (!parts.IsPart(omodOverlay.FormKey)) continue;
                var edid = omodOverlay.EditorID ?? string.Empty;
                try
                {
                    GiveLooseMod(patchMod.ObjectModifications.GetOrAddAsOverride(omodOverlay), omodOverlay, edid, "");
                }
                catch (Exception ex)
                {
                    CPrint($"  -> [Warning] Failed to patch OMOD {edid}: {ex.Message}");
                }
            }

            CPrint("  -> [Logic] Processing COBJs: Extracting Native Overrides and translating Condition schemas...");
            foreach (var cobjOverlay in targetMod.ConstructibleObjects)
            {
                var edid = cobjOverlay.EditorID ?? string.Empty;
                if (edid.Contains("_Swap", StringComparison.OrdinalIgnoreCase)) continue; // a loose-mod recipe SwapNSavePlus made earlier

                var (part, repaired) = parts.MadeBy(cobjOverlay);
                if (part == null) continue;
                try
                {
                    ApplyMode(cobjOverlay, edid, part.Value, part.Value, parts.IsCarried(part.Value), repaired, () => patchMod.ConstructibleObjects.GetOrAddAsOverride(cobjOverlay), null);
                }
                catch (Exception ex)
                {
                    CPrint($"  -> [Warning] Failed to patch COBJ {edid}: {ex.Message}");
                }
            }

            // The Mk.III's copied parts (DSTGO and DSM) are parts of their own: each gets its own loose mod, and its recipe follows the
            // same mode as the part it was copied from (1.0.2). After the mod's own parts, so their loose mods keep their FormIDs.
            if (state.Mk3Isolation is { } mk3 && mk3.CopiedParts.Count > 0)
            {
                CPrint("  -> [Logic] Processing the Mk.III's copied parts...");
                foreach (var (copy, original) in mk3.CopiedParts)
                    if (parts.IsPart(original.FormKey)) GiveLooseMod(copy, original, copy.EditorID ?? string.Empty, " Mk.III");
                foreach (var recipe in targetMod.ConstructibleObjects)
                    if (parts.MadeBy(recipe) is { Part: { } repairedPart, Repaired: true }) mk3.CopyRepairedRecipe(recipe, repairedPart);
                // Asked of the Mk.IIIs, not of the mod's guns: DSM's Mk.IIIs come only in their plain build, so there most copies are craft-only
                var carriedByMk3 = WeaponParts.CarriedByGuns(patchMod.Weapons, patchMod.ObjectModifications);
                foreach (var (copy, original) in mk3.CopiedRecipes)
                    if (parts.MadeBy(original).Part is { } part)
                        ApplyMode(original, copy.EditorID ?? string.Empty, part, copy.CreatedObject.FormKey, carriedByMk3.Contains(copy.CreatedObject.FormKey), false, () => copy, mk3.AddRecipeGate);
            }

            // Makes the part's loose mod. A free part is also hidden from the item card (SwapNSave and SwapNSavePlus), as Bethesda does it.
            void GiveLooseMod(AObjectModification omod, IAObjectModificationGetter original, string edid, string gunSuffix)
            {
                if (parts.IsFree(original.FormKey) && (choice == "2" || choice == "3") && omod is WeaponModification wmod && !WeaponParts.IsHidden(wmod))
                {
                    var hide = new ObjectModFormLinkIntProperty<Weapon.Property>
                    {
                        Property = Weapon.Property.Keyword,
                        FunctionType = ObjectModProperty.FormLinkFunctionType.Add,
                        Value = 1u
                    };
                    hide.Record.SetTo(dontShowUiKeyword);
                    wmod.Properties.Add(hide);
                }

                string originalEdid = original.EditorID ?? string.Empty;
                var miscItem = patchMod.MiscItems.AddNew("MiscMod_" + edid);
                miscItem.Name = $"Mod - {GetWeaponNameFromOMOD(originalEdid, weaponDict)}{gunSuffix} - {EnhanceGenericName(originalEdid, original.Name?.String ?? string.Empty)}";

                // Loose mods have no base item, so ObjectBounds come from the vanilla record that uses the same model.
                if (choice == "2") // SwapNSave
                {
                    miscItem.Value = 100;
                    miscItem.Weight = 0.50f;
                    miscItem.Model = new Model { File = @"SetDressing\OutfitContainer01.nif" };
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
                    miscItem.Model = new Model { File = @"SetDressing\WeaponsCases\weaponscase_pistols01.nif" };
                    // Loot_Display_WeaponsCase_Pistols_Common (246226:Starfield.esm)
                    miscItem.ObjectBounds = new ObjectBounds
                    {
                        First = new P3Float(-0.35156372f, -0.22236176f, -0.00249134f),
                        Second = new P3Float(0.35399902f, 0.25249174f, 0.21258056f)
                    };
                }

                omod.LooseMod.SetTo(miscItem.FormKey);
                omodToMiscMap[omod.FormKey] = miscItem.FormKey;
                patchedOmodCount++;
            }

            // Changes one recipe the way the chosen mode wants it. Source is the mod's own recipe, original the mod's own part and part the
            // one the recipe makes (the copy on a Mk.III); carried says whether some gun comes with it; edit gives the record to change; gate puts back what a cleared recipe must keep.
            void ApplyMode(IConstructibleObjectGetter source, string edid, FormKey original, FormKey part, bool carried, bool repaired, Func<ConstructibleObject> edit, Action<ConstructibleObject>? gate)
            {
                ConstructibleObject Edit()
                {
                    var cobj = edit();
                    if (repaired) cobj.CreatedObject.SetTo(part);
                    return cobj;
                }
                if (repaired) repairedCobjCount++;

                if (choice == "2") // SwapNSave: the loose mods are all it adds
                {
                    if (repaired) Edit();
                    return;
                }
                if (parts.IsFree(original))
                {
                    // Already free and nothing to repair: an override would change nothing (no ITM records)
                    if (repaired || !AlreadyFree(source)) MakeFree(Edit());
                    return;
                }
                bool hasMisc = omodToMiscMap.TryGetValue(part, out FormKey miscKey);
                // A part the mod gives away stays free. In ModRequired a part no gun of the mod comes with keeps the mod's own recipe too: there
                // is nothing to strip it from, so its loose mod could never be found (your call, 2026-12-30)
                if (!hasMisc || AlreadyFree(source) || (choice == "1" && !carried))
                {
                    if (repaired) Edit();
                    return;
                }

                if (choice == "3") // SwapNSavePlus: the mod's own recipe while you have no loose mod, and a second one that uses it
                {
                    var cobj = Edit();
                    // Appended (AND) as before; but if the recipe's last condition has the OR flag, the new one would join that
                    // OR group and the research gate could be skipped, so it goes first instead: "has none" AND (the original conditions).
                    var hasNone = HasLooseMod(miscKey, CompareOperator.EqualTo, 0f);
                    if (cobj.Conditions.Count > 0 && cobj.Conditions[^1].Flags.HasFlag(Condition.Flag.OR)) cobj.Conditions.Insert(0, hasNone);
                    else cobj.Conditions.Add(hasNone);

                    var swap = patchMod.ConstructibleObjects.DuplicateInAsNewRecord(source);
                    swap.EditorID = edid + "_Swap";
                    swap.CreatedObject.SetTo(part);
                    NeedLooseMod(swap, miscKey);
                    generatedSwapCount++;
                }
                else if (choice == "1") NeedLooseMod(Edit(), miscKey); // ModRequired

                void MakeFree(ConstructibleObject cobj)
                {
                    cobj.RequiredPerks?.Clear();
                    cobj.ConstructibleComponents?.Clear();
                    cobj.Conditions?.Clear();
                    gate?.Invoke(cobj);
                }

                void NeedLooseMod(ConstructibleObject cobj, FormKey looseMod)
                {
                    MakeFree(cobj);
                    cobj.ConstructibleComponents ??= new ExtendedList<ConstructibleObjectComponent>();
                    var component = new ConstructibleObjectComponent { RequiredCount = 1 };
                    component.Component.SetTo(looseMod);
                    cobj.ConstructibleComponents.Add(component);
                    cobj.Conditions!.Add(HasLooseMod(looseMod, CompareOperator.GreaterThanOrEqualTo, 1f));
                }
            }

            static ConditionFloat HasLooseMod(FormKey looseMod, CompareOperator compare, float count)
            {
                var data = new GetItemCountConditionData();
                data.FirstParameter.SetTo(looseMod);
                return new ConditionFloat { Data = data, CompareOperator = compare, ComparisonValue = count };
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

