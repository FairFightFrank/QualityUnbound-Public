using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    // A scaled payload is still the same logical native effect. Its interval,
    // lifetime, one-shot latch and nonstackable identity are not quality stats.
    internal static class StatusEffectCopies
    {
        sealed class Identity { internal StatusEffect Root; internal bool Supplement; }
        static ConditionalWeakTable<StatusEffect,Identity> identities=new ConditionalWeakTable<StatusEffect,Identity>();
        static readonly FieldInfo Timers=AccessTools.Field(typeof(StatusEffect),"intervalTimers");
        static readonly FieldInfo Disabled=AccessTools.Field(typeof(StatusEffect),"<Disabled>k__BackingField");
        static readonly FieldInfo Lifetime=AccessTools.Field(typeof(StatusEffect),"lifeTimer");
        static readonly FieldInfo Parent=AccessTools.Field(typeof(DurationListElement),nameof(DurationListElement.Parent));
        static readonly MethodInfo Clone=AccessTools.Method(typeof(object),"MemberwiseClone");
        internal static void Install(Harmony h)
        {
            foreach(var target in new[]{typeof(ISerializableEntity),typeof(IReadOnlyList<ISerializableEntity>)})
            {
                var args=new[]{typeof(ActionType),typeof(float),typeof(Entity),target,typeof(Vector2?)};
                h.Patch(AccessTools.Method(typeof(StatusEffect),nameof(StatusEffect.Apply),args),prefix:new HarmonyMethod(typeof(StatusEffectCopies),nameof(BeforeDispatch)){priority=Priority.First},transpiler:new HarmonyMethod(typeof(StatusEffectCopies),nameof(DurationIdentity)));
                var delayed=typeof(StatusEffect).Assembly.GetType("Barotrauma.DelayedEffect");
                if(delayed!=null)h.Patch(AccessTools.Method(delayed,nameof(StatusEffect.Apply),args),prefix:new HarmonyMethod(typeof(StatusEffectCopies),nameof(BeforeDispatch)){priority=Priority.First},transpiler:new HarmonyMethod(typeof(StatusEffectCopies),nameof(DelayIdentity)));
            }
            h.Patch(AccessTools.Method(typeof(StatusEffect),nameof(StatusEffect.ShouldWaitForInterval)),prefix:new HarmonyMethod(typeof(StatusEffectCopies),nameof(BeforeInterval)),postfix:new HarmonyMethod(typeof(StatusEffectCopies),nameof(AfterInterval)));
            h.Patch(AccessTools.Method(typeof(StatusEffect),nameof(StatusEffect.Apply),new[]{typeof(float),typeof(Entity),typeof(IReadOnlyList<ISerializableEntity>),typeof(Vector2?)}),prefix:new HarmonyMethod(typeof(StatusEffectCopies),nameof(BeforePayload)),finalizer:new HarmonyMethod(typeof(StatusEffectCopies),nameof(AfterPayload)));
        }
        internal static void Register(StatusEffect source,StatusEffect copy)
        {
            var id=IdentityOf(source);
            identities.Add(copy,new Identity{Root=id.Root,Supplement=id.Supplement});
            // Keep null until native code initializes it: null also controls
            // randomized initial delays, not just dictionary allocation.
            Timers.SetValue(copy,Timers.GetValue(id.Root));
        }
        static Identity IdentityOf(StatusEffect effect)=>identities.TryGetValue(effect,out var id)?id:new Identity{Root=effect};
        internal static void Supplement(StatusEffect effect){if(identities.TryGetValue(effect,out var id))id.Supplement=true;}
        internal static bool Same(StatusEffect a,StatusEffect b)
        {
            if(ReferenceEquals(a,b))return true;
            identities.TryGetValue(a,out var x);identities.TryGetValue(b,out var y);
            return ReferenceEquals(x?.Root??a,y?.Root??b)&&(x?.Supplement??false)==(y?.Supplement??false);
        }
        static void BeforeDispatch(StatusEffect __instance)
        {if(identities.TryGetValue(__instance,out var id))Disabled.SetValue(__instance,Disabled.GetValue(id.Root));}
        static void BeforeInterval(StatusEffect __instance)
        {if(identities.TryGetValue(__instance,out var id))Timers.SetValue(__instance,Timers.GetValue(id.Root));}
        static void AfterInterval(StatusEffect __instance)
        {if(identities.TryGetValue(__instance,out var id))Timers.SetValue(id.Root,Timers.GetValue(__instance));}
        static void BeforePayload(StatusEffect __instance,out StatusEffect __state)
        {
            __state=null;
            if(!identities.TryGetValue(__instance,out var id))return;
            __state=id.Root;Disabled.SetValue(__instance,Disabled.GetValue(id.Root));Lifetime.SetValue(__instance,Lifetime.GetValue(id.Root));Timers.SetValue(__instance,Timers.GetValue(id.Root));
        }
        static Exception AfterPayload(StatusEffect __instance,StatusEffect __state,Exception __exception)
        {
            if(__state!=null){Disabled.SetValue(__state,Disabled.GetValue(__instance));Lifetime.SetValue(__state,Lifetime.GetValue(__instance));Timers.SetValue(__state,Timers.GetValue(__instance));}
            return __exception;
        }
        static IEnumerable<CodeInstruction> DurationIdentity(IEnumerable<CodeInstruction> instructions,MethodBase __originalMethod)
        {
            var find=AccessTools.Method(typeof(List<DurationListElement>),nameof(List<DurationListElement>.Find));
            bool single=__originalMethod.GetParameters()[3].ParameterType==typeof(ISerializableEntity);
            foreach(var code in instructions)
            {
                if(code.Calls(find))
                {
                    // Leave native eligibility/condition/interval checks and its
                    // target predicate in place; broaden only parent identity.
                    var load=new CodeInstruction(OpCodes.Ldarg_0);load.MoveLabelsFrom(code);load.MoveBlocksFrom(code);yield return load;
                    yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(StatusEffectCopies),single?nameof(FindSingle):nameof(FindMany)));
                }
                else yield return code;
            }
        }
        static DurationListElement FindSingle(List<DurationListElement> list,Predicate<DurationListElement> predicate,StatusEffect current)=>Find(list,predicate,current,current.ResetDurationWhenReapplied);
        static IEnumerable<CodeInstruction> DelayIdentity(IEnumerable<CodeInstruction> instructions)
        {
            var parent=AccessTools.Field(typeof(StatusEffect).Assembly.GetType("Barotrauma.DelayedListElement"),"Parent");
            var codes=instructions.ToList();
            for(int i=0;i<codes.Count;i++)
            {
                yield return codes[i];
                if(codes[i].LoadsField(parent)&&i+1<codes.Count&&codes[i+1].IsLdarg(0))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(StatusEffectCopies),nameof(DelayParent)));
                }
            }
        }
        static StatusEffect DelayParent(StatusEffect candidate,StatusEffect current)=>Same(candidate,current)?current:candidate;
        static DurationListElement FindMany(List<DurationListElement> list,Predicate<DurationListElement> predicate,StatusEffect current)=>Find(list,predicate,current,true);
        static DurationListElement Find(List<DurationListElement> list,Predicate<DurationListElement> predicate,StatusEffect current,bool refresh)
        {
            foreach(var entry in list)
            {
                if(predicate(entry))return entry;
                if(!Same(entry.Parent,current))continue;
                // A view for the native predicate, without running constructor
                // hooks or mutating an active entry before its targets match.
                var view=(DurationListElement)Clone.Invoke(entry,null);Parent.SetValue(view,current);
                if(!predicate(view))continue;
                if(refresh){Reparent(entry,current);MedicalEffects.RebindSupplement(entry,current);}
                return entry;
            }
            return null;
        }
        internal static void Reparent(DurationListElement entry,StatusEffect effect)=>Parent.SetValue(entry,effect);
        internal static void Clear()=>identities=new ConditionalWeakTable<StatusEffect,Identity>();
    }
}
