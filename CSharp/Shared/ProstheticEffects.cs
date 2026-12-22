using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    // Follow native mode links, never arbitrary container contents or ammo/fuel.
    internal static class ProstheticEffects
    {
        sealed class Owner { internal Item Limb; }
        sealed class HitCache { internal float Factor; internal readonly Dictionary<StatusEffect,StatusEffect> Copies=new(); }
        static ConditionalWeakTable<Item,Owner> owners=new();
        static ConditionalWeakTable<RepairTool,HitCache> hits=new();
        static readonly Type SwapType=typeof(Item).Assembly.GetType("Barotrauma.SwappableProsthetic");
        static readonly FieldInfo Links=SwapType==null?null:AccessTools.Field(SwapType,"linkedItems");
        static readonly FieldInfo RepairItem=AccessTools.Field(typeof(Repairable),"currentRepairItem");
        [ThreadStatic] static Repairable repairing;
        [ThreadStatic] static bool refreshing;
        internal static bool IsLimb(Item item)=>item?.Prefab!=null&&GradeStore.Rule(item).Prosthetic;
        internal static Item Parent(Item item)=>item!=null&&owners.TryGetValue(item,out var owner)&&owner.Limb!=null&&!owner.Limb.Removed?owner.Limb:null;
        internal static bool Applies(Item item)=>QualityPlugin.Enabled&&GradeStore.Rule(item).Eligible&&(IsLimb(item)||Parent(item)!=null);
        internal static float Factor(Item item)=>EquipmentEffects.Enabled&&Applies(item)?Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(item)):1;
        static ItemComponent Swap(Item item)=>item?.Components.FirstOrDefault(c=>c.GetType()==SwapType);
        internal static IReadOnlyList<Item> Parts(Item item)=>Swap(item) is ItemComponent swap&&Links?.GetValue(swap) is List<Item> parts?parts:Array.Empty<Item>();
        internal static int Mode(Item item)=>Swap(item) is ItemComponent swap?(int)AccessTools.Property(SwapType,"Mode").GetValue(swap):0;
        internal static void Install(Harmony h)
        {
            // A preceding mod can JIT these consumers before our tiny modifier
            // getter is patched. A non-inlined call site keeps the live getter
            // visible, including on built-ins that have no Quality component.
            foreach(var method in new[]{AccessTools.Method(typeof(Item),nameof(Item.RecalculateConditionValues)),AccessTools.Method(typeof(MeleeWeapon),"Use"),AccessTools.Method(typeof(MeleeWeapon),"HandleImpact"),AccessTools.Method(typeof(RangedWeapon),"Use"),AccessTools.Method(typeof(RepairTool),"FixBody"),AccessTools.Method(typeof(Repairable),"Update")})
                h.Patch(method,transpiler:new HarmonyMethod(typeof(ProstheticEffects),nameof(QualityReads)));
            if(SwapType!=null&&Links!=null)
            {
                h.Patch(AccessTools.Method(SwapType,"InitializeLinkedItems"),postfix:new HarmonyMethod(typeof(ProstheticEffects),nameof(Linked)));
                h.Patch(AccessTools.Method(SwapType,"Update"),prefix:new HarmonyMethod(typeof(ProstheticEffects),nameof(Linked)));
                h.Patch(AccessTools.Method(SwapType,"SetMode"),prefix:new HarmonyMethod(typeof(ProstheticEffects),nameof(Linked)));
            }
            h.Patch(AccessTools.Method(typeof(Item),nameof(Item.Save)),prefix:new HarmonyMethod(typeof(ProstheticEffects),nameof(BeforeSave)));
            foreach(string name in new[]{"Force","MaxVelocity"})h.Patch(AccessTools.PropertyGetter(typeof(Propulsion),name),postfix:new HarmonyMethod(typeof(ProstheticEffects),nameof(Thrust)));
            h.Patch(AccessTools.PropertyGetter(typeof(Propulsion),"FixedForce"),postfix:new HarmonyMethod(typeof(ProstheticEffects),nameof(FixedThrust)));
            foreach(string name in new[]{"LevelWallFixAmount","TargetForce"})h.Patch(AccessTools.PropertyGetter(typeof(RepairTool),name),postfix:new HarmonyMethod(typeof(ProstheticEffects),nameof(ToolWork)));
            h.Patch(AccessTools.Method(typeof(Repairable),"Update"),prefix:new HarmonyMethod(typeof(ProstheticEffects),nameof(BeforeRepair)),finalizer:new HarmonyMethod(typeof(ProstheticEffects),nameof(AfterRepair)));
            h.Patch(AccessTools.Method(typeof(Item),nameof(Item.GetQualityModifier)),postfix:new HarmonyMethod(typeof(ProstheticEffects),nameof(RepairModifier)){priority=Priority.Last});
            h.Patch(AccessTools.Method(typeof(RepairTool),"ApplyStatusEffectOnTarget"),prefix:new HarmonyMethod(typeof(ProstheticEffects),nameof(ToolHit)));
#if CLIENT
            h.Patch(AccessTools.PropertyGetter(typeof(StatusHUD),"Range"),postfix:new HarmonyMethod(typeof(ProstheticEffects),nameof(SensorRange)));
#endif
        }
        static void Linked(ItemComponent __instance)=>Refresh(__instance.Item);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static float CurrentQuality(Item item,Quality.StatType type)=>item.GetQualityModifier(type);
        static IEnumerable<CodeInstruction> QualityReads(IEnumerable<CodeInstruction> instructions)
        {
            var original=AccessTools.Method(typeof(Item),nameof(Item.GetQualityModifier));
            var current=AccessTools.Method(typeof(ProstheticEffects),nameof(CurrentQuality));
            foreach(var instruction in instructions)
            {
                if(instruction.Calls(original)){instruction.opcode=OpCodes.Call;instruction.operand=current;}
                yield return instruction;
            }
        }
        static void BeforeSave(Item __instance)=>Refresh(Parent(__instance)??__instance);
        internal static void Refresh(Item limb)
        {
            if(refreshing||!QualityPlugin.Enabled||!IsLimb(limb)||!GradeStore.Rule(limb).Eligible)return;
            refreshing=true;
            try
            {
                foreach(var part in Parts(limb))
                {
                    if(part==null||part==limb||part.Removed)continue;
                    var rule=GradeStore.Rule(part);
                    if(!rule.Eligible||rule.Resource||rule.Ammunition||rule.Medical)continue;
                    owners.GetOrCreateValue(part).Limb=limb;
                    if(QualityPlugin.Authority)Assign(part,GradeStore.Stored(limb));
                }
            }
            finally{refreshing=false;}
        }
        static void Assign(Item part,int q)
        {
            if(GradeStore.Stored(part)==q)return;
            float fraction=part.ConditionPercentage/100f,battery=EquipmentEffects.BatteryFraction(part);
            // Store the full grade: the effect cap is applied at consumption,
            // not baked into the built-in item or re-rolled as generated loot.
            GradeStore.Store(part,q);
            var native=part.GetComponent<Quality>();if(native!=null)native.QualityLevel=Rules.Project(GradeStore.Effective(part));
            part.RecalculateConditionValues();part.Condition=part.MaxCondition*Math.Clamp(fraction,0,1);
            EquipmentEffects.RefreshBattery(part,battery);
        }
        internal static void GradeChanged(Item item)=>Refresh(Parent(item)??item);
        static void Thrust(Propulsion __instance,ref float __result)=>__result=Rules.Finite((double)__result*Factor(__instance.Item));
        static void FixedThrust(Propulsion __instance,ref Vector2 __result)
        {float f=Factor(__instance.Item);__result=new Vector2(Rules.Finite((double)__result.X*f),Rules.Finite((double)__result.Y*f));}
