using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class EquipmentEffects
    {
        sealed class Owner { internal Item Item; }
        static ConditionalWeakTable<DamageModifier,Owner> armor=new ConditionalWeakTable<DamageModifier,Owner>();
        [ThreadStatic] static int baseReadDepth;
        [ThreadStatic] static HashSet<object> powerCalls;
        internal const float LightRangeLimit=4096;
        static readonly FieldInfo AdjustedCapacity=AccessTools.Field(typeof(PowerContainer),"adjustedCapacity");
        static readonly FieldInfo FabricatingRecipe=AccessTools.Field(typeof(Fabricator),"fabricatedItem"),FabricatingUser=AccessTools.Field(typeof(Fabricator),"user"),CraftDuration=AccessTools.Field(typeof(Fabricator),"requiredTime"),CraftRemaining=AccessTools.Field(typeof(Fabricator),"timeUntilReady");
        static readonly MethodInfo RequiredCraftTime=AccessTools.Method(typeof(Fabricator),"GetRequiredTime");
        internal static bool Enabled=>QualityPlugin.Enabled&&baseReadDepth==0;
        static float Factor(Item item)=>Enabled&&GradeStore.Rule(item).Eligible?Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(item)):1;
        static readonly HashSet<string> Properties=new HashSet<string>(new[]{"pressureprotection","speedmultiplier","decreasedoxygenconsumption"},StringComparer.OrdinalIgnoreCase);
        internal static void Install(Harmony h)
        {
            void Post(Type type,string method,string handler,bool property=false)
            {
                var target=property?AccessTools.PropertyGetter(type,method):AccessTools.Method(type,method);
                if(target==null)throw new MissingMethodException(type.Name+"."+method);
                h.Patch(target,postfix:new HarmonyMethod(typeof(EquipmentEffects),handler));
            }
            foreach(var p in new[]{(typeof(Engine),"MaxForce"),(typeof(Pump),"MaxFlow"),(typeof(Fabricator),"FabricationSpeed"),(typeof(Deconstructor),"DeconstructionSpeed"),(typeof(Sonar),"Range"),(typeof(OxygenGenerator),"GeneratedAmount"),(typeof(PowerContainer),"MaxOutPut")})Post(p.Item1,p.Item2,nameof(More),true);
            Post(typeof(LightComponent),nameof(LightComponent.Range),nameof(LightRange),true);
            Post(typeof(PowerContainer),"GetCapacity",nameof(Capacity));
            // These consumers may already have inlined their tiny getters before
            // LuaCs starts us. Rebuild the call sites through non-inlined bridges
            // so simulation, charge limits, and native UI use the same live value.
            foreach(var method in new[]{AccessTools.Method(typeof(PowerContainer),"Update"),AccessTools.Method(typeof(PowerContainer),"MinMaxPowerOut"),AccessTools.PropertySetter(typeof(PowerContainer),"Capacity")})
                h.Patch(method,transpiler:new HarmonyMethod(typeof(EquipmentEffects),nameof(BatteryReads)));
            h.Patch(AccessTools.Method(typeof(Fabricator),"GetRequiredTime"),transpiler:new HarmonyMethod(typeof(EquipmentEffects),nameof(FabricatorReads)));
            Post(typeof(ReactorBase),"GetMaxOutput",nameof(More));Post(typeof(ReactorBase),"GetFuelConsumption",nameof(Less));
            Post(typeof(Repairable),"DeteriorationSpeed",nameof(Less),true);
            var powerMethods=typeof(Powered).Assembly.GetTypes().Where(t=>typeof(Powered).IsAssignableFrom(t)).Select(t=>t.GetMethod("GetCurrentPowerConsumption",BindingFlags.Instance|BindingFlags.Public|BindingFlags.DeclaredOnly)).Where(m=>m!=null);
            foreach(var method in powerMethods)h.Patch(method,prefix:new HarmonyMethod(typeof(EquipmentEffects),nameof(BeforePower)),postfix:new HarmonyMethod(typeof(EquipmentEffects),nameof(Power)),finalizer:new HarmonyMethod(typeof(EquipmentEffects),nameof(PowerFinally)),ilmanipulator:null);
            h.Patch(AccessTools.Constructor(typeof(Wearable),new[]{typeof(Item),typeof(ContentXElement)}),postfix:new HarmonyMethod(typeof(EquipmentEffects),nameof(WearableCreated)));
            Post(typeof(DamageModifier),"DamageMultiplier",nameof(Armor),true);
            h.Patch(AccessTools.PropertyGetter(typeof(WifiComponent),nameof(WifiComponent.Range)),postfix:new HarmonyMethod(typeof(FreeholderCompatibility),nameof(FreeholderCompatibility.Range)));
            h.Patch(AccessTools.PropertyGetter(typeof(RemoteController),nameof(RemoteController.Range)),postfix:new HarmonyMethod(typeof(FreeholderCompatibility),nameof(FreeholderCompatibility.Range)));
            Post(typeof(Character),"OnWearablesChanged",nameof(WearablesChanged));
            h.Patch(AccessTools.PropertySetter(typeof(Item),nameof(Item.Quality)),prefix:new HarmonyMethod(typeof(EquipmentEffects),nameof(GradeChanging)),postfix:new HarmonyMethod(typeof(EquipmentEffects),nameof(GradeChanged)));
            h.Patch(AccessTools.Method(typeof(Item),nameof(Item.Save)),prefix:new HarmonyMethod(typeof(EquipmentEffects),nameof(BeginSave)),finalizer:new HarmonyMethod(typeof(EquipmentEffects),nameof(EndSave)),ilmanipulator:null);
            h.Patch(AccessTools.Method(typeof(Upgrade),nameof(Upgrade.ApplyUpgrade)),transpiler:new HarmonyMethod(typeof(EquipmentEffects),nameof(VendorReads)));
#if CLIENT
            LampEffects.Install(h);
#endif
        }
        static void More(ItemComponent __instance,ref float __result){if(__result>0)__result=Rules.Finite((double)__result*Factor(__instance.Item));}
        static void LightRange(LightComponent __instance,ref float __result)
        {if(__result>0)__result=Math.Min(LightRangeLimit,Rules.Finite((double)__result*Factor(__instance.Item)));}
        internal static float BaseLightRange(LightComponent light)
        {
            // Query the native base without our quality multiplier. Dividing a
            // capped value by its multiplier would invent a smaller base range.
            baseReadDepth++;try{return light.Range;}finally{baseReadDepth--;}
        }
        // ApplyUpgrade captures the first value it reads as the permanent
        // pre-upgrade baseline. Only suppress QU during that read. Setters
        // (notably battery capacity and lamp range) need live quality again.
        internal static object VendorValue(SerializableProperty property,object target)
        {
            baseReadDepth++;
            try{return property.GetValue(target);}
            finally{baseReadDepth--;}
        }
        static IEnumerable<CodeInstruction> VendorReads(IEnumerable<CodeInstruction> instructions)
        {
            var read=AccessTools.Method(typeof(SerializableProperty),nameof(SerializableProperty.GetValue),new[]{typeof(object)});
            var unscaled=AccessTools.Method(typeof(EquipmentEffects),nameof(VendorValue));
            foreach(var instruction in instructions)
            {
                if(instruction.Calls(read)){instruction.opcode=OpCodes.Call;instruction.operand=unscaled;}
                yield return instruction;
            }
        }
        static void Less(ItemComponent __instance,ref float __result){if(__result>0)__result=Rules.Finite(__result/(double)Factor(__instance.Item));}
        static void Capacity(PowerContainer __instance,ref float __result)
        {if(Enabled&&GradeStore.Rule(__instance.Item).Eligible)__result=Rules.Finite((double)__result*Rules.Factor(QualityPlugin.Config.NewStatPerQuality,GradeStore.Effective(__instance.Item)));}
        [MethodImpl(MethodImplOptions.NoInlining)]
        static float CurrentBatteryCapacity(PowerContainer battery)=>battery.GetCapacity();
        [MethodImpl(MethodImplOptions.NoInlining)]
        static float CurrentBatteryOutput(PowerContainer battery)=>battery.MaxOutPut;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static float CurrentFabricationSpeed(Fabricator fabricator)=>fabricator.FabricationSpeed;
        static IEnumerable<CodeInstruction> FabricatorReads(IEnumerable<CodeInstruction> instructions)
        {
            var getter=AccessTools.PropertyGetter(typeof(Fabricator),nameof(Fabricator.FabricationSpeed));
            foreach(var instruction in instructions)
            {
                if(instruction.Calls(getter)){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(EquipmentEffects),nameof(CurrentFabricationSpeed));}
                yield return instruction;
            }
        }
        static IEnumerable<CodeInstruction> BatteryReads(IEnumerable<CodeInstruction> instructions)
        {
            var capacity=AccessTools.Method(typeof(PowerContainer),"GetCapacity");var output=AccessTools.PropertyGetter(typeof(PowerContainer),"MaxOutPut");
            foreach(var instruction in instructions)
            {
                if(instruction.Calls(capacity)){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(EquipmentEffects),nameof(CurrentBatteryCapacity));}
                else if(instruction.Calls(output)){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(EquipmentEffects),nameof(CurrentBatteryOutput));}
                yield return instruction;
            }
        }
        static void BeforePower(Powered __instance,out bool __state){powerCalls??=new HashSet<object>();__state=powerCalls.Add(__instance);}
        static void Power(Powered __instance,bool __state,ref float __result)
        {
            // Transfer demand and battery charging are native power accounting,
            // not appliance costs. Relay outputs return a -1 source marker;
            // writing it into the input-demand cache starves downstream grids.
            if(!__state||__instance is PowerContainer||__instance is PowerTransfer||!(__result>0))return;
            __result=Rules.Finite(__result/(double)Factor(__instance.Item));
            // Some appliances use the field directly after returning. Only a
            // positive appliance result may update their positive demand cache.
            if(Enabled&&__result>0&&__instance.CurrPowerConsumption>0)__instance.CurrPowerConsumption=__result;
        }
        static Exception PowerFinally(Powered __instance,bool __state,Exception __exception){if(__state)powerCalls?.Remove(__instance);return __exception;}
        static void WearableCreated(Wearable __instance)
        {foreach(var modifier in __instance.DamageModifiers){armor.Remove(modifier);armor.Add(modifier,new Owner{Item=__instance.Item});}}
        static void Armor(DamageModifier __instance,ref float __result)
        {
            if(!Enabled||__result<=0||__result>=1||!armor.TryGetValue(__instance,out var owner))return;
            if(FreeholderCompatibility.OwnsOutfit(owner.Item))return;
            // Improve existing protection without introducing a negative damage sign.
            __result=Rules.Finite(1d/(1d+(1d/__result-1d)*Factor(owner.Item)));
        }
        static void WearablesChanged(Character __instance)
        {
            if(!Enabled||__instance.Inventory==null)return;
            var stats=(Dictionary<StatTypes,float>)AccessTools.Field(typeof(Character),"wearableStatValues").GetValue(__instance);
            var skills=(Dictionary<Identifier,float>)AccessTools.Field(typeof(Character),"wearableSkillModifiers").GetValue(__instance);
            var seen=new HashSet<Wearable>();
            for(int i=0;i<__instance.Inventory.Capacity;i++)
            {
                var slot=__instance.Inventory.SlotTypes[i];if(slot==InvSlotType.Any||slot==InvSlotType.LeftHand||slot==InvSlotType.RightHand)continue;
                var w=__instance.Inventory.GetItemAt(i)?.GetComponent<Wearable>();
                if(w==null||!seen.Add(w)||!w.HasRequiredContainedItems(__instance,false))continue;
                float extra=Factor(w.Item)-1;
                foreach(var pair in w.WearableStatValues)if(pair.Value>0&&!(pair.Key==StatTypes.StoreBuyMultiplier&&FreeholderCompatibility.OwnsOutfit(w.Item)))stats[pair.Key]=Rules.Finite(stats.GetValueOrDefault(pair.Key)+(double)pair.Value*extra);
                foreach(var pair in w.SkillModifiers)if(pair.Value>0)skills[pair.Key]=Rules.Finite(skills.GetValueOrDefault(pair.Key)+(double)pair.Value*extra);
            }
        }
        internal static bool HasProperties(StatusEffect effect)=>effect.PropertyEffects.Any(p=>Properties.Contains(p.propertyName.ToString()));
        internal static float PropertyValue(string name,float value,float factor)
        {
            name=name.ToLowerInvariant();
            if(name=="pressureprotection"&&value>0)return Rules.Finite((double)value*factor);
            if(name=="speedmultiplier"&&value>0)return value>=1?Rules.Finite(1d+(value-1d)*factor):Rules.Finite(1d-(1d-value)/factor);
            if(name=="decreasedoxygenconsumption"&&value>0)return Rules.Finite((double)value*factor);
            return value;
        }
        internal static void ScaleProperties(StatusEffect effect,int q)
        {
            if(!HasProperties(effect))return;
            float factor=Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q);
            var values=effect.PropertyEffects.Select(p=>
            {
                if(!(p.value is float)&&!(p.value is int))return p;
                float value=PropertyValue(p.propertyName.ToString(),Convert.ToSingle(p.value),factor);
                return (p.propertyName,(object)value);
            }).ToImmutableArray();
            AccessTools.Field(typeof(StatusEffect),nameof(StatusEffect.PropertyEffects)).SetValue(effect,values);
        }
        internal static float BatteryFraction(Item item)
        {var battery=item?.GetComponent<PowerContainer>();if(battery==null)return -1;float cap=(float)AdjustedCapacity.GetValue(battery);return cap>0?Math.Clamp(battery.Charge/cap,0,1):0;}
        static void GradeChanging(Item __instance,out float __state)=>__state=BatteryFraction(__instance);
        static void GradeChanged(Item __instance,float __state)
        {
            if(!Enabled||!GradeStore.Rule(__instance).Eligible)return;
            RefreshBattery(__instance,__state);
            RefreshFabricator(__instance);
#if CLIENT
            LampEffects.RefreshItem(__instance);
#endif
            (__instance.GetRootInventoryOwner() as Character)?.OnWearablesChanged();
        }
        static void RefreshFabricator(Item item)
        {
            var f=item.GetComponent<Fabricator>();if(f==null)return;
            var recipe=FabricatingRecipe.GetValue(f);float old=(float)CraftDuration.GetValue(f);
            if(recipe!=null&&old>0)
            {
                float current=(float)RequiredCraftTime.Invoke(f,new[]{recipe,FabricatingUser.GetValue(f)});
                if(float.IsFinite(current)&&current>0)
                {
                    float remaining=(float)CraftRemaining.GetValue(f);
                    CraftDuration.SetValue(f,current);CraftRemaining.SetValue(f,Rules.Finite((double)remaining*current/old));
#if SERVER
                    if(QualityPlugin.Authority)item.CreateServerEvent(f);
#endif
                }
            }
#if CLIENT
            if(f.SelectedItem!=null)f.RefreshSelectedItem();
#endif
        }
        internal static void RefreshBattery(Item item,float fraction)
        {
            var battery=item.GetComponent<PowerContainer>();if(battery==null||fraction<0)return;
            float cap=battery.GetCapacity();AdjustedCapacity.SetValue(battery,cap);battery.Charge=Rules.Finite((double)cap*Math.Clamp(fraction,0,1));
        }
        static void BeginSave()=>baseReadDepth++;
        static Exception EndSave(Exception __exception){baseReadDepth=Math.Max(0,baseReadDepth-1);return __exception;}
        internal static void Save(Item item,XElement xml)
        {float fraction=BatteryFraction(item);if(fraction>=0)xml.SetAttributeValue("qubatteryfraction",fraction);}
        internal static void Restore(Item item,XElement xml,float fallback)
        {
            if(float.TryParse((string)xml.Attribute("qubatteryfraction"),NumberStyles.Float,CultureInfo.InvariantCulture,out float fraction)&&float.IsFinite(fraction))fallback=Math.Clamp(fraction,0,1);
            RefreshBattery(item,fallback);
#if CLIENT
            LampEffects.RefreshItem(item);
#endif
        }
        internal static string Describe(Item item)
        {
            var rule=GradeStore.Rule(item);int q=GradeStore.Effective(item);if(!rule.Eligible||q==0)return "";
            string factor=Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q).ToString("0.###",CultureInfo.InvariantCulture);
            string result="";
            if(rule.Components.Contains("PowerContainer"))result+="\n  Battery capacity: ×"+Rules.Factor(QualityPlugin.Config.NewStatPerQuality,q).ToString("0.###",CultureInfo.InvariantCulture);
            if(rule.Components.Contains("Wearable"))result+="\n  Existing protection and equipment bonuses: quality factor ×"+factor;
            if(item.Components.Any(c=>c is Powered&&!(c is PowerContainer)&&!(c is PowerTransfer)))result+="\n  Supported operating properties: ×"+factor+"; positive power/fuel costs ÷"+factor;
            return result;
        }
        internal static void Clear(){armor=new ConditionalWeakTable<DamageModifier,Owner>();baseReadDepth=0;powerCalls=null;}
    }
}
