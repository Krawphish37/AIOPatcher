using System;
using System.Linq;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Plugins;

namespace StarfieldMutagenMultiTool.Patchers
{
    public enum ArmorArchetype
    {
        Spacesuit,
        Helmet,
        Pack,
        Neuroamp,
        Headwear,
        Apparel,
        Accessory,
        Unknown
    }

    public enum WeaponGroup
    {
        Pistol, Rifle, Shotgun, Heavy, Melee, Unknown
    }

    public enum WeaponKind
    {
        FullyAutomatic, SemiAutomatic, Burst, Unknown
    }

    public enum WeaponClass
    {
        Magnum, Sniper, DMR, Launcher, Minigun, Beam, DoubleBarrel, PumpAction, SMG, Polearm, Knife, Sword, Standard, Unknown
    }

    public enum WeaponType
    {
        Ballistic, Laser, Particle, EM, Explosive, Physical, Unknown
    }



    public static class UniversalItemFilter
    {
        public static ArmorArchetype GetArmorArchetype(IArmorGetter armor)
        {
            ulong bipedFlags = armor.FirstPersonFlags != null ? (ulong)armor.FirstPersonFlags.Value : 0UL;
            
            if ((bipedFlags & (1UL << 35)) != 0) return ArmorArchetype.Spacesuit;
            if ((bipedFlags & (1UL << 36)) != 0) return ArmorArchetype.Helmet;
            if ((bipedFlags & (1UL << 37)) != 0) return ArmorArchetype.Pack;
            
            if ((bipedFlags & (1UL << 18)) != 0) return ArmorArchetype.Neuroamp;
            // Body before head: an outfit that also covers the head (Hazmat Suit, Miner Hard Hat Outfit) is Apparel, as in darkstar.esm and DSM.
            if ((bipedFlags & (1UL << 3)) != 0) return ArmorArchetype.Apparel;
            if ((bipedFlags & (1UL << 4)) != 0) return ArmorArchetype.Headwear;
            
            return ArmorArchetype.Accessory;
        }

        public static WeaponGroup GetWeaponGroup(IWeaponGetter wpn)
        {
            var starfield = new ModKey("Starfield", ModType.Master);
            
            // Melee
            if (wpn.HasKeyword(new FormKey(starfield, 0x2811D0)) || wpn.HasKeyword(new FormKey(starfield, 0x04A0A4)) || wpn.HasKeyword(new FormKey(starfield, 0x04A0A5))) 
                return WeaponGroup.Melee;
                
            // Heavy
            if (wpn.HasKeyword(new FormKey(starfield, 0x2811CF)) || wpn.HasKeyword(new FormKey(starfield, 0x04A0A3)) || wpn.HasKeyword(new FormKey(starfield, 0x04C922))) 
                return WeaponGroup.Heavy;

            // Shotgun
            if (wpn.HasKeyword(new FormKey(starfield, 0x2811CE)) || wpn.HasKeyword(new FormKey(starfield, 0x298ED2)) || wpn.HasKeyword(new FormKey(starfield, 0x226454))) 
                return WeaponGroup.Shotgun;

            // Rifle
            if (wpn.HasKeyword(new FormKey(starfield, 0x2811CC)) || wpn.HasKeyword(new FormKey(starfield, 0x1C84DD)) || wpn.HasKeyword(new FormKey(starfield, 0x298ECF)) || wpn.HasKeyword(new FormKey(starfield, 0x298ED1)) || wpn.HasKeyword(new FormKey(starfield, 0x04A0A1)) || wpn.HasKeyword(new FormKey(starfield, 0x04A0A2))) 
                return WeaponGroup.Rifle;

            // Pistol
            if (wpn.HasKeyword(new FormKey(starfield, 0x2811CA)) || wpn.HasKeyword(new FormKey(starfield, 0x298ECE)) || wpn.HasKeyword(new FormKey(starfield, 0x298ED0)) || wpn.HasKeyword(new FormKey(starfield, 0x04A0A0)) || wpn.HasKeyword(new FormKey(starfield, 0x00E6C5))) 
                return WeaponGroup.Pistol;

            return WeaponGroup.Unknown;
        }

