using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class LootGeneration
    {
        sealed class Roll { }
        internal sealed class Batch { internal bool Eligible; internal int? Bonus; internal Batch Previous; }
        static ConditionalWeakTable<Item,Roll> rolled=new ConditionalWeakTable<Item,Roll>();
        static readonly Random random=new Random();
        [ThreadStatic] static Batch batch;
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(AutoItemPlacer),"CreateItems"),prefix:new HarmonyMethod(typeof(LootGeneration),nameof(Begin)),finalizer:new HarmonyMethod(typeof(LootGeneration),nameof(End)),ilmanipulator:null);
        }
        static void Begin(KeyValuePair<ItemContainer,PreferredContainer> validContainer,out Batch __state)
        {
            __state=batch;
            var sub=validContainer.Key.Item.Submarine;
            string type=sub?.Info?.Type.ToString()??"";
            bool hostile=type=="Wreck"||type=="Ruin"||(type=="AIControlled"&&sub.TeamID==CharacterTeamType.Team2);
            batch=new Batch{Eligible=hostile,Previous=batch};
        }
        static Exception End(Exception __exception,Batch __state){batch=__state;return __exception;}
        internal static int GradeNewItem(Item item,int native)
        {
            if(!QualityPlugin.Enabled||!QualityPlugin.Authority||!QualityPlugin.Config.EnableRareLoot||batch?.Eligible!=true||!GradeStore.Rule(item).Eligible||rolled.TryGetValue(item,out _))return native;
            // One chain for this native generated group, before it enters a slot.
            if(!batch.Bonus.HasValue)batch.Bonus=Rules.RollLoot(0,random.NextDouble);
            rolled.Add(item,new Roll());
            return Rules.AddGrade(native,batch.Bonus.Value);
        }
        internal static void Save(Item item,XElement xml){if(rolled.TryGetValue(item,out _))xml.SetAttributeValue("qualityunboundloot",1);}
        internal static void Load(Item item,XElement xml){if((string)xml.Attribute("qualityunboundloot")=="1")rolled.GetOrCreateValue(item);}
        internal static void Clear(){rolled=new ConditionalWeakTable<Item,Roll>();batch=null;}
    }
}
