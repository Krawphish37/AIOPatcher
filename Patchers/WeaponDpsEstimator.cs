using System;
using System.Linq;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;

namespace StarfieldMutagenMultiTool.Patchers
{
    // Game-generic weapon math shared by the DarkStar generators. Holds no DSM or TGO data.
    public static class WeaponDpsEstimator
    {
        // The quality archetype DarkStar scales by: Pistol, Rifle, Shotgun, Heavy, Sniper or Melee (same rule as the TGO generator).
        public static string GetQualityArchetype(IWeaponGetter wpn, ILinkCache linkCache)
        {
            if (UniversalItemFilter.GetWeaponClass(wpn, linkCache) == WeaponClass.Sniper) return "Sniper";
            var group = UniversalItemFilter.GetWeaponGroup(wpn);
            if (group == WeaponGroup.Unknown) return "Rifle";
            return group.ToString();
        }

        // Which quality curve a weapon uses: its archetype, except melee, which is grouped by speed class
        // (Melee_Knife, Melee_Sword, Melee_Standard), because every weapon in a speed class swings at the same speed.
        public static string GetCurveKey(IWeaponGetter wpn, ILinkCache linkCache)
        {
            string arch = GetQualityArchetype(wpn, linkCache);
            return arch == "Melee" ? $"Melee_{UniversalItemFilter.GetMeleeSpeedClass(wpn)}" : arch;
        }

        // The strength number the quality curve works from: sustained DPS for guns, damage per strike for melee.
        public static float QualityMetric(IWeaponGetter wpn, ILinkCache linkCache)
        {
            var s = ReadStats(wpn, linkCache);
            if (UniversalItemFilter.GetWeaponGroup(wpn) == WeaponGroup.Melee) return s.Damage;
            return (s.Capacity * s.Damage) / ((s.Capacity * s.AttackSeconds) + (1.0f / s.ReloadSpeed));
        }

        // Sustained DPS inputs, the same as the TGO generator's UpdateQualityProperties: damage per shot (physical + every
        // damage type above 1, plus default-template Add mods), fire rate, magazine and reload, with default-template Set/Add
        // overrides. Pellets are counted once per shot, as in TGO. Guns: DPS = magazine x damage / (time to empty + reload).
        private static (float Damage, float Capacity, float AttackSeconds, float ReloadSpeed) ReadStats(IWeaponGetter wpn, ILinkCache linkCache)
        {
            float cap = wpn.AmmoCapacity;
            float attackSeconds = wpn.ShotsPerSecond > 0 ? (1.0f / wpn.ShotsPerSecond) : (wpn.AttackSeconds > 0 ? wpn.AttackSeconds : 0.1f);
            float reloadSpeed = wpn.ReloadSpeed;

            float dmg = wpn.AttackDamage;
            if (wpn.DamageTypes != null)
            {
                foreach (var dt in wpn.DamageTypes)
                {
                    if (dt.Value > 1) dmg += dt.Value;
                }
            }

            var defaultTemplate = wpn.ObjectTemplates?.FirstOrDefault(t => t.Default) ?? wpn.ObjectTemplates?.FirstOrDefault();
            if (defaultTemplate?.Includes != null)
            {
                foreach (var inc in defaultTemplate.Includes)
                {
                    if (!linkCache.TryResolve<IAObjectModificationGetter>(inc.Mod.FormKey, out var omod) || omod is not IWeaponModificationGetter wmod) continue;
                    foreach (var prop in wmod.Properties)
                    {
                        if (prop is IObjectModFormLinkFloatPropertyGetter<Weapon.Property> dtProp && dtProp.Property == Weapon.Property.DamageTypeValue)
                        {
                            if (dtProp.FunctionType == ObjectModProperty.FloatFunctionType.Add && dtProp.Value > 1f) dmg += dtProp.Value;
                        }
                        else if (prop is IObjectModFloatPropertyGetter<Weapon.Property> fProp)
                        {
                            if (fProp.Property == Weapon.Property.AttackDamage && fProp.FunctionType == ObjectModProperty.FloatFunctionType.Add && fProp.Value > 1f) dmg += fProp.Value;
                            else if (fProp.Property == Weapon.Property.AttackSeconds && fProp.FunctionType == ObjectModProperty.FloatFunctionType.Set) attackSeconds = fProp.Value;
                            else if (fProp.Property == Weapon.Property.ShotsperSecond)
                            {
                                if (fProp.FunctionType == ObjectModProperty.FloatFunctionType.Set && fProp.Value > 0) attackSeconds = 1.0f / fProp.Value;
                                else if (fProp.FunctionType == ObjectModProperty.FloatFunctionType.Add && wpn.ShotsPerSecond + fProp.Value > 0) attackSeconds = 1.0f / (wpn.ShotsPerSecond + fProp.Value);
                            }
                            else if (fProp.Property == Weapon.Property.ReloadSpeed)
                            {
                                if (fProp.FunctionType == ObjectModProperty.FloatFunctionType.Set) reloadSpeed = fProp.Value;
                                else if (fProp.FunctionType == ObjectModProperty.FloatFunctionType.Add) reloadSpeed += fProp.Value;
                            }
                        }
                        else if (prop is IObjectModIntPropertyGetter<Weapon.Property> capProp && capProp.Property == Weapon.Property.AmmoCapacity)
                        {
                            if (capProp.FunctionType.ToString() == "Set") cap = capProp.Value;
                            else if (capProp.FunctionType.ToString() == "Add") cap += capProp.Value;
                        }
                    }
                }
            }

            if (dmg <= 0) dmg = 1.0f;
            if (cap <= 0) cap = 1.0f;
            if (reloadSpeed <= 0) reloadSpeed = 1.0f;
            if (attackSeconds <= 0) attackSeconds = 0.1f;
            return (dmg, cap, attackSeconds, reloadSpeed);
        }

        // DarkStar's quality curve: Q6 strength = a x (base strength)^b, so the Q6 multiplier is a x metric^(b-1) - 1.
        // The curve value is kept inside DarkStar's own observed range first, then the global multiplier scales the Q6 target.
        public static float QualityQ6(float metric, float a, float b, float multiplier, float floor, float ceiling)
        {
            if (metric <= 0) metric = 1.0f;
            float curveQ6 = Math.Clamp(a * MathF.Pow(metric, b - 1.0f) - 1.0f, floor, ceiling);
            return Math.Max(0f, multiplier * (1.0f + curveQ6) - 1.0f);
        }
    }
}
