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
            }
            catch(Exception error)
            {
                foreach(var method in patches)h.Unpatch(method,HarmonyPatchType.All,h.Id);
                DebugConsole.AddWarning("[Quality Unbound] NPC food quality adapter unavailable. "+error.Message);
                return;
            }
            // Calling LuaCsLogger here can start the plugin services again during reload.
            Diagnostics.Event("outposts","DLC chef food quality adapter loaded.");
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

    // The DLC is optional. Share the owner and reserve ledger using framework
    // types only, so unloading one plugin cannot invalidate the other plugin.
    internal static class OutpostStock
    {
        const string Slot = "Barotrauma.Unbound.OutpostStock.v1";
        const string HookId = "unbound.outpoststock.v1";
        static List<(string Id, Action<bool> Toggle, Func<int> Limit)> Participants =>
            (List<(string, Action<bool>, Func<int>)>)AppDomain.CurrentDomain.GetData(Slot);
        static ConditionalWeakTable<object, Dictionary<Identifier,(double Visible,double Carry)>> Reserves =>
            (ConditionalWeakTable<object, Dictionary<Identifier,(double Visible,double Carry)>>)AppDomain.CurrentDomain.GetData(Slot+".stock");
        static int Limit => Participants.Min(p => Math.Clamp(p.Limit(),1,10000));
        static readonly Harmony hooks = new Harmony(HookId);
        static Type itemType, rowType;
        static FieldInfo quantities, manager, outpost, generators, rows, missed;
        static PropertyInfo ratio, owned, rowId, resourceId, maxItems, choices, gradual;
        static MethodInfo count, getItems, tick, target, enter, capture, save;
        static ConstructorInfo load;
        static bool installed;

        internal static void Install(Harmony owner, Func<int> readLimit)
        {
            if (owner==null) return;
            var entries=Participants;
            if (entries!=null && entries.Any(e=>e.Id==owner.Id)) return;
            var dll=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetType("HomeAndHarbor.Resources.ItemResource")!=null);
            if (dll==null) return;
            try
            {
                var rg=dll.GetType("HomeAndHarbor.ResourceGenerator",true);
                var data=dll.GetType("HomeAndHarbor.PersistentOutpostData",true);
                itemType=dll.GetType("HomeAndHarbor.Resources.ItemResource",true);
                rowType=dll.GetType("HomeAndHarbor.ResourceGenerator+ProducedResource",true);
                quantities=AccessTools.Field(itemType,"itemAmountsByIdentifier");
                manager=AccessTools.Field(dll.GetType("HomeAndHarbor.Resource",true),"Manager");
                outpost=AccessTools.Field(manager.FieldType,"OutpostData");
                generators=AccessTools.Field(data,"ResourceGenerators");
                rows=AccessTools.Field(rg,"ProducedResourcesList");
                missed=AccessTools.Field(itemType,"ItemsThatDidntFitInContainers");
                ratio=AccessTools.Property(itemType,"ItemRatio");
                owned=AccessTools.Property(data,"IsPlayerOwned");
                rowId=AccessTools.Property(rowType,"Identifier");
                resourceId=AccessTools.Property(itemType,"Identifier");
                maxItems=AccessTools.Property(rowType,"MaxItemCount");
                choices=AccessTools.Property(rowType,"ItemResourceAddedItems");
                gradual=AccessTools.Property(itemType,"DepletesGradually");
                count=AccessTools.Method(rowType,"GetItemCount");
                getItems=AccessTools.Method(itemType,"GetOutpostItems");
                tick=AccessTools.Method(rg,"Tick");
                target=AccessTools.Method(itemType,"GetTargetItemAmount");
                enter=AccessTools.Method(itemType,"SetItemsToMatchResources");
                capture=AccessTools.Method(itemType,"SetResourceToMatchItems");
                save=AccessTools.Method(itemType,"Save");
                load=AccessTools.Constructor(itemType,new[]{dll.GetType("HomeAndHarbor.ResourcePrefab",true),manager.FieldType,typeof(XElement)});
                if (new MemberInfo[]{save,load,quantities,manager,outpost,generators,rows,missed,ratio,owned,rowId,
                    resourceId,maxItems,choices,gradual,count,getItems,tick,target,enter,capture}.Any(x=>x==null))
                    throw new MissingMemberException("Home & Harbor inventory API changed");
                if (entries==null)
                {
                    entries=new List<(string,Action<bool>,Func<int>)>();
                    AppDomain.CurrentDomain.SetData(Slot,entries);
                    AppDomain.CurrentDomain.SetData(Slot+".stock",new ConditionalWeakTable<object, Dictionary<Identifier,(double Visible,double Carry)>>());
                }
                if (entries.Count==0) Toggle(true);
                entries.Add((owner.Id,Toggle,readLimit));
            }
            catch(Exception error)
            {
                if (entries?.Count==0) Clear();
                DebugConsole.AddWarning("Unbound outpost protection unavailable. "+error.GetBaseException().Message);
            }
        }
        static void Toggle(bool enable)
        {
            if (enable==installed) return;
            if (!enable) { hooks.UnpatchSelf(); installed=false; return; }
            HarmonyMethod M(string name)=>new HarmonyMethod(typeof(OutpostStock),name);
            try
            {
                hooks.Patch(save,postfix:M(nameof(SaveCarry)));
                hooks.Patch(load,postfix:M(nameof(LoadCarry)));
                hooks.Patch(target,postfix:M(nameof(VisibleTarget)));
                hooks.Patch(enter,prefix:M(nameof(BeforeEntry)),finalizer:M(nameof(AfterEntry)));
                var restore=M(nameof(AfterCount));
                restore.priority=Priority.First;
                hooks.Patch(capture,prefix:M(nameof(BeforeCount)),postfix:restore,finalizer:M(nameof(CountFailed)));
                hooks.Patch(tick,transpiler:M(nameof(LimitProduction)));
                installed=true;
            }
            catch { hooks.UnpatchSelf(); throw; }
        }
        static void Clear()
        {
            AppDomain.CurrentDomain.SetData(Slot,null);
            AppDomain.CurrentDomain.SetData(Slot+".stock",null);
        }
        internal static void Release(Harmony owner)
        {
            var entries=Participants;
            if (owner==null || entries==null) return;
            int index=entries.FindIndex(e=>e.Id==owner.Id);
            if(index<0) return;
            if(index==0) entries[0].Toggle(false);
            entries.RemoveAt(index);
            if(entries.Count==0) Clear();
            else if(index==0) entries[0].Toggle(true);
        }

        static Dictionary<Identifier,float> Stock(object resource) =>
            (Dictionary<Identifier,float>)quantities.GetValue(resource);
        static bool Managed(object resource) =>
            GameMain.NetworkMember?.IsClient!=true && manager.GetValue(resource) is object context &&
            outpost.GetValue(context) is object station && (bool)owned.GetValue(station);
        static double Physical(float amount,float scale) => Math.Max(0d,(double)amount*scale);

        // Apply the limit after diminishing returns, before Tick's one-at-a-time
        // generation loop. Do not change preview values, wealth or cooking recipes.
        static IEnumerable<CodeInstruction> LimitProduction(IEnumerable<CodeInstruction> instructions)
        {
            var code=instructions.ToList();
            var scale=AccessTools.Method(rowType,"GetScaledAmount");
            int at=code.FindIndex(c=>c.Calls(scale));
            if(at<5 || at+2>=code.Count || code.FindLastIndex(c=>c.Calls(scale))!=at ||
               code[at+2].opcode!=System.Reflection.Emit.OpCodes.Mul ||
               !code[at-1].LoadsField(manager) || !code[at-2].IsLdloc() ||
               !(code[at-5].operand is System.Reflection.Emit.LocalBuilder row) || row.LocalType!=rowType)
                throw new InvalidOperationException("Unrecognized resource production calculation");
            code.InsertRange(at+3,new[]{
                new CodeInstruction(System.Reflection.Emit.OpCodes.Ldloc,row),
                new CodeInstruction(System.Reflection.Emit.OpCodes.Box,rowType),
                new CodeInstruction(code[at-2].opcode,code[at-2].operand),
                CodeInstruction.Call(typeof(OutpostStock),nameof(Batch))
            });
            return code;
        }
        static float Batch(float amount,object row,object resource)
        {
            if(!itemType.IsInstanceOfType(resource) || !Managed(resource)) return amount;
            return LimitBatch(amount,row,resource);
        }
        static float LimitBatch(float amount,object row,object resource)
        {
            if(float.IsNaN(amount)) return 0;
            if(amount<=0) return amount;
            float scale=(float)ratio.GetValue(resource);
            if(!float.IsFinite(scale) || scale<=0) return 0;
            double room=Limit-Stock(resource).Values.Sum(v=>Physical(v,scale));
            if(maxItems.GetValue(row) is float maximum)
            {
                float used=(float)count.Invoke(row,new[]{manager.GetValue(resource),(object)false});
                room=Math.Min(room,(double)maximum-used);
            }
            if(!(room>0)) return 0;
            // Also bound the number of iterations for custom resources with tiny ratios.
            return (float)Math.Min(amount,Math.Min(10000d,room/scale));
        }

        // Keep the full native stock in the save. Restrict the second (spawn)
        // pass only. The first pass must never delete items to meet our limit.
        sealed class Window
        {
            internal object Resource;
            internal double Remaining;
            internal readonly Dictionary<Identifier,double> Existing=new();
            internal readonly HashSet<Identifier> Limited=new();
            internal readonly List<(Dictionary<Identifier,float> Keys,double Remaining)> Caps=new();
            internal Window Previous;
        }
        [ThreadStatic] static Window current;
        static bool Matches(Dictionary<Identifier,float> keys,Identifier id) =>
            keys.ContainsKey(id) || (ItemPrefab.Prefabs.TryGet(id,out var p) && p.Tags.Any(keys.ContainsKey));

        static Dictionary<Identifier,double> InRoom(object resource,Submarine sub)
        {
            var result=new Dictionary<Identifier,double>();
            var stock=Stock(resource);
            var live=(IEnumerable<Item>)getItems.Invoke(resource,new object[]{sub});
            bool partial=(bool)gradual.GetValue(resource);
            foreach(var item in live.Union((List<Item>)missed.GetValue(resource)))
            {
                var id=item.Prefab.Identifier;
                if(!stock.ContainsKey(id)) continue;
                double units=partial && item.MaxCondition>0 ? Math.Clamp(item.Condition/item.MaxCondition,0,1) : 1;
                result[id]=result.GetValueOrDefault(id)+units;
            }
            return result;
        }

        static void BeforeEntry(object __instance,Submarine __0,object __1,out Window __state)
        {
            __state=Managed(__instance) ? BeginVisit(__instance,__0,generators.GetValue(__1) as IEnumerable) : null;
        }
        static Window BeginVisit(object resource,Submarine sub,IEnumerable sources)
        {
            var id=(Identifier)resourceId.GetValue(resource);
            // These pools can remain in old saves after the workstation is removed.
            bool supply=id=="rawfish" || id=="goods_mining" || id=="goods_essentials_raw"
                || id=="goods_essentials" || id=="workstation_goods";
            var window=new Window{Resource=resource,Remaining=Limit,Previous=current};
            if(sources!=null)
            foreach(object source in sources)
            foreach(object row in (IEnumerable)rows.GetValue(source))
            {
                var keys=(Dictionary<Identifier,float>)choices.GetValue(row);
                if(keys==null || keys.Count==0) continue;
                // Stock can be mirrored in another supply pool. The same item
                // must respect its workstation limit through either pool.
                if((Identifier)rowId.GetValue(row)==id) supply=true;
                if(maxItems.GetValue(row) is float cap) window.Caps.Add((keys,cap));
            }
            if(!supply) return null;
            foreach(var pair in InRoom(resource,sub))
            {
                window.Existing[pair.Key]=pair.Value;
                window.Remaining-=Math.Ceiling(pair.Value);
                Spend(window,pair.Key,pair.Value);
            }
            return current=window;
        }
        static void Spend(Window window,Identifier id,double amount)
        {
            for(int i=0;i<window.Caps.Count;i++)
            {
                var cap=window.Caps[i];
                if(Matches(cap.Keys,id)) window.Caps[i]=(cap.Keys,cap.Remaining-amount);
            }
        }
        static void VisibleTarget(object __instance,Identifier __0,bool __2,bool __3,ref float __result)
        {
            var w=current;
            if(w==null || w.Resource!=__instance || !__2) return;
            if(__3)
            {
                // A float at int.MaxValue rounds up and overflows the native conversion.
                __result=Math.Min(__result,2147483520f);
                return;
            }
            double present=w.Existing.GetValueOrDefault(__0);
            double room=w.Remaining;
            foreach(var cap in w.Caps)
                if(Matches(cap.Keys,__0)) room=Math.Min(room,cap.Remaining);
            double wanted=Math.Max(0,__result-present);
            double add=Math.Min(wanted,Math.Max(0,Math.Floor(room)));
            if(wanted>add)
            {
                w.Limited.Add(__0);
                __result=(float)(present+add);
            }
            w.Remaining-=Math.Ceiling(add);
            Spend(w,__0,add);
        }
        static Exception AfterEntry(object __instance,Submarine __0,Window __state,Exception __exception)
        {
            if(__state==null) return __exception;
            current=__state.Previous;
            if(__exception!=null) return __exception;
            var ledger=Reserves;
            if(__state.Limited.Count==0 && !ledger.TryGetValue(__instance,out _)) return null;
            var entries=ledger.GetOrCreateValue(__instance);
            var live=InRoom(__instance,__0);
            double scale=(float)ratio.GetValue(__instance);
            foreach(var id in __state.Limited.Concat(entries.Keys).Distinct().ToArray())
            {
                double carry=entries.GetValueOrDefault(id).Carry;
                if(!__state.Limited.Contains(id) && carry==0) entries.Remove(id);
                else entries[id]=(live.GetValueOrDefault(id)/scale,carry);
            }
            return null;
        }

        // Vanilla compares the visible amount before and after a visit. Apply
        // that delta once to the total. Never serialize a second copy of stock.
        static void BeforeCount(object __instance,out Dictionary<Identifier,float> __state)
        {
            __state=null;
            if(!Reserves.TryGetValue(__instance,out var entries)) return;
            var stock=Stock(__instance);
            __state=new Dictionary<Identifier,float>();
            foreach(var pair in entries)
            {
                if(double.IsNaN(pair.Value.Visible) || !stock.TryGetValue(pair.Key,out float full)) continue;
                __state[pair.Key]=full;
                stock[pair.Key]=(float)Math.Min(full,pair.Value.Visible);
            }
        }
        static void AfterCount(object __instance,Dictionary<Identifier,float> __state)
        {
            if(__state==null) return;
            var stock=Stock(__instance);
            var entries=Reserves.GetOrCreateValue(__instance);
            foreach(var pair in __state)
            {
                var entry=entries[pair.Key];
                float now=stock.GetValueOrDefault(pair.Key);
                float before=(float)Math.Min(pair.Value,entry.Visible);
                double delta=entry.Carry+((double)now-before);
                float total=(float)Math.Clamp(pair.Value+delta,0d,float.MaxValue);
                stock[pair.Key]=total;
                entries[pair.Key]=(now,total==0 || total==float.MaxValue ? 0 : delta-((double)total-pair.Value));
            }
        }
        static Exception CountFailed(object __instance,Dictionary<Identifier,float> __state,Exception __exception)
        {
            if(__exception!=null && __state!=null)
                foreach(var pair in __state) Stock(__instance)[pair.Key]=pair.Value;
            return __exception;
        }

        // At 24 million units the game's single-precision count can skip an
        // entire withdrawal. Store only the rounding error on that native row.
        const string Remainder="unboundStockRemainder";
        static void SaveCarry(object __instance,XElement __result)
        {
            if(__result==null || !Reserves.TryGetValue(__instance,out var entries)) return;
            foreach(var element in __result.Elements("AccumulatedItem"))
            {
                var id=((string)element.Attribute("identifier")??"").ToIdentifier();
                if(entries.TryGetValue(id,out var entry) && entry.Carry!=0)
                    element.SetAttributeValue(Remainder,entry.Carry);
            }
        }
        static void LoadCarry(object __instance,XElement __2)
        {
            if(__2==null || GameMain.NetworkMember?.IsClient==true) return;
            foreach(var element in __2.Elements("AccumulatedItem"))
            {
                if(!double.TryParse((string)element.Attribute(Remainder),NumberStyles.Float,
                    CultureInfo.InvariantCulture,out double carry) || !double.IsFinite(carry) || carry==0) continue;
                var id=((string)element.Attribute("identifier")??"").ToIdentifier();
                if(!Stock(__instance).TryGetValue(id,out float amount) || !float.IsFinite(amount) ||
                    amount<=0 || amount==float.MaxValue || Math.Abs(carry)>(MathF.BitIncrement(amount)-amount)*0.5d) continue;
                Reserves.GetOrCreateValue(__instance)[id]=(double.NaN,carry);
            }
        }
    }
}
