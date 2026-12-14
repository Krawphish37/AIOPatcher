using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StarfieldMutagenMultiTool.Patchers
{
    public class MagneticHolstersPatcher
    {
        public static readonly FormKey fk_DarkStar_Holster = FormKey.Factory("0096AD:darkstar.esm");
        public static readonly FormKey fk_DarkStar_HolsterMelee = FormKey.Factory("0096BA:darkstar.esm");

        public static bool InjectHolsterKeywords(AllInOneState state)
        {
            StarfieldMod patchMod = state.PatchMod!;
            IStarfieldModGetter targetMod = state.TargetMod!;
            int mwhSelection = state.MwhSelection;
            bool isDarkStarMode = state.DarkstarMod != null;

            Console.WriteLine("  -> [Logic] Running Magnetic Holster QA Sanitization Engine...");

            bool patchPistols = (mwhSelection == 1 || mwhSelection == 2);
            bool patchMelee = (mwhSelection == 1 || mwhSelection == 3);

            // Step 1: Master Keyword Resolution
            FormKey? masterHolsterKey = targetMod.Keywords.FirstOrDefault(k => k.EditorID == "xR_Holster")?.FormKey;
            FormKey? masterHolsterMeleeKey = targetMod.Keywords.FirstOrDefault(k => k.EditorID == "xR_HolsterMelee")?.FormKey;

            FormKey? synthesizedHolsterKey = null;
            FormKey? synthesizedHolsterMeleeKey = null;

            FormKey GetHolsterKey(int type)
            {
                if (type == 1) // Melee
                {
                    if (isDarkStarMode) return fk_DarkStar_HolsterMelee;
                    if (masterHolsterMeleeKey != null) return masterHolsterMeleeKey.Value;
                    if (synthesizedHolsterMeleeKey == null)
                    {
                        var kw = patchMod.Keywords.FirstOrDefault(k => k.EditorID == "xR_HolsterMelee");
                        if (kw == null)
                        {
                            kw = patchMod.Keywords.AddNew();
                            kw.EditorID = "xR_HolsterMelee";
                        }
                        synthesizedHolsterMeleeKey = kw.FormKey;
                    }
                    return synthesizedHolsterMeleeKey.Value;
                }
                else // Pistol (type == 0)
                {
                    if (isDarkStarMode) return fk_DarkStar_Holster;
                    if (masterHolsterKey != null) return masterHolsterKey.Value;
                    if (synthesizedHolsterKey == null)
                    {
                        var kw = patchMod.Keywords.FirstOrDefault(k => k.EditorID == "xR_Holster");
                        if (kw == null)
                        {
                            kw = patchMod.Keywords.AddNew();
                            kw.EditorID = "xR_Holster";
                        }
                        synthesizedHolsterKey = kw.FormKey;
                    }
                    return synthesizedHolsterKey.Value;
                }
            }

            bool IsLongMelee(IWeaponGetter weapon) =>
                UniversalItemFilter.GetWeaponGroup(weapon) == WeaponGroup.Melee &&
                UniversalItemFilter.GetWeaponClass(weapon, state.Environment!.LinkCache) == WeaponClass.Polearm;

            // Each option does exactly what it says (your call, 2026-11-08): a weapon of the kind the option is for gets its
            // holster; every other holster keyword comes off, including on the kind the option leaves out, and always on
            // rifles, shotguns and heavies.
            string? GetExpectedHolsterEdid(IWeaponGetter weapon, out int type)
            {
                type = -1;
                WeaponGroup group = UniversalItemFilter.GetWeaponGroup(weapon);
                if (patchPistols && group == WeaponGroup.Pistol)
                {
                    type = 0;
                    return "xR_Holster";
                }
                if (patchMelee && group == WeaponGroup.Melee)
                {
                    // Polearms, staffs and spears (the Nomad Polearm and Staff): no hip holster unless the user chose it
                    if (IsLongMelee(weapon) && !state.LongMeleeHolsters)
                    {
                        return null;
                    }
                    type = 1;
                    return "xR_HolsterMelee";
                }
                return null;
            }

            string[] allHolsterEdids = new[] { "xR_Holster", "xR_HolsterMelee" };

            // A keyword's EditorID, looked up in the target mod and the patch first: a target read straight from disk (not
            // enabled in plugins.txt) isn't in the link cache, and its own holster keyword would go unseen (and the weapon
            // would get an override that changes nothing). darkstar.esm's two holster keywords are known by FormKey.
            string? KeywordEdid(IFormLinkGetter<IKeywordGetter> link)
            {
                var fk = link.FormKey;
                if (fk == fk_DarkStar_Holster) return "xR_Holster";
                if (fk == fk_DarkStar_HolsterMelee) return "xR_HolsterMelee";
                if (targetMod.Keywords.TryGetValue(fk, out var own)) return own.EditorID;
                if (patchMod.Keywords.TryGetValue(fk, out var made)) return made.EditorID;
                return link.TryResolve(state.Environment!.LinkCache, out var resKw) ? resKw.EditorID : null;
            }

            int addedCount = 0;
            int removedCount = 0;
            int candidateCount = 0; // weapons the chosen option holsters

            void SanitizeWeapon(IWeaponGetter weapon, bool isBaseWeapon)
            {
                if (weapon.Keywords == null) return;

                // If it's a base weapon, we check if it's valid to patch at all
                if (isBaseWeapon && !UniversalItemFilter.IsValidWeapon(weapon, state.Environment!.LinkCache)) return;

                string? expectedEdid = GetExpectedHolsterEdid(weapon, out int type);
                if (expectedEdid != null) candidateCount++;

                bool needsOverride = false;
                bool hasExpected = false;
                List<IFormLinkGetter<IKeywordGetter>> keywordsToRemove = new List<IFormLinkGetter<IKeywordGetter>>();

                foreach (var kwLink in weapon.Keywords)
                {
                    string? edid = KeywordEdid(kwLink);
                    if (edid != null && edid == expectedEdid)
                    {
                        hasExpected = true;
                    }
                    else if (edid != null && allHolsterEdids.Contains(edid))
                    {
                        keywordsToRemove.Add(kwLink);
                        needsOverride = true;
                    }
                }

                if (expectedEdid != null && !hasExpected)
                {
                    needsOverride = true;
                }

                bool added = false;
                if (needsOverride)
                {
                    Weapon overrideWeapon = isBaseWeapon
                        ? patchMod.Weapons.GetOrAddAsOverride(weapon)
                        : (Weapon)weapon; // Synthesized weapons are already mutable Weapons

                    overrideWeapon.Keywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();

                    if (keywordsToRemove.Count > 0)
                    {
                        foreach (var kw in keywordsToRemove)
                        {
                            overrideWeapon.Keywords.Remove(kw);
                        }
                        removedCount++;
                    }

                    if (expectedEdid != null && !hasExpected)
                    {
                        var key = GetHolsterKey(type);
                        if (!overrideWeapon.Keywords.Any(k => k.FormKey == key))
                        {
                            overrideWeapon.Keywords.Add(key);
                            addedCount++;
                            added = true;
                        }
                    }
                }

                // Say what happened to every long melee weapon, so the polearm rule is never silent
                if (IsLongMelee(weapon))
                {
                    string name = weapon.EditorID ?? $"Weapon_{weapon.FormKey.ID:X6}";
                    string removedText = keywordsToRemove.Count > 0 ? $"removed {string.Join(", ", keywordsToRemove.Select(KeywordEdid))}" : "";
                    string result = expectedEdid != null
                        ? "melee holster (" + string.Join("; ", new[] { added ? "added xR_HolsterMelee" : "already has xR_HolsterMelee", removedText }.Where(s => s.Length > 0)) + ")"
                        : "no holster" + (removedText.Length > 0 ? $" ({removedText})" : "");
                    Console.WriteLine($"  -> [Logic] Long melee weapon {name}: {result}");
                }
            }

            // TGO mode: the mod's own base weapons get the keyword only when the user said yes (it overrides their records).
            // The Mk.II/Mk.III weapons below always get it.
            var handledBase = new HashSet<FormKey>();
            if (!isDarkStarMode || state.TgoBaseHolsters)
            {
                Console.WriteLine("  -> [System] Sanitizing Custom Mod Weapons...");
                foreach (var weapon in targetMod.Weapons)
                {
                    SanitizeWeapon(weapon, true);
                    handledBase.Add(weapon.FormKey);
                }
            }

            if (patchMod.Weapons.Count > 0)
            {
                Console.WriteLine("  -> [System] Sanitizing Synthesized Weapons...");
                // ToList() is needed if we add overrides while iterating, but we only iterate existing overrides here.
                // The overrides the loop above just made are skipped: they're already done (it only doubled the log).
                foreach (var weapon in patchMod.Weapons.ToList())
                {
                    if (handledBase.Contains(weapon.FormKey)) continue;
                    SanitizeWeapon(weapon, false);
                }
            }

            if (candidateCount == 0 && addedCount == 0 && removedCount == 0)
            {
                string what = patchPistols && patchMelee ? "pistols or melee weapons" : patchPistols ? "pistols" : "melee weapons";
                Console.WriteLine($"  -> [Notice] No valid {what} were found.");
                return false;
            }

            if (addedCount == 0 && removedCount == 0)
            {
                Console.WriteLine($"  -> [Notice] All weapons were already clean. No modifications needed.");
                return false; // No patching changes made
            }
            
            Console.WriteLine($"  -> [Success] QA Engine finished: fixed {removedCount} errors, injected {addedCount} holsters.");

            return true;
        }

    }
}
