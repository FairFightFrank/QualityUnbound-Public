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
    internal static class GridEffects
    {
        static readonly FieldInfo Inverse=AccessTools.Field(typeof(RelayComponent),"thirdInverseMax"),Constant=AccessTools.Field(typeof(RelayComponent),"loadEqnConstant");
        static float Factor(Item item)=>EquipmentEffects.Enabled&&GradeStore.Rule(item).Eligible?Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(item)):1;
        internal static float Threshold(PowerTransfer transfer,float value)=>transfer is RelayComponent?value:Math.Max(1,value);
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.PropertyGetter(typeof(PowerTransfer),nameof(PowerTransfer.OverloadVoltage)),postfix:new HarmonyMethod(typeof(GridEffects),nameof(More)));
            h.Patch(AccessTools.PropertyGetter(typeof(RelayComponent),nameof(RelayComponent.MaxPower)),postfix:new HarmonyMethod(typeof(GridEffects),nameof(More)));
            foreach(string method in new[]{"Update","GetCurrentPowerConsumption","MinMaxPowerOut","GetConnectionPowerOut","GridResolved","UpdateBuffer","SetLoadFormulaValues"})
                h.Patch(AccessTools.Method(typeof(RelayComponent),method),transpiler:new HarmonyMethod(typeof(GridEffects),nameof(Reads)));
            h.Patch(AccessTools.Method(typeof(PowerTransfer),"UpdateOvervoltage"),transpiler:new HarmonyMethod(typeof(GridEffects),nameof(Reads)));
            h.Patch(AccessTools.Method(typeof(RelayComponent),"GetCurrentPowerConsumption"),prefix:new HarmonyMethod(typeof(GridEffects),nameof(RefreshCoefficients)));
            h.Patch(AccessTools.Method(typeof(RelayComponent),"SetLoadFormulaValues"),postfix:new HarmonyMethod(typeof(GridEffects),nameof(RefreshCoefficients)));
        }
        static void More(ItemComponent __instance,ref float __result){if(__result>0)__result=Rules.Finite((double)__result*Factor(__instance.Item));}
        // Native MaxPower's setter also initializes controller coefficients. A
        // quality/config change must refresh these without refilling its buffer,
        // changing demand, or manufacturing power. Never rewrite maxPower.
        static void RefreshCoefficients(RelayComponent __instance)
        {
            float max=__instance.MaxPower;
            Inverse.SetValue(__instance,max>0?Rules.Finite(1d/(3d*max)):0f);
            Constant.SetValue(__instance,Rules.Finite(8d*max/3d));
        }
        internal static void Restore(Item item)
        {
            if(Inverse==null||Constant==null)return;
            foreach(var relay in item.GetComponents<RelayComponent>())RefreshCoefficients(relay);
        }
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentCapacity(RelayComponent relay)=>relay.MaxPower;
        [MethodImpl(MethodImplOptions.NoInlining)] static float CurrentTolerance(PowerTransfer transfer)=>transfer.OverloadVoltage;
        static IEnumerable<CodeInstruction> Reads(IEnumerable<CodeInstruction> instructions)
        {
            var capacity=AccessTools.PropertyGetter(typeof(RelayComponent),nameof(RelayComponent.MaxPower));
            var tolerance=AccessTools.PropertyGetter(typeof(PowerTransfer),nameof(PowerTransfer.OverloadVoltage));
            foreach(var instruction in instructions)
            {
                if(instruction.Calls(capacity)){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(GridEffects),nameof(CurrentCapacity));}
                else if(instruction.Calls(tolerance)){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(GridEffects),nameof(CurrentTolerance));}
                yield return instruction;
            }
        }
    }
}