        public static WeaponKind GetWeaponKind(IWeaponGetter wpn)
        {
            if (GetWeaponGroup(wpn) == WeaponGroup.Melee) return WeaponKind.Unknown; // Melee weapons bypass this tier
            
            if (wpn.BurstCount > 0 || wpn.FiringType == Weapon.FiringTypeEnum.Burst) return WeaponKind.Burst;
            
            // Fast Shotguns -> Automatic override
            if (GetWeaponGroup(wpn) == WeaponGroup.Shotgun)
            {
                float sps = wpn.ShotsPerSecond > 0 ? wpn.ShotsPerSecond : (wpn.AttackSeconds > 0 ? (1.0f / wpn.AttackSeconds) : 0);
                if (sps >= 5.0f) return WeaponKind.FullyAutomatic;
            }

            if (wpn.FiringType == Weapon.FiringTypeEnum.Automatic) return WeaponKind.FullyAutomatic;
            if (wpn.FiringType == Weapon.FiringTypeEnum.SingleOrBinary) return WeaponKind.SemiAutomatic;
            
            return WeaponKind.Unknown;
        }

        public static IProjectileGetter? GetWeaponProjectile(IWeaponGetter wpn, Mutagen.Bethesda.Plugins.Cache.ILinkCache linkCache)
        {
            IProjectileGetter? proj = null;
            if (wpn.OverrideProjectile != null && !wpn.OverrideProjectile.IsNull) {
                if (linkCache.TryResolve<IProjectileGetter>(wpn.OverrideProjectile.FormKey, out var resProj)) {
                    proj = resProj;
                }
            } else if (wpn.AmmoType != null && !wpn.AmmoType.IsNull) {
                if (linkCache.TryResolve<IAmmunitionGetter>(wpn.AmmoType.FormKey, out var ammo)) {
                    if (ammo.Projectile != null && !ammo.Projectile.IsNull) {
                        if (linkCache.TryResolve<IProjectileGetter>(ammo.Projectile.FormKey, out var ammoProj)) {
                            proj = ammoProj;
                        }
                    }
                }
            }
            return proj;
        }

        public static float GetTotalDamage(IWeaponGetter wpn, Mutagen.Bethesda.Plugins.Cache.ILinkCache linkCache)
        {
            float dmg = wpn.AttackDamage;
            if (wpn.DamageTypes != null) {
                foreach (var dt in wpn.DamageTypes) {
                    if (dt.Value > 1f) dmg += dt.Value;
                }
            }

            IProjectileGetter? proj = GetWeaponProjectile(wpn, linkCache);

            if (proj != null && proj.Explosion != null && !proj.Explosion.IsNull) {
                if (linkCache.TryResolve<IExplosionGetter>(proj.Explosion.FormKey, out var explosion)) {
                    float expDmg = explosion.Damage;
                    float projCount = wpn.ProjectilesCount > 0 ? wpn.ProjectilesCount : 1f;
                    dmg += (expDmg * projCount);
                }
            }

            return dmg;
        }

        public static float GetSDPS(IWeaponGetter wpn, Mutagen.Bethesda.Plugins.Cache.ILinkCache linkCache)
        {
            float totalDmg = GetTotalDamage(wpn, linkCache);
            WeaponGroup group = GetWeaponGroup(wpn);
            float attackSeconds = wpn.ShotsPerSecond > 0 ? (1.0f / wpn.ShotsPerSecond) : (wpn.AttackSeconds > 0 ? wpn.AttackSeconds : 0.1f);
            
            if (group == WeaponGroup.Melee) {
                return totalDmg / (attackSeconds > 0 ? attackSeconds : 1f);
            } else {
                float ammoCap = wpn.AmmoCapacity > 0 ? wpn.AmmoCapacity : 1.0f;
                float reload = wpn.ReloadSpeed > 0 ? wpn.ReloadSpeed : 1.0f;
                return (ammoCap * totalDmg) / ((ammoCap * attackSeconds) + (1.0f / reload));
            }
        }

        // Melee speed class from the animation keyword (polearms included). Every weapon in a class swings at the same speed;
        // vanilla AttackSeconds (the 3-strike combo): AnimKnife 2.017, AnimSword 2.361, no Anim keyword (Tanto, Painblade, Rescue Axe) 2.056.
        public static WeaponClass GetMeleeSpeedClass(IWeaponGetter wpn)
        {
            var starfield = new ModKey("Starfield", ModType.Master);
            if (wpn.HasKeyword(new FormKey(starfield, 0x00B0A1))) return WeaponClass.Knife; // AnimKnife
            if (wpn.HasKeyword(new FormKey(starfield, 0x040DD3))) return WeaponClass.Sword; // AnimSword
            return WeaponClass.Standard;
        }

