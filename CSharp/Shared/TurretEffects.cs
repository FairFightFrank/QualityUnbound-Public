using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class TurretEffects
    {
        static readonly System.Reflection.MethodInfo Ammo=AccessTools.Method(typeof(Turret),"GetActiveAmmo");
        internal static Item ActiveAmmo(Turret turret)=>(Item)Ammo.Invoke(turret,null);
        internal static float Factor(Turret turret,Quality.StatType stat)=>EquipmentEffects.Enabled&&GradeStore.Rule(turret.Item).Eligible?1f+turret.Item.GetQualityModifier(stat):1f;
        internal static void Install(Harmony h)
        {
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
