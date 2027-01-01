using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class AmmoEffects
    {
        internal sealed class Shot
        {
            internal int Q;
            internal float Factor, BlastFactor=1, ExplosionDamage, ExplosionRadius;
            internal ushort Source;
        }
        sealed class BeamCache
        {
            internal float Factor;
            internal readonly Dictionary<StatusEffect,StatusEffect> Effects=new Dictionary<StatusEffect,StatusEffect>();
        }
        static ConditionalWeakTable<Attack,Shot> shots=new ConditionalWeakTable<Attack,Shot>();
        static ConditionalWeakTable<Item,Shot> launched=new ConditionalWeakTable<Item,Shot>();
        static ConditionalWeakTable<Item,Shot> pending=new ConditionalWeakTable<Item,Shot>();
        static ConditionalWeakTable<TurretAmmo,BeamCache> beams=new ConditionalWeakTable<TurretAmmo,BeamCache>();
        [ThreadStatic] static Shot spawning;
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(Projectile),nameof(Projectile.Use),new[]{typeof(Character),typeof(float)}),prefix:new HarmonyMethod(typeof(AmmoEffects),nameof(BeforeUse)));
            h.Patch(AccessTools.PropertyGetter(typeof(Attack),nameof(Attack.DamageMultiplier)),postfix:new HarmonyMethod(typeof(AmmoEffects),nameof(Damage)));
            h.Patch(AccessTools.Method(typeof(Explosion),nameof(Explosion.Explode)),transpiler:new HarmonyMethod(typeof(AmmoEffects),nameof(ExplosionCode)));
            h.Patch(AccessTools.Method(typeof(TurretAmmo),nameof(TurretAmmo.GetHitStatusEffects)),postfix:new HarmonyMethod(typeof(AmmoEffects),nameof(BeamEffects)));
            h.Patch(AccessTools.PropertyGetter(typeof(TurretAmmo),nameof(TurretAmmo.StructureFixAmountMultiplier)),postfix:new HarmonyMethod(typeof(AmmoEffects),nameof(BeamStructure)));
            h.Patch(AccessTools.Method(typeof(StatusEffect),"SpawnItem"),prefix:new HarmonyMethod(typeof(AmmoEffects),nameof(BeforeSpawn)),finalizer:new HarmonyMethod(typeof(AmmoEffects),nameof(AfterSpawn)));
            h.Patch(AccessTools.Method(typeof(EntitySpawner),nameof(EntitySpawner.AddItemToSpawnQueue),new[]{typeof(ItemPrefab),typeof(Microsoft.Xna.Framework.Vector2),typeof(float?),typeof(int?),typeof(Action<Item>)}),prefix:new HarmonyMethod(typeof(AmmoEffects),nameof(QueueSpawn)));
        }
        static void BeforeUse(Projectile __instance)
        {
            if(!QualityPlugin.Enabled||!QualityPlugin.Authority||__instance.IsActive)return;
            Item projectile=__instance.Item;
            if(pending.TryGetValue(projectile,out var inherited))
            {
                pending.Remove(projectile);Attach(__instance.Attack,projectile,inherited);return;
            }
            Item feed=projectile.Container??projectile.PreviousParentInventory?.Owner as Item;
            Snapshot(__instance.Attack,projectile,feed);
        }
        internal static Shot Snapshot(Attack attack,Item projectile,Item immediateFeed)
        {
            var shot=PreviewShot(projectile,immediateFeed);
            Attach(attack,projectile,shot);
            return shot;
        }
        // The preview reads the same launch rules without attaching a shot or
        // changing a projectile, attack, or its ammunition container.
        internal static Shot PreviewShot(Item projectile,Item immediateFeed)
        {
            Item source=projectile;
            var projectileRule=GradeStore.Rule(projectile);
            // Syringes use the medical path. An ammunition damage multiplier
            // could otherwise amplify overdose or other injection side effects.
            int q=projectileRule.Eligible&&!projectileRule.Medical?GradeStore.Effective(projectile):0;
            var feedRule=GradeStore.Rule(immediateFeed);
            if(!projectileRule.Medical&&feedRule.Eligible&&feedRule.Ammunition&&!feedRule.Medical&&GradeStore.Effective(immediateFeed)>q){source=immediateFeed;q=GradeStore.Effective(source);}
            var rule=GradeStore.Rule(source);
            float k=DamageCoefficient(rule);
            var shot=new Shot{Q=q,Factor=Rules.Factor(k,q),Source=source?.ID??0};
            // An existing ExplosionDamage coefficient replaces the added blast
            // bonus. Capture it now, before the ammunition leaves its feed.
            if(projectileRule.Native.TryGetValue("ExplosionDamage",out float explosive)||rule.Native.TryGetValue("ExplosionDamage",out explosive))
                shot.ExplosionDamage=Rules.Contribution(explosive,q);
            else shot.BlastFactor=shot.Factor;
            if(QualityPlugin.Config.EnableExplosionRadiusScaling)shot.ExplosionRadius=projectile?.GetQualityModifier(Quality.StatType.ExplosionRadius)??0;
            return shot;
        }
        internal static float DamageCoefficient(ItemRule rule)=>rule.Native.TryGetValue("FirepowerMultiplier",out float native)?native:QualityPlugin.Config.NewStatPerQuality;
        static void Attach(Attack attack,Item projectile,Shot shot)
        {
            if(attack!=null){shots.Remove(attack);shots.Add(attack,shot);}
            if(projectile!=null){launched.Remove(projectile);launched.Add(projectile,shot);}
        }
        static void Damage(Attack __instance,ref float __result)
        {
            if(QualityPlugin.Enabled&&shots.TryGetValue(__instance,out var shot))__result=Rules.Finite((double)__result*shot.Factor);
        }
        internal static float BlastFactor(Entity source)=>QualityPlugin.Enabled&&source is Item item&&launched.TryGetValue(item,out var shot)?shot.BlastFactor:1f;
        internal static float ExplosionModifier(Item item,Quality.StatType stat)
        {
            // Vanilla asks here for both the explosive and its launcher. A frozen
            // projectile or an inherited fragment must obey the same server rule.
            if(stat==Quality.StatType.ExplosionRadius&&QualityPlugin.Enabled&&!QualityPlugin.Config.EnableExplosionRadiusScaling)return 0;
            if(QualityPlugin.Enabled&&launched.TryGetValue(item,out var shot))
            {
                if(stat==Quality.StatType.ExplosionDamage)return shot.ExplosionDamage;
                if(stat==Quality.StatType.ExplosionRadius)return shot.ExplosionRadius;
            }
            return item.GetQualityModifier(stat);
        }
        static float ComposeBlastFactor(float current,Entity source)=>Rules.Finite((double)current*BlastFactor(source));
        // Compose at the first damage assignment, preserving the value already
        // on the stack. Other mods (Freeholder Warden III) can transform the
        // native 1f before this setter. Do not assume the literal is adjacent,
        // or scale later read/modify/write assignments a second time.
        static IEnumerable<CodeInstruction> ExplosionCode(IEnumerable<CodeInstruction> instructions)
        {
            var code=instructions.Select(c=>new CodeInstruction(c)).ToList();
            var setter=AccessTools.PropertySetter(typeof(Attack),nameof(Attack.DamageMultiplier));
            var getter=AccessTools.Method(typeof(Item),nameof(Item.GetQualityModifier));
            int reset=code.FindIndex(c=>c.Calls(setter));
            int firstModifier=code.FindIndex(c=>c.Calls(getter));
            int modifiers=code.Count(c=>c.Calls(getter));
            if(reset<0||reset>=firstModifier||modifiers!=4)
                throw new InvalidOperationException("Unsupported native explosion quality layout: initialization="+reset+", "+modifiers+" modifiers.");
            for(int i=0;i<code.Count;i++)
            {
                var c=code[i];
                if(i==reset)
                {
                    var load=new CodeInstruction(OpCodes.Ldarg_2);load.MoveLabelsFrom(c);load.MoveBlocksFrom(c);
                    yield return load;
                    yield return CodeInstruction.Call(typeof(AmmoEffects),nameof(ComposeBlastFactor));
                }
                if(c.Calls(getter)){c.opcode=OpCodes.Call;c.operand=AccessTools.Method(typeof(AmmoEffects),nameof(ExplosionModifier));}
                yield return c;
            }
        }
        static float BeamFactor(TurretAmmo ammo)
        {
            var rule=GradeStore.Rule(ammo.Item);
            return QualityPlugin.Enabled&&QualityPlugin.Authority&&rule.Eligible&&!rule.Medical?Rules.Factor(DamageCoefficient(rule),GradeStore.Effective(ammo.Item)):1f;
        }
        static void BeamEffects(TurretAmmo __instance,ref IEnumerable<StatusEffect> __result)
        {
            float factor=BeamFactor(__instance);if(factor==1)return;
            var cache=beams.GetOrCreateValue(__instance);
            if(cache.Factor!=factor){cache.Factor=factor;cache.Effects.Clear();}
            // Materialize now so a later quality change cannot alter this hit.
            __result=__result.Select(effect=>
            {
                if(!cache.Effects.TryGetValue(effect,out var copy))
                {copy=MedicalEffects.Copy(effect);cache.Effects.Add(effect,copy);}
                copy.AttackMultiplier=Rules.Finite((double)effect.AttackMultiplier*factor);
                return copy;
            }).ToArray();
        }
        static void BeamStructure(TurretAmmo __instance,ref float __result)=>__result=Rules.Finite((double)__result*BeamFactor(__instance));
        static void BeforeSpawn(StatusEffect.ItemSpawnInfo chosenItemSpawnInfo,Entity entity,out Shot __state)
        {
            __state=spawning;spawning=null;
            if(!QualityPlugin.Enabled||!QualityPlugin.Authority||!(entity is Item item))return;
            // Inventory refills remain ordinary inventory items. Only launched
            // continuations/fragments inherit a shot's frozen quality.
            if(chosenItemSpawnInfo.SpawnPosition!=StatusEffect.ItemSpawnInfo.SpawnPositionType.This&&chosenItemSpawnInfo.SpawnPosition!=StatusEffect.ItemSpawnInfo.SpawnPositionType.Target)return;
            if(launched.TryGetValue(item,out var shot)&&!GradeStore.Rule(item).Medical)spawning=shot;
        }
        static void AfterSpawn(Shot __state)=>spawning=__state;
        static void QueueSpawn(ref Action<Item> onSpawned)
        {
            var shot=spawning;if(shot==null)return;
            var original=onSpawned;
            onSpawned=item=>{Inherit(item,shot);original?.Invoke(item);};
        }
        internal static void Inherit(Item child,Shot parent)
        {
            var rule=GradeStore.Rule(child);
            if(!rule.Eligible||rule.Medical||!(rule.Components.Contains("Projectile")||rule.Components.Contains("PropelledProjectile")))return;
            var shot=new Shot{Q=parent.Q,Factor=rule.Native.TryGetValue("FirepowerMultiplier",out float firepower)?Rules.Factor(firepower,parent.Q):parent.Factor,Source=parent.Source,
                ExplosionRadius=QualityPlugin.Config.EnableExplosionRadiusScaling&&rule.Native.TryGetValue("ExplosionRadius",out float radius)?Rules.Contribution(radius,parent.Q):0};
            if(rule.Native.TryGetValue("ExplosionDamage",out float k))shot.ExplosionDamage=Rules.Contribution(k,parent.Q);
            else shot.BlastFactor=shot.Factor;
            pending.Remove(child);pending.Add(child,shot);
        }
        internal static void Clear()
        {
            shots=new ConditionalWeakTable<Attack,Shot>();launched=new ConditionalWeakTable<Item,Shot>();
            pending=new ConditionalWeakTable<Item,Shot>();beams=new ConditionalWeakTable<TurretAmmo,BeamCache>();spawning=null;
        }
    }
}
