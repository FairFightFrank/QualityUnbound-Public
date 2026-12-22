using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
#if CLIENT
using Barotrauma.Lights;
using Microsoft.Xna.Framework;
#endif

// Calls the installed game's native grid, overload and light-source methods.
// Graphics drawing and GPU performance still require an in-game visual check.
public static class GridLightTests
{
    const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    static readonly List<string> results=new();
    static T Bare<T>()=>(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static FieldInfo Field(Type t,string n){for(;t!=null;t=t.BaseType){var f=t.GetField(n,F|BindingFlags.DeclaredOnly);if(f!=null)return f;}throw new Exception("Fixture field "+n);}
    static void Set(object o,string n,object v)=>Field(o.GetType(),n).SetValue(o,v);
    static void Empty(object o,string n){var f=Field(o.GetType(),n);f.SetValue(o,Activator.CreateInstance(f.FieldType));}
    static float Value(object o,string n)=>(float)Field(o.GetType(),n).GetValue(o);
    static bool Silent()=>false;
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);results.Add("PASS: "+label);}
    static void Near(float a,float b,string label)=>Check(float.IsFinite(a)&&Math.Abs(a-b)<=Math.Max(.001,Math.Abs(b)*.0001),label+" expected="+b+" actual="+a);
    static Item Item(string component)=> (Item)typeof(NativeTests).GetMethod("Item",F).Invoke(null,new object[]{"<Item identifier='qu_gridlight_"+component.ToLowerInvariant()+"'><"+component+"/><Repairable/><Quality/></Item>"});
    static T Add<T>(Item item) where T:ItemComponent
    {
        var c=Bare<T>();Set(c,"item",item);item.Components.Add(c);
        var types=(Dictionary<Type,List<ItemComponent>>)Field(typeof(Item),"componentsByType").GetValue(item);
        for(Type t=typeof(T);typeof(ItemComponent).IsAssignableFrom(t);t=t.BaseType)types[t]=new(){c};
        return c;
    }
    static T Transfer<T>(out Connection input,out Connection output) where T:PowerTransfer
    {
        var item=Item(typeof(T).Name);Set(item,"hasStatusEffectsOfType",new bool[Enum.GetValues<ActionType>().Max(a=>(int)a)+1]);var c=Add<T>(item);c.OverloadVoltage=2;c.CanBeOverloaded=true;
        Set(item,"repairables",new List<Repairable>{Add<Repairable>(item)});
        var panel=Add<ConnectionPanel>(item);Set(panel,"Connections",new List<Connection>());
        Empty(c,"connectedRecipients");Empty(c,"connectionDirty");
        input=Bare<Connection>();Set(input,"item",item);input.Grid=new GridInfo(81){Voltage=1};Set(c,"powerIn",input);
        output=Bare<Connection>();Set(output,"item",item);output.Grid=new GridInfo(82){Voltage=1};Set(c,"powerOuts",new List<Connection>{output});
        if(c is RelayComponent relay){relay.MaxPower=1000;relay.IsOn=true;Set(relay,"prevVoltage",1f);}
        return c;
    }
    static void Overvoltage(PowerTransfer c)=>AccessTools.Method(typeof(PowerTransfer),"UpdateOvervoltage").Invoke(c,new object[]{1f});
    static IEnumerable<CodeInstruction> Minimum(IEnumerable<CodeInstruction> instructions)
    {
        foreach(var instruction in instructions)
        {
            if(instruction.operand is MethodInfo m&&m.DeclaringType==typeof(Rand)&&m.Name=="Range"&&m.ReturnType==typeof(float))
            {
                for(int i=1;i<m.GetParameters().Length;i++)
                {var pop=new CodeInstruction(OpCodes.Pop);if(i==1){pop.MoveLabelsFrom(instruction);pop.MoveBlocksFrom(instruction);}yield return pop;}
            }
            else yield return instruction;
        }
    }
#if CLIENT
    static LightSource Source(float range)
    {
        var light=Bare<LightSource>();Set(light,"lightSourceParams",new LightSourceParams(range,Color.White));
        Empty(light,"convexHullsInRange");Empty(light,"HullsUpToDate");return light;
    }
