using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;

namespace QualityUnbound
{
    // Per-dose persistence only: never change affliction definitions, caps,
    // resistance, positive progression, damage ticks or treatment reductions.
    internal static class PoisonEffects
    {
        internal sealed class State { internal float Duration; }
        sealed class Application { internal AfflictionPrefab Prefab; internal Affliction Existing,Applied; internal float Duration; }
        static ConditionalWeakTable<Affliction,State> states=new ConditionalWeakTable<Affliction,State>();
        [ThreadStatic] static Application applying;
        static readonly FieldInfo Afflictions=AccessTools.Field(typeof(CharacterHealth),"afflictions");
        internal static bool Payload(StatusEffect effect,Affliction a)=>!a.Prefab.IsBuff&&a.Strength>0&&
            !(effect.Type==ActionType.OnImpact&&a.Prefab.AfflictionType==AfflictionPrefab.StunType);
        internal static State Get(Affliction a)=>QualityPlugin.Enabled&&a!=null&&!a.Prefab.IsBuff&&a.Strength>0&&states.TryGetValue(a,out var s)?s:null;
        internal static void Mark(Affliction a,float duration)
        {
            if(a==null||a.Prefab.IsBuff||a.Strength<=0||!float.IsFinite(duration)||duration<1)return;
            states.Remove(a);states.Add(a,new State{Duration=duration});
        }
        internal static void Forget(Affliction a){if(a!=null)states.Remove(a);}
        internal static float Decay(float native,Affliction a)
        {var s=Get(a);return native<0&&s!=null?Rules.Finite(native/(double)s.Duration):native;}
        internal static void Install(Harmony h)
        {
            void Post(MethodBase method,string name)=>h.Patch(method,postfix:new HarmonyMethod(typeof(PoisonEffects),name));
            Post(AccessTools.Method(typeof(Affliction),nameof(Affliction.CreateMultiplied)),nameof(Multiplied));
            Post(AccessTools.Method(typeof(Affliction),nameof(Affliction.CopyProperties)),nameof(Copied));
            Post(AccessTools.Constructor(typeof(AttackResult),new[]{typeof(List<Affliction>),typeof(Limb),typeof(List<DamageModifier>),typeof(float)}),nameof(AttackCopied));
            Post(AccessTools.Method(typeof(AfflictionPrefab),nameof(AfflictionPrefab.Instantiate)),nameof(Instantiated));
            Post(AccessTools.PropertySetter(typeof(Affliction),nameof(Affliction.Strength)),nameof(StrengthChanged));
            Post(AccessTools.Method(typeof(Affliction),nameof(Affliction.SetStrength)),nameof(DirectStrengthChanged));
            Post(AccessTools.Method(typeof(Affliction),nameof(Affliction.Update)),nameof(DirectStrengthChanged));
            var add=typeof(CharacterHealth).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance).Single(m=>m.Name=="AddLimbAffliction"&&m.GetParameters().Length==5);
            h.Patch(add,prefix:new HarmonyMethod(typeof(PoisonEffects),nameof(BeforeAdd)),finalizer:new HarmonyMethod(typeof(PoisonEffects),nameof(AfterAdd)));
            Post(AccessTools.Method(typeof(CharacterHealth),nameof(CharacterHealth.Save)),nameof(Save));
            Post(AccessTools.Method(typeof(CharacterHealth),nameof(CharacterHealth.Load)),nameof(Load));
        }
        static void Copied(Affliction __instance,Affliction source)
        {var s=Get(source);if(s!=null)Mark(__instance,s.Duration);}
        static void Multiplied(Affliction __instance,Affliction __result)
        {var s=Get(__instance);if(s!=null)Mark(__result,s.Duration);}
        static void AttackCopied(ref AttackResult __instance,List<Affliction> afflictions)
        {
            if(__instance.Afflictions==null)return;
            for(int i=0;i<Math.Min(afflictions.Count,__instance.Afflictions.Count);i++)
            {var s=Get(afflictions[i]);if(s!=null)Mark(__instance.Afflictions[i],s.Duration);}
        }
        static void BeforeAdd(CharacterHealth __instance,object limbHealth,Affliction newAffliction,out Application __state)
        {
            __state=applying;applying=null;
            if(!QualityPlugin.Enabled||newAffliction.Prefab.IsBuff||newAffliction.Strength<=0)return;
            Affliction existing=null;
            foreach(DictionaryEntry e in (IDictionary)Afflictions.GetValue(__instance))
                if(((Affliction)e.Key).Prefab==newAffliction.Prefab&&ReferenceEquals(e.Value,limbHealth)){existing=(Affliction)e.Key;break;}
            var incoming=Get(newAffliction);var prior=Get(existing);
            if(incoming==null&&prior==null)return;
            applying=new Application{Prefab=newAffliction.Prefab,Existing=existing,Duration=Math.Max(incoming?.Duration??1,prior?.Duration??1)};
        }
        static void Instantiated(AfflictionPrefab __instance,Affliction __result)
        {if(applying?.Prefab==__instance&&applying.Existing==null)applying.Applied=__result;}
        static void StrengthChanged(Affliction __instance)
        {
            if(__instance.Strength<=0)Forget(__instance);
            if(applying!=null&&ReferenceEquals(applying.Existing,__instance))applying.Applied=__instance;
        }
        static void DirectStrengthChanged(Affliction __instance){if(__instance.Strength<=0)Forget(__instance);}
        static Exception AfterAdd(Exception __exception,Application __state)
        {
            try
            {
                // Only an actual native assignment/creation commits metadata.
                // Immunity/target-species early returns never reach these paths.
                var a=applying?.Applied;
                if(__exception==null&&a!=null&&a.Strength>0)
                {
                    Mark(a,applying.Duration);
                    if(a.Prefab.Duration>0)a.Duration=Rules.Finite((double)a.Prefab.Duration*applying.Duration);
                }
            }
            finally{applying=__state;}
            return __exception;
        }
        static XElement Row(XElement health,int limb,Affliction a)
        {
            var parent=limb<0?health:health.Elements("LimbHealth").FirstOrDefault(e=>(int?)e.Attribute("i")==limb);
            return parent?.Elements("Affliction").FirstOrDefault(e=>(string)e.Attribute("identifier")==a.Identifier.ToString());
        }
        static void Save(CharacterHealth __instance,XElement healthElement)
        {
            foreach(var entry in BuffEffects.Entries(__instance))
            {
                var s=Get(entry.Affliction);if(s==null)continue;var row=Row(healthElement,entry.Limb,entry.Affliction);if(row==null)continue;
                row.SetAttributeValue("qualityunboundpoisonversion",1);row.SetAttributeValue("qupoisondurationfactor",s.Duration);row.SetAttributeValue("qupoisonremainingduration",entry.Affliction.Duration);
            }
        }
        static void Load(CharacterHealth __instance,XElement element)
        {
            if(!QualityPlugin.Enabled)return;
            foreach(var entry in BuffEffects.Entries(__instance))
            {
                var row=Row(element,entry.Limb,entry.Affliction);
                if((string)row?.Attribute("qualityunboundpoisonversion")!="1"||entry.Affliction.Prefab.IsBuff)continue;
                bool Number(string name,out float n)=>float.TryParse((string)row.Attribute(name),NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&float.IsFinite(n);
                if(Number("qupoisondurationfactor",out float d)&&d>=1)
                {
                    entry.Affliction.Strength=Math.Min(entry.Affliction.Strength,entry.Affliction.Prefab.MaxStrength);Mark(entry.Affliction,d);
                    if(Number("qupoisonremainingduration",out float remaining))entry.Affliction.Duration=Math.Max(0,remaining);
                }
            }
        }
        internal static void Clear(){states=new ConditionalWeakTable<Affliction,State>();applying=null;}
    }
}