        public static WeaponClass GetWeaponClass(IWeaponGetter wpn, Mutagen.Bethesda.Plugins.Cache.ILinkCache linkCache)
        {
            WeaponGroup group = GetWeaponGroup(wpn);
            WeaponKind kind = GetWeaponKind(wpn);
            
            float attackSec = wpn.ShotsPerSecond > 0 ? (1.0f / wpn.ShotsPerSecond) : (wpn.AttackSeconds > 0 ? wpn.AttackSeconds : 0.1f);
            float fireRate = wpn.ShotsPerSecond > 0 ? wpn.ShotsPerSecond : (1.0f / attackSec);

            var starfield = new ModKey("Starfield", ModType.Master);

            if (group == WeaponGroup.Pistol)
            {
                if (kind == WeaponKind.SemiAutomatic && GetTotalDamage(wpn, linkCache) >= 30.0f && fireRate <= 2.5f) return WeaponClass.Magnum;
            }
            else if (group == WeaponGroup.Rifle)
            {
                if (fireRate >= 15.0f)
                {
                    return WeaponClass.SMG;
                }

                if (wpn.HasKeyword(new FormKey(starfield, 0x1E325D)))
                {
                    if (wpn.AmmoCapacity > 20) return WeaponClass.DMR;
                    return WeaponClass.Sniper;
                }
                
                if (kind == WeaponKind.SemiAutomatic && fireRate <= 2.5f) return WeaponClass.DMR;
            }
            else if (group == WeaponGroup.Heavy)
            {
                if (wpn.HasKeyword(new FormKey(starfield, 0x04C922))) return WeaponClass.Launcher;
                if (wpn.HasKeyword(new FormKey(starfield, 0x03165E))) return WeaponClass.Minigun;
                var proj = GetWeaponProjectile(wpn, linkCache);
                // Beam weapons: projectiles flagged Continuous Impacts + Variable Intensity, and no other high flag
                // (in Starfield.esm: LaserBeamCutter, LaserBeamArcWelder and TurretMiningBeam). Up to Mutagen fixes.5
                // this read Projectile.Type, which really held flag bits 16-19 (value 5).
                const Projectile.Flag highFlags = Projectile.Flag.ContinuousImpacts | Projectile.Flag.NoExplosiveIndicator
                    | Projectile.Flag.VariableIntensity | Projectile.Flag.ApplyChargeMultiplier;
                if (proj != null
                    && (proj.Flags & highFlags) == (Projectile.Flag.ContinuousImpacts | Projectile.Flag.VariableIntensity)
                    && GetWeaponType(wpn) != WeaponType.Ballistic) return WeaponClass.Beam;
            }
            else if (group == WeaponGroup.Shotgun)
            {
                if (wpn.AmmoCapacity <= 2) return WeaponClass.DoubleBarrel;
                if (fireRate <= 1.0f) return WeaponClass.PumpAction;
            }
            else if (group == WeaponGroup.Melee)
            {
                string edid = wpn.EditorID?.ToLower() ?? "";
                string name = wpn.Name?.String?.ToLower() ?? "";

                if (edid.Contains("polearm") || edid.Contains("lance") || edid.Contains("staff") || edid.Contains("trident") || edid.Contains("spear") || edid.Contains("halberd") || edid.Contains("pike") ||
                    name.Contains("polearm") || name.Contains("lance") || name.Contains("staff") || name.Contains("trident") || name.Contains("spear") || name.Contains("halberd") || name.Contains("pike"))
                {
                    return WeaponClass.Polearm; // long melee: only used to keep Magnetic Weapon Holster keywords off them
                }

                return GetMeleeSpeedClass(wpn);
            }

            return WeaponClass.Standard;
        }

        public static WeaponType GetWeaponType(IWeaponGetter wpn)
        {
            WeaponGroup group = GetWeaponGroup(wpn);
            if (group == WeaponGroup.Melee) return WeaponType.Physical;

            var starfield = new ModKey("Starfield", ModType.Master);
            if (wpn.HasKeyword(new FormKey(starfield, 0x0027BAFE))) return WeaponType.Particle;
            if (wpn.HasKeyword(new FormKey(starfield, 0x00092A86))) return WeaponType.Ballistic;
            if (wpn.HasKeyword(new FormKey(starfield, 0x00092A84))) return WeaponType.Laser;
            if (wpn.HasKeyword(new FormKey(starfield, 0x0027DF95))) return WeaponType.EM;
            if (wpn.HasKeyword(new FormKey(starfield, 0x0004C922))) return WeaponType.Explosive;
            
            return WeaponType.Unknown;
        }


