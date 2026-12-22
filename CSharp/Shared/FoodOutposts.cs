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
    // The DLC stores off-screen food as counts, not Item instances. Keep a
    // parallel grade inventory in physical units, shared by overlapping resources.
    internal static class FoodOutposts
    {
        internal sealed class Stock
        {
            internal readonly SortedDictionary<int,double> Lots=new SortedDictionary<int,double>();
            internal void Add(int q,double amount){if(amount>0&&double.IsFinite(amount))Lots[Math.Max(q,0)]=Lots.GetValueOrDefault(Math.Max(q,0))+amount;}
            internal void Fit(double amount)
            {
                amount=Math.Max(0,amount);double delta=Lots.Values.Sum()-amount;
                if(delta<0){Add(0,-delta);return;}
                foreach(int q in Lots.Keys.ToArray())
                {double used=Math.Min(delta,Lots[q]);Lots[q]-=used;delta-=used;if(Lots[q]<.00001)Lots.Remove(q);if(delta<=.00001)break;}
            }
            internal Dictionary<int,int> Whole()
            {
                var counts=new Dictionary<int,int>();double sum=0;long previous=0;
                foreach(var lot in Lots){sum+=lot.Value;long next=(long)Math.Min(int.MaxValue,Math.Floor(sum+.00001));counts[lot.Key]=(int)(next-previous);previous=next;}
                return counts;
            }
        }
        sealed class Inventory { internal readonly Dictionary<Identifier,Stock> Food=new Dictionary<Identifier,Stock>(); }
        static ConditionalWeakTable<object,Inventory> inventories=new ConditionalWeakTable<object,Inventory>();
        static Type resourceType;
        static FieldInfo amounts;
        static MethodInfo getItems,validItem;
        static bool installed;
        [ThreadStatic] static int? cookingGrade;
        static bool Enabled=>QualityPlugin.Enabled&&QualityPlugin.Authority&&installed;
        static object Manager(object resource)=>AccessTools.Field(resourceType,"Manager").GetValue(resource);
        static double Ratio(object resource)=>Convert.ToDouble(AccessTools.Property(resourceType,"ItemRatio").GetValue(resource));
        static Dictionary<Identifier,float> Amounts(object resource)=>(Dictionary<Identifier,float>)amounts.GetValue(resource);
        static Inventory InventoryFor(object resource)=>inventories.GetOrCreateValue(Manager(resource));
        static bool Food(Identifier id)=>ItemPrefab.Prefabs.TryGet(id,out var prefab)&&GradeStore.Rule(prefab).Eligible&&GradeStore.Rule(prefab).Food;
        static Stock Get(object resource,Identifier id,double total)
        {
            var inventory=InventoryFor(resource);
            if(!inventory.Food.TryGetValue(id,out var stock))inventory.Food[id]=stock=new Stock();
            stock.Fit(total);return stock;
        }
        internal static void Install(Harmony h)
        {
            if(h==null||installed)return;
            var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetType("HomeAndHarbor.Resources.ItemResource")!=null);
            if(assembly==null)return;
            resourceType=assembly.GetType("HomeAndHarbor.Resources.ItemResource");
            var generator=assembly.GetType("HomeAndHarbor.ResourceGenerator");
            var patches=new List<MethodBase>();
            try
            {
                amounts=AccessTools.Field(resourceType,"itemAmountsByIdentifier");getItems=AccessTools.Method(resourceType,"GetOutpostItems");validItem=AccessTools.Method(resourceType,"IsValidResourceItem");
                var tick=AccessTools.Method(generator,"Tick");var update=AccessTools.Method(resourceType,"UpdateItemAmount",new[]{typeof(Identifier),typeof(float)});
                var save=AccessTools.Method(resourceType,"Save");var capture=AccessTools.Method(resourceType,"SetResourceToMatchItems");var materialize=AccessTools.Method(resourceType,"SetItemsToMatchResources");
                var ctor=resourceType.GetConstructors(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Single(c=>c.GetParameters().Length==3&&c.GetParameters()[2].ParameterType==typeof(XElement));
                if(amounts==null||getItems==null||validItem==null||new[]{tick,update,save,capture,materialize}.Any(m=>m==null)||AccessTools.Field(resourceType,"Manager")==null||AccessTools.Property(resourceType,"ItemRatio")==null)throw new MissingMethodException("DLC food resource API changed");
                void Patch(MethodBase target,string prefix=null,string postfix=null,string finalizer=null)
                {patches.Add(target);HarmonyMethod M(string n)=>n==null?null:new HarmonyMethod(typeof(FoodOutposts),n);h.Patch(target,prefix:M(prefix),postfix:M(postfix),finalizer:M(finalizer));}
                Patch(tick,nameof(BeforeCook),finalizer:nameof(AfterCook));
                Patch(update,nameof(BeforeAmount),nameof(AfterAmount));
                Patch(save,postfix:nameof(Save));Patch(ctor,postfix:nameof(Load));
                Patch(capture,postfix:nameof(Capture));Patch(materialize,postfix:nameof(Materialized));
                installed=true;
                LuaCsLogger.Log("[Quality Unbound] DLC chef food quality adapter loaded.");
            }
            catch(Exception error)
            {
                foreach(var method in patches)h.Unpatch(method,HarmonyPatchType.All,h.Id);
                LuaCsLogger.Log("[Quality Unbound] NPC food quality adapter unavailable: "+error.Message);
            }
        }
        static void BeforeCook(object __instance,out int? __state)
        {
            __state=cookingGrade;cookingGrade=null;
            var type=__instance.GetType();
            if(!Enabled||!QualityPlugin.Config.EnableExtendedCrafting||!(bool)AccessTools.Property(type,"IsWorkstation").GetValue(__instance))return;
            if((Identifier)AccessTools.Property(type,"SkillIdentifier").GetValue(__instance)!=FoodEffects.Farming)return;
            cookingGrade=FoodEffects.ChefQuality((float)AccessTools.Property(type,"AssignedSkillLevel").GetValue(__instance));
        }
        static Exception AfterCook(Exception __exception,int? __state){cookingGrade=__state;return __exception;}
        static void BeforeAmount(object __instance,Identifier prefabIdentifier,out double __state)
        {
            __state=-1;if(!Enabled||!Food(prefabIdentifier))return;
            __state=Amounts(__instance).GetValueOrDefault(prefabIdentifier)*Ratio(__instance);
            Get(__instance,prefabIdentifier,__state);
        }
        static void AfterAmount(object __instance,Identifier prefabIdentifier,double __state)
        {
            if(__state<0)return;double after=Amounts(__instance).GetValueOrDefault(prefabIdentifier)*Ratio(__instance);
            var stock=InventoryFor(__instance).Food[prefabIdentifier];
            if(after>__state)stock.Add(cookingGrade??0,after-__state);else stock.Fit(after);
        }
        static void Save(object __instance,XElement __result)
        {
            if(!Enabled)return;
            foreach(var pair in Amounts(__instance).Where(p=>Food(p.Key)))
            {
                if(!InventoryFor(__instance).Food.TryGetValue(pair.Key,out var stock))continue;
                stock.Fit(pair.Value*Ratio(__instance));
                foreach(var lot in stock.Lots.Where(l=>l.Key>0))__result.Add(new XElement("QualityUnboundFood",new XAttribute("version",1),new XAttribute("identifier",pair.Key),new XAttribute("quality",lot.Key),new XAttribute("count",lot.Value.ToString("R",CultureInfo.InvariantCulture))));
            }
        }
        static void Load(object __instance,XElement element)
        {
            if(!Enabled||element==null)return;
            foreach(var group in element.Elements("QualityUnboundFood").Where(e=>(string)e.Attribute("version")=="1").GroupBy(e=>(string)e.Attribute("identifier")))
            {
                Identifier id=(group.Key??"").ToIdentifier();if(!Food(id)||!Amounts(__instance).ContainsKey(id))continue;
                var stock=new Stock();
                foreach(var e in group)
                    if(int.TryParse((string)e.Attribute("quality"),out int q)&&q>0&&double.TryParse((string)e.Attribute("count"),NumberStyles.Float,CultureInfo.InvariantCulture,out double n)&&n>0&&double.IsFinite(n))stock.Add(q,n);
                stock.Fit(Amounts(__instance)[id]*Ratio(__instance));InventoryFor(__instance).Food[id]=stock;
            }
        }
        static Item[] Items(object resource,Submarine outpost)=>((IEnumerable<Item>)getItems.Invoke(resource,new object[]{outpost})).Where(i=>!i.Removed&&(bool)validItem.Invoke(resource,new object[]{i})&&GradeStore.Rule(i).Food).ToArray();
        static void Capture(object __instance,Submarine outpost)
        {
            if(!Enabled)return;var items=Items(__instance,outpost);var inventory=InventoryFor(__instance);
            foreach(var pair in Amounts(__instance).Where(p=>Food(p.Key)))
            {
                var stock=new Stock();foreach(var item in items.Where(i=>i.Prefab.Identifier==pair.Key))stock.Add(GradeStore.Stored(item),1);
                stock.Fit(pair.Value*Ratio(__instance));inventory.Food[pair.Key]=stock;
            }
        }
        static void Materialized(object __instance,Submarine outpost)
        {
            if(!Enabled)return;var inventory=InventoryFor(__instance);var items=Items(__instance,outpost);
            foreach(var group in items.GroupBy(i=>i.Prefab.Identifier).Where(g=>Amounts(__instance).ContainsKey(g.Key)))
            {
                if(!inventory.Food.TryGetValue(group.Key,out var stock))continue;
                stock.Fit(Amounts(__instance).GetValueOrDefault(group.Key)*Ratio(__instance));var counts=stock.Whole();
                var pending=new List<Item>();
                foreach(var item in group){int grade=GradeStore.Stored(item);if(counts.GetValueOrDefault(grade)>0)counts[grade]--;else pending.Add(item);}
                foreach(var item in pending)
                {
                    int grade=counts.Where(p=>p.Value>0).Select(p=>p.Key).FirstOrDefault();if(counts.GetValueOrDefault(grade)<=0)continue;
                    counts[grade]--;float fraction=item.ConditionPercentage/100f;GradeStore.Store(item,grade);
                    var quality=item.GetComponent<Barotrauma.Items.Components.Quality>();
                    if(quality!=null)quality.QualityLevel=Rules.Project(GradeStore.Effective(item));
                    item.RecalculateConditionValues();item.Condition=item.MaxCondition*fraction;
                }
            }
        }
        internal static void Clear(){inventories=new ConditionalWeakTable<object,Inventory>();installed=false;cookingGrade=null;}
    }
}
