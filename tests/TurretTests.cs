using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

// Native launch, reload and Attack damage are real. Fixtures replace physics,
// rendering and item movement, which require an initialized graphical world.
public static partial class TurretTests
{
    const BindingFlags F=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static readonly List<string> checks=new();
    static T Bare<T>()=>(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static FieldInfo Field(Type t,string n){for(;t!=null;t=t.BaseType){var f=t.GetField(n,F|BindingFlags.DeclaredOnly);if(f!=null)return f;}throw new Exception(n);}
    static void Set(object o,string n,object v)=>Field(o.GetType(),n).SetValue(o,v);
    static void Empty(object o,string n){var f=Field(o.GetType(),n);f.SetValue(o,Activator.CreateInstance(f.FieldType));}
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);checks.Add("PASS: "+label);}
    static void Near(float a,float b,string label)=>Check(float.IsFinite(a)&&Math.Abs(a-b)<=Math.Max(.000005,Math.Abs(b)*.0001),label+" expected="+b+" actual="+a);
    static Item Item(string xml)=>(Item)typeof(NativeTests).GetMethod("Item",F).Invoke(null,new object[]{xml});
    static T Add<T>(Item i) where T:ItemComponent
    {
        var c=Bare<T>();Set(c,"item",i);Empty(c,"statusEffectLists");i.Components.Add(c);
        var types=(Dictionary<Type,List<ItemComponent>>)Field(typeof(Item),"componentsByType").GetValue(i);
        for(var t=typeof(T);typeof(ItemComponent).IsAssignableFrom(t);t=t.BaseType)types[t]=new(){c};
        return c;
    }
    static Turret Make(out Projectile projectile,string quality="")
    {
        var i=Item("<Item identifier='qu_turret_fixture'><Turret/>"+quality+"</Item>");Empty(i,"linkedTo");Set(i,"hasStatusEffectsOfType",new bool[64]);
        var t=Add<Turret>(i);Empty(t,"activeProjectiles");t.DamageMultiplier=1;t.Reload=.5f;t.PowerConsumption=1000;t.ShotsPerBurst=1;
        var round=Item("<Item identifier='qu_turret_round'><Projectile/></Item>");projectile=Add<Projectile>(round);
        Set(projectile,"<Attack>k__BackingField",new Attack(0,0,0,0,100));
        return t;
    }
    static bool Skip()=>false;
    static Harmony Environment()
    {
        var h=new Harmony("qualityunbound.tests.turret.environment");
        foreach(var method in new[]{AccessTools.Method(typeof(Item),nameof(Barotrauma.Item.Drop)),AccessTools.Method(typeof(Item),nameof(Barotrauma.Item.SetTransform)),AccessTools.Method(typeof(Item),nameof(Barotrauma.Item.UpdateTransform)),AccessTools.Method(typeof(Submarine),nameof(Submarine.PickBody)),AccessTools.Method(typeof(Turret),"TryDetermineProjectileSpeed"),AccessTools.Method(typeof(Projectile),nameof(Projectile.Use),new[]{typeof(Character),typeof(float)})})
            h.Patch(method,prefix:new HarmonyMethod(typeof(TurretTests),nameof(Skip)));
#if CLIENT
        h.Patch(AccessTools.Method(typeof(Turret),"LaunchProjSpecific"),prefix:new HarmonyMethod(typeof(TurretTests),nameof(Skip)));
#endif
        return h;
    }
    static void Launch(Turret t,Projectile p,float tinkering=0)=>AccessTools.Method(typeof(Turret),"Launch").Invoke(t,new object[]{p?.Item,null,null,tinkering});
    static void DrawPower(int q)
    {
        var t=Make(out _);t.Item.Quality=q;t.LaunchWithoutProjectile=true;t.LaunchWithoutRequiredItemsInLoaders=true;t.ProjectileCount=1;t.MaxActiveProjectiles=-1;
        var b=Add<PowerContainer>(Item("<Item identifier='qu_turret_capacitor'><PowerContainer/></Item>"));b.Capacity=100;b.MaxOutPut=120000;b.Charge=50;
        var output=Bare<Connection>();Set(output,"item",b.Item);Set(output,"IsOutput",true);Set(output,"<IsPower>k__BackingField",true);
        var input=Bare<Connection>();Set(input,"item",t.Item);Set(input,"recipients",new List<Connection>{output});Set(input,"<IsPower>k__BackingField",true);Set(t,"powerIn",input);
        var panel=Add<ConnectionPanel>(t.Item);Set(panel,"Connections",new List<Connection>{input});
        Check(t.HasPowerToShoot(),"Native capacitor check permits turret shot Q"+q);
        Check((bool)AccessTools.Method(typeof(Turret),"TryLaunch").Invoke(t,new object[]{.016f,null,false}),"Native TryLaunch succeeds Q"+q);
        Near(50-b.Charge,1000/(1+.1f*q)/3600,"Native turret shot withdraws effective capacitor energy Q"+q);
        b.Charge=0;Set(t,"reload",0f);
        Check(!t.HasPowerToShoot(),"Empty capacitor still prevents firing Q"+q);
        Check(!(bool)AccessTools.Method(typeof(Turret),"TryLaunch").Invoke(t,new object[]{.016f,null,false}),"Native TryLaunch rejects empty capacitor Q"+q);
    }
    public static void Warm()
    {
        var h=Environment();try{var t=Make(out var p);for(int n=0;n<100;n++){Launch(t,p);t.GetPowerRequiredToShoot();}}finally{h.UnpatchSelf();}
    }
    public static string[] Run(Assembly quality)
    {
        checks.Clear();var plugin=quality.GetType("QualityUnbound.QualityPlugin",true);var config=plugin.GetField("Config",F);var old=config.GetValue(null);
        var settings=Activator.CreateInstance(quality.GetType("QualityUnbound.Settings",true));settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.1f);config.SetValue(null,settings);
        var h=Environment();
        try
        {
            var t=Make(out var p);
            foreach(int q in new[]{0,20,100,1000})
            {
                DrawPower(q);
                t.Item.Quality=q;float damage=1+.05f*q,gear=1+.1f*q;Launch(t,p);
                Near(p.Attack.GetItemDamage(1),100*damage,"Native turret launch applies quality to projectile damage Q"+q);
                Near((float)Field(typeof(Turret),"reload").GetValue(t),.5f/damage,"Native turret launch sets effective cooldown Q"+q);
                Near(t.GetPowerRequiredToShoot(),1000/gear,"Actual turret capacitor power requirement Q"+q);
                Near(t.GetCurrentPowerConsumption(),0,"Turret keeps zero direct grid demand Q"+q);
                t.DelayBetweenBursts=2;t.ShotsPerBurst=2;Set(t,"shotCounter",1);Launch(t,p);
                Near((float)Field(typeof(Turret),"reload").GetValue(t),2.5f/damage,"Native burst delay follows quality Q"+q);t.ShotsPerBurst=1;
                t.MaxChargeTime=2;Near((float)AccessTools.Property(typeof(Turret),"CurrentMaxChargeTime").GetValue(t),2/damage,"Native charge time follows quality Q"+q);
                var preview=JsonDocument.Parse((string)quality.GetType("QualityUnbound.QualityTooltipApi").GetMethod("GetStatsJson").Invoke(null,new object[]{t.Item}));
                var rows=preview.RootElement.GetProperty("Rows").EnumerateArray().ToArray();
                Near(rows.Single(r=>r.GetProperty("Key").GetString()=="turret.damage").GetProperty("Value").GetSingle(),damage,"Turret tooltip matches native projectile multiplier Q"+q);
                Near(rows.Single(r=>r.GetProperty("Key").GetString()=="turret.reload").GetProperty("Value").GetSingle(),.5f/damage,"Turret tooltip matches native shot interval Q"+q);
                Near(rows.Single(r=>r.GetProperty("Key").GetString()=="turret.power").GetProperty("Value").GetSingle(),t.GetPowerRequiredToShoot(),"Turret tooltip matches actual capacitor requirement Q"+q);
                Check(!rows.Any(r=>r.GetProperty("Key").GetString()=="power.rated"),"Turret tooltip does not claim ordinary appliance demand Q"+q);
            }
            t.Item.Quality=100;p.Item.Quality=20;Launch(t,p);
            Near(p.Attack.GetItemDamage(1),1200,"Q100 turret and Q20 ammunition multiply exactly once");
            t.Item.Quality=0;Near(p.Attack.GetItemDamage(1),1200,"Already launched damage retains original turret bonus");
            t.Item.Quality=100;settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");Launch(t,p);
            Near(p.Attack.GetItemDamage(1),400,"Capped Q20 turret composes with independent Q20 ammunition");
            Near((float)Field(typeof(Turret),"reload").GetValue(t),.25f,"Capped native turret cooldown");
            Near(t.GetPowerRequiredToShoot(),1000f/3,"Capped native turret capacitor requirement");
            settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");Launch(t,p,1);
            Near(p.Attack.GetItemDamage(1),1240,"Native additive tinkering damage retained after quality");
            Near((float)Field(typeof(Turret),"reload").GetValue(t),.5f/6/1.2f,"Native tinkering reload retained after quality");
            var native=Make(out var np,"<Quality><QualityStat stattype='FirepowerMultiplier' value='0.1'/><QualityStat stattype='FiringRateMultiplier' value='0.2'/></Quality>");native.Item.Quality=20;Launch(native,np);
            Near(np.Attack.GetItemDamage(1),300,"Modded native turret damage coefficient takes precedence");
            Near((float)Field(typeof(Turret),"reload").GetValue(native),.1f,"Modded native turret speed coefficient takes precedence");
            settings.GetType().GetProperty("ExcludedIdentifiers").SetValue(settings,new[]{"qu_turret_fixture"});quality.GetType("QualityUnbound.GradeStore").GetMethod("ClearRules",F).Invoke(null,null);Launch(t,p);
            Near((float)Field(typeof(Turret),"reload").GetValue(t),.5f,"Excluded turret keeps native cooldown");Near(t.GetPowerRequiredToShoot(),1000,"Excluded turret keeps native firing cost");
        }
        finally{h.UnpatchSelf();config.SetValue(null,old);quality.GetType("QualityUnbound.GradeStore").GetMethod("ClearRules",F).Invoke(null,null);}
        return checks.ToArray();
    }
}