        // Vanilla ammo -> the type of every Bethesda gun that fires it (checked in Starfield.esm and ShatteredSpace.esm, 2026-12-31).
        // The heavy particle fuse is also the EM Novablast's; EM guns are told by their damage first.
        private static readonly Dictionary<uint, uint> TypeKeywordByAmmo = new()
        {
            { 0x2B5598, KwBallistic }, { 0x0547A1, KwBallistic }, { 0x2B558D, KwBallistic }, { 0x2B5590, KwBallistic }, // .45, 12g, 7.62, 6.5
            { 0x2B5599, KwBallistic }, { 0x2B4AFC, KwBallistic }, { 0x2B558F, KwBallistic }, { 0x2B559A, KwBallistic }, // .43, 15x25 CLL, .65 MI, .43 MI
            { 0x2B5597, KwBallistic }, { 0x2B5594, KwBallistic }, { 0x2B5596, KwBallistic }, { 0x2B558E, KwBallistic }, // .50, rivet, .50 MI, 7.5
            { 0x2B559C, KwBallistic }, { 0x2B4AFB, KwBallistic }, { 0x2B5595, KwBallistic }, { 0x04AD3E, KwBallistic }, // .27, caseless shell, 11, 7.77
            { 0x2B559B, KwBallistic }, { 0x2B5592, 0x04C922 },                                                         // 9x39; 40mm XPL: WeaponTypeExplosive
            { 0x00E8EC, 0x092A84 }, { 0x2BAE3F, 0x092A84 }, { 0x014CBC, 0x092A84 },                                     // laser cartridges, Cutter: WeaponTypeLaser
            { 0x2B558A, 0x27BAFE }, { 0x2B558B, 0x27BAFE },                                                            // particle fuses: WeaponTypeParticleBeam
        };
        private const uint KwBallistic = 0x092A86; // WeaponTypeBallistic

        /// <summary>The weapon as the DSTGO and DSM generators should read it. A gun with no type keyword gets the one its ammo implies, on a
        /// copy in memory, so its Mk.II and Mk.III carry it. A gun with neither a type nor a vanilla ammo isn't built
        /// properly: DarkStar can't tell which upgrades it needs, so it is named in the log and skipped (null).</summary>
        public static IWeaponGetter? WithType(IWeaponGetter wpn)
        {
            if (GetWeaponType(wpn) != WeaponType.Unknown) return wpn;
            var starfield = new ModKey("Starfield", ModType.Master);
            var em = new FormKey(starfield, 0x023190); // dtEM
            if (wpn.AttackDamage <= 0 && wpn.DamageTypes?.Any(d => d.DamageType.FormKey == em) == true) return wpn;
            string name = wpn.EditorID ?? wpn.FormKey.ToString();
            if (wpn.AmmoType.FormKey.ModKey == starfield && TypeKeywordByAmmo.TryGetValue(wpn.AmmoType.FormKey.ID, out uint keyword))
            {
                var typed = wpn.DeepCopy();
                (typed.Keywords ??= new()).Add(new FormLink<IKeywordGetter>(new FormKey(starfield, keyword)));
                Program.CPrint($"  -> [Notice] {name} has no weapon type. Its ammo tells it: {GetWeaponType(typed)}.");
                return typed;
            }
            Program.CPrint($"  -> [Warning] Skipped {name}: it has no weapon type (ballistic, laser, particle, EM or melee), and its ammo doesn't tell. Its mod needs to set one.");
            return null;
        }

