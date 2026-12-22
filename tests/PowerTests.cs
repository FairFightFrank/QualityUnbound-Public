using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

// Uses native game objects/methods. The supplied assembly owns all QU hooks and
// rules, so the same regression can validate the tests build and shipped DLLs.
public static class PowerTests
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static readonly List<string> results=new();
    static T Bare<T>()=>(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static FieldInfo Field(Type t,string name)
    {for(;t!=null;t=t.BaseType){var f=t.GetField(name,Flags|BindingFlags.DeclaredOnly);if(f!=null)return f;}throw new Exception("Missing fixture field: "+name);}
    static void Set(object o,string name,object v)=>Field(o.GetType(),name).SetValue(o,v);
    static void Near(float actual,float expected,string label)
    {if(!float.IsFinite(actual)||Math.Abs(actual-expected)>Math.Max(.001f,Math.Abs(expected)*.0001f))throw new Exception(label+": expected="+expected+", actual="+actual);results.Add("PASS: "+label+" = "+actual);}
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);results.Add("PASS: "+label);}
    static Item Item(string component,int q)
    {
        var item=(Item)typeof(NativeTests).GetMethod("Item",Flags).Invoke(null,new object[]{"<Item identifier='qu_power_"+component.ToLowerInvariant()+"'><"+component+"/><Powered/><Quality/></Item>"});
        item.Quality=q;return item;
    }
    static T Component<T>(int q) where T:Powered
    {
        var c=Bare<T>();var item=Item(typeof(T).Name,q);Set(c,"item",item);Set(c,"powerOuts",new List<Connection>());Set(c,"isActive",true);
        item.Components.Add(c);
        var byType=(Dictionary<Type,List<ItemComponent>>)Field(typeof(Item),"componentsByType").GetValue(item);
        for(Type t=typeof(T);typeof(ItemComponent).IsAssignableFrom(t);t=t.BaseType)byType[t]=new List<ItemComponent>{c};
        return c;
    }
    static Connection Connect(Powered p,GridInfo grid,bool output)
    {
        var c=Bare<Connection>();Set(c,"item",p.Item);c.Grid=grid;c.Priority=p is PowerTransfer?PowerPriority.Relay:PowerPriority.Default;
        grid?.Connections.Add(c);
        if(output)((List<Connection>)Field(typeof(Powered),"powerOuts").GetValue(p)).Add(c);else Set(p,"powerIn",c);
        return c;
    }
    static PowerContainer RunningBattery()
    {
        var b=Component<PowerContainer>(0);b.Capacity=500;b.MaxOutPut=650;b.MaxRechargeSpeed=1000;b.RechargeSpeed=1000;b.Efficiency=1;
        var panel=Bare<ConnectionPanel>();Set(panel,"item",b.Item);Set(panel,"Connections",new List<Connection>());
        b.Item.Components.Add(panel);((Dictionary<Type,List<ItemComponent>>)Field(typeof(Item),"componentsByType").GetValue(b.Item))[typeof(ConnectionPanel)]=new(){panel};
        Connect(b,new GridInfo(71){Voltage=1},false);Connect(b,new GridInfo(72),true);
        return b;
    }
    static Fabricator RunningFabricator(out FabricationRecipe recipe)
    {
        var f=Component<Fabricator>(0);f.FabricationSpeed=1;
        recipe=new FabricationRecipe(new ContentXElement(null,XElement.Parse("<Fabricate requiredtime='90'/>")),"qu_fabricated_fixture".ToIdentifier());
        foreach(string name in new[]{"fabricationLimits","availableIngredients","usedIngredients","ingredientFlexibilityCache","chosenIngredients"})
        {var field=Field(typeof(Fabricator),name);field.SetValue(f,Activator.CreateInstance(field.FieldType));}
        Set(f,"fabricatedItem",recipe);Set(f,"refreshIngredientsTimer",100f);
        var state=Field(typeof(Fabricator),"state");state.SetValue(f,Enum.ToObject(state.FieldType,1));
        return f;
    }
    static float CraftTime(Fabricator f,FabricationRecipe recipe)=>(float)AccessTools.Method(typeof(Fabricator),"GetRequiredTime").Invoke(f,new object[]{recipe,null});
    // Reproduce a game that has already run before LuaCs initializes plugins.
    public static void WarmMachineryConsumers()
    {
        var b=RunningBattery();b.Charge=250;Set(b,"prevCharge",250f);
        for(int n=0;n<100;n++){b.Update(1f/60,null);b.MinMaxPowerOut(((List<Connection>)Field(typeof(Powered),"powerOuts").GetValue(b))[0]);}
        var r=Component<Reactor>(0);r.MaxPowerOutput=3000;Set(r,"temperature",50f);Set(r,"turbineOutput",50f);
        for(int n=0;n<100;n++)r.MinMaxPowerOut(null,1000);
        var f=RunningFabricator(out var recipe);for(int n=0;n<100;n++)CraftTime(f,recipe);
        TurretTests.Warm();
        GridLightTests.Warm();
    }
    static void LiveFabricator(int q)
    {
        var f=RunningFabricator(out var recipe);f.Item.Quality=q;
        float expected=90/(1+.1f*q),time=CraftTime(f,recipe);
        Near(time,expected,"Fabricator native recipe duration Q"+q);
        Set(f,"requiredTime",time);Set(f,"timeUntilReady",time);
        f.Update(expected*.25f,null);
        Near((float)Field(typeof(Fabricator),"timeUntilReady").GetValue(f),expected*.75f,"Fabricator native work countdown Q"+q);
        int next=q==0?100:0;f.Item.Quality=next;float changed=90/(1+.1f*next);
        Near((float)Field(typeof(Fabricator),"requiredTime").GetValue(f),changed,"In-progress fabrication duration updates after grade change Q"+q+" -> "+next);
        Near((float)Field(typeof(Fabricator),"timeUntilReady").GetValue(f),changed*.75f,"In-progress fabrication preserves completed fraction Q"+q+" -> "+next);
    }
    static void FabricatorModes(object settings)
    {
        var f=RunningFabricator(out var recipe);f.Item.Quality=100;
        f.Item.StatManager.ApplyStatDirect(TalentStatIdentifier.CreateUnstackable(ItemTalentStats.FabricationSpeed,"qu_test".ToIdentifier(),false),2);
        Near(CraftTime(f,recipe),90f/11/2,"Fabricator retains native talent multiplier with Q100");
        settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");
        Near(CraftTime(f,recipe),15,"Capped Q20 fabrication time retains native talent multiplier");
        settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");
        Near(CraftTime(f,recipe),90f/11/2,"Unlimited fabrication time returns without reapplying a kit");
    }
    static void LiveBattery(int q)
    {
        var b=RunningBattery();b.Charge=250;b.Item.Quality=q;float expected=500*(1+.05f*q);
        var cin=(Connection)Field(typeof(Powered),"powerIn").GetValue(b);var cout=((List<Connection>)Field(typeof(Powered),"powerOuts").GetValue(b))[0];
        for(int tick=0;tick<120;tick++)b.Update(1f/60,null);
        Near((float)Field(typeof(PowerContainer),"adjustedCapacity").GetValue(b),expected,"Battery simulation cache after 120 native ticks Q"+q);
        Near(b.ChargePercentage,50,"Battery native UI percentage after live upgrade Q"+q);
        Near(b.Charge,expected*.5f,"Battery actual stored energy after live upgrade Q"+q);
        Set(b,"prevCharge",b.Charge);Near(b.MinMaxPowerOut(cout).Max,650*(1+.1f*q),"Battery actual grid maximum output Q"+q);
        b.Charge=expected-1;b.CurrPowerConsumption=3600;b.GridResolved(cin);
        Near(b.Charge,expected,"Battery actual charging reaches upgraded capacity Q"+q);
        Near(b.GetCurrentPowerConsumption(cin),0,"Battery charging stops at effective full capacity Q"+q);
        b.CurrPowerOutput=3600;b.GridResolved(cout);Near(b.Charge,expected-1,"Battery actual discharge uses upgraded energy store Q"+q);
    }
    static RelayComponent Relay(int q,GridInfo input,GridInfo output,out Connection cin,out Connection cout)
    {
        var relay=Component<RelayComponent>(q);relay.MaxPower=1000;Set(relay,"internalLoadBuffer",0f);Set(relay,"prevVoltage",1f);relay.IsOn=true;
        cin=Connect(relay,input,false);cout=Connect(relay,output,true);return relay;
    }
    public static string[] Run(Assembly quality)
    {
        results.Clear();var plugin=quality.GetType("QualityUnbound.QualityPlugin",true);var configField=plugin.GetField("Config",Flags);object old=configField.GetValue(null);
        var settings=Activator.CreateInstance(quality.GetType("QualityUnbound.Settings",true));
        settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.1f);configField.SetValue(null,settings);
        var extra=new Harmony("qualityunbound.tests.power.derived");
        var effects=quality.GetType("QualityUnbound.EquipmentEffects",true);
        var method=typeof(ForwardingAppliance).GetMethod(nameof(Powered.GetCurrentPowerConsumption));
        extra.Patch(method,prefix:new HarmonyMethod(effects.GetMethod("BeforePower",Flags)),postfix:new HarmonyMethod(effects.GetMethod("Power",Flags)),finalizer:new HarmonyMethod(effects.GetMethod("PowerFinally",Flags)));
        try
        {
            foreach(int q in new[]{0,20,100,1000})LiveFabricator(q);
            FabricatorModes(settings);
            results.AddRange(TurretTests.Run(quality));
            results.AddRange(GridLightTests.Run(quality));
            foreach(int q in new[]{0,20,100,1000000})
            {
                var input=new GridInfo(1){Voltage=1,Power=1000,Load=1000};var output=new GridInfo(2){Load=500};
                var relay=Relay(q,input,output,out var cin,out var cout);relay.CurrPowerConsumption=1000;
                Near(relay.GetCurrentPowerConsumption(cout),-1,"Relay output source marker Q"+q);
                Near(relay.CurrPowerConsumption,1000,"Relay output query preserves input demand Q"+q);
                relay.GridResolved(cin);relay.GridResolved(cout);
                Near((float)Field(typeof(RelayComponent),"internalLoadBuffer").GetValue(relay),1000,"Native relay grid resolution refills buffer Q"+q);
                Near(relay.MinMaxPowerOut(cout,500).Max,500,"Native downstream capacity Q"+q);
                Near(relay.GetCurrentPowerConsumption(cin),1000*(1+.1f*q),"Relay buffer refill demand uses full upgraded capacity Q"+q);
                var junction=Component<PowerTransfer>(q);var jc=Connect(junction,input,false);junction.PowerConsumption=800;junction.ExtraLoad=200;junction.CurrPowerConsumption=456;
                Near(junction.GetCurrentPowerConsumption(jc),1000,"Junction transfer/extra load stays native Q"+q);
                Near(junction.CurrPowerConsumption,456,"Junction query does not rewrite cached transfer demand Q"+q);
                var derived=Component<DerivedTransfer>(q);var dc=Connect(derived,input,false);derived.PowerConsumption=500;derived.CurrPowerConsumption=123;
                Near(derived.GetCurrentPowerConsumption(dc),500,"Modded transfer subclass inherits exclusion Q"+q);
                Near(derived.CurrPowerConsumption,123,"Modded transfer cache preserved Q"+q);
                if(q==100)
                {
                    var preview=quality.GetType("QualityUnbound.QualityTooltipApi",true).GetMethod("GetStatsJson");
                    string transferText=(string)preview.Invoke(null,new object[]{junction.Item});
                    Check(!transferText.Contains("power.rated"),"Transfer tooltip does not promise appliance efficiency");
                    var appliance=Component<Powered>(100);Connect(appliance,null,false);appliance.PowerConsumption=1100;
                    using var rows=System.Text.Json.JsonDocument.Parse((string)preview.Invoke(null,new object[]{appliance.Item}));
                    var row=rows.RootElement.GetProperty("Rows").EnumerateArray().Single(r=>r.GetProperty("Key").GetString()=="power.rated");
                    Near(row.GetProperty("Value").GetSingle(),appliance.GetCurrentPowerConsumption((Connection)Field(typeof(Powered),"powerIn").GetValue(appliance)),"Appliance tooltip matches native adjusted consumption");
#if CLIENT
                    var stats=quality.GetType("QualityUnbound.QualityPresentation",true).GetMethod("Stats",Flags);
                    Check(!((string)stats.Invoke(null,new object[]{junction.Item})).Contains("Power Consumption"),"Transfer percentage tooltip omits appliance bonus");
                    Check(((string)stats.Invoke(null,new object[]{appliance.Item})).Contains("Power Consumption"),"Ordinary appliance percentage bonus remains visible");
#endif
                }
                Appliances(q,1+.1f*q);Battery(q);LiveBattery(q);Reactor(q);Cascade(q);if(q>0)Cascade(q,true);
            }
            settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");Appliances(100,3);
            settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");
            var guarded=Component<ForwardingAppliance>(100);var conn=Connect(guarded,null,false);guarded.PowerConsumption=1100;guarded.Fail=true;
            try{guarded.GetCurrentPowerConsumption(conn);throw new Exception("Expected fixture exception");}catch(InvalidOperationException){}
            guarded.Fail=false;Near(guarded.GetCurrentPowerConsumption(conn),100,"Exception finalizer releases recursion guard for next native call");
        }
        finally{extra.UnpatchSelf();configField.SetValue(null,old);}
        return results.ToArray();
    }
    static void Appliances(int q,float factor)
    {
        foreach(var c in new Powered[]{Component<Powered>(q),Component<Engine>(q),Component<Pump>(q),Component<ForwardingAppliance>(q)})
        {
            var cin=Connect(c,null,false);c.PowerConsumption=1100;c.CurrPowerConsumption=1100;
            if(c is Engine)Set(c,"targetForce",100f);if(c is Pump)Set(c,"flowPercentage",100f);
            for(int n=0;n<60;n++)
            {
                float demand=c.GetCurrentPowerConsumption(cin);
                if(Math.Abs(demand-1100/factor)>.01f)throw new Exception(c.GetType().Name+" efficiency drift Q"+q+" tick="+n+" demand="+demand);
            }
            Near(c.GetCurrentPowerConsumption(cin),1100/factor,c.GetType().Name+" quality reduction applied once over 60 queries Q"+q+" factor="+factor);
            Near(c.CurrPowerConsumption,1100/factor,c.GetType().Name+" positive native demand cache Q"+q);
            c.CurrPowerConsumption=321;Near(c.GetCurrentPowerConsumption(Bare<Connection>()),0,c.GetType().Name+" unrelated output query remains zero Q"+q);
            Near(c.CurrPowerConsumption,321,c.GetType().Name+" zero query does not replace cached input Q"+q);
        }
        var source=Component<Powered>(q);var sourceIn=Connect(source,null,false);source.PowerConsumption=-1;source.CurrPowerConsumption=321;
        Near(source.GetCurrentPowerConsumption(sourceIn),-1,"Negative generic source marker is unchanged Q"+q);
        Near(source.CurrPowerConsumption,321,"Negative generic source marker does not overwrite cache Q"+q);
    }
    static void Battery(int q)
    {
        var battery=Component<PowerContainer>(q);var cin=Connect(battery,null,false);var cout=Connect(battery,null,true);
        Set(battery,"adjustedCapacity",1000f);Set(battery,"charge",500f);Set(battery,"rechargeSpeed",600f);Set(battery,"maxRechargeSpeed",1000f);battery.CurrPowerConsumption=600;
        Near(battery.GetCurrentPowerConsumption(cin),600,"Battery charge accounting remains native Q"+q);
        Near(battery.GetCurrentPowerConsumption(cout),-1,"Battery source marker stays native Q"+q);
        Near(battery.CurrPowerConsumption,600,"Battery output query preserves charging cache Q"+q);
        Set(battery,"charge",1000f);Near(battery.GetCurrentPowerConsumption(cin),0,"Full battery stops charging Q"+q);
        Set(battery,"capacity",1000f);battery.MaxOutPut=500;
        Near(battery.GetCapacity(),1000*(1+.05f*q),"Battery quality capacity bonus retained Q"+q);
        Near(battery.MaxOutPut,500*(1+.1f*q),"Battery quality output bonus retained Q"+q);
    }
    static void Reactor(int q)
    {
        var reactor=Component<Reactor>(q);reactor.MaxPowerOutput=10000;reactor.FuelConsumptionRate=.2f;
        Near((float)AccessTools.Method(typeof(ReactorBase),"GetMaxOutput").Invoke(reactor,null),10000*(1+.1f*q),"Reactor output quality bonus retained Q"+q);
        Near((float)AccessTools.Method(typeof(ReactorBase),"GetFuelConsumption").Invoke(reactor,null),.2f/(1+.1f*q),"Reactor fuel quality bonus retained Q"+q);
        Set(reactor,"temperature",50f);Set(reactor,"turbineOutput",50f);
        Near(reactor.MinMaxPowerOut(null,1000).Max,5100*(1+.1f*q),"Reactor actual grid range uses quality-adjusted output Q"+q);
    }
    static void Cascade(int q,bool highLoad=false)
    {
        var list=(List<Powered>)Field(typeof(Powered),"poweredList").GetValue(null);var oldList=list.ToArray();var oldGrids=Powered.Grids.ToArray();var oldChanged=Powered.ChangedConnections.ToArray();
#if CLIENT
        var oldCounter=GameMain.PerformanceCounter;GameMain.PerformanceCounter??=new PerformanceCounter();
#endif
        try
        {
            list.Clear();Powered.Grids.Clear();Powered.ChangedConnections.Clear();
            var g0=new GridInfo(10){Voltage=1};var g1=new GridInfo(11){Voltage=1};var g2=new GridInfo(12){Voltage=1};
            Powered.Grids.Add(10,g0);Powered.Grids.Add(11,g1);Powered.Grids.Add(12,g2);
            var source=Component<FixedSource>(0);source.Limit=10000*(1+.1f*q);Connect(source,g0,true);
            var a=Relay(q,g0,g1,out _,out _);var b=Relay(q,g1,g2,out _,out _);
            float demand=highLoad?500*(1+.1f*q):500;
            var load=Component<Powered>(0);Connect(load,g2,false);load.PowerConsumption=demand;
            list.AddRange(new Powered[]{source,a,b,load});
            for(int tick=0;tick<600;tick++)
            {
                Powered.UpdatePower(1f/60);
                if(tick>=300&&(!float.IsFinite(g2.Power)||Math.Abs(g2.Power-demand)>Math.Max(.1f,demand*.0001f)||a.CurrPowerConsumption<0||b.CurrPowerConsumption<0))throw new Exception("Cascaded grid instability Q"+q+" tick="+tick+" delivered="+g2.Power+" demand="+demand);
            }
            Near(g2.Power,demand,"Two cascaded relays supply "+demand+" through 600 native grid ticks Q"+q);
            Near(g2.Voltage,1,"Downstream voltage settles at unity Q"+q);
            // At extreme grades, the native single-precision buffer is much
            // larger than this deliberately tiny load. Allow one buffer ULP,
            // while still requiring exact downstream delivery and no drift.
            float bufferScale=2000*(1+.1f*q),ulp=MathF.BitIncrement(bufferScale)-bufferScale;
            Check(Math.Abs(g0.Load-demand)<=Math.Max(.05f,ulp),"Upstream demand settles within native buffer precision Q"+q+" demand="+g0.Load+" tolerance="+Math.Max(.05f,ulp));
            Check(a.CurrPowerConsumption>0&&b.CurrPowerConsumption>0,"Both relays retain positive input demand Q"+q);
        }
        finally{list.Clear();list.AddRange(oldList);Powered.Grids.Clear();foreach(var pair in oldGrids)Powered.Grids.Add(pair.Key,pair.Value);Powered.ChangedConnections.Clear();foreach(var c in oldChanged)Powered.ChangedConnections.Add(c);
#if CLIENT
            GameMain.PerformanceCounter=oldCounter;
#endif
        }
    }
    sealed class DerivedTransfer:PowerTransfer {public DerivedTransfer(Item i,ContentXElement e):base(i,e){}}
    sealed class ForwardingAppliance:Powered
    {
        public bool Fail;
        public ForwardingAppliance(Item i,ContentXElement e):base(i,e){}
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override float GetCurrentPowerConsumption(Connection c=null){if(Fail)throw new InvalidOperationException("fixture");return base.GetCurrentPowerConsumption(c);}
    }
    sealed class FixedSource:Powered
    {
        public float Limit=10000;
        public FixedSource(Item i,ContentXElement e):base(i,e){}
        public override float GetCurrentPowerConsumption(Connection c=null)=>-1;
        public override PowerRange MinMaxPowerOut(Connection c,float load=0)=>new PowerRange(0,Limit);
        public override float GetConnectionPowerOut(Connection c,float power,PowerRange range,float load)=>Math.Clamp(load-power,0,Limit);
    }
}
