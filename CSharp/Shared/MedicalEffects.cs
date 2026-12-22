using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    internal static class MedicalEffects
    {
        sealed class DoseCache
        {
            internal readonly Dictionary<int,StatusEffect> ByGrade=new Dictionary<int,StatusEffect>();
            internal float Potency,Duration,Equipment;
            internal void Configure(float potency,float duration,float equipment)
            {
                if(Potency==potency&&Duration==duration&&Equipment==equipment)return;
                ByGrade.Clear();Potency=potency;Duration=duration;Equipment=equipment;
            }
        }
        sealed class EffectCache { internal readonly ConditionalWeakTable<Item,DoseCache> Items=new ConditionalWeakTable<Item,DoseCache>(); }
        internal sealed class Dose { internal float Potency, DurationFactor; internal StatusEffect Benefits; }
        static ConditionalWeakTable<StatusEffect,EffectCache> cache=new ConditionalWeakTable<StatusEffect,EffectCache>();
        static ConditionalWeakTable<StatusEffect,Dose> prepared=new ConditionalWeakTable<StatusEffect,Dose>();
        static ConditionalWeakTable<DurationListElement,DurationListElement> supplements=new ConditionalWeakTable<DurationListElement,DurationListElement>();
        static readonly MethodInfo Clone=AccessTools.Method(typeof(object),"MemberwiseClone");
        static readonly FieldInfo Reductions=AccessTools.Field(typeof(StatusEffect),nameof(StatusEffect.ReduceAffliction));
        static readonly FieldInfo Afflictions=AccessTools.Field(typeof(StatusEffect),"<Afflictions>k__BackingField");
        static readonly FieldInfo Duration=AccessTools.Field(typeof(StatusEffect),nameof(StatusEffect.Duration));
        internal static void Install(Harmony h)
        {
            StatusEffectCopies.Install(h);
            h.Patch(AccessTools.Method(typeof(StatusEffect),nameof(StatusEffect.Apply),new[]{typeof(ActionType),typeof(float),typeof(Entity),typeof(ISerializableEntity),typeof(Vector2?)}),prefix:new HarmonyMethod(typeof(MedicalEffects),nameof(ApplySingle)));
            h.Patch(AccessTools.Method(typeof(StatusEffect),nameof(StatusEffect.Apply),new[]{typeof(ActionType),typeof(float),typeof(Entity),typeof(IReadOnlyList<ISerializableEntity>),typeof(Vector2?)}),prefix:new HarmonyMethod(typeof(MedicalEffects),nameof(ApplyMany)));
            var delayed=typeof(StatusEffect).Assembly.GetType("Barotrauma.DelayedEffect");
            if(delayed!=null)
            {
                h.Patch(AccessTools.Method(delayed,"Apply",new[]{typeof(ActionType),typeof(float),typeof(Entity),typeof(ISerializableEntity),typeof(Vector2?)}),prefix:new HarmonyMethod(typeof(MedicalEffects),nameof(ApplySingle)));
                h.Patch(AccessTools.Method(delayed,"Apply",new[]{typeof(ActionType),typeof(float),typeof(Entity),typeof(IReadOnlyList<ISerializableEntity>),typeof(Vector2?)}),prefix:new HarmonyMethod(typeof(MedicalEffects),nameof(ApplyMany)));
            }
            h.Patch(AccessTools.Constructor(typeof(DurationListElement),new[]{typeof(StatusEffect),typeof(Entity),typeof(IEnumerable<ISerializableEntity>),typeof(float),typeof(Character)}),postfix:new HarmonyMethod(typeof(MedicalEffects),nameof(DurationCreated)));
            h.Patch(AccessTools.Method(typeof(DurationListElement),"Reset"),postfix:new HarmonyMethod(typeof(MedicalEffects),nameof(DurationReset)));
            BuffEffects.Install(h);
            PoisonEffects.Install(h);
        }
        static bool ApplySingle(StatusEffect __instance,ActionType type,float deltaTime,Entity entity,ISerializableEntity target,Vector2? worldPosition)
        {
            var dose=GetDose(__instance,entity);
            if(dose==null)return true;
            dose.Apply(type,deltaTime,entity,target,worldPosition);return false;
        }
        static bool ApplyMany(StatusEffect __instance,ActionType type,float deltaTime,Entity entity,IReadOnlyList<ISerializableEntity> targets,Vector2? worldPosition)
        {
            var dose=GetDose(__instance,entity);
            if(dose==null)return true;
            dose.Apply(type,deltaTime,entity,targets,worldPosition);return false;
        }
        static StatusEffect GetDose(StatusEffect original,Entity entity)
        {
            if(!QualityPlugin.Enabled||!(entity is Item item)||!GradeStore.Rule(item).Eligible||prepared.TryGetValue(original,out _))return null;
            if(original.GetType()!=typeof(StatusEffect)&&original.GetType().FullName!="Barotrauma.DelayedEffect")return null;
            int q=GradeStore.Effective(item);if(q==0)return null;
            var rule=GradeStore.Rule(item);bool medical=rule.Medical,poison=rule.Poison;
            if(!(medical&&(poison?original.Afflictions.Any(a=>PoisonEffects.Payload(original,a)):original.ReduceAffliction.Any(r=>r.ReduceAmount>0)||original.Afflictions.Any(a=>a.Prefab.IsBuff)))&&!EquipmentEffects.HasProperties(original))return null;
            var entry=cache.GetOrCreateValue(original).Items.GetOrCreateValue(item);
            var settings=QualityPlugin.Config;
            entry.Configure(rule.Food?settings.FoodPotencyPerQuality:settings.MedicalPotencyPerQuality,rule.Food?settings.FoodDurationPerQuality:settings.MedicalDurationPerQuality,settings.EquipmentPerQuality);
            var doses=entry.ByGrade;
            if(!doses.TryGetValue(q,out var dose))
            {
                dose=medical?Prepare(original,Potency(rule,q),Persistence(rule,q),poison,rule.Food):Prepare(original,1f,1f);
                EquipmentEffects.ScaleProperties(dose,q);
                // Bound cached versions. Active duration entries retain their own clones.
                if(doses.Count>=8)doses.Clear();
                doses[q]=dose;
            }
            // Native SetUser runs before Apply. Copy the current applier on every use.
            dose.SetUser((Character)AccessTools.Field(typeof(StatusEffect),"user").GetValue(original));
            dose.AttackMultiplier=original.AttackMultiplier;
            if(prepared.TryGetValue(dose,out var state)&&state.Benefits!=null)
            {state.Benefits.SetUser((Character)AccessTools.Field(typeof(StatusEffect),"user").GetValue(original));state.Benefits.AttackMultiplier=original.AttackMultiplier;}
            return dose;
        }
        internal static StatusEffect Prepare(StatusEffect original,int q)
        {
            float potency=Rules.Factor(QualityPlugin.Config.MedicalPotencyPerQuality,q);
            float duration=Rules.Factor(QualityPlugin.Config.MedicalDurationPerQuality,q);
            return Prepare(original,potency,duration);
        }
        internal static StatusEffect Prepare(StatusEffect original,float potency,float duration)
            =>Prepare(original,potency,duration,false);
        // Shared by application and the read-only tooltip preview. Never prepare
        // a live dose merely to draw a tooltip (that would register dose state).
        internal static bool ScaledPayload(StatusEffect effect,Affliction affliction,bool poison)
            =>poison?PoisonEffects.Payload(effect,affliction):affliction.Prefab.IsBuff;
        internal static float Potency(ItemRule rule,int q)=>Rules.Factor(rule.Food?QualityPlugin.Config.FoodPotencyPerQuality:QualityPlugin.Config.MedicalPotencyPerQuality,q);
        internal static float Persistence(ItemRule rule,int q)=>Rules.Factor(rule.Food?QualityPlugin.Config.FoodDurationPerQuality:QualityPlugin.Config.MedicalDurationPerQuality,q);
        internal static float PayloadAmount(float amount,float factor)=>Rules.Finite((double)amount*factor);
        internal static float PayloadDuration(StatusEffect effect,bool scaled,float factor)
            =>effect.Duration>0&&scaled?PayloadAmount(effect.Duration,factor):effect.Duration;
        internal static StatusEffect Prepare(StatusEffect original,float potency,float duration,bool poison,bool food=false)
        {
            var clone=Copy(original);
            bool Selected(Affliction a)=>ScaledPayload(original,a,poison);
            var reductions=original.ReduceAffliction.Select(r=>(r.AfflictionIdentifier,!poison&&r.ReduceAmount>0?PayloadAmount(r.ReduceAmount,potency):r.ReduceAmount)).ToList();
            Reductions.SetValue(clone,reductions);
            var afflictions=original.Afflictions.Select(a=>a.CreateMultiplied(Selected(a)?potency:1f,a)).ToList();
            foreach(var affliction in afflictions.Where(Selected))
                if(poison)PoisonEffects.Mark(affliction,duration);else BuffEffects.Mark(affliction,potency,duration);
            Afflictions.SetValue(clone,afflictions);
            bool onlyBeneficial=original.Afflictions.All(Selected)&&(poison?original.ReduceAffliction.Count==0:original.ReduceAffliction.All(r=>r.ReduceAmount>=0))&&original.PropertyEffects.IsEmpty;
            bool hasBenefits=afflictions.Any(Selected)||!poison&&reductions.Any(r=>r.Item2>0);
            var dose=new Dose{Potency=potency,DurationFactor=duration};
            if(onlyBeneficial&&hasBenefits&&original.Duration>0&&!food)
                Duration.SetValue(clone,PayloadDuration(original,true,duration));
            else if(hasBenefits&&original.Duration>0&&!food)
            {
                // The native Apply runs its one-shot actions once. Only its
                // duration payload is split into independent timelines.
                var benefits=Copy(clone);
                StatusEffectCopies.Supplement(benefits);
                Reductions.SetValue(benefits,reductions.Where(r=>!poison&&r.Item2>0).ToList());
                Afflictions.SetValue(benefits,afflictions.Where(Selected).ToList());
                AccessTools.Field(typeof(StatusEffect),nameof(StatusEffect.PropertyEffects)).SetValue(benefits,System.Collections.Immutable.ImmutableArray<(Identifier,object)>.Empty);
                AccessTools.Field(typeof(StatusEffect),"animationsToTrigger").SetValue(benefits,null);
                Duration.SetValue(benefits,PayloadDuration(original,true,duration));
                Reductions.SetValue(clone,reductions.Where(r=>poison||r.Item2<=0).ToList());
                Afflictions.SetValue(clone,afflictions.Where(a=>!Selected(a)).ToList());
                dose.Benefits=benefits;
                prepared.Add(benefits,new Dose{Potency=potency,DurationFactor=duration});
            }
            prepared.Add(clone,dose);
            return clone;
        }
        internal static StatusEffect Copy(StatusEffect original)
        {
            var clone=(StatusEffect)Clone.Invoke(original,null);
            var currentTargets=AccessTools.Field(typeof(StatusEffect),"currentTargets");
            if(currentTargets!=null)currentTargets.SetValue(clone,Activator.CreateInstance(currentTargets.FieldType));
            StatusEffectCopies.Register(original,clone);
            return clone;
        }
        static void DurationCreated(DurationListElement __instance,StatusEffect parentEffect,Entity parentEntity,IEnumerable<ISerializableEntity> targets,Character user)
        {
            if(!QualityPlugin.Enabled)return;
            RebindSupplement(__instance,parentEffect,user);
        }
        internal static void RebindSupplement(DurationListElement main,StatusEffect current)
            =>RebindSupplement(main,current,(Character)AccessTools.Field(typeof(StatusEffect),"user").GetValue(current));
        static void RebindSupplement(DurationListElement main,StatusEffect current,Character user)
        {
            supplements.TryGetValue(main,out var old);supplements.Remove(main);
            var benefits=Prepared(current)?.Benefits;
            if(benefits==null){if(old!=null)StatusEffect.DurationList.Remove(old);return;}
            benefits.SetUser(user);
            // A longer beneficial tail can survive its main timeline. Reuse it
            // on reapplication rather than accidentally stacking a second tail.
            var extra=!current.Stackable?StatusEffect.DurationList.Find(d=>StatusEffectCopies.Same(d.Parent,benefits)&&d.Targets.SequenceEqual(main.Targets)):null;
            if(extra==null){extra=new DurationListElement(benefits,main.Entity,main.Targets,benefits.Duration,user);StatusEffect.DurationList.Add(extra);}
            else{StatusEffectCopies.Reparent(extra,benefits);extra.Reset(Math.Max(extra.Timer,benefits.Duration),user);}
            if(old!=null&&!ReferenceEquals(old,extra))StatusEffect.DurationList.Remove(old);
            supplements.Add(main,extra);
        }
        static void DurationReset(DurationListElement __instance,Character newUser)
        {
            if(supplements.TryGetValue(__instance,out var extra))extra.Reset(Math.Max(extra.Timer,extra.Parent.Duration),newUser);
        }
        internal static Dose Prepared(StatusEffect effect)=>prepared.TryGetValue(effect,out var dose)?dose:null;
        internal static void Clear(){cache=new ConditionalWeakTable<StatusEffect,EffectCache>();prepared=new ConditionalWeakTable<StatusEffect,Dose>();supplements=new ConditionalWeakTable<DurationListElement,DurationListElement>();StatusEffectCopies.Clear();BuffEffects.Clear();PoisonEffects.Clear();}
    }
}