#endif
    public static void Warm()
    {
        var transfer=Transfer<PowerTransfer>(out _,out _);var relay=Transfer<RelayComponent>(out var input,out var output);
        for(int i=0;i<100;i++){Overvoltage(transfer);relay.GetCurrentPowerConsumption(input);relay.MinMaxPowerOut(output,500);relay.Update(.016f,null);}
#if CLIENT
        var source=Source(700);for(int i=0;i<100;i++)source.Range=700+i;
#endif
    }
    public static string[] Run(Assembly quality)
    {
        results.Clear();var plugin=quality.GetType("QualityUnbound.QualityPlugin",true);var config=plugin.GetField("Config",F);var old=config.GetValue(null);
        var settings=Activator.CreateInstance(quality.GetType("QualityUnbound.Settings",true));settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.1f);config.SetValue(null,settings);
        void Option(string name,object value)=>settings.GetType().GetProperty(name).SetValue(settings,value);
        var fixtures=new Harmony("qualityunbound.tests.gridlight.environment");
        // Remove randomness only; actual overload damage and condition setters run.
        fixtures.Patch(AccessTools.Method(typeof(PowerTransfer),"UpdateOvervoltage"),transpiler:new HarmonyMethod(typeof(GridLightTests),nameof(Minimum)));
#if CLIENT
        fixtures.Patch(AccessTools.Method(typeof(ItemComponent),"PlaySound",new[]{typeof(ActionType),typeof(Character)}),prefix:new HarmonyMethod(typeof(GridLightTests),nameof(Silent)));
