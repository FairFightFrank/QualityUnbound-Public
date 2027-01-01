using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using QualityUnbound;

public static partial class NativeTests
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static readonly List<string> Results=new List<string>();
    static T Bare<T>()=>(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static FieldInfo Field(Type type,string name)
    {
        for(;type!=null;type=type.BaseType){var f=type.GetField(name,Flags|BindingFlags.DeclaredOnly);if(f!=null)return f;}
        throw new Exception("Fixture field missing: "+name);
    }
    static void Set(object instance,string name,object value)=>Field(instance.GetType(),name).SetValue(instance,value);
    static void Empty(object instance,string name){var field=Field(instance.GetType(),name);field.SetValue(instance,Activator.CreateInstance(field.FieldType));}
    static void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);Results.Add("PASS: "+label);}
    static void Near(float actual,float expected,string label)=>Check(Math.Abs(actual-expected)<Math.Max(.0001f,Math.Abs(expected)*.00001f),label+"; expected="+expected+", observed="+actual);
    static Item Item(string xml)
    {
        var x=XElement.Parse(xml);var item=Bare<Item>();var prefab=Bare<ItemPrefab>();
        Set(prefab,"Identifier",((string)x.Attribute("identifier")).ToIdentifier());Set(prefab,"tags",ImmutableHashSet.CreateRange(((string)x.Attribute("tags")??"").Split(',').Select(s=>s.ToIdentifier())));
        Set(prefab,"health",100f);Set(prefab,"maxStackSize",8);Set(prefab,"name",(LocalizedString)"Quality test fixture");Set(prefab,"<ConfigElement>k__BackingField",new ContentXElement(null,x));
        foreach(var field in typeof(ItemPrefab).GetFields(Flags))
            if(!field.IsStatic&&field.FieldType.IsGenericType&&field.FieldType.GetGenericTypeDefinition()==typeof(ImmutableArray<>))field.SetValue(prefab,field.FieldType.GetField("Empty").GetValue(null));
        Set(item,"Prefab",prefab);Set(item,"condition",100f);Set(item,"<MaxCondition>k__BackingField",100f);
        Set(item,"healthMultiplier",1f);Set(item,"conditionMultiplierCampaign",1f);Set(item,"maxRepairConditionMultiplier",1f);
        foreach(var n in new[]{"components","componentsByType","allPropertyObjects","tags","<SerializableProperties>k__BackingField"})Empty(item,n);
        Set(item,"OwnInventories",ImmutableArray<ItemInventory>.Empty);((IList)Field(typeof(Item),"allPropertyObjects").GetValue(item)).Add(item);
        if(x.Element("Quality")!=null){var q=new Quality(item,new ContentXElement(null,x.Element("Quality")));item.Components.Add(q);((IDictionary)Field(typeof(Item),"componentsByType").GetValue(item))[typeof(Quality)]=new List<ItemComponent>{q};Set(item,"qualityComponent",q);}
        item.RecalculateConditionValues();
        return item;
    }
    static Affliction Affliction(string id,bool buff,float strength)
    {
        var prefab=Bare<AfflictionPrefab>();Set(prefab,"Identifier",id.ToIdentifier());Set(prefab,"AfflictionType",id.ToIdentifier());
        Set(prefab,"MaxStrength",10000f);Set(prefab,"IsBuff",buff);
        Set(prefab,"constructor",typeof(Affliction).GetConstructor(new[]{typeof(AfflictionPrefab),typeof(float)}));
        Empty(prefab,"periodicEffects");Empty(prefab,"effects");
        var affliction=Bare<Affliction>();Set(affliction,"Prefab",prefab);Set(affliction,"<Identifier>k__BackingField",id.ToIdentifier());Set(affliction,"_strength",strength);Set(affliction,"_nonClampedStrength",-1f);
        return affliction;
    }
    static void PureRules()
    {
        var c=new Settings();c.Validate();
        foreach(var pair in new[]{(100f,0),(119f,0),(120f,1),(140f,2),(200f,5)})Check(Rules.SkillBonus(pair.Item1)==pair.Item2,"20-point crafting threshold at "+pair.Item1);
        Check(Rules.AddGrade(int.MaxValue,1)==int.MaxValue,"Grade overflow stays within documented storage");
        c.Mode="Capped";Check(Rules.Effective(100,c)==20,"Capped default is Q20");c.Mode="Unlimited";Check(Rules.Effective(100,c)==100,"Unlimited retains Q100");
        Near(Rules.Factor(.03f,100),4,"Q100 medical factor has no gameplay cap");Near(Rules.Factor(.03f,1000),31,"Q1000 medical factor continues growing");
        Near(Rules.ImproveCost(2,.05f,100),1f/3,"Intervals improve without becoming negative");
        var samples=new Queue<double>(new[]{.05,.2,.2,.8});Check(Rules.RollLoot(3,()=>samples.Dequeue())==6,"Deterministic rare-loot chain preserves base grade");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='steel' tags='ore'><Holdable/></Item>"),c).Eligible,"Raw material excluded");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='steel' category='Material' tags='scrapcannonammo,alloymaterial'><Holdable/></Item>"),c).Eligible,"Steel remains excluded despite native scrapcannon ammo tag");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='steel' category='Material' tags='scrapcannonammo,alloymaterial'><Holdable/><Projectile hitscan='true'><Attack itemdamage='2'/></Projectile></Item>"),c).Eligible,"Actual steel scrap-cannon projectile component does not defeat raw-material exclusion");
        Check(ItemRule.FromXml(XElement.Parse("<Item identifier='custom_shell' category='Material'><Holdable/><Projectile/></Item>"),c).Eligible,"Dedicated projectile ammunition still qualifies in a modded Material category");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='uraniumore' tags='ore'><LightComponent/><LevelResource/><Holdable/></Item>"),c).Eligible,"Glowing ores remain excluded despite light and level-resource components");
        Check(ItemRule.FromXml(XElement.Parse("<Item identifier='med' tags='chem,medical'><MeleeWeapon/></Item>"),c).Medical,"Usable chemical medicine remains eligible");
    }
    static void NativeQuality()
    {
        var item=Item("<Item identifier='qu_tool' tags='tool'><RepairTool/><Quality><QualityStat stattype='RepairSpeed' value='0.1'/><QualityStat stattype='Condition' value='0.1'/></Quality></Item>");
        foreach(int q in new[]{0,1,2,3,5,10,20,100})
        {
            item.Quality=q;Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),q*.1f,"Native repair contribution Q"+q);
            Check(item.Quality==Math.Min(q,3),"Native wire projection remains bounded at Q"+q);
        }
        item.Quality=0;item.Condition=50;item.Quality=5;
        Near(item.MaxCondition,150,"Native condition capacity actually grows at Q5");Near(item.Condition,75,"Quality change preserves half-used condition");
        var xml=new XElement("Item");GradeStore.Write(item,xml);Check((int)xml.Attribute("qualityunboundq")==5,"Custom save record retains Q5");
        var second=Item("<Item identifier='qu_tool' tags='tool'><RepairTool/><Quality><QualityStat stattype='Condition' value='0.1'/></Quality></Item>");second.Condition=50;
        GradeStore.Read(second,xml);Near(second.ConditionPercentage,50,"Custom load preserves remaining fraction");Check(GradeStore.Stored(second)==5,"Custom load restores full Q");
        QualityPlugin.Config.Mode="Capped";QualityPlugin.Config.MaximumQuality=20;GradeStore.Store(item,100);Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),2,"Capped effects use Q20");Check(GradeStore.Stored(item)==100,"Switching mode preserves stored Q100");QualityPlugin.Config.Mode="Unlimited";
        var material=Item("<Item identifier='steel' tags='ore'><Holdable/></Item>");material.Quality=100;var mx=new XElement("Item");GradeStore.Write(material,mx);Check(!mx.HasAttributes,"Excluded material acquires no mod record");
        var gun=Item("<Item identifier='qu_gun' tags='weapon'><RangedWeapon/><Quality><QualityStat stattype='FirepowerMultiplier' value='0.1'/></Quality></Item>");gun.Quality=5;
        Near(gun.GetQualityModifier(Quality.StatType.FirepowerMultiplier),.5f,"Native gun damage coefficient retained once");Near(gun.GetQualityModifier(Quality.StatType.FiringRateMultiplier),.25f,"Missing firing speed gains its own effect");
        var slot=new Inventory.ItemSlot(null);((List<Item>)Field(typeof(Inventory.ItemSlot),"items").GetValue(slot)).Add(item);GradeStore.Store(item,5);GradeStore.Store(second,10);Check(!slot.CanBePut(second,true),"Native stack path rejects different extended grades");
    }
    static float observedRange;
    static bool RecordRange(float range){observedRange=range;return false;}
    static bool SkipBlastVisuals()=>false;
    static void BlastRanges(Item restored)
    {
        // Observe the radius passed by the real explosion to character damage.
        // No world, visuals or characters are needed in the test process.
        var probe=new Harmony("qu.tests.blast");
        var previous=GameMain.GameScreen;
        try
        {
            var visuals=AccessTools.Method(typeof(Explosion),"ExplodeProjSpecific");
            if(visuals!=null)probe.Patch(visuals,prefix:new HarmonyMethod(typeof(NativeTests),nameof(SkipBlastVisuals)));
            probe.Patch(AccessTools.Method(typeof(Explosion),"DamageCharacters"),prefix:new HarmonyMethod(typeof(NativeTests),nameof(RecordRange)));
            var screen=Bare<GameScreen>();
            AccessTools.Field(typeof(GameMain),"GameScreen").SetValue(null,screen);
#if CLIENT
            Set(screen,"cam",Bare<Camera>());
#endif
            void Fire(Item source,float range,float damage,string label,float baseRange=750,float baseDamage=10)
            {
                observedRange=float.NaN;
                var explosion=new Explosion(baseRange,0,0,0,baseDamage){CameraShakeRange=1};
                explosion.Explode(Microsoft.Xna.Framework.Vector2.Zero,source,null);
                Near(observedRange,range,label+" actual blast radius");
                Near(explosion.Attack.GetItemDamage(1),damage,label+" actual item damage");
            }
            Fire(restored,750,10*(1+.1f*500002),"Reloaded Q500002 grenade");
            // Use the installed game's coefficients, radii and item damage.
            XElement Definition(string file,string id)=>XElement.Load(System.IO.Path.Combine(
                Environment.GetEnvironmentVariable("QU_TEST_GAME"),"Content","Items","Weapons",file))
                .Elements("Item").Single(e=>(string)e.Attribute("identifier")==id);
            var nuclearXml=Definition("railgun.xml","nuclearshell");
            var nuclear=Item(nuclearXml.ToString());nuclear.Quality=100;
            var primary=nuclearXml.Descendants("Explosion").First(e=>e.Attribute("itemdamage")!=null);
            AmmoEffects.Snapshot(null,nuclear,null);
            Fire(nuclear,1500,6000,"Q100 nuclear railgun shell primary",
                (float)primary.Attribute("range"),(float)primary.Attribute("itemdamage"));
            var fragXml=Definition("weapons.xml","fraggrenade");
            var frag=Item(fragXml.ToString());frag.Quality=14;
            var blast=fragXml.Descendants("Explosion").First(e=>e.Attribute("itemdamage")!=null);
            float baseRange=(float)blast.Attribute("range"),baseDamage=(float)blast.Attribute("itemdamage");
            var effect=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnBroken' target='This'/>")),"frag preview");
            Set(effect,"explosions",new List<Explosion>{new Explosion(baseRange,0,0,0,baseDamage)});
            var throwable=Bare<Throwable>();Set(throwable,"item",frag);
            Set(throwable,"statusEffectLists",new Dictionary<ActionType,List<StatusEffect>>{{ActionType.OnBroken,new List<StatusEffect>{effect}}});
            frag.Components.Add(throwable);
            foreach(bool scaling in new[]{false,true})
            {
                QualityPlugin.Config.EnableExplosionRadiusScaling=scaling;
                Fire(frag,scaling?1800:750,1200,"Legendary +10 frag scaling="+scaling,baseRange,baseDamage);
                var radius=EffectiveStats.Read(frag).Rows.Single(r=>r.Key=="blast.0.radius");
                Near((float)radius.Value,observedRange,"Frag tooltip matches measured range");
#if CLIENT
                Check(QualityPresentation.Stats(frag).Contains("Explosion Radius")==scaling,"Frag radius bonus visibility follows rule");
#endif
            }
            QualityPlugin.Config.EnableExplosionRadiusScaling=false;
            var shell=Item("<Item identifier='qu_oversized_shell'><Projectile/><Quality><QualityStat stattype='ExplosionDamage' value='0.15'/><QualityStat stattype='ExplosionRadius' value='0.1'/></Quality></Item>");
            var launcher=Item("<Item identifier='qu_test_launcher'><Turret/><Quality><QualityStat stattype='ExplosionRadius' value='0.05'/></Quality></Item>");
            var projectile=Bare<Projectile>();Set(projectile,"item",shell);projectile.Launcher=launcher;
            shell.Components.Add(projectile);
            ((IDictionary)Field(typeof(Item),"componentsByType").GetValue(shell))[typeof(Projectile)]=new List<ItemComponent>{projectile};
            Fire(shell,750,10,"Q0 shell");
            shell.Quality=100;launcher.Quality=20;
            AmmoEffects.Snapshot(null,shell,null);
            Fire(shell,750,160,"Q100 shell plus Q20 launcher by default");
            QualityPlugin.Config.EnableExplosionRadiusScaling=true;
            AmmoEffects.Snapshot(null,shell,null);
            Fire(shell,9000,160,"Q100 shell plus Q20 launcher opted in");
        }
        finally
        {
            QualityPlugin.Config.EnableExplosionRadiusScaling=false;
            AccessTools.Field(typeof(GameMain),"GameScreen").SetValue(null,previous);
            probe.UnpatchSelf();
        }
    }
    static void ExplosiveFuses()
    {
        const string xml="<Item identifier='qu_fuse' tags='handgrenade'><Throwable><StatusEffect type='OnBroken' target='This'><Explosion range='750'/></StatusEffect></Throwable><ItemComponent><StatusEffect type='OnActive' target='This' condition='-24'/></ItemComponent><Quality><QualityStat stattype='ExplosionDamage' value='0.1'/><QualityStat stattype='ExplosionRadius' value='0.1'/></Quality></Item>";
        var grenade=Item(xml);
        foreach(int q in new[]{1,12,500002})
        {
            grenade.Quality=q;
            Near(grenade.MaxCondition,100,"Grenade fuse capacity stays native at Q"+q);
            Near(grenade.GetQualityModifier(Quality.StatType.ExplosionDamage),.1f*q,"Native explosion damage continues scaling at Q"+q);
            Near(grenade.GetQualityModifier(Quality.StatType.ExplosionRadius),0,"Native explosion radius stays at base by default at Q"+q);
            QualityPlugin.Config.EnableExplosionRadiusScaling=true;
            Near(grenade.GetQualityModifier(Quality.StatType.ExplosionRadius),.1f*q,"Opt-in restores native radius scaling at Q"+q);
            QualityPlugin.Config.EnableExplosionRadiusScaling=false;
        }
        grenade.Condition=40;var saved=new XElement("Item");GradeStore.Write(grenade,saved);
        var restored=Item(xml);restored.Condition=40;GradeStore.Read(restored,saved);
        Near(restored.GetQualityModifier(Quality.StatType.ExplosionRadius),0,"Restored explosive keeps base radius");
        Near(restored.GetQualityModifier(Quality.StatType.ExplosionDamage),50000.2f,"Restored explosive keeps damage");
        BlastRanges(restored);
        Near(restored.Condition,40,"Grade restoration retains a partially burned native fuse");
        Check(GradeStore.Stored(restored)==500002,"Fuse correction preserves the full stored quality");
        var untagged=Item("<Item identifier='qu_custom_explosive'><Holdable><StatusEffect type='OnUse' target='This' condition='-100'/><StatusEffect type='OnBroken'><Explosion range='100'/></StatusEffect></Holdable></Item>");
        untagged.Quality=100;Near(untagged.MaxCondition,100,"Untagged condition-triggered mod explosive receives no added durability");
        var scripted=Item("<Item identifier='qu_scripted_grenade' tags='handgrenade'><Throwable/></Item>");
        scripted.Quality=100;Near(scripted.MaxCondition,100,"Hand-grenade tag protects fuses defined outside XML explosions");
        var explicitNative=Item("<Item identifier='qu_custom_native_fuse' tags='handgrenade'><Throwable/><Quality><QualityStat stattype='Condition' value='0.1'/></Quality></Item>");
        explicitNative.Quality=5;Near(explicitNative.MaxCondition,150,"An explicit third-party native condition coefficient remains authoritative");
        var machine=Item("<Item identifier='qu_exploding_machine'><Repairable/><Reactor><StatusEffect type='InWater' target='This' condition='-0.5'/><StatusEffect type='OnBroken'><Explosion range='100'/></StatusEffect></Reactor></Item>");
        machine.Quality=5;Near(machine.MaxCondition,125,"Machinery that explodes when destroyed keeps its added durability");
        var tank=Item("<Item identifier='qu_exploding_tank' tags='oxygensource'><Holdable><StatusEffect type='OnFire' target='This' condition='-1'/><StatusEffect type='OnBroken'><Explosion range='100'/></StatusEffect></Holdable></Item>");
        tank.Quality=5;Near(tank.MaxCondition,125,"Consumable resource capacity remains distinct from an explosive fuse");
    }
    static void ConditionPolicy()
    {
        foreach(string component in new[]{"RangedWeapon","MeleeWeapon","Wearable","PowerContainer","ItemContainer","Projectile"})
        {
            var item=Item("<Item identifier='qu_plain_"+component+"'><"+component+"/></Item>");item.Quality=100;
            Near(item.MaxCondition,100,"No blanket condition bonus on "+component);
        }
        foreach(string tag in new[]{"reactorfuel","weldingtoolfuel","oxygensource","mobilebattery","batterycell"})
        {
            var resource=Item("<Item identifier='qu_resource_"+tag+"' tags='"+tag+"'><Holdable/></Item>");resource.Condition=40;resource.Quality=20;
            Near(resource.MaxCondition,200,"Condition capacity for "+tag);
            Near(resource.ConditionPercentage,40,"Quality retains remaining resource fraction for "+tag);
        }
        var mobileCell=Item("<Item identifier='qu_native_mobile_cell' tags='mobilebattery'><Holdable/><Quality><QualityStat stattype='Condition' value='0.1'/></Quality></Item>");mobileCell.Quality=20;
        Near(mobileCell.MaxCondition,300,"Native mobile-battery capacity extends its existing ten-percent coefficient");
        var feed=Item("<Item identifier='qu_feed' tags='ammobox'><ItemContainer><StatusEffect type='OnUse' target='This' condition='-5'/></ItemContainer></Item>");feed.Quality=20;
        Near(feed.MaxCondition,200,"Magazine/feed condition represents usable ammunition charges");
        var light=Item("<Item identifier='qu_flare'><Throwable/><LightComponent><StatusEffect type='OnActive' target='This' condition='-1'/></LightComponent></Item>");light.Quality=20;
        Near(light.MaxCondition,200,"A consumable light retains useful burn-time capacity");
        var opted=Item("<Item identifier='qu_custom_capacity' tags='qualityunbound_conditioncapacity'><ItemContainer/></Item>");opted.Quality=20;
        Near(opted.MaxCondition,200,"Explicit capacity tag supports custom useful condition pools");
        var disabled=Item("<Item identifier='qu_disabled_condition' tags='QUALITYUNBOUND_NOCONDITION,qualityunbound_conditioncapacity'><Throwable/><Quality><QualityStat stattype='Condition' value='0.1'/><QualityStat stattype='ExplosionDamage' value='0.2'/></Quality></Item>");disabled.Quality=100;
        Near(disabled.MaxCondition,100,"Case-insensitive no-condition tag overrides native and added quality condition");
        Near(disabled.GetQualityModifier(Quality.StatType.ExplosionDamage),20,"Condition opt-out retains independent explosion quality bonuses");
        foreach(string tag in new[]{"explosive","qualityunbound_explosive"})
        {
            var bomb=Item("<Item identifier='qu_tagged_bomb' tags='weldingtoolfuel,qualityunbound_conditioncapacity,"+tag+"'><Throwable/></Item>");bomb.Quality=100;
            Near(bomb.MaxCondition,100,"Explosive marker takes priority over inherited fuel/capacity tags: "+tag);
        }
        var inferred=Item("<Item identifier='qu_inferred_fuelbomb' tags='weldingtoolfuel'><Holdable><StatusEffect type='OnUse' target='This' condition='-100'/><StatusEffect type='OnBroken'><Explosion range='50'/></StatusEffect></Holdable></Item>");inferred.Quality=100;
        Near(inferred.MaxCondition,100,"An XML detonation trigger takes priority over an inherited fuel tag");
        var machine=Item("<Item identifier='qu_machine' damagedbyprojectiles='true'><Engine/></Item>");machine.Quality=20;
        Near(machine.MaxCondition,200,"Explicitly damageable health receives a useful durability bonus");
        var indestructible=Item("<Item identifier='qu_indestructible' indestructible='true' damagedbyprojectiles='true'><Engine/></Item>");indestructible.Quality=20;
        Near(indestructible.MaxCondition,100,"Indestructible equipment receives no added health pool");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='qu_ore' tags='ore,qualityunbound_conditioncapacity'><Holdable/></Item>"),QualityPlugin.Config).Eligible,"Capacity opt-in cannot override material exclusion");
    }
    static void Ammo()
    {
        var box=Item("<Item identifier='qu_box' tags='coilgunammo,ammobox'><ItemContainer/></Item>");
        var round=Item("<Item identifier='qu_round' tags='coilgunammo'><Projectile/></Item>");
        var attack=new Attack(0,0,0,0,100);attack.DamageMultiplier=1;
        foreach(int q in new[]{0,3,5,10,100}){box.Quality=q;AmmoEffects.Snapshot(attack,round,box);Near(attack.GetItemDamage(1),100+5*q,"Actual Attack.GetItemDamage from Q"+q+" source");}
        box.Quality=5;round.Quality=3;AmmoEffects.Snapshot(attack,round,box);Near(attack.GetItemDamage(1),125,"Q5 box and Q3 round contribute once");box.Quality=100;Near(attack.GetItemDamage(1),125,"In-flight snapshot ignores later box changes");
        var backpack=Item("<Item identifier='qu_bag' tags='bag'><ItemContainer/></Item>");backpack.Quality=100;round.Quality=0;AmmoEffects.Snapshot(attack,round,backpack);Near(attack.GetItemDamage(1),100,"Ordinary container confers no ammunition bonus");
        var explosion=new Attack(0,0,0,0,100);explosion.DamageMultiplier=1;Near(explosion.GetItemDamage(1),100,"Separate secondary attack remains unchanged");
        attack.DamageMultiplier=2;box.Quality=5;AmmoEffects.Snapshot(attack,round,box);Near(attack.GetItemDamage(1),250,"Independent launcher multiplier composes once");
        var syringe=Item("<Item identifier='qu_syringe' tags='medical'><Projectile/></Item>");syringe.Quality=100;
        AmmoEffects.Snapshot(attack,syringe,box);Near(attack.GetItemDamage(1),200,"Medical projectiles do not gain an ammunition damage multiplier");
        Near(AmmoEffects.BlastFactor(syringe),1,"Medical projectiles do not gain blast damage");
        box.Quality=100;round.Quality=0;var frozen=AmmoEffects.Snapshot(attack,round,box);
        Near(AmmoEffects.BlastFactor(round),6,"Q100 feed supplies secondary explosion damage");
        box.Quality=0;round.Quality=500;
        Near(AmmoEffects.BlastFactor(round),6,"Explosion keeps launch quality after feed and projectile change");
        var native=Item("<Item identifier='qu_native_shell'><Projectile/><Quality><QualityStat stattype='ExplosionDamage' value='0.15'/><QualityStat stattype='ExplosionRadius' value='0.1'/></Quality></Item>");
        QualityPlugin.Config.EnableExplosionRadiusScaling=true;
        native.Quality=100;AmmoEffects.Snapshot(new Attack(0,0,0,0,100),native,null);
        Near(AmmoEffects.BlastFactor(native),1,"Existing native explosive coefficient suppresses added blast multiplier");
        Near(AmmoEffects.ExplosionModifier(native,Quality.StatType.ExplosionDamage),15,"Native explosive coefficient extends once to Q100");
        native.Quality=0;
        Near(AmmoEffects.ExplosionModifier(native,Quality.StatType.ExplosionDamage),15,"Native explosive damage is frozen at launch");
        Near(AmmoEffects.ExplosionModifier(native,Quality.StatType.ExplosionRadius),10,"Existing native blast radius is frozen at launch");
        var child=Item("<Item identifier='qu_fragment'><Projectile/></Item>");
        AmmoEffects.Inherit(child,frozen);var component=Bare<Projectile>();Set(component,"item",child);Set(component,"<Attack>k__BackingField",new Attack(0,0,0,0,100));
        AccessTools.Method(typeof(AmmoEffects),"BeforeUse").Invoke(null,new object[]{component});
        Near(component.Attack.GetItemDamage(1),600,"Spawned continuation receives frozen parent damage before Use");
        Near(AmmoEffects.BlastFactor(child),6,"Spawned explosive continuation retains quality");
        var customChild=Item("<Item identifier='qu_custom_fragment'><PropelledProjectile/><Quality><QualityStat stattype='FirepowerMultiplier' value='0.3'/><QualityStat stattype='ExplosionDamage' value='0.2'/><QualityStat stattype='ExplosionRadius' value='0.1'/></Quality></Item>");
        AmmoEffects.Inherit(customChild,frozen);Set(component,"item",customChild);AccessTools.Method(typeof(AmmoEffects),"BeforeUse").Invoke(null,new object[]{component});
        Near(component.Attack.GetItemDamage(1),3100,"Spawned modded projectile preserves its own native damage coefficient");
        Near(AmmoEffects.BlastFactor(customChild),1,"Spawned native explosion avoids a second ammunition factor");
        Near(AmmoEffects.ExplosionModifier(customChild,Quality.StatType.ExplosionDamage),20,"Spawned native explosion coefficient uses inherited quality");
        Near(AmmoEffects.ExplosionModifier(customChild,Quality.StatType.ExplosionRadius),10,"Spawned native radius coefficient uses inherited quality");
        QualityPlugin.Config.EnableExplosionRadiusScaling=false;
        Near(AmmoEffects.ExplosionModifier(native,Quality.StatType.ExplosionRadius),0,"Frozen shell follows disabled radius rule");
        Near(AmmoEffects.ExplosionModifier(customChild,Quality.StatType.ExplosionRadius),0,"Frozen child follows disabled radius rule");
        AmmoEffects.Inherit(customChild,frozen);
        Near(AmmoEffects.ExplosionModifier(customChild,Quality.StatType.ExplosionDamage),20,"Child still inherits damage with radius disabled");
        Near(AmmoEffects.ExplosionModifier(customChild,Quality.StatType.ExplosionRadius),0,"New child has no radius bonus by default");
        var beamItem=Item("<Item identifier='qu_beam' category='Material'><TurretAmmo/></Item>");beamItem.Quality=100;
        Check(GradeStore.Rule(beamItem).Ammunition&&GradeStore.Rule(beamItem).Eligible,"TurretAmmo component identifies finished ammunition without tags");
        var beam=new TurretAmmo(beamItem,new ContentXElement(null,XElement.Parse("<TurretAmmo StructureFixAmountMultiplier='2'><HitStatusEffect type='OnUse' target='Limb' interval='0.1'/></TurretAmmo>")));
        var source=((List<StatusEffect>)Field(typeof(TurretAmmo),"hitStatusEffects").GetValue(beam))[0];source.AttackMultiplier=2;
        var effect=beam.GetHitStatusEffects(ActionType.OnUse).Single();
        Near(effect.AttackMultiplier,12,"Native beam effect composes existing multiplier with Q100 once");
        Near(source.AttackMultiplier,2,"Beam quality leaves original hit effect unchanged");
        Check(ReferenceEquals(effect,beam.GetHitStatusEffects(ActionType.OnUse).Single()),"Repeated beam hits retain native interval and duration identity");
        Near(beam.StructureFixAmountMultiplier,12,"Beam wall work scales with the same ammunition quality");
        beamItem.Quality=0;
        Check(ReferenceEquals(source,beam.GetHitStatusEffects(ActionType.OnUse).Single()),"Q0 beam uses original effect");
        Near(effect.AttackMultiplier,12,"Prior beam hit retains its quality snapshot");
        QualityPlugin.Config.Mode="Capped";QualityPlugin.Config.MaximumQuality=20;box.Quality=100;round.Quality=0;AmmoEffects.Snapshot(attack,round,box);
        Near(AmmoEffects.BlastFactor(round),2,"Capped mode also limits explosive ammunition to effective Q20");QualityPlugin.Config.Mode="Unlimited";
    }
    static void Medicine()
    {
        var source=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' duration='10'/>")),"medicine fixture");
        source.ReduceAffliction.Add(("qu_damage".ToIdentifier(),10));
        foreach(int q in new[]{1,5,20,100,1000})
        {
            var dose=MedicalEffects.Prepare(source,q);float factor=1+.03f*q;
            Near(dose.ReduceAffliction[0].ReduceAmount,10*factor,"Medical healing payload Q"+q);
            Near(dose.Duration,10*factor,"Native StatusEffect duration Q"+q);
            var duration=new DurationListElement(dose,null,Array.Empty<ISerializableEntity>(),dose.Duration,null);Near(duration.Timer,10*factor,"Actual duration timer starts at scaled value Q"+q);
            var damage=Affliction("qu_damage",false,9000);var health=Bare<CharacterHealth>();health.Unkillable=true;Empty(health,"afflictions");Empty(health,"matchingAfflictions");((IDictionary)Field(typeof(CharacterHealth),"afflictions").GetValue(health)).Add(damage,null);
            health.ReduceAfflictionOnAllLimbs("qu_damage".ToIdentifier(),dose.ReduceAffliction[0].ReduceAmount);
            Near(damage.Strength,9000-10*factor,"Actual CharacterHealth healing reduces damage at Q"+q);
        }
        Near(source.ReduceAffliction[0].ReduceAmount,10,"Medical source definition never mutated");Near(source.Duration,10,"Source duration never mutated");
        var beneficial=Affliction("qu_buff",true,2);var harmful=Affliction("qu_harm",false,3);
        source.Afflictions.Add(beneficial);source.Afflictions.Add(harmful);
        var mixed=MedicalEffects.Prepare(source,100);
        Near(MedicalEffects.Prepared(mixed).Benefits.Afflictions[0].Strength,8,"Mixed dose splits scaled beneficial affliction payload");
        Near(mixed.Afflictions[0].Strength,3,"Mixed dose leaves harmful affliction payload unchanged");
        Near(mixed.Duration,10,"Mixed dose keeps harmful duration native");
        Near(MedicalEffects.Prepared(mixed).Benefits.Duration,40,"Mixed dose extends only beneficial duration");
        var buff=Affliction("qu_timed_buff",true,10000);BuffEffects.Mark(buff,4,4);buff.Strength=40000;
        Near(buff.Strength,40000,"Native buff Strength setter accepts quality-scaled maximum");
        Near(BuffEffects.Limit(10000,buff),40000,"Buff maximum grows with medicine quality");
        var attackResult=new AttackResult(new List<Affliction>{buff},null,new List<DamageModifier>(),1f);
        Near(BuffEffects.Get(attackResult.Afflictions[0]).Potency,4,"Native AttackResult clone retains medicine potency metadata");
        QualityPlugin.Config.ExperimentalDisableEffectCaps=true;buff.Strength=80000;
        Near(buff.Strength,80000,"Experimental switch removes per-grade native buff stacking limit");
        QualityPlugin.Config.ExperimentalDisableEffectCaps=false;
        Near(beneficial.Strength,2,"Cloned dose leaves original beneficial affliction unchanged");
        Near(harmful.Strength,3,"Cloned dose leaves original harmful affliction unchanged");
    }
    static void Skills()
    {
        var skill=new Skill("mechanical".ToIdentifier(),99);
        skill.IncreaseSkill(2,false);Near(skill.Level,100,"Quality alone leaves ordinary skill gains capped");
        var veteran=new Skill("mechanical".ToIdentifier(),140);
        veteran.IncreaseSkill(1,false);Near(veteran.Level,140,"Quality alone leaves a high skill intact");
        Check(Rules.SkillBonus(veteran.Level)==2,"High skills from saves or other mods still boost crafting");
#if CLIENT
        var folder=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"qu-notice-"+Guid.NewGuid().ToString("N"));
        var marker=System.IO.Path.Combine(folder,"seen");
        try
        {
            Check(SkillNotice.Needed(marker),"First launch without Skills Unbound needs a notice");
            SkillNotice.Acknowledge(marker);
            Check(System.IO.File.Exists(marker)&&!SkillNotice.Needed(marker),"Notice dismissal is persisted locally");
        }
        finally
        {
            System.IO.File.Delete(marker);
            if(System.IO.Directory.Exists(folder))System.IO.Directory.Delete(folder);
        }
