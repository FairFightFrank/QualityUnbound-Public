using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace QualityUnbound
{
    public sealed class Settings
    {
        public string Mode { get; set; } = "Unlimited";
        public string MachineryDisplay { get; set; } = "Floating labels";
        public int MaximumQuality { get; set; } = 20;
        public bool EnableExplosionRadiusScaling { get; set; } = false;
        public int OutpostStockLimit { get; set; } = 100;
        public bool EnableExtendedCrafting { get; set; } = true;
        public bool EnableRareLoot { get; set; } = true;
        public bool ExperimentalDisableEffectCaps { get; set; } = false;
        public bool EnableAdminCommands { get; set; } = false;
        public bool DiagnosticLogging { get; set; } = false;
        public bool AllowUnverifiedMultiplayer { get; set; } = false;
        public float NewStatPerQuality { get; set; } = .05f;
        public float MedicalPotencyPerQuality { get; set; } = .03f;
        public float MedicalDurationPerQuality { get; set; } = .03f;
        public float FoodPotencyPerQuality { get; set; } = .03f;
        public float FoodDurationPerQuality { get; set; } = .03f;
        public float EquipmentPerQuality { get; set; } = .03f;
        public string[] ExcludedIdentifiers { get; set; } = Array.Empty<string>();
        public void Validate()
        {
            if (Mode != "Unlimited" && Mode != "Capped") throw new ArgumentException("Mode must be Unlimited or Capped.");
            if (MachineryDisplay != "Floating labels" && MachineryDisplay != "Electrician goggles" && MachineryDisplay != "Both") throw new ArgumentException("Unknown machinery display mode.");
            if (OutpostStockLimit < 1 || OutpostStockLimit > 10000) throw new ArgumentOutOfRangeException(nameof(OutpostStockLimit), "Choose 1 to 10000 physical items per outpost resource group.");
            if (MaximumQuality < 0) throw new ArgumentOutOfRangeException(nameof(MaximumQuality));
            foreach (float v in new[]{NewStatPerQuality,MedicalPotencyPerQuality,MedicalDurationPerQuality,FoodPotencyPerQuality,FoodDurationPerQuality,EquipmentPerQuality})
                if (!float.IsFinite(v) || v < 0) throw new ArgumentException("Coefficients must be finite and nonnegative.");
            if (ExcludedIdentifiers == null) throw new ArgumentException("ExcludedIdentifiers must be an array.");
        }
    }

    public static class Rules
    {
        public static int Effective(int q, Settings settings) => settings.Mode == "Capped" ? Math.Min(Math.Max(0,q),settings.MaximumQuality) : Math.Max(0,q);
        public static int Project(int q) => Math.Min(Math.Max(0,q),3);
        public static int SkillBonus(float skill)
        {
            if (!float.IsFinite(skill) || skill <= 100) return 0;
            double bonus = Math.Floor(((double)skill - 100d) / 20d);
            return bonus >= int.MaxValue ? int.MaxValue : (int)bonus;
        }
        public static int AddGrade(int q, int bonus) => (int)Math.Min(int.MaxValue,(long)Math.Max(q,0)+Math.Max(bonus,0));
        public static float Finite(double value)
        {
            if (double.IsNaN(value)) throw new ArithmeticException("NaN stat result.");
            return (float)Math.Clamp(value, -float.MaxValue, float.MaxValue);
        }
        public static float Contribution(float coefficient,int q) => Finite((double)coefficient*Math.Max(0,q));
        public static float Factor(float coefficient,int q) => Finite(1d+(double)coefficient*Math.Max(0,q));
        public static float ImproveCost(float cost,float coefficient,int q) => Finite(cost/(1d+(double)coefficient*Math.Max(0,q)));
        public static int RollLoot(int floor, Func<double> random)
        {
            int q=Math.Max(0,floor);
            if(random()>=.10) return q;
            do { if(q==int.MaxValue)return q; q++; } while(random()<.25);
            return q;
        }
    }

    public sealed class ItemRule
    {
        public bool Eligible;
        public bool Medical;
        public bool Food;
        public bool Poison;
        public bool Ammunition;
        public bool Resource;
        public bool Prosthetic;
        public bool UpgradeKit;
        public bool SuppressCondition;
        public string ConditionReason = "Not eligible";
        public const string NoConditionTag = "qualityunbound_nocondition";
        public const string ConditionCapacityTag = "qualityunbound_conditioncapacity";
        public const string ExplosiveTag = "qualityunbound_explosive";
        public string Reason;
        public readonly Dictionary<string,float> Native = new Dictionary<string,float>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Components = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Additions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static ItemRule FromXml(XElement xml, Settings config)
        {
            var rule=new ItemRule();
            string id=Attribute(xml,"identifier");
            rule.UpgradeKit=id.Equals("qualityunbound_upgradekit",StringComparison.OrdinalIgnoreCase);
            if(config.ExcludedIdentifiers.Contains(id,StringComparer.OrdinalIgnoreCase)){rule.Reason="Explicit opt-out";return rule;}
            foreach(string tag in Attribute(xml,"tags").Split(','))rule.Tags.Add(tag.Trim());
            foreach(var element in xml.Elements())rule.Components.Add(element.Name.LocalName);
            rule.Prosthetic=rule.Tags.Contains("prosthetic")||rule.Components.Contains("SwappableProsthetic")||xml.Elements().Any(e=>e.Name.LocalName.Equals("Wearable",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrEmpty(Attribute(e,"prostheticslimbtypes")));
            foreach(var quality in xml.Elements().Where(x=>x.Name.LocalName.Equals("Quality",StringComparison.OrdinalIgnoreCase)))
                foreach(var stat in quality.Elements())
                    if(float.TryParse(Attribute(stat,"value"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float k)&&float.IsFinite(k))rule.Native[Attribute(stat,"stattype")]=k;
            rule.Poison=rule.Tags.Overlaps(new[]{"poison","qualityunbound_poison"})&&!rule.Tags.Contains("qualityunbound_nopoison");
            rule.Food=!rule.Poison&&(rule.Tags.Contains("qualityunbound_food")||
                rule.Tags.Overlaps(new[]{"fooditem","food"})&&(rule.Tags.Overlaps(new[]{"cookedplantitem","cookedfishitem","mixedfooditem"})||
                xml.Elements().Any(e=>e.Name.LocalName.Equals("Fabricate",StringComparison.OrdinalIgnoreCase)&&Attribute(e,"suitablefabricators").Split(',').Any(s=>s.Trim().Equals("chefsworkstation",StringComparison.OrdinalIgnoreCase)))));
            if(!rule.Food&&!rule.Tags.Contains("medical")&&!rule.Poison&&rule.Tags.Overlaps(new[]{"fooditem","rawplantitem","rawfishitem"}))
            {rule.Reason="Raw food or cooking ingredient";return rule;}
            bool poisonUse=rule.Poison&&xml.Descendants().Any(x=>x.Name.LocalName.Equals("StatusEffect",StringComparison.OrdinalIgnoreCase)&&x.Elements().Any(a=>a.Name.LocalName.Equals("Affliction",StringComparison.OrdinalIgnoreCase)));
            rule.Medical=rule.Food || poisonUse || rule.Tags.Contains("medical") || rule.Tags.Contains("food") || Attribute(xml,"useinhealthinterface").Equals("true",StringComparison.OrdinalIgnoreCase);
            rule.Resource=rule.Tags.Any(t=>new[]{"reactorfuel","weldingtoolfuel","oxygensource","mobilebattery","battery","batterycell"}.Contains(t,StringComparer.OrdinalIgnoreCase));
            bool material=Attribute(xml,"category").Split(',').Any(c=>c.Trim().Equals("Material",StringComparison.OrdinalIgnoreCase))||rule.Tags.Overlaps(new[]{"ore","mineral","orematerial","alloymaterial","scrap","craftingmaterial","rawmaterial"});
            bool finished=rule.Medical||rule.Resource||new[]{"RangedWeapon","MeleeWeapon","RepairTool","Wearable","PowerContainer","Throwable","GeneticMaterial"}.Any(rule.Components.Contains)||
                !rule.Tags.Contains("scrapcannonammo")&&new[]{"Projectile","PropelledProjectile","TurretAmmo"}.Any(rule.Components.Contains);
            if(material&&!finished){rule.Reason="Raw material or crafting-only ingredient (decorative lights and scrap-ammunition components do not override exclusion)";return rule;}
            rule.Ammunition=new[]{"Projectile","PropelledProjectile","TurretAmmo"}.Any(rule.Components.Contains) || rule.Tags.Any(t=>t=="ammobox"||t.EndsWith("ammo",StringComparison.OrdinalIgnoreCase)||t.EndsWith("ammobox",StringComparison.OrdinalIgnoreCase));
            string[] functional={"RangedWeapon","MeleeWeapon","RepairTool","Wearable","PowerContainer","Reactor","ReactorBase","Engine","Pump","Fabricator","Deconstructor","Turret","TurretAmmo","Sonar","LightComponent","OxygenGenerator","ItemContainer","Repairable","Throwable","Rope","GeneticMaterial","StatusHUD","Scanner","Powered","PowerTransfer","RelayComponent","Controller","Door","Ladder","ButtonTerminal","Terminal","WifiComponent","ConnectionPanel","Propulsion","Sprayer","PaintTool"};
            bool repairItem=rule.Tags.Contains("mechanicalrepairtool")||rule.Tags.Contains("electricalrepairtool");
            bool useful=rule.UpgradeKit||rule.Medical||rule.Ammunition||rule.Resource||repairItem||functional.Any(rule.Components.Contains);
            bool useEffects=xml.Descendants().Any(x=>x.Name.LocalName.Equals("StatusEffect",StringComparison.OrdinalIgnoreCase)&&new[]{"OnUse","OnSuccess","OnWearing"}.Contains(Attribute(x,"type"),StringComparer.OrdinalIgnoreCase));
            if(!useful&&!useEffects){rule.Reason="No verified usable function; material, crafting-only ingredient or unresolved inert item";return rule;}
            rule.Eligible=true;
            rule.Reason="Functional components";
            ConfigureCondition(rule,xml);
            if(repairItem)rule.Additions.Add("RepairSpeed");
            if((rule.Components.Contains("RangedWeapon")||rule.Components.Contains("Turret"))&&!rule.Medical){rule.Additions.Add("FirepowerMultiplier");rule.Additions.Add("FiringRateMultiplier");}
            if(rule.Components.Contains("MeleeWeapon")&&!rule.Medical){rule.Additions.Add("StrikingPowerMultiplier");rule.Additions.Add("StrikingSpeedMultiplier");}
            if(rule.Components.Contains("RepairTool"))
            {
                foreach(var tool in xml.Elements().Where(e=>e.Name.LocalName.Equals("RepairTool",StringComparison.OrdinalIgnoreCase)))
                {
                    if(float.TryParse(Attribute(tool,"structurefixamount"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float work))
                        rule.Additions.Add(work>=0?"RepairToolStructureRepairMultiplier":"RepairToolStructureDamageMultiplier");
                    if(float.TryParse(Attribute(tool,"deattachspeed"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float speed)&&speed>0)rule.Additions.Add("RepairToolDeattachTimeMultiplier");
                }
                if(rule.Tags.Contains("mechanicalrepairtool")||rule.Tags.Contains("electricalrepairtool"))rule.Additions.Add("RepairSpeed");
            }
            return rule;
        }
        static void ConfigureCondition(ItemRule rule,XElement xml)
        {
            // Explicit opt-out affects only quality's Condition modifier, not base
            // health, other quality stats, or a battery's separate charge capacity.
            if(rule.Tags.Contains(NoConditionTag))
            {rule.SuppressCondition=true;rule.ConditionReason="Explicit no-condition tag";return;}
            if(rule.Native.ContainsKey("Condition"))
            {rule.ConditionReason="Existing native condition coefficient";return;}
            var effects=xml.Descendants().Where(e=>e.Name.LocalName.Equals("StatusEffect",StringComparison.OrdinalIgnoreCase)).ToArray();
            bool SelfDrain(XElement e)=>
                (Attribute(e,"target")+","+Attribute(e,"targettype")).Split(',').Any(t=>t.Trim().Equals("This",StringComparison.OrdinalIgnoreCase))&&
                !Attribute(e,"setvalue").Equals("true",StringComparison.OrdinalIgnoreCase)&&
                float.TryParse(Attribute(e,"condition"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out float drain)&&drain<0;
            bool selfCountdown=effects.Any(e=>SelfDrain(e)&&
                new[]{"OnUse","OnSecondaryUse","OnActive","Always","OnImpact","OnNotContained"}.Contains(Attribute(e,"type"),StringComparer.OrdinalIgnoreCase));
            bool explosive=rule.Tags.Overlaps(new[]{"handgrenade","grenade","explosive",ExplosiveTag})||selfCountdown&&effects.Any(e=>
                Attribute(e,"type").Equals("OnBroken",StringComparison.OrdinalIgnoreCase)&&
                e.Descendants().Any(child=>child.Name.LocalName.Equals("Explosion",StringComparison.OrdinalIgnoreCase)));
            if(explosive){rule.ConditionReason="Explosive tag or condition-driven detonation";return;}
            if(rule.Medical){rule.ConditionReason="Medicine potency/duration, not condition capacity";return;}
            void Add(string reason){rule.Additions.Add("Condition");rule.ConditionReason=reason;}
            if(rule.Tags.Contains(ConditionCapacityTag)){Add("Explicit condition-capacity tag");return;}
            if(rule.Tags.Overlaps(new[]{"reactorfuel","weldingtoolfuel","oxygensource"})||
                !rule.Components.Contains("PowerContainer")&&rule.Tags.Overlaps(new[]{"mobilebattery","batterycell"}))
            {Add("Fuel, gas or portable-cell charge stored as condition");return;}
            if(rule.Components.Contains("Projectile")||rule.Components.Contains("PropelledProjectile"))
            {rule.ConditionReason="Individual projectile lifecycle";return;}
            if(rule.Ammunition&&rule.Components.Contains("ItemContainer")&&effects.Any(e=>SelfDrain(e)&&Attribute(e,"type").Equals("OnUse",StringComparison.OrdinalIgnoreCase)))
            {Add("Ammunition feed charges stored as condition");return;}
            if(rule.Components.Contains("LightComponent")&&effects.Any(e=>SelfDrain(e)&&new[]{"OnActive","Always"}.Contains(Attribute(e,"type"),StringComparer.OrdinalIgnoreCase)))
            {Add("Consumable light burn time");return;}
            bool damageable=!Attribute(xml,"indestructible").Equals("true",StringComparison.OrdinalIgnoreCase)&&
                !Attribute(xml,"invulnerabletodamage").Equals("true",StringComparison.OrdinalIgnoreCase)&&
                (rule.Components.Contains("Repairable")||rule.Components.Contains("Door")||
                new[]{"damagedbyprojectiles","damagedbymeleeweapons","damagedbyrepairtools","damagedbymonsters","damagedbyexplosions"}.Any(a=>Attribute(xml,a).Equals("true",StringComparison.OrdinalIgnoreCase)));
            if(damageable){Add("Repairable or explicitly damageable item health");return;}
            rule.ConditionReason=rule.Components.Contains("PowerContainer")?"Battery charge capacity scales separately":"No identified condition capacity or damageable health";
        }
        public static string Attribute(XElement e,string name)=>e?.Attributes().FirstOrDefault(a=>a.Name.LocalName.Equals(name,StringComparison.OrdinalIgnoreCase))?.Value??"";
    }
}