        public static bool IsValidWeapon(IWeaponGetter wpn, Mutagen.Bethesda.Plugins.Cache.ILinkCache linkCache)
        {
            string editorId = wpn.EditorID ?? wpn.FormKey.ToString();
            string rawName = wpn.Name?.String ?? "";
            string wName = rawName.Replace("\r", "").Replace("\n", " ").Trim();
            
            bool isNonPlayable = wpn.NonPlayable || wpn.MajorFlags.HasFlag(Weapon.MajorFlag.NonPlayable) || 
                                 wName.Contains("NOT PLAYABLE", StringComparison.OrdinalIgnoreCase);

            bool hasEmptyName = string.IsNullOrWhiteSpace(wName);
            bool hasNoEquipType = wpn.EquipmentType.IsNull;
            
            bool isOldJunk = editorId.StartsWith("OLD_", StringComparison.OrdinalIgnoreCase);
            bool isDebug = editorId.Contains("Debug", StringComparison.OrdinalIgnoreCase) || 
                           editorId.Contains("NOCLUTTER", StringComparison.OrdinalIgnoreCase) || 
                           editorId.Contains("Clutter", StringComparison.OrdinalIgnoreCase);
                               
            bool isEcliptic = editorId.Contains("Ecliptic", StringComparison.OrdinalIgnoreCase) ||
                              wName.Contains("Ecliptic", StringComparison.OrdinalIgnoreCase);
                              
            bool isModelA = editorId.Contains("ModelA_", StringComparison.OrdinalIgnoreCase);
            
            bool isUnique = editorId.Contains("SFFL_SE_", StringComparison.OrdinalIgnoreCase);
                           
            bool isGrenadeOrMine = false;
            var sfbgs = new ModKey("Starfield", ModType.Master);
            if (wpn.HasKeyword(new FormKey(sfbgs, 0x04A0A6)) || wpn.HasKeyword(new FormKey(sfbgs, 0x10C414)))
            {
                isGrenadeOrMine = true;
            }
            // fallback generic keyword check
            if (wpn.Keywords != null && !isGrenadeOrMine) {
                var kwIds = wpn.Keywords.Select(k => k.FormKey.IDString()).ToList();
                if (kwIds.Contains("04A0A6") || kwIds.Contains("10C414")) isGrenadeOrMine = true;
            }
            
            bool isDlcJunk = editorId.Contains("Vortex", StringComparison.OrdinalIgnoreCase) ||
                             editorId.Contains("NonEquippable", StringComparison.OrdinalIgnoreCase) ||
                             editorId.Contains("NOTPLAYABLE", StringComparison.OrdinalIgnoreCase);

            bool isZeroDamage = GetTotalDamage(wpn, linkCache) <= 0;
            
            if (isNonPlayable || hasEmptyName || hasNoEquipType || isOldJunk || isDebug || 
                isGrenadeOrMine || isEcliptic || isModelA || isUnique || isDlcJunk || isZeroDamage) 
            {
                return false;
            }

            return true;
        }

        public static bool IsValidArmor(IArmorGetter armor)
        {
            string editorId = armor.EditorID ?? armor.FormKey.ToString();
            string rawName = armor.Name?.String ?? "";
            string aName = rawName.Replace("\r", "").Replace("\n", " ").Trim();

            bool isNonPlayable = armor.MajorFlags.HasFlag(Armor.MajorFlag.NonPlayable) || 
                                 aName.Contains("NOT PLAYABLE", StringComparison.OrdinalIgnoreCase) ||
                                 armor.MajorFlags.HasFlag((Armor.MajorFlag)0x40000000);
            
            bool hasEmptyName = string.IsNullOrWhiteSpace(aName) && !editorId.StartsWith("DarkStar_", StringComparison.OrdinalIgnoreCase);
            
            bool isNpc = editorId.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase);
            bool isCreature = (!armor.Race.IsNull && armor.Race.FormKey.ID != 0x00347D);
            bool isOldJunk = editorId.StartsWith("OLD_", StringComparison.OrdinalIgnoreCase);

            bool isDebug = editorId.Contains("Debug", StringComparison.OrdinalIgnoreCase) || 
                           editorId.Contains("NOCLUTTER", StringComparison.OrdinalIgnoreCase) || 
                           editorId.Contains("Clutter", StringComparison.OrdinalIgnoreCase) ||
                           editorId.Contains("Crew_Elite_", StringComparison.OrdinalIgnoreCase);

            bool isDlcJunk = editorId.Contains("Vortex", StringComparison.OrdinalIgnoreCase) ||
                             editorId.Contains("NonEquippable", StringComparison.OrdinalIgnoreCase) ||
                             editorId.Contains("NOTPLAYABLE", StringComparison.OrdinalIgnoreCase) ||
                             editorId.Contains("Armor_Model_A_", StringComparison.OrdinalIgnoreCase) ||
                             editorId.Contains("Skin_", StringComparison.OrdinalIgnoreCase);

            if (isNonPlayable || hasEmptyName || isNpc || isCreature || isOldJunk || isDebug || isDlcJunk)
            {
                return false;
            }

            return true;
        }
    }
}