#endif
    }
    static void Poisons()
    {
        var c=QualityPlugin.Config;
        Check(ItemRule.FromXml(XElement.Parse("<Item identifier='mod_poison' tags='qualityunbound_poison'><MeleeWeapon><StatusEffect type='OnUse' target='UseTarget'><Affliction identifier='x' amount='1'/></StatusEffect></MeleeWeapon></Item>"),c).Poison,"Modded poisons can opt in with a tag");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='mod_poison' tags='poison,qualityunbound_nopoison'><MeleeWeapon/></Item>"),c).Poison,"Poison opt-out takes precedence");
        Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='toxic_ore' category='Material' tags='poison,ore'><Holdable/></Item>"),c).Eligible,"Poison tag alone does not enable raw crafting materials");
        var item=Item("<Item identifier='qu_poison' tags='chem,poison,syringe' useinhealthinterface='true'><MeleeWeapon/><Projectile/></Item>");
        var source=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' duration='10'/>")),"poison fixture");
        var harm=Affliction("qu_poisoning",false,20);Set(harm.Prefab,"MaxStrength",100f);source.Afflictions.Add(harm);
        var getDose=AccessTools.Method(typeof(MedicalEffects),"GetDose");
        foreach(int q in new[]{0,1,20,100,1000})
        {
            item.Quality=q;var dose=(StatusEffect)getDose.Invoke(null,new object[]{source,item});
            if(q==0){Check(dose==null,"Q0 poison uses native effect unchanged");continue;}
            float f=1+.03f*q;
            Near(dose.Afflictions[0].Strength,20*f,"Poison delivered dose Q"+q);
            Near(dose.Duration,10*f,"Poison application duration Q"+q);
            Near(PoisonEffects.Get(dose.Afflictions[0]).Duration,f,"Poison dose captures persistence Q"+q);
            var copied=dose.Afflictions[0].CreateMultiplied(1,dose.Afflictions[0]);
            Near(PoisonEffects.Get(copied).Duration,f,"Native affliction copy retains poison persistence Q"+q);
            copied.Strength=100000;Near(copied.Strength,100,"Poison native strength cap remains Q"+q);
            c.ExperimentalDisableEffectCaps=true;copied.Strength=200000;Near(copied.Strength,100,"Medicine uncap switch never uncaps poison Q"+q);c.ExperimentalDisableEffectCaps=false;
            Near(PoisonEffects.Decay(-.25f,copied),-.25f/f,"Natural poison recovery slows Q"+q);
            Near(PoisonEffects.Decay(2,copied),2,"Positive poison progression stays native Q"+q);
            var result=new AttackResult(new List<Affliction>{copied},null,new List<DamageModifier>(),1f);
            Near(PoisonEffects.Get(result.Afflictions[0]).Duration,f,"Native attack clone retains poison persistence Q"+q);
            var health=Bare<CharacterHealth>();health.Unkillable=true;Empty(health,"afflictions");Empty(health,"matchingAfflictions");((IDictionary)Field(typeof(CharacterHealth),"afflictions").GetValue(health)).Add(copied,null);
            health.ReduceAfflictionOnAllLimbs("qu_poisoning".ToIdentifier(),10);Near(copied.Strength,90,"Treatment reduction is not weakened Q"+q);
            copied.SetStrength(0);Check(PoisonEffects.Get(copied)==null,"Full cure clears poison persistence Q"+q);
            copied.Strength=5;Near(PoisonEffects.Decay(-.25f,copied),-.25f,"Later ordinary exposure recovers normally Q"+q);
        }
        Near(harm.Strength,20,"Poison source payload unchanged");Near(source.Duration,10,"Poison source duration unchanged");Near(harm.Prefab.MaxStrength,100,"Shared poison definition cap unchanged");
        item.Quality=100;c.Mode="Capped";c.MaximumQuality=20;var capped=(StatusEffect)getDose.Invoke(null,new object[]{source,item});Near(capped.Afflictions[0].Strength,32,"Capped poison uses effective Q20");Check(GradeStore.Stored(item)==100,"Capped poison retains full stored Q100");c.Mode="Unlimited";
        var beneficial=Affliction("qu_poison_secondary_buff",true,2);source.Afflictions.Add(beneficial);source.ReduceAffliction.Add(("qu_damage".ToIdentifier(),5));
        var mixed=MedicalEffects.Prepare(source,4,4,true);var extra=MedicalEffects.Prepared(mixed).Benefits;
        Near(extra.Duration,40,"Mixed poison extends only poison timeline");Near(extra.Afflictions[0].Strength,80,"Mixed poison strengthens harmful payload");Near(mixed.Duration,10,"Mixed poison ancillary timeline stays native");Near(mixed.Afflictions[0].Strength,2,"Mixed poison ancillary buff stays native");Near(mixed.ReduceAffliction[0].ReduceAmount,5,"Mixed poison healing is not amplified");Check(extra.ReduceAffliction.Count==0,"Poison extended timeline does not repeat healing");
        var impact=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnImpact' target='UseTarget'/>")),"impact fixture");var stun=Affliction("qu_impact",false,.1f);Set(stun.Prefab,"AfflictionType",AfflictionPrefab.StunType);impact.Afflictions.Add(stun);
        Check(getDose.Invoke(null,new object[]{impact,item})==null,"Incidental syringe impact stun is unchanged");
        impact.Afflictions.Add(harm);var poisonImpact=(StatusEffect)getDose.Invoke(null,new object[]{impact,item});Near(poisonImpact.Afflictions[0].Strength,.1f,"Modded impact poison preserves incidental stun");Near(poisonImpact.Afflictions[1].Strength,80,"Modded impact poison payload gains quality");
        var shot=AmmoEffects.Snapshot(new Attack(0,0,0,0,1,0),item,null);Near(shot.Factor,1,"Poison syringe is not multiplied again by ammunition quality");
#if CLIENT
        var tooltip=QualityPresentation.Stats(item);Check(tooltip.Contains("Poison Dose")&&tooltip.Contains("Poison Duration")&&!tooltip.Contains("Beneficial Effect"),"Poison tooltip uses poison-specific green stat rows");
#endif
    }
    static void NetworkProtocol()
    {
        var root=System.IO.Directory.CreateTempSubdirectory("qu-package-");
        try
        {
            string local=System.IO.Path.Combine(root.FullName,"LocalMods","QualityUnbound");
            string dev=System.IO.Path.Combine(root.FullName,"LocalMods","QualityUnboundDev");
            string installed=System.IO.Path.Combine(root.FullName,"WorkshopMods","Installed","123456");
            string FileFor(string folder,string side)=>System.IO.Path.Combine(folder,"bin",side,"QualityUnbound.dll");
            foreach(string folder in new[]{local,dev,installed})
            foreach(string side in new[]{"Client","Server"})
            {
                string path=FileFor(folder,side);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                System.IO.File.WriteAllText(path,side);
            }
            string expected=SyncService.PackageHash(local);
            Check(SyncService.PackageHash(installed)==expected,"Workshop and local package IDs agree without C# sources");
            Check(QualityPlugin.SettingsDirectory(installed)==System.IO.Path.Combine("Data","Mods","QualityUnbound")&&
                QualityPlugin.SettingsDirectory(local)==QualityPlugin.SettingsDirectory(installed),"Workshop and publisher data stay outside uploaded folders");
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dev,"CSharp"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(dev,"Config.json"),"{}");
            Check(QualityPlugin.SettingsDirectory(dev)==dev&&SyncService.PackageHash(dev)==expected,"Development config is preserved and excluded from matching");
            Check(QualityPlugin.SettingsDirectory(local)==QualityPlugin.SettingsDirectory(installed),"Sibling development preferences remain private");
            foreach(string side in new[]{"Client","Server"})
            {
                string path=FileFor(installed,side);
                System.IO.File.AppendAllText(path," changed");
                Check(SyncService.PackageHash(installed)!=expected,"Different "+side+" binary changes package identity");
                System.IO.File.Delete(path);
                bool rejected=false;
                try{SyncService.PackageHash(installed);}catch(System.IO.FileNotFoundException){rejected=true;}
                Check(rejected,"Missing "+side+" binary fails package check");
                System.IO.File.WriteAllText(path,side);
            }
        }
        finally{root.Delete(true);}
        string nonce=new string('a',32),life=new string('b',32);
        var row=new SyncService.Record{Kind="item",Id=100,Prefab="morphine",Nonce=nonce,Life=life,Revision=3,Grade=100,Condition=40};
        var packet=new SyncService.Packet{Kind="state",Records=new List<SyncService.Record>{row}};
        var decoded=System.Text.Json.JsonSerializer.Deserialize<SyncService.Packet>(System.Text.Json.JsonSerializer.Serialize(packet));
        Check(SyncService.Valid(decoded)&&decoded.Records[0].Grade==100,"JSON wire roundtrip preserves Q100 above vanilla range");
        Check(SyncService.AcceptRecord(row,nonce,life,2),"Newer authoritative entity revision accepted");
        Check(!SyncService.AcceptRecord(row,nonce,life,4),"Out-of-order entity revision rejected");
        Check(!SyncService.AcceptRecord(row,new string('c',32),life,2),"Reused local entity ID with old nonce rejected");
        Check(!SyncService.AcceptRecord(row,nonce,new string('d',32),2),"Old server entity lifetime rejected");
        row.Condition=float.NaN;Check(!SyncService.Valid(packet),"Nonfinite network condition rejected");row.Condition=40;
        row.Grade=-1;Check(!SyncService.Valid(packet),"Negative network grade rejected");row.Grade=100;
        row.Buffs.Add(new SyncService.Buff{Id="haste",Limb=-1,Strength=13020,Potency=31,DurationFactor=31,Remaining=930});
        Check(SyncService.Valid(packet),"Q1000 buff payload accepts actual extended strength and duration");
        row.Buffs[0].Potency=float.PositiveInfinity;Check(!SyncService.Valid(packet),"Nonfinite network medicine potency rejected");
        row.Buffs[0]=new SyncService.Buff{Poison=true,Id="cyanidepoisoning",Limb=-1,Strength=100,Potency=1,DurationFactor=31,Remaining=0};
        decoded=System.Text.Json.JsonSerializer.Deserialize<SyncService.Packet>(System.Text.Json.JsonSerializer.Serialize(packet));
        Check(SyncService.Valid(decoded)&&decoded.Records[0].Buffs[0].Poison&&decoded.Records[0].Buffs[0].DurationFactor==31,"Poison metadata wire roundtrip keeps bounded strength separate from persistence");
        row.Buffs[0].DurationFactor=float.NaN;Check(!SyncService.Valid(packet),"Nonfinite poison persistence rejected");
    }
    public static string[] Run()
    {
        Results.Clear();QualityPlugin.Config=new Settings();PureRules();NetworkProtocol();
        PowerTests.WarmMachineryConsumers();
        var harmony=new Harmony("qualityunbound.tests.runtime");
        try{QualityPlugin.Install(harmony);QualityPlugin.Active=true;PackageIdentity();MenuSettings();DiagnosticLogging(harmony);Results.AddRange(PowerTests.Run(typeof(QualityPlugin).Assembly));Results.AddRange(GenericHookTests.Run(typeof(QualityPlugin).Assembly));Results.AddRange(UpgradeKitTests.Run(typeof(QualityPlugin).Assembly,Environment.GetEnvironmentVariable("QU_TEST_PACKAGE")??Environment.CurrentDirectory));NativeQuality();ExplosiveFuses();ConditionPolicy();Ammo();Medicine();Poisons();Skills();Cybernetics();Foods();
#if CLIENT
            Presentation();DetailedTooltipEffects();
#endif
        }
        finally{QualityPlugin.Active=false;harmony.UnpatchSelf();GradeStore.Clear();AmmoEffects.Clear();MedicalEffects.Clear();}
        return Results.ToArray();
    }
    static void Foods()
    {
        var original=QualityPlugin.Config;
        try
        {
            QualityPlugin.Config=new Settings{FoodPotencyPerQuality=.1f,FoodDurationPerQuality=.2f,MedicalPotencyPerQuality=.5f,MedicalDurationPerQuality=.7f};
            var food=Item("<Item identifier='qu_meal' tags='fooditem,mixedfooditem' useinhealthinterface='true'><Holdable/></Item>");
            Check(GradeStore.Rule(food).Food,"Cooked meals use food settings");
            Check(!GradeStore.Rule(food).Additions.Contains("Condition"),"Eating condition is not increased");
            Check(!ItemRule.FromXml(XElement.Parse("<Item identifier='raw' tags='fooditem,rawfishitem' useinhealthinterface='true'><Holdable/></Item>"),QualityPlugin.Config).Eligible,"Raw edible ingredients stay excluded");
            Check(ItemRule.FromXml(XElement.Parse("<Item identifier='modmeal' tags='qualityunbound_food'><Holdable/></Item>"),QualityPlugin.Config).Food,"Explicit cooked-food opt-in supports modded meals");
            var source=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' duration='5'/>")),"food fixture");
            var nourishment=Affliction("qu_nourished",true,6);Set(nourishment.Prefab,"MaxStrength",100f);
            var band=new AfflictionPrefab.Effect(new ContentXElement(null,XElement.Parse("<Effect minstrength='0' maxstrength='100' strengthchange='-0.08' minskillmultiplier='1' maxskillmultiplier='1.1'><StatValue stattype='MaximumHealthMultiplier' minvalue='0' maxvalue='0.15'/></Effect>")),"food band");
            ((IList)Field(typeof(AfflictionPrefab),"effects").GetValue(nourishment.Prefab)).Add(band);Set(nourishment,"activeEffectDirty",true);source.Afflictions.Add(nourishment);
            foreach(int q in new[]{20,100})
            {
                food.Quality=q;float p=1+.1f*q,d=1+.2f*q;
                var dose=(StatusEffect)AccessTools.Method(typeof(MedicalEffects),"GetDose").Invoke(null,new object[]{source,food});
                Near(dose.Afflictions[0].Strength,6*p,"Food dose uses separate potency Q"+q);
                Near(dose.Duration,5,"Food delivery stays five seconds Q"+q);
                Near(BuffEffects.Get(dose.Afflictions[0]).Duration,d,"Food buff captures separate persistence Q"+q);
                var actual=dose.Afflictions[0].CreateMultiplied(1,dose.Afflictions[0]);actual.Strength=(30-.08f*5/d)*p;
                var rows=EffectiveStats.Medicine(food,new[]{source});
                Near((float)rows.Single(r=>r.Key.EndsWith(".health")).Value,actual.GetStatValue(StatTypes.MaximumHealthMultiplier)*100,"Food health preview matches native buff getter Q"+q);
                Near((float)rows.Single(r=>r.Key.EndsWith(".skills")).Value,(actual.GetSkillMultiplier()-1)*100,"Food skill preview matches native buff getter Q"+q);
                Near((float)rows.Single(r=>r.Key.EndsWith(".remaining")).Value,actual.Strength/(.08f*p/d),"Food fade preview uses actual quality decay Q"+q);
            }
            QualityPlugin.Config.Mode="Capped";food.Quality=100;
            var capped=(StatusEffect)AccessTools.Method(typeof(MedicalEffects),"GetDose").Invoke(null,new object[]{source,food});Near(capped.Afflictions[0].Strength,18,"Capped food uses Q20 settings");
            Near(FoodEffects.ChefQuality(2100),20,"NPC chef respects capped mode");QualityPlugin.Config.Mode="Unlimited";
            Near(FoodEffects.ChefQuality(0),0,"Unskilled chef Q0");Near(FoodEffects.ChefQuality(50),1,"Farming50 native quality tier");Near(FoodEffects.ChefQuality(75),2,"Farming75 native quality tier");Near(FoodEffects.ChefQuality(500),22,"Farming500 extends quality past masterwork");
            Near(FoodEffects.ChefQuality(3000),147,"Farming3000 cooking quality");
            Near(FoodEffects.ChefQuality(1000000),49997,"Farming1000000 cooking quality");
            var stock=new FoodOutposts.Stock();stock.Add(0,2);stock.Add(100,5);stock.Fit(5);Near(stock.Whole().GetValueOrDefault(100),5,"Offscreen consumption uses ordinary meals first");stock.Fit(3.5);Near(stock.Whole().GetValueOrDefault(100),3,"Fractional outpost resources retain whole graded portions");stock.Add(20,2);Near(stock.Whole().GetValueOrDefault(20),2,"Distinct NPC batches retain distinct grades");
        }
        finally{QualityPlugin.Config=original;MedicalEffects.Clear();GradeStore.ClearRules();}
    }
    static void Cybernetics()
    {
        var before=QualityPlugin.Config;QualityPlugin.Config=new Settings{EquipmentPerQuality=.1f};
        try
        {
            var limb=Item("<Item identifier='qu_cyber_limb'><Wearable/><SwappableProsthetic/></Item>");
            Check(GradeStore.Rule(limb).Prosthetic,"Native swappable component identifies tagless modded prosthetics");
            var tool=Item("<Item identifier='qu_cyber_driver' tags='electricalrepairtool'><Holdable/></Item>");
            var jet=Item("<Item identifier='qu_cyber_jet'><Propulsion force='-150'/></Item>");
            var fuel=Item("<Item identifier='qu_cyber_fuel' tags='weldingtoolfuel'><Holdable/></Item>");fuel.Quality=3;
            Check(GradeStore.Rule(tool).Eligible,"Built-in wrench/screwdriver remain functional without a MeleeWeapon");
            var type=typeof(Item).Assembly.GetType("Barotrauma.SwappableProsthetic");
            var swap=(ItemComponent)Activator.CreateInstance(type,new object[]{limb,limb.Prefab.ConfigElement.GetChildElement("SwappableProsthetic")});
            limb.Components.Add(swap);Set(swap,"linkedItems",new List<Item>{tool,jet,fuel});
            AccessTools.Method(type,"InitializeLinkedItems").Invoke(swap,null);
            foreach(int q in new[]{0,20,100,500002})
            {
                limb.Quality=q;Near(GradeStore.Stored(tool),q,"Built-in full quality follows limb Q"+q);
                Near(tool.GetQualityModifier(Quality.StatType.RepairSpeed),.05f*q,"Built-in machine tool modifier Q"+q);
                Near(GradeStore.Stored(fuel),3,"Fuel does not inherit prosthetic quality Q"+q);
            }
            limb.Quality=100;QualityPlugin.Config.Mode="Capped";QualityPlugin.Config.MaximumQuality=20;ProstheticEffects.Refresh(limb);
            Near(GradeStore.Stored(tool),100,"Capped mode preserves full inherited grade");Near(tool.GetQualityModifier(Quality.StatType.RepairSpeed),1,"Capped mode limits the inherited effect");
            var xml=new XElement("Item");GradeStore.Write(tool,xml);Near((int)xml.Attribute("qualityunboundq"),100,"Capped built-in serialization retains full grade");
            QualityPlugin.Config.Mode="Unlimited";Near(tool.GetQualityModifier(Quality.StatType.RepairSpeed),5,"Removing cap restores inherited effect without regrading");
            var thrust=new Propulsion(jet,new ContentXElement(null,XElement.Parse("<Propulsion force='-150' fixedforce='0,32' maxvelocity='5'/>")));jet.Components.Add(thrust);
            Near(thrust.Force,-1650,"Prosthetic thrust scales magnitude while preserving direction");Near(thrust.FixedForce.Y,352,"Prosthetic fixed lift scales");Near(thrust.MaxVelocity,55,"Prosthetic speed limit scales");
            var cutter=Bare<RepairTool>();Set(cutter,"item",jet);cutter.LevelWallFixAmount=-20;cutter.TargetForce=50;jet.Components.Add(cutter);
            Near(cutter.LevelWallFixAmount,-120,"Cybernetic terrain cutting native value scales");Near(cutter.TargetForce,300,"Cybernetic native target push scales");
            Near((float)EffectiveStats.Read(jet).Rows.Single(r=>r.Key=="tool.terrain").Value,120,"Terrain tooltip matches native work");
            var ordinary=Item("<Item identifier='qu_ordinary_scooter'><Propulsion/></Item>");ordinary.Quality=100;
            var normalThrust=new Propulsion(ordinary,new ContentXElement(null,XElement.Parse("<Propulsion force='150'/>")));Near(normalThrust.Force,150,"Cybernetics patch leaves unrelated propulsion unchanged");
#if CLIENT
            var eyes=Item("<Item identifier='qu_cyber_eyes' tags='prosthetic'><Wearable/><StatusHUD/></Item>");eyes.Quality=100;
            var sensor=new StatusHUD(eyes,new ContentXElement(null,XElement.Parse("<StatusHUD range='3000' thermalgoggles='true'/>")));eyes.Components.Add(sensor);
            Near(sensor.Range,33000,"Thermal overlay native range getter uses cybernetic quality");
            Near((float)EffectiveStats.Read(eyes).Rows.Single(r=>r.Key=="sensor.range").Value,330,"Thermal tooltip agrees with native detection range in metres");
            QualityPlugin.Config.Mode="Capped";Near(sensor.Range,9000,"Thermal native range obeys Q20 cap");QualityPlugin.Config.Mode="Unlimited";
            var preview=DetailedTooltips.Render(EffectiveStats.Read(limb),true);Check(preview.Contains("Built-in:")&&preview.Contains("Machine repair speed"),"Shift details include actual built-in tool stats");
#endif
        }
        finally{QualityPlugin.Config=before;ProstheticEffects.Clear();}
    }