#endif
        var equipment=quality.GetType("QualityUnbound.EquipmentEffects",true);
        try
        {
            foreach(int q in new[]{0,20,100,1000,1000000})
            {
                float factor=1+.1f*q;
                var junction=Transfer<PowerTransfer>(out var ji,out _);junction.Item.Quality=q;
                ji.Grid.Voltage=2*factor;float before=junction.Item.Condition;Overvoltage(junction);
                Near(junction.Item.Condition,before,"Junction survives at effective threshold Q"+q);Check(!junction.Overload,"Junction remains below overload Q"+q);
                ji.Grid.Voltage=2*factor+1;Overvoltage(junction);
                Check(junction.Overload&&junction.Item.Condition<before,"Junction takes actual damage above upgraded threshold Q"+q+" overload="+junction.Overload+" condition="+junction.Item.Condition+" before="+before+" voltage="+junction.Voltage);
                var relay=Transfer<RelayComponent>(out var input,out var output);relay.Item.Quality=q;
                input.Grid.Voltage=2*factor;relay.Update(.016f,null);Check(relay.Item.Condition>0,"Native relay update survives effective threshold Q"+q);
                float capacity=1000*factor;Set(relay,"internalLoadBuffer",capacity);Set(relay,"prevVoltage",1f);
                Near(relay.GetCurrentPowerConsumption(input),capacity,"Native relay refill limit Q"+q);
                Near(relay.MinMaxPowerOut(output,capacity*2).Max,capacity,"Native relay output limit Q"+q);
                Near(relay.GetConnectionPowerOut(output,0,new PowerRange(0,capacity),capacity*2),capacity,"Native relay delivers upgraded throughput Q"+q);
                relay.IsOn=false;Near(relay.MinMaxPowerOut(output,capacity).Max,0,"Switched-off relay remains off Q"+q);relay.IsOn=true;
                input.Grid.Voltage=2*factor+1;relay.Update(.016f,null);Near(relay.Item.Condition,0,"Native relay still breaks above threshold Q"+q);
                Near(Value(relay,"maxPower"),1000,"Relay base capacity is never rewritten Q"+q);
            }
            var live=Transfer<RelayComponent>(out var liveInput,out _);Set(live,"internalLoadBuffer",1250f);live.Item.Quality=100;
            live.GetCurrentPowerConsumption(liveInput);Near(Value(live,"internalLoadBuffer"),1250,"Upgrade does not refill relay buffer");
            Near(Value(live,"thirdInverseMax"),1f/33000,"Live relay controller uses upgraded capacity");
            Option("Mode","Capped");Near(live.MaxPower,3000,"Existing relay follows Q20 cap");live.GetCurrentPowerConsumption(liveInput);
            Near(Value(live,"loadEqnConstant"),8000,"Capped mode updates native controller coefficients");
            Option("Mode","Unlimited");Near(live.MaxPower,11000,"Unlimited restores stored relay grade");
            Option("EquipmentPerQuality",.03f);Near(live.MaxPower,4000,"Relay follows configured coefficient");Option("EquipmentPerQuality",.1f);
            equipment.GetMethod("BeginSave",F).Invoke(null,null);
            try{Near(live.MaxPower,1000,"Save scope exposes base relay capacity");Near(live.OverloadVoltage,2,"Save scope exposes base overload voltage");}
            finally{equipment.GetMethod("EndSave",F).Invoke(null,new object[]{null});}
            var saved=new XElement("Item");var grades=quality.GetType("QualityUnbound.GradeStore",true);grades.GetMethod("Write",F).Invoke(null,new object[]{live.Item,saved});
            Check(saved.Attribute("qualityunboundq")?.Value=="100","Relay full grade written for save/load");
            var restored=Transfer<RelayComponent>(out var restoredInput,out _);grades.GetMethod("Read",F).Invoke(null,new object[]{restored.Item,saved});
            Near(restored.MaxPower,11000,"Reloaded relay restores full quality capacity");Near(restored.OverloadVoltage,22,"Reloaded relay restores overload threshold");restored.GetCurrentPowerConsumption(restoredInput);Near(Value(restored,"loadEqnConstant"),88000f/3,"Reloaded relay initializes effective controller coefficients");
            Option("ExcludedIdentifiers",new[]{live.Item.Prefab.Identifier.Value});grades.GetMethod("ClearRules",F).Invoke(null,null);Near(live.MaxPower,1000,"Explicit exclusion keeps native relay capacity");Option("ExcludedIdentifiers",Array.Empty<string>());grades.GetMethod("ClearRules",F).Invoke(null,null);
            var preview=quality.GetType("QualityUnbound.QualityTooltipApi",true).GetMethod("GetStatsJson");
            using(var json=JsonDocument.Parse((string)preview.Invoke(null,new object[]{live.Item})))
            {
                var rows=json.RootElement.GetProperty("Rows").EnumerateArray().ToArray();
                Near(rows.Single(r=>r.GetProperty("Key").GetString()=="relay.capacity").GetProperty("Value").GetSingle(),11000,"Relay tooltip matches native throughput");
                Near(rows.Single(r=>r.GetProperty("Key").GetString()=="grid.overload").GetProperty("Value").GetSingle(),22,"Grid tooltip matches native overload threshold");
            }
            var zero=Transfer<RelayComponent>(out var zi,out _);zero.MaxPower=0;zero.Item.Quality=100;Near(zero.GetCurrentPowerConsumption(zi),0,"Zero-capacity relay stays finite and disabled");
            var immune=Transfer<RelayComponent>(out var ii,out _);immune.Item.Quality=100;immune.CanBeOverloaded=false;ii.Grid.Voltage=1000;immune.Update(.016f,null);Check(immune.Item.Condition>0,"Overload-disabled relay retains immunity");
            live.GetCurrentPowerConsumption(liveInput);plugin.GetField("Active",F).SetValue(null,false);
            try{quality.GetType("QualityUnbound.GridEffects",true).GetMethod("Restore",F).Invoke(null,new object[]{live.Item});Near(Value(live,"loadEqnConstant"),8000f/3,"Unloading restores native relay controller cache");Near(live.MaxPower,1000,"Disabled relay returns native capacity");}
            finally{plugin.GetField("Active",F).SetValue(null,true);}
            foreach(float baseline in new[]{0,150,700,2048,4096})
            foreach(int q in new[]{0,20,100,1000,int.MaxValue})
            {
                var item=Item("LightComponent");var light=Add<LightComponent>(item);light.Range=baseline;item.Quality=q;
                float expected=(float)Math.Min(4096,baseline*(1d+.1d*q));Near(light.Range,expected,"Shared lamp range stays within native cap base="+baseline+" Q"+q);
                Near((float)equipment.GetMethod("BaseLightRange",F).Invoke(null,new object[]{light}),baseline,"Capped lamp retains correct base range Q"+q);
                if(baseline>0)
                {
                    using var json=JsonDocument.Parse((string)preview.Invoke(null,new object[]{item}));var row=json.RootElement.GetProperty("Rows").EnumerateArray().Single(r=>r.GetProperty("Key").GetString()=="light.range");
                    Near(row.GetProperty("BaseValue").GetSingle(),baseline,"Lamp tooltip shows original base Q"+q);Near(row.GetProperty("Value").GetSingle(),expected,"Lamp tooltip matches capped native value Q"+q);
                }
            }
#if CLIENT
            var lampItem=Item("LightComponent");var lamp=Add<LightComponent>(lampItem);Set(lamp,"<Light>k__BackingField",Source(700));lamp.Range=700;
            foreach(int q in new[]{0,20,100,1000,int.MaxValue})
            {
                float previous=lamp.Light.Range;lamp.Light.NeedsRecalculation=false;lampItem.Quality=q;float expected=(float)Math.Min(4096,700*(1d+.1d*q));
                Near(lamp.Light.Range,expected,"Actual light-source radius after live grade change Q"+q);
                Near(lamp.Light.TextureRange,expected,"Actual render texture radius Q"+q);
                Near(lamp.DrawSize.X,expected*2,"Native light draw bounds Q"+q);
                Near(Value(lamp,"range"),700,"Lamp serialized base range unchanged Q"+q);
                Check(lamp.Light.NeedsRecalculation==(previous!=expected),"Only changed light ranges invalidate native shadow hulls Q"+q);
            }
            lampItem.Quality=100;Option("Mode","Capped");lamp.Update(.016f,null);Near(lamp.Light.Range,2100,"Lamp runtime update follows Q20 cap");
            Option("Mode","Unlimited");lamp.Update(.016f,null);Near(lamp.Light.Range,4096,"Unlimited quality still respects native light radius cap");
            lamp.Range=1000;Near(lamp.Light.Range,4096,"Changed base range still respects actual radius cap");
            var lampSave=new XElement("Item");grades.GetMethod("Write",F).Invoke(null,new object[]{lampItem,lampSave});
            var loadedItem=Item("LightComponent");var loadedLamp=Add<LightComponent>(loadedItem);Set(loadedLamp,"<Light>k__BackingField",Source(1000));loadedLamp.Range=1000;
            grades.GetMethod("Read",F).Invoke(null,new object[]{loadedItem,lampSave});Near(loadedLamp.Light.Range,4096,"Reloaded lamp receives capped radius before active ticks");
            equipment.GetMethod("BeginSave",F).Invoke(null,null);try{Near(lamp.Range,1000,"Save scope exposes unscaled lamp base");}finally{equipment.GetMethod("EndSave",F).Invoke(null,new object[]{null});}
            plugin.GetField("Active",F).SetValue(null,false);try{lamp.Update(.016f,null);Near(lamp.Light.Range,1000,"Disabling effects restores native light radius");}finally{plugin.GetField("Active",F).SetValue(null,true);}
            lamp.Update(.016f,null);Near(lamp.Light.Range,4096,"Re-enabling effects restores capped light radius");
            lamp.Range=2048;lampItem.Quality=1000;Near(lamp.Light.Range,4096,"Reported Q1000 coilgun light caps at 4096");
            string stats=(string)quality.GetType("QualityUnbound.QualityPresentation",true).GetMethod("Stats",F).Invoke(null,new object[]{lampItem});
            Check(stats.Contains("+100%")&&stats.Contains("Light Range")&&!stats.Contains("+10,000%"),"Light percentage describes actual capped doubling");
            foreach(var setter in new[]{AccessTools.PropertySetter(typeof(LightSource),"Range"),AccessTools.PropertySetter(typeof(LightSourceParams),"Range")})
            {
                var patches=Harmony.GetPatchInfo(setter);Check(patches==null||!patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers).Concat(patches.Finalizers).Any(p=>p.PatchMethod.DeclaringType.Assembly==quality),"Renderer setter remains unpatched: "+setter.DeclaringType.Name);
            }
            var unrelated=Source(700);unrelated.Range=7700;Near(unrelated.Range,4096,"Unrelated lights keep native range limit");
            lampItem.Quality=0;lamp.Range=7700;Near(lamp.Range,4096,"Lamp base property still honors native authoring limit");Near(lamp.Light.Range,4096,"Q0 lamp has native maximum radius");
#endif
        }
        finally{fixtures.UnpatchSelf();config.SetValue(null,old);}
        return results.ToArray();
    }
}