#if CLIENT
        static void SensorRange(StatusHUD __instance,ref float __result)=>__result=Rules.Finite((double)__result*Factor(__instance.Item));
#endif
        static void BeforeRepair(Repairable __instance,out Repairable __state){__state=repairing;repairing=__instance;}
        static Exception AfterRepair(Repairable __state,Exception __exception){repairing=__state;return __exception;}
        static void RepairModifier(Item __instance,Quality.StatType statType,ref float __result)
        {
            if(!QualityPlugin.Enabled)return;
            if(Parent(__instance)!=null&&statType==Quality.StatType.ExplosionDamage&&!GradeStore.Rule(__instance).Native.ContainsKey("ExplosionDamage")&&
                __instance.Prefab.ConfigElement.Descendants().Any(e=>e.Name.LocalName.Equals("Explosion",StringComparison.OrdinalIgnoreCase)))
                __result+=Rules.Contribution(QualityPlugin.Config.NewStatPerQuality,GradeStore.Effective(__instance));
            if(repairing?.Item!=__instance||statType!=Quality.StatType.RepairSpeed)return;
            var tool=RepairItem.GetValue(repairing) as Item;
            if(Parent(tool)==null)return;
            __result=Rules.Finite((1d+__result)*(1d+tool.GetQualityModifier(statType))-1d);
        }
        internal static float ToolDamageFactor(Item item)=>Applies(item)?Rules.Factor(QualityPlugin.Config.NewStatPerQuality,GradeStore.Effective(item)):1;
        static void ToolWork(RepairTool __instance,ref float __result)
        {if(EquipmentEffects.Enabled)__result=Rules.Finite((double)__result*ToolDamageFactor(__instance.Item));}
        static void ToolHit(RepairTool __instance,ref StatusEffect statusEffect)
        {
            if(!QualityPlugin.Authority||!Applies(__instance.Item)||statusEffect==null||statusEffect.GetType()!=typeof(StatusEffect)||
                !(statusEffect.HasTargetType(StatusEffect.TargetType.UseTarget)||statusEffect.HasTargetType(StatusEffect.TargetType.Limb)))return;
            float factor=ToolDamageFactor(__instance.Item);if(factor==1||statusEffect.Afflictions.Count==0)return;
            var cache=hits.GetOrCreateValue(__instance);if(cache.Factor!=factor){cache.Factor=factor;cache.Copies.Clear();}
            if(!cache.Copies.TryGetValue(statusEffect,out var copy)){copy=MedicalEffects.Copy(statusEffect);cache.Copies.Add(statusEffect,copy);}
            // Native AttackMultiplier honors afflictions that opt out (e.g. stun).
            copy.AttackMultiplier=Rules.Finite((double)statusEffect.AttackMultiplier*factor);statusEffect=copy;
        }
        internal static void Clear(){owners=new();hits=new();repairing=null;refreshing=false;FreeholderBionicsCompatibility.Clear();}
    }
}