#if CLIENT
    public static string[] CheckMoreInfoWriters(string[] descriptions)
    {
        var output=new List<string>();
        for(int i=0;i<descriptions.Length;i++)
        {
            bool medicine=i%2==0;
            var preview=new EffectiveStats.Preview{Medicine=medicine,Combat=!medicine};
            string retained=DetailedTooltips.AdaptMoreInfo(descriptions[i],preview,true,out string reference);
            if(!retained.Contains("Buy: 100")||!retained.Contains("Recipe: opium")||string.IsNullOrEmpty(reference)||retained.Contains("2 type")||retained==descriptions[i])
                throw new Exception("Actual More Info writer output was not adapted: "+i);
            if(DetailedTooltips.AdaptMoreInfo(descriptions[i],preview,false,out _)!=descriptions[i])throw new Exception("Disabled MID integration changed text");
            output.Add("PASS: actual More Info "+(medicine?"medicine":"weapon")+" writer "+(i<2?"English":"localized")+" keeps metadata and separates base stats");
        }
        return output.ToArray();
    }
    static void DetailedTooltipEffects()
    {
        var before=QualityPlugin.Config;
        QualityPlugin.Config=new Settings{MedicalPotencyPerQuality=.1f,MedicalDurationPerQuality=.1f,EquipmentPerQuality=.1f};
        try
        {
            var med=Item("<Item identifier='qu_tooltip_med' tags='medical'><MeleeWeapon/></Item>");
            var source=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnSuccess' target='UseTarget' duration='20'/>")),"tooltip dose");
            source.ReduceAffliction.Add(("qu_damage".ToIdentifier(),2));source.Afflictions.Add(Affliction("qu_overdose",false,1));
            var component=Bare<MeleeWeapon>();Set(component,"item",med);Set(component,"statusEffectLists",new Dictionary<ActionType,List<StatusEffect>>{{ActionType.OnSuccess,new List<StatusEffect>{source}}});med.Components.Add(component);
            ((IDictionary)Field(typeof(Item),"componentsByType").GetValue(med))[typeof(MeleeWeapon)]=new List<ItemComponent>{component};
            int timers=StatusEffect.DurationList.Count;
            foreach(int q in new[]{0,1,20,100,1000,int.MaxValue})
            {
                med.Quality=q;
                var preview=EffectiveStats.Read(med);var heal=preview.Rows.Single(r=>r.Label.EndsWith("recovery"));var harm=preview.Rows.Single(r=>r.Label.EndsWith("dose"));
                var dose=MedicalEffects.Prepare(source,Rules.Factor(.1f,q),Rules.Factor(.1f,q));var benefits=MedicalEffects.Prepared(dose).Benefits;
                Near((float)heal.Value,benefits.ReduceAffliction[0].ReduceAmount,"Tooltip healing matches prepared native payload Q"+q);
                Near((float)heal.Duration,benefits.Duration,"Tooltip duration matches beneficial native timeline Q"+q);
                Near((float)harm.Value,dose.Afflictions[0].Strength,"Tooltip overdose matches unchanged native payload Q"+q);
                Near((float)harm.Duration,dose.Duration,"Tooltip side-effect duration stays at 20 seconds Q"+q);
                var damage=Affliction("qu_damage",false,9000);var health=Bare<CharacterHealth>();health.Unkillable=true;Empty(health,"afflictions");Empty(health,"matchingAfflictions");((IDictionary)Field(typeof(CharacterHealth),"afflictions").GetValue(health)).Add(damage,null);
                health.ReduceAfflictionOnAllLimbs("qu_damage".ToIdentifier(),benefits.ReduceAffliction[0].ReduceAmount);
                Check(Math.Abs((9000-damage.Strength)-Math.Min(9000,(float)heal.Value))<.001f,"Displayed healing agrees with native health reduction Q"+q+" (within float precision)");
                var rich=RichString.Rich(DetailedTooltips.Render(preview,true));
                Check(!rich.SanitizedValue.Contains("NaN")&&!rich.SanitizedValue.Contains("Infinity"),"Detailed tooltip remains finite Q"+q);
            }
            Check(StatusEffect.DurationList.Count==timers,"Reading detailed tooltips never starts a treatment timer");
            Near(source.Duration,20,"Detailed tooltip preserves shared status duration");Near(source.ReduceAffliction[0].ReduceAmount,2,"Detailed tooltip preserves shared medicine strength");
            QualityPlugin.Config.Mode="Capped";QualityPlugin.Config.MaximumQuality=20;med.Quality=100;
            // Store preserves a grade across a mode change, like an existing save.
            QualityPlugin.Config.Mode="Unlimited";med.Quality=100;QualityPlugin.Config.Mode="Capped";
            var capped=EffectiveStats.Read(med);Near((float)capped.Rows[0].Value,6,"Detailed tooltip uses effective Q20 for stored Q100");Near((float)capped.Rows[0].Duration,60,"Detailed tooltip capped duration is 60 seconds");
            QualityPlugin.Config.Mode="Unlimited";
            const string generated="Flavor. [id: ‖color:gui.white‖qu_tooltip_med‖end‖]\nBuy: 100\nRecipe: opium\n‖color:gui.green‖Success (20 sec):‖end‖ damage -2\nFailure (20 sec): damage -1.25";
            string original=generated;var displayed=DetailedTooltips.Compose(med,generated,false,true);
            Check(displayed.Contains("Buy: 100")&&displayed.Contains("Recipe: opium"),"MID recipe and price information survives integration");
            Check(!displayed.Contains("damage -2")&&!displayed.Contains("Success (20 sec)"),"MID static medical numbers are replaced rather than shown as effective");
            Check(displayed.Contains("2 -> ‖color:gui.green‖22/s for 20 -> 220 s"),"MID integration displays original and effective Q100 healing and duration");
            Check(original==generated,"MID shared description is never rewritten");
            Check(DetailedTooltips.AdaptMoreInfo(generated,capped,false,out _)==generated,"MID absent/disabled leaves unrelated descriptions alone");
            Check(DetailedTooltips.AdaptMoreInfo("Handwritten Success (20 sec): custom",capped,true,out _).StartsWith("Handwritten"),"MID adapter preserves unrecognized handwritten text");
            med.Quality=20;var other=DetailedTooltips.Compose(med,generated,false,true);
            Check(other.Contains("6/s for 20 -> 60 s")&&displayed.Contains("22/s for 20 -> 220 s"),"Two instances/grades do not share stale effective descriptions");
            var failure=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnFailure' target='UseTarget' duration='20'/>")),"tooltip failure");failure.ReduceAffliction.Add(("qu_damage".ToIdentifier(),1.25f));
            ((Dictionary<ActionType,List<StatusEffect>>)Field(typeof(ItemComponent),"statusEffectLists").GetValue(component)).Add(ActionType.OnFailure,new List<StatusEffect>{failure});
            var outcomes=EffectiveStats.Read(med);
            Check(!DetailedTooltips.Render(outcomes,false).Contains("Failed use")&&DetailedTooltips.Render(outcomes,true).Contains("3.75/s for 20 -> 60 s"),"Shift expands correctly scaled failure outcomes");
            var poison=Item("<Item identifier='qu_tooltip_poison' tags='poison'><MeleeWeapon><StatusEffect><Affliction identifier='cyanidepoisoning'/></StatusEffect></MeleeWeapon></Item>");poison.Quality=100;
            var pe=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnSuccess' target='UseTarget'/>")),"poison tooltip");var pa=Affliction("qu_poison",false,11);Set(pa.Prefab,"MaxStrength",100f);pe.Afflictions.Add(pa);
            var pr=EffectiveStats.Medicine(poison,new[]{pe}).Single();Near((float)pr.Value,121,"Poison tooltip reports delivered dose before the native cap");Check(pr.Note.Contains("severity cap 100")&&pr.Note.Contains("recovery ÷11"),"Poison tooltip distinguishes dose, cap, and recovery");Check(!pr.Rate&&pr.Duration==0,"Instant poison is not incorrectly labeled as a one-second treatment");
            var round=Item("<Item identifier='qu_tooltip_round'><Projectile/></Item>");var feed=Item("<Item identifier='qu_tooltip_feed' tags='ammobox'><ItemContainer/></Item>");feed.Quality=100;
            var shot=AmmoEffects.PreviewShot(round,feed);var attack=new Attack(0,0,0,20,50,100);
            Near(attack.GetItemDamage(1),50,"Ammo tooltip snapshot has no effect on attack state");
            AmmoEffects.Snapshot(attack,round,feed);Near(attack.GetItemDamage(1),50*shot.Factor,"Ammo preview factor matches actual patched native damage");
            Near(AmmoEffects.BlastFactor(round),shot.BlastFactor,"Ammo preview blast factor matches actual launch snapshot");
            var armor=Item("<Item identifier='qu_tooltip_armor'><Wearable><DamageModifier afflictiontypes='damage' damagemultiplier='0.3'/></Wearable></Item>");
            var wearable=new Wearable(armor,armor.Prefab.ConfigElement.GetChildElement("Wearable"));armor.Components.Add(wearable);((IDictionary)Field(typeof(Item),"componentsByType").GetValue(armor))[typeof(Wearable)]=new List<ItemComponent>{wearable};armor.Quality=20;
            var protection=EffectiveStats.Read(armor).Rows.Single(r=>r.Key.StartsWith("armor."));
            Near((float)protection.BaseValue.Value,70,"Protection tooltip shows base 70 percent");Near((float)protection.Value,87.5f,"Protection tooltip shows effective 87.5 percent at Q20");
            Near(100*(1-wearable.DamageModifiers.Single().DamageMultiplier),(float)protection.Value,"Protection tooltip agrees with actual native damage modifier");
            Check(DetailedTooltips.Render(EffectiveStats.Read(armor),false).Contains("70 -> ‖color:gui.green‖87.5 %"),"Protection comparison shows base and effective numbers without redundant gains");
            var independent=DetailedTooltips.Compose(med,"Ordinary description.",false,false);
            Check(independent.Contains("6/s for 20 -> 60 s"),"Full numerical comparisons work by default with More Info absent");
            var compact=new EffectiveStats.Preview();
            compact.Rows.Add(new EffectiveStats.Row{Key="light.range",Label="Light range",BaseValue=150,Value=945,Unit="px",Note="when active"});
            compact.Rows.Add(new EffectiveStats.Row{Key="light.range",Label="Light range",BaseValue=150,Value=945,Unit="px",Note="when active"});
            compact.Rows.Add(new EffectiveStats.Row{Key="glow",Label="Decorative glow",BaseValue=0,Value=0,Unit="px"});
            compact.Rows.Add(new EffectiveStats.Row{Key="tool.work",Label="Hull repair",BaseValue=4,Value=25.2,Unit="/s",Note="before skill and talents"});
            compact.Rows.Add(new EffectiveStats.Row{Key="medical.1",Label="Conditional treatment",BaseValue=0,Value=0,Duration=10,Hint="per update",Group="OnSuccess (conditional)"});
            var clean=RichString.Rich(DetailedTooltips.Render(compact,false));
            Check(clean.SanitizedValue.Contains("Light range: 150 -> 945 px")&&clean.SanitizedValue.Split("Light range:").Length==2,"Repeated identical component rows collapse with a font-safe separator");
            Check(!clean.SanitizedValue.Contains("Decorative glow")&&!clean.SanitizedValue.Contains("(+")&&!clean.SanitizedValue.Contains("Q0"),"Default tooltip omits zero glow, redundant gains and explanatory header");
            Check(clean.SanitizedValue.Contains("Hull repair: 4 -> 25.2/s")&&!clean.SanitizedValue.Contains("before skill")&&DetailedTooltips.Render(compact,true).Contains("before skill and talents"),"Compact default rows retain qualifications in Shift details");
            Check(clean.SanitizedValue.Contains("conditional")&&clean.SanitizedValue.Contains("per update"),"Essential conditions and timing remain visible in compact tooltips");
            compact.Rows.Add(new EffectiveStats.Row{Key="light.range",Label="Light range",BaseValue=200,Value=1260,Unit="px",Note="when active"});
            Check(DetailedTooltips.Render(compact,false).Contains("1,260"),"Different component values are not removed as duplicates");
            var crowbar=Item("<Item identifier='qu_tooltip_crowbar'><MeleeWeapon/><Quality><QualityStat stattype='StrikingPowerMultiplier' value='0.1'/></Quality></Item>");
            var melee=Bare<MeleeWeapon>();Set(melee,"item",crowbar);Set(melee,"statusEffectLists",new Dictionary<ActionType,List<StatusEffect>>());
            var hit=new Attack(new ContentXElement(null,XElement.Parse("<Attack duration='0.5' itemdamage='8' structuredamage='8'/>")),"tooltip melee",crowbar);
            Set(melee,"originalAttack",hit);crowbar.Components.Add(melee);crowbar.Quality=999;
            var hitRow=EffectiveStats.Read(crowbar).Rows.Single(r=>r.Key=="Per hit.item");
            Near((float)hitRow.Value,hit.GetItemDamage(1)*(1+crowbar.GetQualityModifier(Quality.StatType.StrikingPowerMultiplier)),"Melee tooltip matches native one-hit damage evaluation");
            Check(!hitRow.Rate&&hitRow.Group=="Per hit","Melee swing window is not mislabeled as damage per second");
            var haste=Affliction("qu_tooltip_haste",true,420);Set(haste.Prefab,"MaxStrength",600f);
            var band=new AfflictionPrefab.Effect(new ContentXElement(null,XElement.Parse("<Effect minstrength='0' maxstrength='600' strengthchange='-1' minspeedmultiplier='1' maxspeedmultiplier='1.35'><StatValue stattype='SwimmingSpeed' minvalue='0' maxvalue='0.3'/></Effect>")),"tooltip buff");
            ((IList)Field(typeof(AfflictionPrefab),"effects").GetValue(haste.Prefab)).Add(band);Set(haste,"activeEffectDirty",true);
            var buffSource=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnSuccess' target='UseTarget' disabledeltatime='true'/>")),"tooltip buff");buffSource.Afflictions.Add(haste);
            med.Quality=100;QualityPlugin.Config.Mode="Unlimited";
            var buffRows=EffectiveStats.Medicine(med,new[]{buffSource});var actualBuff=MedicalEffects.Prepare(buffSource,11,11).Afflictions.Single();
            Near((float)buffRows.Single(r=>r.Key.EndsWith(".speed")).Value,actualBuff.GetSpeedMultiplier(),"Buff preview matches actual quality-adjusted native movement multiplier");
            Near((float)buffRows.Single(r=>r.Key.EndsWith(".SwimmingSpeed")).Value,actualBuff.GetStatValue(StatTypes.SwimmingSpeed)*100,"Buff preview matches native swimming bonus in percentage points");
            Near((float)buffRows.Single(r=>r.Key.EndsWith(".fade")).Value,4620,"Single-band buff preview reports real natural fade time");
            Check(BuffEffects.Get(haste)==null&&haste.Strength==420,"Buff preview never marks or mutates the source payload");
        }
        finally{QualityPlugin.Config=before;}
    }
    static void Presentation()
    {
        Check(QualityPresentation.Label(4).Contains("Legendary quality")&&!QualityPresentation.Label(4).Contains("+0"),"Q4 introduces Legendary without a +0 suffix");
        Check(QualityPresentation.Label(5).Contains("Legendary +1 quality"),"Q5 displays Legendary +1");
        Check(QualityPresentation.Label(12).Contains("Legendary +8 quality"),"Q12 displays Legendary +8");
        Check(QualityPresentation.Label(500002).Contains("Legendary +499,998 quality"),"Extreme quality labels retain the full tier number");
        Check(QualityPresentation.QualityName("itemname.quality12","[itemname]","Revolver\n").Value.Contains("Legendary +8"),"Fabricator/tooltip title formatter resolves extended quality");
        Check(QualityPresentation.QualityText("quality13").Value.Contains("Legendary +9"),"Fabricator bonus-roll quality label resolves extended grade");
        Check(QualityPresentation.PreviewGrade(14,0,3)==14,"Fabricator chance preview does not clamp extended rolls to Masterwork");
        var gun=Item("<Item identifier='qu_ui_revolver' tags='weapon'><RangedWeapon/><Quality><QualityStat stattype='FirepowerMultiplier' value='0.1'/></Quality></Item>");
        Set(gun,"description",".38 caliber.");gun.Quality=12;
        Set(gun.Prefab,"<UnlockedRecipeInToolTip>k__BackingField",Array.Empty<Identifier>());
        string stats=QualityPresentation.Stats(gun);
        Check(stats.Contains("‖color:gui.green‖+120%‖color:end‖ Firepower"),"Actual Q12 native firepower is rendered with green percentage and a readable label");
        Check(!stats.Contains("Multiplier")&&!stats.Contains("Quality Unbound:"),"User-facing bonuses omit internal property names and debug header");
        Check(gun.Description==".38 caliber.","Formatting does not modify or append to the game's stored item description");
        LocalizedString name="Revolver",description=".38 caliber.";
        gun.GetComponent<Quality>().AddTooltipInfo(ref name,ref description);
        Check(description.Value==".38 caliber.","Native Q3 quality rows are suppressed to avoid duplicate/wrong bonus lines");
        var rich=(RichString)AccessTools.Method(typeof(Inventory.SlotReference),"GetTooltip").Invoke(null,new object[]{gun,Array.Empty<Item>(),null});
        Check(rich.SanitizedValue.Contains("Legendary +8 quality")&&rich.SanitizedValue.Contains("+120% Firepower"),"Patched native inventory tooltip produces Legendary and the real bonus");
        Check(!rich.SanitizedValue.Contains("Masterwork")&&!rich.SanitizedValue.Contains("Quality Unbound:"),"Native tooltip no longer carries the projected Masterwork label or diagnostic block");
        Check(rich.RichTextData.HasValue&&rich.RichTextData.Value.Any(span=>span.Color.HasValue&&span.Color.Value==(Microsoft.Xna.Framework.Color)GUIStyle.Green),"Native rich-text parser resolves bonus values to vanilla green");
        var medicine=Item("<Item identifier='qu_ui_medicine' tags='medical'><MeleeWeapon/></Item>");
        Set(medicine,"description","A medicine.");Set(medicine.Prefab,"<UnlockedRecipeInToolTip>k__BackingField",Array.Empty<Identifier>());medicine.Quality=4;
        var medTooltip=(RichString)AccessTools.Method(typeof(Inventory.SlotReference),"GetTooltip").Invoke(null,new object[]{medicine,Array.Empty<Item>(),null});
        Check(medTooltip.SanitizedValue.Contains("Legendary quality")&&medTooltip.SanitizedValue.Contains("+12% Medicine Potency"),"Eligible items without a native Quality component receive the correct tier and medicine bonuses");
        Check(QualityPresentation.GradeColor(12)==GUIStyle.Orange&&QualityPresentation.GradeColor(3)==GUIStyle.ItemQualityColorMasterwork,"Legendary border is amber and Masterwork retains native purple");
        QualityPlugin.Config.Mode="Capped";QualityPlugin.Config.MaximumQuality=7;
        Check(QualityPresentation.PreviewGrade(14,0,3)==7,"Fabricator preview obeys configured quality cap");
        Check(QualityPresentation.Stats(gun).Contains("+70%")&&QualityPresentation.Stats(gun).Contains("Bonuses capped at"),"Tooltip shows effective capped bonuses while retaining the stored Legendary tier");
        QualityPlugin.Config.Mode="Unlimited";QualityPlugin.Config.MaximumQuality=20;
        var harness=Item("<Item identifier='freeholder_abyssal_cargo_harness'><Wearable><StatValue stattype='SwimmingSpeed' value='0.5'/><StatValue stattype='WalkingSpeed' value='0.25'/></Wearable></Item>");
        var wearable=new Wearable(harness,harness.Prefab.ConfigElement.GetChildElement("Wearable"));harness.Components.Add(wearable);
        ((IDictionary)Field(typeof(Item),"componentsByType").GetValue(harness))[typeof(Wearable)]=new List<ItemComponent>{wearable};harness.Quality=20;
        Check(QualityPresentation.Stats(harness).Contains("+80%‖color:end‖ Swimming Speed (while worn)")&&QualityPresentation.Stats(harness).Contains("+40%‖color:end‖ Walking Speed (while worn)"),"Harness tooltip uses total quality-scaled movement bonuses");
        var swimming=EffectiveStats.Read(harness).Rows.Single(r=>r.Key=="wearable.SwimmingSpeed");
        Near((float)swimming.BaseValue.Value,50,"Harness comparison reads its base swimming bonus");
        Near((float)swimming.Value,80,"Harness comparison reads its effective swimming bonus");
        const string baseDescription="While worn: +50% swimming speed and +25% walking speed.";
        Check(!FreeholderCompatibility.Description(harness,baseDescription).Contains("+50%"),"Graded harness tooltip removes stale fixed movement numbers");
        harness.Quality=0;Check(FreeholderCompatibility.Description(harness,baseDescription)==baseDescription,"Ungraded harness keeps its base description");
    }
