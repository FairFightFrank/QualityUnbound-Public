using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    // Use the part's applied records. Campaign totals can include purchases
    // that are still pending, or upgrades that don't apply to this part.
    internal static class VendorPresentation
    {
        static bool Installed(Upgrade upgrade)=>upgrade is {Disposed:false,Level:>0,Prefab:not null};
        internal static bool HasUpgrades(MapEntity part)=>part?.GetUpgrades()?.Exists(Installed)==true;
        internal static bool InstalledPart(Item item)
        {
            if(item==null||item.Removed||item.IsDisabled||item.ParentInventory!=null||!HasUpgrades(item))return false;
            var pickable=item.GetComponent<Pickable>();
            return pickable==null||pickable is Holdable {Attached:true};
        }

        internal static void Append(List<ColoredText> lines,MapEntity part,bool expanded)
        {
            if(!HasUpgrades(part))return;
            var title=expanded&&part is Item
                ?TextManager.Get("qualityunbound.vendor.detail").Fallback("Ship upgrades (before quality)")
                :TextManager.Get("qualityunbound.vendor.title").Fallback("Ship upgrades");
            lines.Add(new ColoredText(title.Value,Color.LightBlue,false,false));
            var format=TextManager.Get("qualityunbound.vendor.level").Fallback("[name]  Lv [level]").Value;
            foreach(var upgrade in part.GetUpgrades())
            {
                if(!Installed(upgrade))continue;
                var name=upgrade.Prefab.Name;
                string label=string.IsNullOrWhiteSpace(name?.Value)?upgrade.Identifier.Value:RichString.Rich(name).SanitizedValue;
                lines.Add(new ColoredText(format.Replace("[name]",label).Replace("[level]",upgrade.Level.ToString("N0",CultureInfo.InvariantCulture)),Color.LightBlue,false,false));
                if(!expanded)continue;
                var seen=new HashSet<string>();
                foreach(var (target,properties) in upgrade.TargetComponents)
                {
                    if(target?.SerializableProperties==null||properties==null)continue;
                    foreach(var reference in properties)
                    {
                        if(reference?.OriginalValue==null||!target.SerializableProperties.TryGetValue(reference.Name,out var property)||property==null)continue;
                        string change=Change(target,reference,property);
                        if(change!=null&&seen.Add(change))lines.Add(new ColoredText("  "+change,Color.LightGray,false,false));
                    }
                }
            }
        }

        // Read the actual post-purchase value, including native setter limits.
        // Never replay an upgrade, parse a guessed percentage, or change an item.
        static string Change(ISerializableEntity target,PropertyReference reference,SerializableProperty property)
        {
            var (label,unit)=reference.Name.Value.ToLowerInvariant() switch
            {
                "maxhealth"=>("Wall health",""),
                "crushdepth"=>("Crush depth"," m"),
                "healthmultiplier"=>("Maximum condition","×"),
                "fixdurationlowskill"=>("Repair time (low skill)"," s"),
                "skillrequirementmultiplier"=>("Skill requirement","×"),
                "fabricationspeed"=>("Fabrication speed","×"),
                "deconstructionspeed"=>("Deconstruction speed","×"),
                "powerconsumption"=>(target is Turret?"Firing power":"Rated power"," kW"),
                "rotationspeedlowskill"=>("Rotation (low skill)"," rad/s"),
                "offsetonselectedmultiplier"=>("View distance","×"),
                "range" when target is LightComponent=>("Light range"," px"),
                "maxpoweroutput"=>("Reactor output"," kW"),
                "fuelconsumptionrate"=>("Fuel consumption",""),
                "meltdowndelay"=>("Meltdown delay"," s"),
                "maxflow"=>("Pump flow",""),
                "maxforce"=>("Engine force",""),
                "capacity" when target is PowerContainer=>("Capacity"," kW·min"),
                "maxrechargespeed"=>("Recharge rate"," kW"),
                "fireprobability"=>("Fire probability","%"),
                "overloadvoltage"=>("Overload threshold","× load"),
                "hasmineralscanner"=>("Mineral scanner",""),
                _=>(Regex.Replace(property.Name,"([a-z])([A-Z])","$1 $2"),"")
            };
            object before=reference.OriginalValue;
            if(before is not (bool or int or float or double))return null;
            object after=EquipmentEffects.VendorValue(property,target);
            if(before is bool initial&&after is bool current)
                return label+": "+(initial?"On":"Off")+" -> "+(current?"On":"Off");
            if(before is bool||after is not (int or float or double))return null;
            double scale=unit=="%"?100:1;
            double from=Convert.ToDouble(before)*scale,to=Convert.ToDouble(after)*scale;
            if(!double.IsFinite(from)||!double.IsFinite(to))return null;
            return label+": "+EffectiveStats.Number(from)+" -> "+EffectiveStats.Number(to)+unit;
        }
    }
}
