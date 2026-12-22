using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
#if CLIENT
using Microsoft.Xna.Framework;
#endif

public static partial class UpgradeKitTests
{
    // Isolate the shop/price step. Use the actual game parser, property
    // references, ApplyUpgrade and save records on the selected part.
    static Upgrade Vendor(MapEntity part,string id,string name,string effects,int level,XElement saved=null)
    {
        var prefab=Bare<UpgradePrefab>();
        Set(prefab,"Identifier",id.ToIdentifier());
        Set(prefab,"<Name>k__BackingField",(LocalizedString)name);
        Set(prefab,"<SourceElement>k__BackingField",new ContentXElement(null,XElement.Parse("<UpgradeModule>"+effects+"</UpgradeModule>")));
        if(part.GetUpgrades()==null)Empty(part,"Upgrades");
        Set(part,"<SerializableProperties>k__BackingField",SerializableProperty.GetProperties(part));
        if(part is Item item)foreach(var c in item.Components)
        {
            Set(c,"name",c.GetType().Name);
            Set(c,"<SerializableProperties>k__BackingField",SerializableProperty.GetProperties(c));
        }
        var upgrade=new Upgrade((ISerializableEntity)part,prefab,level,saved);
        upgrade.ApplyUpgrade();
        part.GetUpgrades().Add(upgrade);
        return upgrade;
    }
    static void VendorUpgrades(Assembly quality,object settings)
    {
        var item=Item("<Item identifier='qu_vendor_engine'><Engine/><Repairable/></Item>",20);
        var engine=Component<Engine>(item);engine.MaxForce=100;
        const string effect="<Engine maxforce='+8%'/>";
        var thrust=Vendor(item,"increaseenginemaxforce","Engine Power",effect,2);
        Near(engine.MaxForce,348,"Vendor level 2 and Q20 stack once on a pre-graded engine");
        Near(Convert.ToSingle(thrust.TargetComponents[engine].Single().OriginalValue),100,"Vendor captures actual engine base");
        var other=Item("<Item identifier='qu_vendor_second'><Engine/></Item>");
        var otherEngine=Component<Engine>(other);otherEngine.MaxForce=100;
        var first=Vendor(other,"increaseenginemaxforce","Engine Power",effect,2);
        Near(otherEngine.MaxForce,116,"Vendor-only engine uses native level 2");
        other.Quality=20;Near(otherEngine.MaxForce,engine.MaxForce,"Kit after purchase gives the same force");
        var saved=new XElement("Item");thrust.Save(saved);
        var loaded=Item("<Item identifier='qu_vendor_loaded'><Engine/></Item>",20);
        var loadedEngine=Component<Engine>(loaded);loadedEngine.MaxForce=116;
        Vendor(loaded,"increaseenginemaxforce","Engine Power",effect,2,saved.Element("Upgrade"));
        Near(loadedEngine.MaxForce,348,"Reloading the native upgrade keeps original force and single quality bonus");
        thrust.Level=3;thrust.ApplyUpgrade();Near(engine.MaxForce,372,"Second purchase uses original baseline");
        thrust.ApplyUpgrade();Near(engine.MaxForce,372,"Native reapplication does not compound quality");
        var batteryItem=Item("<Item identifier='qu_vendor_battery'><PowerContainer/></Item>",20);
        var battery=Component<PowerContainer>(batteryItem);battery.Capacity=500;
        Vendor(batteryItem,"increasebatterycapacity","Enhanced Battery Capacity","<PowerContainer capacity='+20%'/>",2);
        Near(battery.GetCapacity(),1400,"Vendor capacity and battery quality stack once");
        Near((float)Field(typeof(PowerContainer),"adjustedCapacity").GetValue(battery),1400,"Native battery cache sees quality during purchase");
        var junction=Item("<Item identifier='qu_vendor_junction'><PowerTransfer/><Repairable/></Item>",20);
        var transfer=Component<PowerTransfer>(junction);transfer.OverloadVoltage=2;transfer.FireProbability=.15f;
        Vendor(junction,"increaseovervoltageresistance","Enhanced Resistors","<PowerTransfer overloadvoltage='+10%' fireprobability='-10%'/>",2);
        Near(transfer.OverloadVoltage,7.2f,"Vendor and kit apply once to native overload threshold");
        Near(transfer.FireProbability,.12f,"Vendor-only fire probability remains native");
        var monitor=Item("<Item identifier='qu_vendor_sonar'><Sonar/></Item>");
        var sonar=Component<Sonar>(monitor);
        Vendor(monitor,"enablemineralscanner","Mineral Scanner","<Sonar hasmineralscanner='True'/>",1);
        Check(sonar.HasMineralScanner,"Native vendor unlock activates the sonar scanner");
        var wall=Bare<Structure>();wall.MaxHealth=200;wall.CrushDepth=4000;
        Vendor(wall,"increasewallhealth","Hull Reinforcements","<Structure maxhealth='+20%' crushdepth='+15%'/>",2);
        Near(wall.MaxHealth,280,"Native reinforced wall health");Near(wall.CrushDepth,5200,"Native reinforced wall crush depth");
#if CLIENT
        var hud=quality.GetType("QualityUnbound.MachineryPresentation",true);
        var compose=hud.GetMethod("Compose",F);
        var native=new List<ColoredText>{new ColoredText("Engine",Color.White,false,false),new ColoredText("Interact",Color.Cyan,false,false)};
        string[] Expanded(Item part)=>((List<ColoredText>)compose.Invoke(null,new object[]{part,native,true,null,true})).Select(l=>l.Text.Trim()).ToArray();
        Set(item,"texts",native);
        var compact=item.GetHUDTexts(null,false);
        Check(compact.First().Text=="Engine +20"&&compact.Last().Text=="Interact","Ship upgrades preserve the kit grade and native controls");
        Check(compact.Any(l=>l.Text=="Engine Power  Lv 3")&&compact.Any(l=>l.Text=="Maximum engine force: 124 -> 372"),"Floating display separates purchased level and effective force");
        Check(!compact.Any(l=>l.Text.Contains("100 -> 124")),"Compact display leaves property breakdown for expanded view");
        var full=Expanded(item);
        Check(full.Contains("Engine force: 100 -> 124")&&full.Any(l=>l.Contains("before quality")),"Goggles show actual vendor change before quality");
        Check(native.Count==2&&item.GetHUDTexts(null,false).Count==compact.Count,"Hover does not modify or accumulate on cached native text");
        Check(Expanded(loaded).Contains("Engine Power  Lv 2"),"Restored vendor level appears on loaded machine");
        item.Quality=100;settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");
        var capped=Expanded(item);
        Check(capped.Contains("Engine Power  Lv 3")&&capped.Contains("Maximum engine force: 124 -> 372"),"Q100 capped at Q20 leaves level 3 intact");
        settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");
        item.Quality=0;
        Check(item.GetHUDTexts(null,false).Any(l=>l.Text=="Engine Power  Lv 3")&&Expanded(item).Contains("Maximum engine force: 124"),"Vendor-only bonuses remain visible at Q0");
        var durability=Vendor(item,"decreasedeteriorationspeed","Enhanced Durability","<Item healthmultiplier='+0.2'/>",2);
        Check(Expanded(item).Contains("Maximum condition: 1 -> 1.4×")&&Expanded(item).Contains("Enhanced Durability  Lv 2"),"Second item-level upgrade uses its localized name and actual multiplier");
        Near(item.MaxCondition,140,"Reading upgrades preserves vendor health bonus");
        durability.Level=0;durability.ApplyUpgrade();
        Check(!Expanded(item).Any(l=>l.Contains("Enhanced Durability")),"Zero-level upgrade disappears immediately");
        thrust.Dispose();
        Check(!Expanded(item).Any(l=>l.Contains("Ship upgrades")),"Disposed upgrade leaves no stale heading");
        var vendor=quality.GetType("QualityUnbound.VendorPresentation",true);
        string[] Breakdown(MapEntity part)
        {
            var lines=new List<ColoredText>();vendor.GetMethod("Append",F).Invoke(null,new object[]{lines,part,true});return lines.Select(l=>l.Text.Trim()).ToArray();
        }
        var resistors=Breakdown(junction);
        Check(resistors.Contains("Overload threshold: 2 -> 2.4× load")&&resistors.Contains("Fire probability: 15 -> 12%"),"Junction breakdown includes both vendor effects without kit multiplier");
        Check(Breakdown(batteryItem).Contains("Capacity: 500 -> 700 kW·min"),"Battery vendor baseline excludes quality");
        Check(Breakdown(monitor).Contains("Mineral scanner: Off -> On"),"Sonar upgrade shows its toggle instead of a numeric gain");
        var reinforcement=Breakdown(wall);
        Check(reinforcement.Contains("Hull Reinforcements  Lv 2")&&reinforcement.Contains("Wall health: 200 -> 280")&&reinforcement.Contains("Crush depth: 4,000 -> 5,200 m"),"Hull hover includes actual health and crush depth");
        Set(wall,"Prefab",Bare<StructurePrefab>());Set(wall,"rect",new Rectangle(-100,20,200,40));
        var at=hud.GetMethod("WallAt",F);Structure.WallList.Add(wall);
        try
        {
            Check(ReferenceEquals(wall,at.Invoke(null,new object[]{Vector2.Zero,Vector2.Zero})),"Nearby mouse hit locates the reinforced wall");
            Check(at.Invoke(null,new object[]{Vector2.Zero,new Vector2(0,400)})==null&&at.Invoke(null,new object[]{new Vector2(0,80),Vector2.Zero})==null,"Distant or missed wall is hidden");
        }
        finally{Structure.WallList.Remove(wall);}
        var module=Item("<Item identifier='qu_vendor_module'><Controller/></Item>");
        Vendor(module,"moddedmodule","Custom Lens","<Item offsetonselectedmultiplier='+0.5'/>",2);
        Set(module,"texts",native);var moduleLines=module.GetHUDTexts(null,false);
        Check(moduleLines[0].Text=="Engine"&&moduleLines.Any(l=>l.Text=="Custom Lens  Lv 2"),"Modded vendor-only part shows upgrade without claiming kit eligibility");
        settings.GetType().GetProperty("MachineryDisplay").SetValue(settings,"Electrician goggles");
        Check(module.GetHUDTexts(null,false).Count==2,"Goggles-only mode hides vendor floating lines");
        settings.GetType().GetProperty("MachineryDisplay").SetValue(settings,"Floating labels");
        var periscope=Item("<Item identifier='qu_vendor_turret'><LightComponent/></Item>",1000);
        var lamp=Component<LightComponent>(periscope);lamp.Range=2048;periscope.OffsetOnSelectedMultiplier=1;
        Vendor(periscope,"turretincreaseoffsetonselected","Enhanced Periscopes","<Item offsetonselectedmultiplier='+4%'/><LightComponent range='+16%'/>",2);
        var periscopeLines=Expanded(periscope);
        Check(periscopeLines.Contains("Light range: 2,048 -> 2,703.36 px")&&periscopeLines.Contains("Light range: 2,703.36 -> 4,096 px"),"Periscope and capped Q1000 light radius remain distinct");
        Check(periscopeLines.Contains("View distance: 1 -> 1.08×"),"Secondary periscope bonus is present");
        Near(lamp.Range,4096,"Inspection leaves lighting cap intact");
#endif
    }
}