#endif

    static void CheckMenuRateEffects()
    {
        var gun=Item("<Item identifier='qu_rate_gun' tags='weapon'><RangedWeapon/><Quality><QualityStat stattype='FirepowerMultiplier' value='0.1'/></Quality></Item>");
        var machine=Item("<Item identifier='qu_rate_engine'><Engine/></Item>");
        var drive=Bare<Engine>();Set(drive,"item",machine);machine.Components.Add(drive);drive.MaxForce=150;
        var med=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' duration='10'/>")),"rate medicine");
        med.ReduceAffliction.Add(("qu_damage".ToIdentifier(),10));
        var meal=Item("<Item identifier='qu_rate_meal' tags='fooditem,mixedfooditem' useinhealthinterface='true'><Holdable/></Item>");
        var food=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' duration='5'/>")),"rate food");
        food.Afflictions.Add(Affliction("qu_rate_buff",true,6));
        foreach(var (q,factor) in new[]{(0,1f),(20,1.2f),(100,2f)})
        {
            gun.Quality=q;machine.Quality=q;meal.Quality=q;
            Near(gun.GetQualityModifier(Quality.StatType.FiringRateMultiplier),factor-1,"Saved 1% added firing rate Q"+q);
            Near(gun.GetQualityModifier(Quality.StatType.FirepowerMultiplier),.1f*q,"Saved rate leaves native firepower unchanged Q"+q);
            Near(drive.MaxForce,150*factor,"Saved 1% equipment thrust Q"+q);
            if(q==0)continue;
            var dose=MedicalEffects.Prepare(med,q);
            Near(dose.ReduceAffliction[0].ReduceAmount,10*factor,"Saved 1% medicine healing Q"+q);
            var timer=new DurationListElement(dose,null,Array.Empty<ISerializableEntity>(),dose.Duration,null);
            Near(timer.Timer,10*factor,"Saved 1% medicine duration Q"+q);
            var serving=(StatusEffect)AccessTools.Method(typeof(MedicalEffects),"GetDose").Invoke(null,new object[]{food,meal});
            Near(serving.Afflictions.Single().Strength,6*factor,"Saved 1% food strength Q"+q);
            Near(BuffEffects.Get(serving.Afflictions.Single()).Duration,factor,"Saved 1% food persistence Q"+q);
        }
    }

    static void MenuSettings()
    {
        string package=Environment.GetEnvironmentVariable("QU_TEST_PACKAGE");
        var xml=XDocument.Load(System.IO.Path.Combine(package,"Config","SettingsShared.xml"));
        var entries=new Dictionary<string,Barotrauma.LuaCs.Data.ISettingBase>();
        foreach(var element in xml.Root.Element("Settings").Elements("Setting"))
        {
            var info=new Barotrauma.LuaCs.Data.ConfigInfo{InternalName=(string)element.Attribute("Name"),DataType=(string)element.Attribute("Type"),Element=element};
            Barotrauma.LuaCs.Data.ISettingBase setting=info.DataType switch
            {
                "bool"=>new Barotrauma.LuaCs.Data.SettingEntry<bool>.Factory().CreateInstance(info,null),
                "int"=>new Barotrauma.LuaCs.Data.SettingEntry<int>.Factory().CreateInstance(info,null),
                "string"=>new Barotrauma.LuaCs.Data.SettingEntry<string>.Factory().CreateInstance(info,null),
                "listString"=>new Barotrauma.LuaCs.Data.SettingList<string>.LFactory().CreateInstance(info,null),
                _=>throw new Exception("Unsupported settings fixture: "+info.DataType)
            };
            entries.Add(info.InternalName,setting);
        }
        Check(entries.Count==16,"All 16 shipped menu controls instantiate through native LuaCs setting factories");
        string path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"qu-settings-"+Guid.NewGuid().ToString("N")+".json");
        var rates=entries.Keys.Where(k=>k.EndsWith("PerQuality",StringComparison.Ordinal)).ToArray();
        Check(rates.Length==6&&rates.All(k=>entries[k] is Barotrauma.LuaCs.Data.SettingEntry<string>),
            "All six rates use the LuaCs text editor instead of its single-decimal float widget");
        var original=System.Text.Json.JsonSerializer.Deserialize<Settings>(
            "{\"EnableSkillUncap\":true,\"EnableAdminCommands\":true,\"MaximumQuality\":27,\"ExcludedIdentifiers\":[\"customingredient\"]}");
        Check(!original.EnableExplosionRadiusScaling&&!entries.ContainsKey("EnableSkillUncap"),"Legacy enabled skill setting cannot enable blast growth");
        Settings Read()=>System.Text.Json.JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(path));
        Barotrauma.LuaCs.Data.ISettingBase<T> Entry<T>(string name) where T:IEquatable<T>,IConvertible=>(Barotrauma.LuaCs.Data.ISettingBase<T>)entries[name];
        try
        {
            System.IO.File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(original));
            QualityPlugin.Config=original;
            Diagnostics.Configure(System.IO.Path.Combine(System.IO.Path.GetTempPath(),"qu-menu-logs-"+Guid.NewGuid().ToString("N")),_=>{});
            using(var menu=QualityUnbound.SettingsMenu.Open(name=>entries[name],original,path,_=>{}))
            {
                Check(Entry<bool>("EnableAdminCommands").Value&&Entry<int>("MaximumQuality").Value==27,"Existing JSON playtest preferences initialize menu without resetting them");
                var radius=Entry<bool>("EnableExplosionRadiusScaling");
                Check(!radius.Value&&radius.TrySetValue(true)&&Read().EnableExplosionRadiusScaling&&!original.EnableExplosionRadiusScaling,
                    "Radius is opt-in and saved for restart");
                Check(radius.TrySetValue(false)&&!Read().EnableExplosionRadiusScaling,"Radius scaling can be turned off again");
                var limit=Entry<int>("OutpostStockLimit");
                Check(limit.Value==100, "Default outpost stock limit");
                limit.TrySetValue(65);
                Check(Read().OutpostStockLimit==65 && QualityPlugin.Config.OutpostStockLimit==100,"Outpost limit persists pending restart");
                limit.TrySetValue(0);
                Check(Read().OutpostStockLimit==65 && limit.Value==65,"Reject invalid outpost limit");
                foreach(string name in rates)
                    Check(entries[name].GetStringValue()==(name=="NewStatPerQuality"?"0.05":"0.03"),name+" opens at full default precision");
                foreach(string display in new[]{"Electrician goggles","Both","Floating labels"})
                {
                    Check(Entry<string>("MachineryDisplay").TrySetValue(display),"Native display selector accepts "+display);
                    Check(Read().MachineryDisplay==display&&SyncService.LocalSettings.MachineryDisplay==display,"Display selection persists and applies immediately: "+display);
                }
                Check(!Entry<string>("MachineryDisplay").TrySetValue("invalid"),"Native display selector refuses unknown mode");
                Entry<string>("Mode").TrySetValue("Capped");Entry<int>("MaximumQuality").TrySetValue(7);
                entries["MedicalDurationPerQuality"].TrySetSerializedValue("0.08");
                entries["FoodPotencyPerQuality"].TrySetSerializedValue("0.04");entries["FoodDurationPerQuality"].TrySetSerializedValue("0.06");
                Check(Read().FoodPotencyPerQuality==.04f&&Read().FoodDurationPerQuality==.06f&&Read().MedicalPotencyPerQuality==.03f,"Food settings persist independently of medicine");
                entries["FoodDurationPerQuality"].TrySetSerializedValue("-0.01");
                Check(Read().FoodDurationPerQuality==.06f&&entries["FoodDurationPerQuality"].GetStringValue()=="0.06","Negative food coefficient rejected without changing saved settings");
                Check(Read().Mode=="Capped"&&Read().MaximumQuality==7&&Read().MedicalDurationPerQuality==.08f,"Native menu changes persist together to configuration");
                Check(Read().ExcludedIdentifiers.SequenceEqual(original.ExcludedIdentifiers),"Menu edits retain JSON-only item exclusions");
                Entry<bool>("DiagnosticLogging").TrySetValue(true);
                Check(Diagnostics.Enabled&&Read().DiagnosticLogging&&!original.DiagnosticLogging,"Native diagnostic menu enables logging immediately and keeps gameplay config unchanged");
                Entry<bool>("DiagnosticLogging").TrySetValue(false);
                Check(!Diagnostics.Enabled&&!Read().DiagnosticLogging,"Native diagnostic menu disables logging immediately and persists opt-out");
                Check(original.Mode=="Unlimited"&&original.MaximumQuality==27&&original.MedicalDurationPerQuality==.03f,"Menu edits leave the running round's rules unchanged");
                var item=Item("<Item identifier='qu_menu_tool' tags='tool'><RepairTool/><Quality><QualityStat stattype='RepairSpeed' value='0.1'/></Quality></Item>");
                item.Quality=100;Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10,"Running native Q100 repair effect remains unchanged before settings reload");
                QualityPlugin.Config=Read();GradeStore.ClearRules();
                Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),.7f,"Reloaded menu cap actually changes native repair effect to Q7");
                Check(GradeStore.Stored(item)==100,"Reloaded cap retains saved full Q100 grade");
                Entry<int>("MaximumQuality").TrySetValue(-1);
                Check(Entry<int>("MaximumQuality").Value==7&&Read().MaximumQuality==7,"Invalid negative cap rolls back in both menu and saved config");
                var duration=entries["MedicalDurationPerQuality"];
                foreach(string bad in new[]{"","NaN","Infinity","1e99","-0.01","0.0.1","1,2.3","abc"})
                {
                    duration.TrySetSerializedValue(bad);
                    Check(duration.GetStringValue()=="0.08"&&Read().MedicalDurationPerQuality==.08f,
                        "Invalid rate rolls back without corrupting config ["+bad+"]");
                }
                duration.TrySetSerializedValue("0");
                Check(Read().MedicalDurationPerQuality==0,"Deliberate zero is saved");
                duration.TrySetSerializedValue("0,005");
                Check(Read().MedicalDurationPerQuality==.005f,"Decimal comma saves half a percent");
                foreach(string name in rates)
                    Check(entries[name].TrySetSerializedValue("0.01")&&entries[name].GetStringValue()=="0.01",name+" accepts a 1% rate");
                Entry<string>("Mode").TrySetValue("Unlimited");
                Check(Read().ExcludedIdentifiers.SequenceEqual(original.ExcludedIdentifiers),"Applying rates preserves unrelated settings");
            }
            string saved=System.IO.File.ReadAllText(path);
            Entry<int>("MaximumQuality").TrySetValue(44);
            Check(System.IO.File.ReadAllText(path)==saved,"Plugin disposal removes menu callbacks");
            var fresh=System.IO.Directory.CreateTempSubdirectory("qu-preferences-");
            try
            {
                string firstSave=System.IO.Path.Combine(fresh.FullName,"nested","Config.json");
                using(var initial=QualityUnbound.SettingsMenu.Open(name=>entries[name],Read(),firstSave,_=>{}))
                    Check(Entry<int>("MaximumQuality").TrySetValue(18)&&System.IO.File.Exists(firstSave),
                        "First menu edit creates the external settings directory and file");
            }
            finally { fresh.Delete(true); }
            foreach(string name in rates)entries[name].TrySetSerializedValue("0");
            using(var reopened=QualityUnbound.SettingsMenu.Open(name=>entries[name],Read(),path,_=>{}))
            {
                Check(Entry<int>("MaximumQuality").Value==7,"Fresh plugin load restores persisted preferences over stale UI values");
                foreach(string name in rates)
                    Check(entries[name].GetStringValue()=="0.01",name+" restores 0.01 from numeric JSON over stale zero");
                QualityPlugin.Config=Read();GradeStore.ClearRules();
                CheckMenuRateEffects();
            }
        }
        finally
        {
            MedicalEffects.Clear();QualityPlugin.Config=new Settings();GradeStore.ClearRules();
            foreach(var entry in entries.Values)entry.Dispose();
            System.IO.File.Delete(path);System.IO.File.Delete(path+".tmp");
        }
    }
}
