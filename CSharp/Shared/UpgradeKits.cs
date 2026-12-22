using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    internal static class UpgradeKits
    {
        internal const string Identifier="qualityunbound_upgradekit";
        internal const float Reach=250;
#if CLIENT
        sealed class Notice { internal double Next; }
        static ConditionalWeakTable<Character,Notice> notices=new();
#endif
        internal enum Result { Success,Unavailable,HoldKit,Aim,NoTarget,Unsupported,OutOfReach,NoImprovement,Spent }
        internal static bool IsKit(Item item)=>item?.Prefab?.Identifier==Identifier.ToIdentifier();
        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Holdable),nameof(Holdable.Use)),prefix:new HarmonyMethod(typeof(UpgradeKits),nameof(Use)));
            harmony.Patch(AccessTools.Method(typeof(Holdable),nameof(Holdable.SecondaryUse)),prefix:new HarmonyMethod(typeof(UpgradeKits),nameof(Aim)));
        }
        static void Aim(Holdable __instance)
        {
            // Native Item.SecondaryUse also honors DeleteOnUse. Clear the old
            // flag on saved kits, while retaining the native aiming behavior.
            if(IsKit(__instance.Item))__instance.DeleteOnUse=false;
        }
        static bool Use(Holdable __instance,Character character,ref bool __result)
        {
            if(!IsKit(__instance.Item))return true;
            __instance.DeleteOnUse=false;
            __result=false;
            // Native Item.Use performs the input and component checks. Native
            // server input supplies FocusedItem; no client grade is trusted.
            if(!QualityPlugin.Enabled||!QualityPlugin.Authority)return false;
            var target=character?.FocusedItem;
            var result=Apply(__instance.Item,character,target);
            __result=result==Result.Success;
            Show(character,target,result);
            return false;
        }
        internal static bool Supported(Item target)
        {
            if(target==null||target.Removed||target.IsDisabled||target.ParentInventory!=null||IsKit(target))return false;
            var rule=GradeStore.Rule(target);if(!rule.Eligible||rule.Medical||rule.Ammunition||rule.Prosthetic)return false;
            // A dropped handheld item is not installed machinery. Mounted
            // modded devices using Holdable remain eligible once attached.
            var pickable=target.GetComponent<Pickable>();
            if(pickable!=null&&!(pickable is Holdable holdable&&holdable.Attached))return false;
            return target.Components.Any(c=>c is Engine||c is Pump||c is ReactorBase||c is PowerContainer||c is Fabricator||c is Deconstructor||
                c is OxygenGenerator||c is Sonar||c is Turret||c is RelayComponent relay&&relay.MaxPower>0||c is LightComponent light&&light.Range>0||c is Repairable||
                c is Door&&(rule.Additions.Contains("Condition")||rule.Native.ContainsKey("Condition"))||
                c is Powered power&&!(c is PowerTransfer)&&power.PowerConsumption>0);
        }
        internal static bool Nearby(Character user,Item target)
        {
            var rect=target.WorldRect;
            var nearest=new Vector2(Math.Clamp(user.WorldPosition.X,rect.Left,rect.Right),Math.Clamp(user.WorldPosition.Y,rect.Y-rect.Height,rect.Y));
            return Vector2.DistanceSquared(nearest,user.WorldPosition)<=Reach*Reach&&user.CanInteractWith(target,checkLinked:false);
        }
        internal static Result Apply(Item kit,Character user,Item target)
        {
            if(!QualityPlugin.Enabled||!QualityPlugin.Authority||Entity.Spawner==null)return Result.Unavailable;
            if(!IsKit(kit)||kit.Removed||kit.IsDisabled||kit.Condition<=0)return Result.Spent;
            if(!GradeStore.Rule(kit).Eligible)return Result.Unavailable;
            if(user?.Inventory==null||user.Removed||user.IsDead||user.IsUnconscious||!user.CanInteract||
                !(ReferenceEquals(user.Inventory.GetItemInLimbSlot(InvSlotType.RightHand),kit)&&ReferenceEquals(user.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand),kit)))return Result.HoldKit;
            if(!user.IsKeyDown(InputType.Aim))return Result.Aim;
            if(target==null)return Result.NoTarget;
            if(!Supported(target))return Result.Unsupported;
            if(!Nearby(user,target))return Result.OutOfReach;
            int q=GradeStore.Effective(kit);
            // Preserve a higher stored grade even when capped mode hides it.
            if(q<=GradeStore.Stored(target))return Result.NoImprovement;
            target.Quality=q; // Native hooks preserve condition/charge fractions.
            if(GradeStore.Stored(target)!=q)return Result.Unavailable;
            kit.Condition=0; // Latch before queuing removal, including held input.
            Entity.Spawner.AddItemToRemoveQueue(kit);
            Diagnostics.Event("upgrade-kit","target="+target.Prefab.Identifier+"; grade="+q);
            return Result.Success;
        }
        static void Show(Character user,Item target,Result result)
        {
#if CLIENT
            if(user==null||user!=Character.Controlled)return;
            var notice=notices.GetOrCreateValue(user);if(result!=Result.Success&&Timing.TotalTime<notice.Next)return;notice.Next=Timing.TotalTime+2;
            string fallback=result switch
            {
                Result.Success=>"[item] upgraded to Q[quality].",
                Result.HoldKit=>"Equip one upgrade kit in both hands. Unequip it first if needed.",
                Result.Aim=>"Aim at the machine, then press Use.",
                Result.NoTarget=>"Aim at a nearby machine, then press Use.",
                Result.Unsupported=>"This item is not supported installed machinery.",
                Result.OutOfReach=>"Move closer to the machine.",
                Result.NoImprovement=>"The kit must have higher quality than the machine.",
                Result.Spent=>"This upgrade kit has already been used.",
                _=>"Quality upgrades are currently unavailable."
            };
            string text=TextManager.Get("qualityunbound.upgrade."+result.ToString().ToLowerInvariant()).Fallback(fallback).Value
                .Replace("[item]",target?.Name??"").Replace("[quality]",target==null?"":GradeStore.Stored(target).ToString());
            user.AddMessage(text,result==Result.Success?Color.LightGreen:Color.Orange,false,"qualityunbound.upgrade".ToIdentifier());
#endif
        }
        internal static void Clear()
        {
#if CLIENT
            notices=new();
#endif
        }
    }
}
