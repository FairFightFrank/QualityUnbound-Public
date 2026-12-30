using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

// Exercise native calls with either the test assembly or the shipped plugin.
public static class GenericHookTests
{
    const BindingFlags F=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static readonly List<string> results=new();
    static T Bare<T>()=>(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static FieldInfo Field(Type t,string n){for(;t!=null;t=t.BaseType){var f=t.GetField(n,F|BindingFlags.DeclaredOnly);if(f!=null)return f;}throw new Exception(n);}
    static void Set(object o,string n,object v)=>Field(o.GetType(),n).SetValue(o,v);
    static void Empty(object o,string n){var f=Field(o.GetType(),n);f.SetValue(o,Activator.CreateInstance(f.FieldType));}
    static void Check(bool ok,string label)=>results.Add((ok?"PASS: ":"FAIL: ")+label);
    static void Near(float a,float b,string label)=>Check(float.IsFinite(a)&&Math.Abs(a-b)<Math.Max(.001f,Math.Abs(b)*.0001f),label+" expected="+b+" actual="+a);
    static Item Item(string xml,int q=0){var i=(Item)typeof(NativeTests).GetMethod("Item",F).Invoke(null,new object[]{xml});i.Quality=q;return i;}
    static Item Device(int q)=>Item("<Item identifier='qu_generic_device'><Wearable/></Item>",q);
    internal static Character Person()
    {
        var c=Bare<Character>();var info=Bare<CharacterInfo>();var health=Bare<CharacterHealth>();
        foreach(var n in new[]{"statValues","wearableStatValues","wearableSkillModifiers","characterTalents","abilityResistances","Properties"})Empty(c,n);
        Empty(info,"SavedStatValues");Empty(info,"<UnlockedTalents>k__BackingField");Empty(health,"afflictions");
        Set(c,"info",info);Set(c,"<CharacterHealth>k__BackingField",health);Set(health,"Character",c);Set(health,"<MaxVitality>k__BackingField",100f);Set(health,"vitality",100f);info.Character=c;
        foreach(var n in new[]{"SpeedMultiplier","PressureProtection","PropulsionSpeedMultiplier"})c.SerializableProperties[n.ToIdentifier()]=new SerializableProperty(typeof(Character).GetProperty(n));
        Set(c,"propulsionSpeedMultiplier",1f);c.ResetSpeedMultiplier();return c;
    }
    static void Equip(Character c,InvSlotType slot,Item i)
    {
        var inv=Bare<CharacterInventory>();Set(inv,"Owner",c);Set(c,"<Inventory>k__BackingField",inv);
        var s=new Inventory.ItemSlot(inv);((List<Item>)Field(s.GetType(),"items").GetValue(s)).Add(i);Set(i,"parentInventory",inv);
        Set(inv,"capacity",1);Set(inv,"slots",new[]{s});Set(inv,"slotsByType",new Dictionary<InvSlotType,List<Inventory.ItemSlot>>{{slot,new(){s}}});Set(inv,"<SlotTypes>k__BackingField",new[]{slot});c.OnWearablesChanged();
    }
    static float Speed(Character c){c.CalculateSpeedMultiplier();return c.SpeedMultiplier;}
    static StatusEffect Effect(string extra="")=>StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' speedmultiplier='1.5' setvalue='true' "+extra+"/>")),"generic hook fixture");
    static void Apply(StatusEffect e,Item source,Character target,bool many=true,float dt=.1f)
    {if(many)e.Apply(ActionType.OnUse,dt,source,new ISerializableEntity[]{target},Microsoft.Xna.Framework.Vector2.Zero);else e.Apply(ActionType.OnUse,dt,source,(ISerializableEntity)target,Microsoft.Xna.Framework.Vector2.Zero);}
    public static string[] Probe(Assembly quality)
    {
        results.Clear();var plugin=quality.GetType("QualityUnbound.QualityPlugin",true);var config=plugin.GetField("Config",F);var old=config.GetValue(null);
        var settings=Activator.CreateInstance(quality.GetType("QualityUnbound.Settings",true));
        settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.1f);settings.GetType().GetProperty("MedicalPotencyPerQuality").SetValue(settings,.1f);settings.GetType().GetProperty("MedicalDurationPerQuality").SetValue(settings,.1f);config.SetValue(null,settings);
        var oldDurations=StatusEffect.DurationList.ToArray();StatusEffect.DurationList.Clear();var oldDelays=DelayedEffect.DelayList.ToArray();DelayedEffect.DelayList.Clear();
        try
        {
            foreach(int q in new[]{0,100,1000000})
            {
                var person=Person();var device=Device(q);var e=Effect();Apply(e,device,person);
                Near(Speed(person),1+.5f*(1+.1f*q),"Native property application Q"+q);
                Near(Convert.ToSingle(e.PropertyEffects.Single(p=>p.propertyName=="speedmultiplier").value),1.5f,"Source XML property remains unchanged Q"+q);
                var i=Item("<Item identifier='qu_generic_clothes'><Wearable><StatValue stattype='RepairSpeed' value='0.5'/><SkillModifier identifier='mechanical' value='10'/></Wearable></Item>",q);
                var w=new Wearable(i,i.Prefab.ConfigElement.GetChildElement("Wearable"));i.Components.Add(w);((Dictionary<Type,List<ItemComponent>>)Field(typeof(Item),"componentsByType").GetValue(i))[typeof(Wearable)]=new(){w};
                foreach(var slot in new[]{InvSlotType.Any,InvSlotType.LeftHand,InvSlotType.RightHand,InvSlotType.InnerClothes})
                {Equip(person,slot,i);Near(person.GetStatValue(StatTypes.RepairSpeed),slot==InvSlotType.InnerClothes?.5f*(1+.1f*q):0,"Native worn bonus "+slot+" Q"+q);person.OnWearablesChanged();Near(person.GetStatValue(StatTypes.RepairSpeed),slot==InvSlotType.InnerClothes?.5f*(1+.1f*q):0,"Repeated wearable refresh "+slot+" Q"+q);}
            }
            foreach(bool many in new[]{false,true})
            {
                StatusEffect.DurationList.Clear();var c=Person();var source=Effect("duration='10' stackable='false'");var a=Device(0);var b=Device(100);
                Apply(source,a,c,many);Apply(source,b,c,many);Near(StatusEffect.DurationList.Count,1,"Native nonstackable duration across items and Q0 to Q100 (many="+many+")");
                c.ResetSpeedMultiplier();StatusEffect.UpdateAll(.1f);Near(Speed(c),6.5f,"Refreshed duration applies latest quality through native update (many="+many+")");
                b.Quality=0;Apply(source,b,c,many);Near(StatusEffect.DurationList.Count,1,"Native nonstackable duration Q100 to Q0 (many="+many+")");
                c.ResetSpeedMultiplier();StatusEffect.UpdateAll(.1f);Near(Speed(c),1.5f,"Return to Q0 restores native payload (many="+many+")");
                StatusEffect.DurationList.Clear();source=Effect("duration='10' stackable='true'");Apply(source,a,c,many);Apply(source,b,c,many);Near(StatusEffect.DurationList.Count,2,"Explicitly stackable effects still stack (many="+many+")");
            }
            StatusEffect.DurationList.Clear();
            foreach(int first in new[]{0,100})
            {
                var c=Person();var i=Device(first);var source=Effect("interval='10'");Apply(source,i,c);c.ResetSpeedMultiplier();i.Quality=first==0?100:0;Apply(source,i,c);
                Near(Speed(c),1,"Quality change cannot bypass native interval from Q"+first);
                var second=Device(100);Apply(source,second,c);Near(Speed(c),6.5f,"Interval remains per source item from Q"+first);
                c.ResetSpeedMultiplier();Apply(source,i,c,true,11);Near(Speed(c),first==0?6.5f:1.5f,"Native interval expires normally from Q"+first);
                source=Effect("oneshot='true'");i=Device(first);c.ResetSpeedMultiplier();Apply(source,i,c);c.ResetSpeedMultiplier();i.Quality=first==0?100:0;Apply(source,i,c);Near(Speed(c),1,"Quality cannot rearm native one-shot from Q"+first);
                source=Effect("lifetime='0.25'");i=Device(first);Apply(source,i,c,true,.2f);i.Quality=first==0?100:0;c.ResetSpeedMultiplier();Apply(source,i,c,true,.1f);Near(Speed(c),1,"Quality cannot reset native lifetime from Q"+first);
            }
            var med=Item("<Item identifier='qu_generic_medicine' tags='medical'><MeleeWeapon/></Item>",100);
            var effect=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget'/>")),"medicine multiplier fixture");
            var affliction=(Affliction)typeof(NativeTests).GetMethod("Affliction",F).Invoke(null,new object[]{"qu_generic_buff",true,2f});Set(affliction.Prefab,"AffectedByAttackMultipliers",true);effect.Afflictions.Add(affliction);
            var doseMethod=quality.GetType("QualityUnbound.MedicalEffects",true).GetMethod("GetDose",F);
            foreach(float multiplier in new[]{2f,3f,.5f})
            {
                effect.AttackMultiplier=multiplier;var dose=(StatusEffect)doseMethod.Invoke(null,new object[]{effect,med});
                var delivered=(Affliction)AccessTools.Method(typeof(StatusEffect),"GetMultipliedAffliction").Invoke(dose,new object[]{dose.Afflictions[0],med,Person(),1f,false});
                Near(delivered.Strength,22*multiplier,"Native affliction calculation uses current attack multiplier "+multiplier);
            }
            Advanced(quality,settings);
            OperatingProperties(quality);
        }
        finally{StatusEffect.DurationList.Clear();StatusEffect.DurationList.AddRange(oldDurations);DelayedEffect.DelayList.Clear();DelayedEffect.DelayList.AddRange(oldDelays);config.SetValue(null,old);}
        return results.ToArray();
    }
    static void Advanced(Assembly quality,object settings)
    {
        foreach(bool many in new[]{false,true})foreach(int q in new[]{0,100})
        {
            DelayedEffect.DelayList.Clear();var c=Person();var item=Device(q);var delayed=Effect("delay='1' stackable='false'");
            Check(delayed is DelayedEffect,"Native delayed effect fixture loaded");
            Apply(delayed,item,c,many);item.Quality=q==0?100:0;Apply(delayed,item,c,many);
            Near(DelayedEffect.DelayList.Count,1,"Delayed nonstackable queue survives quality change Q"+q+" many="+many);
            DelayedEffect.Update(1.1f);Near(Speed(c),q==0?1.5f:6.5f,"Delayed native execution keeps first queued payload Q"+q+" many="+many);
            Near(DelayedEffect.DelayList.Count,0,"Native delayed queue drains normally");
        }
        StatusEffect.DurationList.Clear();
        foreach(int q in new[]{0,100})
        {
            var c=Person();var item=Device(q);var random=Effect("interval='10' randomizeinitialinterval='true'");
            Apply(random,item,c);Near(Speed(c),1,"Randomized first interval is retained at Q"+q);
            var timers=(Dictionary<Entity,float>)Field(typeof(StatusEffect),"intervalTimers").GetValue(random);
            Check(timers!=null&&timers.ContainsKey(item),"Native randomized timer belongs to original effect Q"+q);
            item.Quality=q==0?100:0;Apply(random,item,c,true,0);Near(Speed(c),1,"Quality change cannot bypass randomized initial interval Q"+q);
            Apply(random,item,c,true,11);Near(Speed(c),q==0?6.5f:1.5f,"Randomized interval eventually allows native effect Q"+q);
        }
        var person=Person();var other=Person();var source=Effect("duration='10' stackable='false' resetdurationwhenreapplied='false'");var a=Device(0);var b=Device(100);
        Apply(source,a,person,false);StatusEffect.DurationList[0].Timer=3;Apply(source,b,person,false);
        Near(StatusEffect.DurationList.Count,1,"Single-target no-refresh effects retain one timeline");Near(StatusEffect.DurationList[0].Timer,3,"Single-target no-refresh preserves remaining duration");
        person.ResetSpeedMultiplier();StatusEffect.UpdateAll(.1f);Near(Speed(person),1.5f,"Single-target no-refresh preserves original payload");
        Apply(source,b,other,false);Near(StatusEffect.DurationList.Count,2,"Different targets keep independent durations");
        var unrelated=Effect("duration='10' stackable='false'");Apply(unrelated,b,person);Near(StatusEffect.DurationList.Count,3,"Distinct effects keep independent durations");
        StatusEffect.DurationList.Clear();source=Effect("duration='10' stackable='false'");Apply(source,b,person);var active=StatusEffect.DurationList[0];active.Timer=3;
        source.Apply(ActionType.OnFailure,.1f,a,(ISerializableEntity)person,Microsoft.Xna.Framework.Vector2.Zero);
        Near(active.Timer,3,"Rejected action does not reset a duration");person.ResetSpeedMultiplier();StatusEffect.UpdateAll(.1f);Near(Speed(person),6.5f,"Rejected action does not replace quality payload");
        StatusEffect.DurationList.Clear();
        // Exercise a mixed timeline through native healing, including a tail
        // that remains after the unextended property timeline expires.
        person=Person();person.CharacterHealth.Unkillable=true;Empty(person.CharacterHealth,"matchingAfflictions");
        var damage=(Affliction)typeof(NativeTests).GetMethod("Affliction",F).Invoke(null,new object[]{"qu_generic_damage",false,9000f});
        ((System.Collections.IDictionary)Field(typeof(CharacterHealth),"afflictions").GetValue(person.CharacterHealth)).Add(damage,null);
        source=Effect("duration='10' stackable='false'");source.ReduceAffliction.Add(("qu_generic_damage".ToIdentifier(),10));
        a=Item("<Item identifier='qu_generic_med_a' tags='medical'><MeleeWeapon/></Item>",0);b=Item("<Item identifier='qu_generic_med_b' tags='medical'><MeleeWeapon/></Item>",100);
        Apply(source,a,person);StatusEffect.UpdateAll(1);Near(damage.Strength,8990,"Q0 native timed healing");
        Apply(source,b,person);Near(StatusEffect.DurationList.Count,2,"Mixed Q100 keeps one main and one beneficial timeline");
        Near(StatusEffect.DurationList.Single(d=>d.Parent.ReduceAffliction.Count==0).Timer,10,"Mixed Q100 preserves native nonbeneficial duration");
        Near(StatusEffect.DurationList.Single(d=>d.Parent.ReduceAffliction.Count>0).Timer,110,"Mixed Q100 extends only healing duration");
        StatusEffect.UpdateAll(1);Near(damage.Strength,8880,"Q100 native timed healing increases without duplicate Q0 dose");
        foreach(var entry in StatusEffect.DurationList)if(entry.Parent.ReduceAffliction.Count==0)entry.Timer=.01f;
        StatusEffect.UpdateAll(.1f);Near(StatusEffect.DurationList.Count,1,"Only beneficial tail survives native main expiry");
        Apply(source,b,person);Near(StatusEffect.DurationList.Count,2,"Reapplying during beneficial tail does not duplicate healing timeline");
        float before=damage.Strength;StatusEffect.UpdateAll(1);Near(before-damage.Strength,110,"Reapplied mixed medicine heals once per native tick");
        Apply(source,a,person);Near(StatusEffect.DurationList.Count,1,"Returning to Q0 removes separate quality supplement");
        before=damage.Strength;StatusEffect.UpdateAll(1);Near(before-damage.Strength,10,"Q0 reapplication restores native timed healing");
        StatusEffect.DurationList.Clear();
        // A server can replace the rules without changing the stored item grade.
        source=Effect();b=Device(100);person=Person();Apply(source,b,person);Near(Speed(person),6.5f,"Original rules applied at Q100");
        settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.2f);person.ResetSpeedMultiplier();Apply(source,b,person);Near(Speed(person),11.5f,"Changed rules invalidate cached payload at same grade");
        settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");settings.GetType().GetProperty("MaximumQuality").SetValue(settings,20);person.ResetSpeedMultiplier();Apply(source,b,person);Near(Speed(person),3.5f,"Capped mode limits effective property bonus to Q20");
        settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.1f);person.ResetSpeedMultiplier();Apply(source,b,person);Near(Speed(person),6.5f,"Restored local rules rebuild original Q100 payload");
    }
    static void OperatingProperties(Assembly quality)
    {
        var active=quality.GetType("QualityUnbound.QualityPlugin",true).GetField("Active",F);var prior=active.GetValue(null);
        try
        {
            foreach(var spec in new[]{(typeof(Engine),"MaxForce"),(typeof(Pump),"MaxFlow"),(typeof(Fabricator),"FabricationSpeed"),(typeof(Deconstructor),"DeconstructionSpeed"),(typeof(LightComponent),"Range"),(typeof(Sonar),"Range"),(typeof(OxygenGenerator),"GeneratedAmount"),(typeof(Repairable),"DeteriorationSpeed")})
            foreach(int q in new[]{0,100})foreach(float value in new[]{0f,-1f,100f})
            {
                var item=Item("<Item identifier='qu_generic_appliance'><"+spec.Item1.Name+"/><Powered/></Item>",q);
                var component=(ItemComponent)RuntimeHelpers.GetUninitializedObject(spec.Item1);Set(component,"item",item);
                var property=AccessTools.Property(spec.Item1,spec.Item2);property.SetValue(component,value);
                active.SetValue(null,false);float baseline=(float)property.GetValue(component);active.SetValue(null,true);
                float expected=baseline<=0?baseline:spec.Item1==typeof(Repairable)?baseline/(1+.1f*q):baseline*(1+.1f*q);
                Near((float)property.GetValue(component),expected,"Native "+spec.Item1.Name+"."+spec.Item2+" Q"+q+" input="+value);
                active.SetValue(null,false);Near((float)property.GetValue(component),baseline,"Quality getter preserves native stored value "+spec.Item1.Name+" Q"+q+" input="+value);active.SetValue(null,true);
            }
            foreach(int q in new[]{0,100})foreach(float multiplier in new[]{0f,.3f,1f,1.5f})
            {
                var item=Item("<Item identifier='qu_generic_armor'><Wearable><DamageModifier afflictiontypes='damage' damagemultiplier='"+multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)+"'/></Wearable></Item>",q);
                var armor=new Wearable(item,item.Prefab.ConfigElement.GetChildElement("Wearable"));
                float expected=multiplier<=0||multiplier>=1?multiplier:1/(1+(1/multiplier-1)*(1+.1f*q));
                Near(armor.DamageModifiers.Single().DamageMultiplier,expected,"Native armor protection/immunity/vulnerability Q"+q+" base="+multiplier);
            }
            foreach(int q in new[]{0,100})
            {
                var item=Item("<Item identifier='qu_generic_beam'><TurretAmmo/></Item>",q);
                var ammo=new TurretAmmo(item,new ContentXElement(null,XElement.Parse("<TurretAmmo><HitStatusEffect type='OnUse' target='Limb' interval='10' propulsionspeedmultiplier='2' setvalue='true'/></TurretAmmo>")));
                var c=Person();Apply(ammo.GetHitStatusEffects(ActionType.OnUse).Single(),item,c);Near(c.PropulsionSpeedMultiplier,2,"Native beam hit effect applies Q"+q);
                c.PropulsionSpeedMultiplier=1;item.Quality=q==0?100:0;Apply(ammo.GetHitStatusEffects(ActionType.OnUse).Single(),item,c);Near(c.PropulsionSpeedMultiplier,1,"Beam cache replacement preserves native hit interval Q"+q);
            }
        }
        finally{active.SetValue(null,prior);}
    }
    public static string[] Run(Assembly quality){var rows=Probe(quality);var failures=rows.Where(x=>x.StartsWith("FAIL:")).ToArray();if(failures.Length>0)throw new Exception(string.Join("\n",failures));return rows;}
}
