using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;

namespace QualityUnbound
{
    // Keep the canonical prefab identity: no globally raised limits, duplicate
    // prefab registrations, or shared definitions modified by a particular dose.
    internal static class BuffEffects
    {
        internal sealed class State { internal float Potency,Duration; internal readonly ConditionalWeakTable<StatusEffect,StatusEffect> Effects=new ConditionalWeakTable<StatusEffect,StatusEffect>(); }
        internal sealed class ApplyContext { internal AfflictionPrefab Prefab; internal State State; internal ApplyContext Previous; }
        static ConditionalWeakTable<Affliction,State> states=new ConditionalWeakTable<Affliction,State>();
        [ThreadStatic] static ApplyContext applying;
        static readonly FieldInfo HealthAfflictions=AccessTools.Field(typeof(CharacterHealth),"afflictions");
        static readonly FieldInfo HealthLimbs=AccessTools.Field(typeof(CharacterHealth),"limbHealths");
        internal static void Install(Harmony h)
        {
            void Patch(MethodBase target,string prefix=null,string postfix=null,string transpiler=null,string finalizer=null)
            {
                if(target==null)throw new MissingMethodException("Medicine buff hook is missing.");
                HarmonyMethod H(string name)=>name==null?null:new HarmonyMethod(typeof(BuffEffects),name);
                h.Patch(target,prefix:H(prefix),postfix:H(postfix),transpiler:H(transpiler),finalizer:H(finalizer),ilmanipulator:null);
            }
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.CreateMultiplied)),postfix:nameof(CopyState));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.CopyProperties)),postfix:nameof(PropertiesCopied));
            Patch(AccessTools.Constructor(typeof(AttackResult),new[]{typeof(List<Affliction>),typeof(Limb),typeof(List<DamageModifier>),typeof(float)}),postfix:nameof(AttackCopied));
            Patch(AccessTools.Method(typeof(AfflictionPrefab),nameof(AfflictionPrefab.Instantiate)),postfix:nameof(Instantiated));
            Patch(AccessTools.PropertySetter(typeof(Affliction),nameof(Affliction.Strength)),prefix:nameof(SetStrength));
            var add=typeof(CharacterHealth).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance).Single(m=>m.Name=="AddLimbAffliction"&&m.GetParameters().Length==5);
            Patch(add,prefix:nameof(BeforeAdd),transpiler:nameof(AddLimits),finalizer:nameof(AfterAdd));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.Update)),transpiler:nameof(UpdateLimits));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.GetActiveEffect)),prefix:nameof(ActiveEffect));
            Patch(AccessTools.Method(typeof(AfflictionPrefab.Effect),nameof(AfflictionPrefab.Effect.GetStrengthFactor),new[]{typeof(Affliction)}),prefix:nameof(StrengthFactor));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.GetStatValue)),postfix:nameof(Stat));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.GetResistance)),postfix:nameof(Stat));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.GetSpeedMultiplier)),postfix:nameof(Multiplier));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.GetSkillMultiplier)),postfix:nameof(Multiplier));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.GetVitalityDecrease),new[]{typeof(CharacterHealth),typeof(float)}),postfix:nameof(Vitality));
            Patch(AccessTools.Method(typeof(Affliction),nameof(Affliction.ApplyStatusEffect)),prefix:nameof(BeneficialTick));
            var durationType=typeof(Affliction).Assembly.GetType("Barotrauma.BuffDurationIncrease");
            if(durationType!=null)Patch(AccessTools.Method(durationType,"GetDiminishMultiplier"),postfix:nameof(Diminish));
            Patch(AccessTools.Method(typeof(CharacterHealth),nameof(CharacterHealth.Save)),postfix:nameof(Save));
            Patch(AccessTools.Method(typeof(CharacterHealth),nameof(CharacterHealth.Load)),postfix:nameof(Load));
        }
        internal static State Get(Affliction affliction)=>QualityPlugin.Enabled&&affliction!=null&&affliction.Prefab.IsBuff&&states.TryGetValue(affliction,out var state)?state:null;
        internal static void Mark(Affliction affliction,float potency,float duration)
        {
            if(affliction==null||!affliction.Prefab.IsBuff||!float.IsFinite(potency)||!float.IsFinite(duration)||potency<1||duration<1)return;
            states.Remove(affliction);states.Add(affliction,new State{Potency=potency,Duration=duration});
            if(Diagnostics.Enabled)Diagnostics.Event("buff-mark",affliction.Identifier+" object="+RuntimeHelpers.GetHashCode(affliction)+" potency="+potency+" duration="+duration);
            if(affliction.Prefab.Duration>0)affliction.Duration=Rules.Finite((double)affliction.Prefab.Duration*duration);
        }
        static void CopyState(Affliction __instance,Affliction __result)
        {var s=Get(__instance);if(s!=null)Mark(__result,s.Potency,s.Duration);}
        static void PropertiesCopied(Affliction __instance,Affliction source)
        {var s=Get(source);if(s!=null)Mark(__instance,s.Potency,s.Duration);}
        static void AttackCopied(ref AttackResult __instance,List<Affliction> afflictions)
        {
            if(__instance.Afflictions==null)return;
            for(int i=0;i<Math.Min(afflictions.Count,__instance.Afflictions.Count);i++)
            {var s=Get(afflictions[i]);if(s!=null)Mark(__instance.Afflictions[i],s.Potency,s.Duration);}
        }
        static void Instantiated(AfflictionPrefab __instance,Affliction __result)
        {if(applying?.Prefab==__instance&&applying.State!=null)Mark(__result,applying.State.Potency,applying.State.Duration);}
        static bool SetStrength(Affliction __instance,float value)
        {
            if(applying?.Prefab==__instance.Prefab&&applying.State!=null)Mark(__instance,applying.State.Potency,applying.State.Duration);
            var state=Get(__instance);if(state==null)return true;
            if(!float.IsFinite(value))return false;
            value=Math.Max(0,Math.Min(value,Limit(__instance.Prefab.MaxStrength,__instance)));
            if(value>__instance.Strength&&__instance.Prefab.Duration>0)__instance.Duration=Rules.Finite((double)__instance.Prefab.Duration*state.Duration);
            __instance.SetStrength(value);return false;
        }
        static void BeforeAdd(CharacterHealth __instance,object limbHealth,Affliction newAffliction,out ApplyContext __state)
        {
            __state=applying;
            var next=Get(newAffliction);
            if(Diagnostics.Enabled&&newAffliction.Prefab.IsBuff)Diagnostics.Event("buff-apply",newAffliction.Identifier+" object="+RuntimeHelpers.GetHashCode(newAffliction)+" potency="+(next?.Potency??0)+" strength="+newAffliction.Strength);
            var dict=(IDictionary)HealthAfflictions.GetValue(__instance);
            foreach(DictionaryEntry entry in dict)
            {
                var existing=(Affliction)entry.Key;
                if(existing.Prefab!=newAffliction.Prefab||!ReferenceEquals(entry.Value,limbHealth))continue;
                var prior=Get(existing);
                if(next==null)next=prior;
                else if(prior!=null)next=new State{Potency=Math.Max(prior.Potency,next.Potency),Duration=Math.Max(prior.Duration,next.Duration)};
                break;
            }
            applying=new ApplyContext{Prefab=newAffliction.Prefab,State=next,Previous=__state};
        }
        static Exception AfterAdd(Exception __exception,ApplyContext __state){applying=__state;return __exception;}
        static float ApplyingMaximum(AfflictionPrefab prefab)=>applying?.Prefab==prefab&&applying.State!=null
            ?(QualityPlugin.Config.ExperimentalDisableEffectCaps?float.MaxValue:Rules.Finite((double)prefab.MaxStrength*applying.State.Potency)):prefab.MaxStrength;
        static float ApplyingDuration(AfflictionPrefab prefab)=>applying?.Prefab==prefab&&applying.State!=null?Rules.Finite((double)prefab.Duration*applying.State.Duration):prefab.Duration;
        static IEnumerable<CodeInstruction> AddLimits(IEnumerable<CodeInstruction> instructions)
        {
            int maximums=0,durations=0;
            foreach(var instruction in instructions)
            {
                if(instruction.opcode==OpCodes.Ldfld&&instruction.operand is FieldInfo field&&field.DeclaringType==typeof(AfflictionPrefab))
                {
                    if(field.Name=="MaxStrength"){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(BuffEffects),nameof(ApplyingMaximum));maximums++;}
                    else if(field.Name=="Duration"){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(BuffEffects),nameof(ApplyingDuration));durations++;}
                }
                yield return instruction;
            }
            if(maximums!=2||durations!=1)throw new InvalidOperationException("Unexpected native health buff limits.");
        }
        internal static float Limit(float native,Affliction affliction)
        {var s=Get(affliction);return s==null?native:QualityPlugin.Config.ExperimentalDisableEffectCaps?float.MaxValue:Rules.Finite((double)native*s.Potency);}
        static float Decay(float native,Affliction affliction)
        {var s=Get(affliction);return native<0&&s!=null?Rules.Finite((double)native*s.Potency/s.Duration):PoisonEffects.Decay(native,affliction);}
        static IEnumerable<CodeInstruction> UpdateLimits(IEnumerable<CodeInstruction> instructions)
        {
            int caps=0,decays=0;
            foreach(var instruction in instructions)
            {
                yield return instruction;
                if(instruction.opcode==OpCodes.Ldfld&&Equals(instruction.operand,AccessTools.Field(typeof(AfflictionPrefab),"MaxStrength")))
                {yield return new CodeInstruction(OpCodes.Ldarg_0);yield return CodeInstruction.Call(typeof(BuffEffects),nameof(Limit));caps++;}
                if(instruction.operand is MethodInfo method&&method.DeclaringType==typeof(AfflictionPrefab.Effect)&&method.Name=="get_StrengthChange")
                {yield return new CodeInstruction(OpCodes.Ldarg_0);yield return CodeInstruction.Call(typeof(BuffEffects),nameof(Decay));decays++;}
            }
            if(caps!=1||decays<2)throw new InvalidOperationException("Unexpected native buff update limits.");
        }
        static float Potency(Affliction a,State s)=>QualityPlugin.Config.ExperimentalDisableEffectCaps&&a.Prefab.MaxStrength>0?Math.Max(s.Potency,a.Strength/a.Prefab.MaxStrength):s.Potency;
        static bool ActiveEffect(Affliction __instance,ref AfflictionPrefab.Effect __result)
        {
            var s=Get(__instance);if(s==null)return true;
            __result=__instance.Prefab.GetActiveEffect(__instance.Strength/Potency(__instance,s));return false;
        }
        static bool StrengthFactor(AfflictionPrefab.Effect __instance,Affliction affliction,ref float __result)
        {
            var s=Get(affliction);if(s==null)return true;
            __result=__instance.GetStrengthFactor(affliction.Strength/Potency(affliction,s));return false;
        }
        static void Stat(Affliction __instance,ref float __result)
        {var s=Get(__instance);if(s!=null)__result=Rules.Finite((double)__result*Potency(__instance,s));}
        static void Multiplier(Affliction __instance,ref float __result)
        {var s=Get(__instance);if(s!=null&&__result>1)__result=Rules.Finite(1d+((double)__result-1)*Potency(__instance,s));}
        static void Vitality(Affliction __instance,ref float __result)
        {if(__result<0)Stat(__instance,ref __result);}
        static void BeneficialTick(Affliction __instance,ref StatusEffect statusEffect)
        {
            var s=Get(__instance);if(s==null)return;
            if(!statusEffect.ReduceAffliction.Any(r=>r.ReduceAmount>0)&&!statusEffect.Afflictions.Any(a=>a.Prefab.IsBuff))return;
            statusEffect=s.Effects.GetValue(statusEffect,e=>MedicalEffects.Prepare(e,s.Potency,1f));
        }
        static void Diminish(Affliction __instance,ref float __result)
        {var s=Get(__instance);if(s!=null&&__result>0&&__result<1)__result=Rules.Finite(1d/(1d+(1d/__result-1d)*Potency(__instance,s)));}
        internal static IEnumerable<(Affliction Affliction,int Limb)> Entries(CharacterHealth health)
        {
            var limbs=(IList)HealthLimbs.GetValue(health);
            foreach(DictionaryEntry entry in (IDictionary)HealthAfflictions.GetValue(health))yield return ((Affliction)entry.Key,entry.Value==null?-1:limbs.IndexOf(entry.Value));
        }
        static void Save(CharacterHealth __instance,XElement healthElement)
        {
            foreach(var pair in Entries(__instance))
            {
                var s=Get(pair.Affliction);if(s==null)continue;
                var parent=pair.Limb<0?healthElement:healthElement.Elements("LimbHealth").FirstOrDefault(e=>(int?)e.Attribute("i")==pair.Limb);
                var element=parent?.Elements("Affliction").FirstOrDefault(e=>(string)e.Attribute("identifier")==pair.Affliction.Identifier.ToString());
                if(element==null)continue;
                element.SetAttributeValue("qualityunboundbuffversion",1);element.SetAttributeValue("qupotency",s.Potency);element.SetAttributeValue("qudurationfactor",s.Duration);element.SetAttributeValue("quremainingduration",pair.Affliction.Duration);
            }
        }
        static void Load(CharacterHealth __instance,XElement element)
        {
            if(!QualityPlugin.Enabled)return;
            foreach(var pair in Entries(__instance))
            {
                var parent=pair.Limb<0?element:element.Elements("LimbHealth").FirstOrDefault(e=>(int?)e.Attribute("i")==pair.Limb);
                var row=parent?.Elements("Affliction").FirstOrDefault(e=>(string)e.Attribute("identifier")==pair.Affliction.Identifier.ToString());
                if((string)row?.Attribute("qualityunboundbuffversion")!="1")continue;
                bool Number(string name,out float number)=>float.TryParse((string)row.Attribute(name),NumberStyles.Float,CultureInfo.InvariantCulture,out number)&&float.IsFinite(number);
                if(Number("qupotency",out float p)&&Number("qudurationfactor",out float d)&&p>=1&&d>=1)
                {Mark(pair.Affliction,p,d);if(Number("quremainingduration",out float remaining))pair.Affliction.Duration=Math.Max(0,remaining);}
            }
        }
        internal static void Clear(){states=new ConditionalWeakTable<Affliction,State>();applying=null;}
    }
}
