using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    // One active transpiler across both assemblies. Skills Unbound takes
    // priority after installing its XP hooks. An earlier JIT compilation of
    // Turret.Update can otherwise inline vanilla ApplySkillGain and miss XP settings.
    internal static class TurretAim
    {
        const string RegistrySlot = "Barotrauma.Unbound.TurretAim.v1";
        static readonly MethodInfo Update = AccessTools.Method(typeof(Turret), nameof(Turret.Update),
            new[] { typeof(float), typeof(Camera) });
        static readonly MethodInfo Patch = AccessTools.Method(typeof(TurretAim), nameof(LimitAim));

        // Shared BCL types let each plugin run by itself in its own load context.
        // LuaCs runs these lifecycle callbacks on the game thread.
        static List<(string Id, Action<bool> Toggle)> Owners
        {
            get => (List<(string, Action<bool>)>)AppDomain.CurrentDomain.GetData(RegistrySlot);
            set => AppDomain.CurrentDomain.SetData(RegistrySlot, value);
        }

        internal static void Install(Harmony owner, bool ownsProgression)
        {
            var entries = Owners ?? new();
            if (entries.Exists(entry => entry.Id == owner.Id)) return;
            void Toggle(bool install)
            {
                if (install) owner.Patch(Update, transpiler: new HarmonyMethod(Patch));
                else owner.Unpatch(Update, Patch);
            }
            if (entries.Count == 0 || ownsProgression)
            {
                if (entries.Count > 0) entries[0].Toggle(false);
                try { Toggle(true); }
                catch
                {
                    if (entries.Count > 0) entries[0].Toggle(true);
                    throw;
                }
                entries.Insert(0, (owner.Id, Toggle));
            }
            else entries.Add((owner.Id, Toggle));
            Owners = entries;
        }

        internal static void Release(Harmony owner)
        {
            var entries = Owners;
            if (owner == null || entries == null) return;
            int index = entries.FindIndex(entry => entry.Id == owner.Id);
            if (index < 0) return;
            if (index == 0) entries[0].Toggle(false);
            entries.RemoveAt(index);
            if (entries.Count == 0) Owners = null;
            else if (index == 0) entries[0].Toggle(true);
        }

        static IEnumerable<CodeInstruction> LimitAim(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var score = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.DegreeOfSuccess),
                new[] { typeof(Character) });
            int at = score == null ? -1 : code.FindIndex(op => op.Calls(score));
            var stiffness = AccessTools.PropertyGetter(typeof(Turret), nameof(Turret.SpringStiffnessHighSkill));
            // Leave unfamiliar layouts alone. Never change the global skill or
            // DegreeOfSuccess itself, which other systems also use.
            if (stiffness == null || at < 0 || code.FindLastIndex(op => op.Calls(score)) != at ||
                code.FindIndex(op => op.Calls(stiffness)) <= at)
            {
                DebugConsole.AddWarning("Unbound: Unrecognized turret aiming code. Skipping the aiming limit.");
                return code;
            }
            // Preserve vanilla's low-skill curve. One is the turret's own
            // high-skill endpoint for stiffness, damping and rotation speed.
            code.Insert(at + 1, new CodeInstruction(OpCodes.Ldc_R4, 1f));
            code.Insert(at + 2, CodeInstruction.Call(typeof(MathF), nameof(MathF.Min),
                new[] { typeof(float), typeof(float) }));
            return code;
        }
    }

    internal static class TurretEffects
    {
        static readonly System.Reflection.MethodInfo Ammo=AccessTools.Method(typeof(Turret),"GetActiveAmmo");
        internal static Item ActiveAmmo(Turret turret)=>(Item)Ammo.Invoke(turret,null);
        internal static float Factor(Turret turret,Quality.StatType stat)=>EquipmentEffects.Enabled&&GradeStore.Rule(turret.Item).Eligible?1f+turret.Item.GetQualityModifier(stat):1f;
        internal static void Install(Harmony h)
        {
            TurretAim.Install(h, ownsProgression: false);
            h.Patch(AccessTools.PropertyGetter(typeof(Turret),nameof(Turret.DamageMultiplier)),postfix:new HarmonyMethod(typeof(TurretEffects),nameof(Damage)));
            foreach(string name in new[]{nameof(Turret.Reload),nameof(Turret.DelayBetweenBursts),nameof(Turret.MaxChargeTime)})
                h.Patch(AccessTools.PropertyGetter(typeof(Turret),name),postfix:new HarmonyMethod(typeof(TurretEffects),nameof(Interval)));
            h.Patch(AccessTools.Method(typeof(Turret),nameof(Turret.GetPowerRequiredToShoot)),postfix:new HarmonyMethod(typeof(TurretEffects),nameof(Power)));
            // Rebuild native consumers too: getters may have been inlined before
            // LuaCs loaded. Preserve native skill, ammunition and tinkering math.
            foreach(var method in new[]{AccessTools.Method(typeof(Turret),"Launch"),AccessTools.PropertyGetter(typeof(Turret),"CurrentMaxChargeTime"),AccessTools.Method(typeof(Turret),"TryLaunch"),AccessTools.Method(typeof(Turret),nameof(Turret.HasPowerToShoot))})
                h.Patch(method,transpiler:new HarmonyMethod(typeof(TurretEffects),nameof(Reads)));
        }
        static void Damage(Turret __instance,ref float __result){if(__result>0)__result=Rules.Finite((double)__result*Factor(__instance,Quality.StatType.FirepowerMultiplier));}
        static void Interval(Turret __instance,ref float __result){if(__result>0)__result=Rules.Finite(__result/(double)Factor(__instance,Quality.StatType.FiringRateMultiplier));}
        static void Power(Turret __instance,ref float __result)
        {if(__result>0&&EquipmentEffects.Enabled&&GradeStore.Rule(__instance.Item).Eligible)__result=Rules.ImproveCost(__result,QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(__instance.Item));}
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentDamage(Turret t)=>t.DamageMultiplier;
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentReload(Turret t)=>t.Reload;
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentBurst(Turret t)=>t.DelayBetweenBursts;
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentCharge(Turret t)=>t.MaxChargeTime;
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentPower(Turret t)=>t.GetPowerRequiredToShoot();
        static IEnumerable<CodeInstruction> Reads(IEnumerable<CodeInstruction> instructions)
        {
            var map=new Dictionary<System.Reflection.MethodInfo,string>{
                [AccessTools.PropertyGetter(typeof(Turret),nameof(Turret.DamageMultiplier))]=nameof(CurrentDamage),
                [AccessTools.PropertyGetter(typeof(Turret),nameof(Turret.Reload))]=nameof(CurrentReload),
                [AccessTools.PropertyGetter(typeof(Turret),nameof(Turret.DelayBetweenBursts))]=nameof(CurrentBurst),
                [AccessTools.PropertyGetter(typeof(Turret),nameof(Turret.MaxChargeTime))]=nameof(CurrentCharge),
                [AccessTools.Method(typeof(Turret),nameof(Turret.GetPowerRequiredToShoot))]=nameof(CurrentPower)};
            foreach(var instruction in instructions)
            {
                foreach(var pair in map)if(instruction.Calls(pair.Key)){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(TurretEffects),pair.Value);break;}
                yield return instruction;
            }
        }
    }
}
