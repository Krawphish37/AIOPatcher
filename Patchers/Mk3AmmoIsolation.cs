using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace StarfieldMutagenMultiTool.Patchers
{
    // MK.III AMMO ISOLATION, shared by the DSTGO and DSM generators (our rule, DSTGO decision D5 / DSM decision 21;
    // darkstar.esm and DSM do not isolate). One copy since 1.0 (2026-11-08); DSM used to have an older copy.
    //
    // When the mod's own weapon mods change the caliber, an NPC's Mk.III would run dry (the DarkStar scripts give only the
    // Mk.III record's ammo). So the mod's weapon mods are cloned to load the Mk.III's ammo, and the Mk.III loses the
    // mod-association keywords those copied parts target, so the originals can't attach. Every other keyword stays,
    // vanilla ones included (your call, card 8B-4: no vanilla part can change ammo at the bench, so e.g. the arx Mk.III
    // keeps ma_CanHaveNullMuzzle). Mk.IIIs on the same keyword and ammo share one set of clones.
    //
    // Which copy fits which Mk.III is the mod's own pairing, one keyword for one keyword (1.0.2): every keyword the parts
    // target gets one Mk.III counterpart per ammo, on the guns and on the copies alike. Never list several guns' keywords
    // on one part: an item must have ALL of a part's target keywords, so such a part fits nothing (1.0 and 1.0.1 did that).
    // Finish() makes the counterparts after everything else, so a remade patch keeps the FormIDs of every older record.
    //
    // Everything that used to be rebuilt for every Mk.III (the mod's OMOD list, who-includes-whom, recipes by created
    // object, the mod's keywords) is built once per run.
    internal sealed class Mk3AmmoIsolation
    {
        private static readonly Regex QualityEditorId = new(@"Quality_(\d|Tiers)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IStarfieldModGetter _targetMod;
        private readonly StarfieldMod _patchMod;
        private readonly ILinkCache _linkCache;
        private readonly string _omodPrefix, _cobjPrefix, _mk3EditorIdPrefix, _keywordPrefix;
        private readonly Func<string, string> _uniqueId;
        private readonly Action<ConstructibleObject>? _prepareRecipe;

        private Dictionary<FormKey, IAObjectModificationGetter>? _targetOmods;
        private Dictionary<FormKey, List<FormKey>>? _includedBy;                                   // child -> parents, in file order
        private Dictionary<FormKey, List<(int Order, IConstructibleObjectGetter Cobj)>>? _cobjsByCreated;
        private Dictionary<FormKey, IKeywordGetter>? _targetKeywords;
        private readonly Dictionary<(FormKey BaseOmod, (FormKey Ammo, bool OwnVolatile) Load), AObjectModification> _sharedClones = new();
        private readonly HashSet<FormKey> _clonedBases = new();
        private readonly List<(AObjectModification Clone, (FormKey Ammo, bool OwnVolatile) Load)> _pendingClones = new();
        private readonly List<(Weapon Mk3, FormKey Keyword, (FormKey Ammo, bool OwnVolatile) Load)> _pendingWeapons = new();
        private readonly List<(ObjectModFormLinkIntProperty<Weapon.Property> Property, FormKey Ammo)> _pendingAmmo = new();
        private readonly List<(WeaponModification Clone, ObjectModFormLinkIntProperty<Weapon.Property> Property, Weapon Mk3)> _ammoLists = new();

        /// <summary>The copied parts and recipes, each with the mod's own record it was copied from (in the order they were made).</summary>
        public List<(AObjectModification Copy, IAObjectModificationGetter Original)> CopiedParts { get; } = new();
        public List<(ConstructibleObject Copy, IConstructibleObjectGetter Original)> CopiedRecipes { get; } = new();

        /// <summary>The conditions every recipe of the patch starts with (DSM's gate; nothing for DSTGO). Put them back after clearing.</summary>
        public void AddRecipeGate(ConstructibleObject recipe) => _prepareRecipe?.Invoke(recipe);

        /// <summary>Copies a recipe that Isolate couldn't match, because the mod left its Created Object empty, for the part's copies.</summary>
        public void CopyRepairedRecipe(IConstructibleObjectGetter recipe, FormKey part)
        {
            foreach (var (copy, original) in CopiedParts)
            {
                if (original.FormKey != part) continue;
                var cobj = _patchMod.ConstructibleObjects.DuplicateInAsNewRecord(recipe);
                cobj.EditorID = _uniqueId(_cobjPrefix + (recipe.EditorID ?? $"Cobj_{recipe.FormKey.ID:X6}"));
                cobj.CreatedObject.SetTo(copy.FormKey);
                AddRecipeGate(cobj);
                CopiedRecipes.Add((cobj, recipe));
            }
        }

        /// <param name="omodPrefix">"mod_DarkStar_Mk3_" or "mod_DSM_Mk3_".</param>
        /// <param name="cobjPrefix">"co_DarkStar_Mk3_" or "co_DSM_Mk3_".</param>
        /// <param name="mk3EditorIdPrefix">The generator's Mk.III EditorID prefix, cut from the weapon tag in clone names.</param>
        /// <param name="uniqueId">Makes an EditorID unique within the patch.</param>
        /// <param name="prepareRecipe">Optional step run on every copied recipe (DSM adds its GetLevel + DarkStarDetected gate).</param>
        public Mk3AmmoIsolation(IStarfieldModGetter targetMod, StarfieldMod patchMod, ILinkCache linkCache,
            string omodPrefix, string cobjPrefix, string mk3EditorIdPrefix, Func<string, string> uniqueId, Action<ConstructibleObject>? prepareRecipe = null)
        {
            _targetMod = targetMod; _patchMod = patchMod; _linkCache = linkCache;
            _omodPrefix = omodPrefix; _cobjPrefix = cobjPrefix; _mk3EditorIdPrefix = mk3EditorIdPrefix; _uniqueId = uniqueId;
            _keywordPrefix = "ma_" + mk3EditorIdPrefix;
            _prepareRecipe = prepareRecipe;
        }

        public static bool IsQualityEditorId(string? edid) => edid != null && QualityEditorId.IsMatch(edid);

        private void BuildIndexes()
        {
            if (_targetOmods != null) return;
            // Not OfType: it returns nothing on a mod read with CreateFromBinary (see mutagen-csharp-gotchas).
            // Weapon mods and generic OMOD collections (a collection can pull in the original receivers); the mod's own quality
            // OMODs are left out (the Mk.III uses DarkStar's / DSM's quality, and those were already removed from its templates).
            _targetOmods = _targetMod.ObjectModifications
                .Where(o => (o is IWeaponModificationGetter || o is IObjectModificationGetter) && !IsQualityEditorId(o.EditorID))
                .ToDictionary(o => o.FormKey, o => o);
            _includedBy = new();
            foreach (var omod in _targetOmods.Values)
                foreach (var inc in omod.Includes)
                {
                    if (!_includedBy.TryGetValue(inc.Mod.FormKey, out var parents)) _includedBy[inc.Mod.FormKey] = parents = new();
                    if (!parents.Contains(omod.FormKey)) parents.Add(omod.FormKey);
                }
            _cobjsByCreated = new();
            int order = 0;
            foreach (var cobj in _targetMod.ConstructibleObjects)
            {
                order++;
                if (cobj.CreatedObject == null || cobj.CreatedObject.IsNull) continue;
                if (!_cobjsByCreated.TryGetValue(cobj.CreatedObject.FormKey, out var list)) _cobjsByCreated[cobj.CreatedObject.FormKey] = list = new();
                list.Add((order, cobj));
            }
            _targetKeywords = new();
            foreach (var kw in _targetMod.Keywords) _targetKeywords.TryAdd(kw.FormKey, kw);
        }

        /// <summary>Makes the Mk.III counterparts of the part keywords and sets them on the Mk.IIIs and the copied parts. Call it
        /// once, after every other step that adds records. Copied parts locked to a mod's own ammo follow the Mk.III to its new
        /// Volatile version (ModVolatileAmmo).</summary>
        public void Finish(IReadOnlyDictionary<FormKey, (FormKey Ammo, FormKey List)> volatileByAmmo)
        {
            var counterparts = new Dictionary<(FormKey Keyword, (FormKey Ammo, bool OwnVolatile) Load), FormKey>();
            FormKey Counterpart(FormKey keyword, (FormKey, bool) load)
            {
                if (counterparts.TryGetValue((keyword, load), out var made)) return made;
                string? edid = _targetKeywords!.TryGetValue(keyword, out var own) ? own.EditorID
                    : _linkCache.TryResolve<IKeywordGetter>(keyword, out var found) ? found.EditorID : null;
                var kw = _patchMod.Keywords.AddNew(_uniqueId(_keywordPrefix + (edid ?? $"{keyword.ID:X6}")));
                kw.Type = Keyword.TypeEnum.ModAssociation;
                return counterparts[(keyword, load)] = kw.FormKey;
            }
            foreach (var (mk3, keyword, load) in _pendingWeapons)
                (mk3.Keywords ??= new()).Add(new FormLink<IKeywordGetter>(Counterpart(keyword, load)));
            foreach (var (clone, load) in _pendingClones)
                for (int i = 0; i < clone.TargetOmodKeywords!.Count; i++)
                    clone.TargetOmodKeywords[i] = new FormLink<IKeywordGetter>(Counterpart(clone.TargetOmodKeywords[i].FormKey, load));
            foreach (var (property, ammo) in _pendingAmmo)
                if (volatileByAmmo.TryGetValue(ammo, out var made)) property.Record.SetTo(made.Ammo);
        }

        /// <summary>Points every copied part that sets an ammo list at the Mk.III's own list, once all lists are final. A Mk.III without a
        /// list: the copy sets none either.</summary>
        public void FinishAmmoLists()
        {
            foreach (var (clone, property, mk3) in _ammoLists)
                if (mk3.AmmoList is { IsNull: false }) property.Record.SetTo(mk3.AmmoList.FormKey);
                else clone.Properties.Remove(property);
        }

        /// <summary>Returns the number of OMODs and recipes it added. OwnVolatile: this Mk.III gets a new Volatile version of its ammo.</summary>
        public (int Omods, int Cobjs) Isolate(IWeaponGetter originalWeapon, Weapon weapMk3, bool ownVolatile)
        {
            if (weapMk3.AmmoType == null || weapMk3.AmmoType.IsNull) return (0, 0);
            FormKey targetMk3Ammo = weapMk3.AmmoType.FormKey;
            var load = (targetMk3Ammo, ownVolatile);
            BuildIndexes();
            var targetOmods = _targetOmods!;
            if (targetOmods.Count == 0) return (0, 0);

            var baseMaKeywords = new HashSet<FormKey>();
            foreach (var kwLink in originalWeapon.Keywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>())
            {
                if (kwLink.TryResolve(_linkCache, out var kwRec) && kwRec.Type == Keyword.TypeEnum.ModAssociation) baseMaKeywords.Add(kwLink.FormKey);
                else if (kwLink.FormKey.ModKey == _targetMod.ModKey && _targetKeywords!.TryGetValue(kwLink.FormKey, out var localKw) && localKw.Type == Keyword.TypeEnum.ModAssociation)
                    baseMaKeywords.Add(kwLink.FormKey);
            }

            var associated = new HashSet<FormKey>();
            var queue = new Queue<FormKey>();
            foreach (var omod in targetOmods.Values)
                if (omod.TargetOmodKeywords != null && omod.TargetOmodKeywords.Any(k => baseMaKeywords.Contains(k.FormKey)) && associated.Add(omod.FormKey)) queue.Enqueue(omod.FormKey);
            foreach (var tmpl in originalWeapon.ObjectTemplates ?? Enumerable.Empty<IObjectTemplateGetter<Weapon.Property>>())
                foreach (var inc in tmpl.Includes)
                    if (targetOmods.ContainsKey(inc.Mod.FormKey) && associated.Add(inc.Mod.FormKey)) queue.Enqueue(inc.Mod.FormKey);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (targetOmods.TryGetValue(current, out var currentOmod))
                    foreach (var inc in currentOmod.Includes)
                        if (targetOmods.ContainsKey(inc.Mod.FormKey) && associated.Add(inc.Mod.FormKey)) queue.Enqueue(inc.Mod.FormKey);
                if (_includedBy!.TryGetValue(current, out var parents))
                    foreach (var parent in parents)
                        if (associated.Add(parent)) queue.Enqueue(parent);
            }

            bool altersAmmo = associated.Any(k => targetOmods[k] is IWeaponModificationGetter w && w.Properties.OfType<IObjectModFormLinkIntPropertyGetter<Weapon.Property>>()
                .Any(p => p.Property == Weapon.Property.AmmoType && !p.Record.IsNull));
            if (!altersAmmo) return (0, 0);

            // Only the keywords the copied parts target come off; every other keyword stays (card 8B-4)
            var stripped = new HashSet<FormKey>();
            foreach (var k in associated)
                foreach (var kw in targetOmods[k].TargetOmodKeywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>())
                    if (baseMaKeywords.Contains(kw.FormKey)) stripped.Add(kw.FormKey);
            weapMk3.Keywords?.RemoveAll(k => stripped.Contains(k.FormKey));
            // The Mk.III gets the counterpart of every keyword it held that the copied parts target, so what fitted the original fits it
            var targeted = associated.SelectMany(k => targetOmods[k].TargetOmodKeywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>()).Select(k => k.FormKey).ToHashSet();
            foreach (var k in (originalWeapon.Keywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>()).Select(k => k.FormKey).Distinct())
                if (targeted.Contains(k)) _pendingWeapons.Add((weapMk3, k, load));

            // Used in clone names only when another Mk.III already cloned the same OMOD for a different ammo
            string weaponTag = weapMk3.EditorID ?? $"Weapon_{weapMk3.FormKey.ID:X6}";
            if (weaponTag.StartsWith(_mk3EditorIdPrefix)) weaponTag = weaponTag.Substring(_mk3EditorIdPrefix.Length);

            int omods = 0, cobjs = 0;
            var map = new Dictionary<FormKey, AObjectModification>();
            var newClones = new List<AObjectModification>();
            var newCloneKeys = new HashSet<FormKey>();
            var weaponTaggedClones = new HashSet<FormKey>();
            foreach (var baseOmod in targetOmods.Values)
            {
                if (!associated.Contains(baseOmod.FormKey)) continue;

                // Another Mk.III on the same keyword and ammo already cloned this OMOD: share it, like the original weapons do
                if (_sharedClones.TryGetValue((baseOmod.FormKey, load), out var shared))
                {
                    map[baseOmod.FormKey] = shared;
                    continue;
                }

                var clone = (AObjectModification)_patchMod.ObjectModifications.DuplicateInAsNewRecord(baseOmod);
                string baseEdid = baseOmod.EditorID ?? $"Omod_{baseOmod.FormKey.ID:X6}";
                if (_clonedBases.Contains(baseOmod.FormKey))
                {
                    clone.EditorID = _uniqueId($"{_omodPrefix}{weaponTag}_{baseEdid}");
                    weaponTaggedClones.Add(clone.FormKey);
                }
                else clone.EditorID = _uniqueId($"{_omodPrefix}{baseEdid}");

                if (clone.TargetOmodKeywords != null && clone.TargetOmodKeywords.Count > 0) _pendingClones.Add((clone, load));
                foreach (var prop in (clone as WeaponModification)?.Properties ?? Enumerable.Empty<AObjectModProperty<Weapon.Property>>())
                {
                    // The ammo, and the list the gun is handed out with: both the Mk.III's own
                    if (prop is not ObjectModFormLinkIntProperty<Weapon.Property> fl) continue;
                    if (fl.Property == Weapon.Property.AmmoList) _ammoLists.Add(((WeaponModification)clone, fl, weapMk3)); // set in FinishAmmoLists
                    else if (fl.Property == Weapon.Property.AmmoType)
                    {
                        fl.Record.SetTo(targetMk3Ammo);
                        if (ownVolatile) _pendingAmmo.Add((fl, targetMk3Ammo));
                    }
                    else continue;
                    fl.FunctionType = ObjectModProperty.FormLinkFunctionType.Set;
                }
                map[baseOmod.FormKey] = clone;
                _sharedClones[(baseOmod.FormKey, load)] = clone;
                _clonedBases.Add(baseOmod.FormKey);
                newClones.Add(clone);
                CopiedParts.Add((clone, baseOmod));
                newCloneKeys.Add(clone.FormKey);
                omods++;
            }

            foreach (var clone in newClones)
                foreach (var inc in clone.Includes)
                    if (map.TryGetValue(inc.Mod.FormKey, out var child)) inc.Mod.SetTo(child.FormKey);
            foreach (var tmpl in weapMk3.ObjectTemplates ?? new ExtendedList<ObjectTemplate<Weapon.Property>>())
                foreach (var inc in tmpl.Includes)
                    if (map.TryGetValue(inc.Mod.FormKey, out var mapped)) inc.Mod.SetTo(mapped.FormKey);

            // Recipes of the newly cloned OMODs (shared clones already have theirs from the first Mk.III), in the mod's file order
            var recipes = new List<(int Order, IConstructibleObjectGetter Cobj, AObjectModification Clone)>();
            foreach (var (baseKey, mappedOmod) in map)
                if (newCloneKeys.Contains(mappedOmod.FormKey) && _cobjsByCreated!.TryGetValue(baseKey, out var list))
                    foreach (var (order, cobj) in list) recipes.Add((order, cobj, mappedOmod));
            foreach (var (_, baseCobj, mappedOmod) in recipes.OrderBy(r => r.Order))
            {
                var cobjMk3 = _patchMod.ConstructibleObjects.DuplicateInAsNewRecord(baseCobj);
                string baseCobjEdid = baseCobj.EditorID ?? $"Cobj_{baseCobj.FormKey.ID:X6}";
                cobjMk3.EditorID = _uniqueId(weaponTaggedClones.Contains(mappedOmod.FormKey) ? $"{_cobjPrefix}{weaponTag}_{baseCobjEdid}" : $"{_cobjPrefix}{baseCobjEdid}");
                cobjMk3.CreatedObject.SetTo(mappedOmod.FormKey);
                _prepareRecipe?.Invoke(cobjMk3);
                CopiedRecipes.Add((cobjMk3, baseCobj));
                cobjs++;
            }
            return (omods, cobjs);
        }
    }
}
