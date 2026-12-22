using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    // Presentation-only adapters. The native quality field stays Q0-Q3 for game
    // saves/network messages; no item descriptions or prefab text are rewritten.
    internal static class QualityPresentation
    {
        static bool Applies(Item item)=>QualityPlugin.Enabled&&GradeStore.Rule(item).Eligible;
        internal static int DisplayGrade(Item item)=>Applies(item)?GradeStore.Stored(item):item.Quality;
        internal static GUIColor GradeColor(int grade)=>QualityPlugin.Enabled&&grade>=4?GUIStyle.Orange:GUIStyle.GetQualityColor(grade);
        internal static string Label(int grade)
        {
            if(grade<4)return TextManager.Get("quality"+grade).Fallback(new[]{"Normal quality","Good quality","Excellent quality","Masterwork quality"}[Math.Clamp(grade,0,3)]).Value;
            string name=grade==4?TextManager.Get("qualityunbound.legendary").Fallback("Legendary quality").Value:
                TextManager.Get("qualityunbound.legendaryplus").Fallback("Legendary +[bonus] quality").Value.Replace("[bonus]",(grade-4).ToString("N0",CultureInfo.InvariantCulture));
            return "‖color:gui.orange‖"+name+"‖color:end‖";
        }
        internal static LocalizedString QualityName(string tag,string variable,LocalizedString value,FormatCapitals capitals=FormatCapitals.No)
        {
            if(QualityPlugin.Enabled&&tag.StartsWith("itemname.quality",StringComparison.Ordinal)&&int.TryParse(tag.Substring(16),out int q)&&q>=4)
                return value+" ("+Label(q)+")";
            return TextManager.GetWithVariable(tag,variable,value,capitals);
        }
        internal static LocalizedString QualityText(string tag)
        {
            if(QualityPlugin.Enabled&&tag.StartsWith("quality",StringComparison.Ordinal)&&int.TryParse(tag.Substring(7),out int q)&&q>=4)return Label(q);
            return TextManager.Get(tag);
        }
        internal static int PreviewGrade(int value,int min,int max)=>QualityPlugin.Enabled&&min==0&&max==3?Rules.Effective(value,QualityPlugin.Config):Math.Clamp(value,min,max);
        static object BadgeComponent(Item item)=>item.GetComponent<Quality>()??(object)(Applies(item)&&GradeStore.Stored(item)>0?item:null);
        static string Description(Item item)
        {
            string text=FreeholderCompatibility.Description(item,item.Description);
            if(!Applies(item))return text;
            return DetailedTooltips.Compose(item,text,PlayerInput.KeyDown(InputType.ContextualCommand),DetailedTooltips.MoreInfoEnabled());
        }
        static bool NativeStats(Quality __instance)=>!Applies(__instance.Item);

        static readonly Dictionary<string,string> NativeLabels=new Dictionary<string,string>
        {
            ["Condition"]="Max Condition",["ExplosionRadius"]="Explosion Radius",["ExplosionDamage"]="Explosion Damage",
            ["RepairSpeed"]="Repair Speed",["RepairToolStructureRepairMultiplier"]="Hull Repair Speed",
            ["RepairToolStructureDamageMultiplier"]="Hull Damage",["RepairToolDeattachTimeMultiplier"]="Deattach Time Reduction",
            ["FirepowerMultiplier"]="Firepower",["StrikingPowerMultiplier"]="Striking Power",
            ["StrikingSpeedMultiplier"]="Striking Speed",["FiringRateMultiplier"]="Firing Rate"
        };
        static string Bonus(double percent,string label)=>"\n  ‖color:gui.green‖"+percent.ToString("+#,0.##;-#,0.##;0",CultureInfo.InvariantCulture)+"%‖color:end‖ "+label;
        static string StatName(string token,string fallback)=>TextManager.Get(token).Fallback(fallback).Value;
        internal static string Stats(Item item)
        {
            if(!Applies(item))return "";
            var rule=GradeStore.Rule(item);int q=GradeStore.Effective(item);string text="";
            if(GradeStore.Stored(item)!=q)text+="\n"+StatName("qualityunbound.cappedbonuses","Bonuses capped at [quality]").Replace("[quality]",Label(q));
            if(q==0)return text;
            foreach(string stat in rule.Native.Keys.Concat(rule.Additions).Distinct(StringComparer.OrdinalIgnoreCase))
                if(Enum.TryParse(stat,true,out Quality.StatType type))
                {
                    float value=item.GetQualityModifier(type);
                    if(value!=0)text+=Bonus(100d*value,StatName("qualitystattypenames."+stat,NativeLabels.GetValueOrDefault(stat,stat)));
                }
            double added=100d*QualityPlugin.Config.NewStatPerQuality*q,gear=100d*QualityPlugin.Config.EquipmentPerQuality*q;
            void Add(double value,string key,string fallback){if(value!=0)text+=Bonus(value,StatName("qualityunbound.stat."+key,fallback));}
            if(rule.Poison){Add(100d*QualityPlugin.Config.MedicalPotencyPerQuality*q,"poisonpotency","Poison Dose (native affliction caps)");Add(100d*QualityPlugin.Config.MedicalDurationPerQuality*q,"poisonduration","Poison Duration and Natural Persistence");}
            else if(rule.Food){Add(100d*QualityPlugin.Config.FoodPotencyPerQuality*q,"foodpotency","Food Potency");Add(100d*QualityPlugin.Config.FoodDurationPerQuality*q,"foodduration","Food Buff Duration");}
            else if(rule.Medical){Add(100d*QualityPlugin.Config.MedicalPotencyPerQuality*q,"medicinepotency","Medicine Potency");Add(100d*QualityPlugin.Config.MedicalDurationPerQuality*q,"medicineduration","Beneficial Effect Duration");}
            if(rule.Ammunition&&!rule.Medical)Add(100d*(Rules.Factor(rule.Native.GetValueOrDefault("FirepowerMultiplier",QualityPlugin.Config.NewStatPerQuality),q)-1),"ammodamage","Ammunition Damage");
            if(rule.Components.Contains("RangedWeapon")&&!rule.Medical)Add(-100d*(1d-1d/Rules.Factor(QualityPlugin.Config.NewStatPerQuality,q)),"weaponspread","Weapon Spread");
            if(rule.Components.Contains("RepairTool"))Add(added,"toolreach","Tool Reach");
            if(rule.Components.Contains("PowerContainer")){Add(added,"batterycapacity","Battery Capacity");Add(gear,"poweroutput","Power Output");}
            foreach(var transfer in item.Components.OfType<PowerTransfer>().Where(c=>c.CanBeOverloaded&&item.Repairables.Any()))
            {
                float baseline=GridEffects.Threshold(transfer,transfer.OverloadVoltage/Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q));
                if(baseline>0)Add(100d*(GridEffects.Threshold(transfer,transfer.OverloadVoltage)/baseline-1),"overloadthreshold","Overload Tolerance");
            }
            if(item.Components.OfType<RelayComponent>().Any(c=>c.MaxPower>0))Add(gear,"relaycapacity","Power Transfer Capacity");
            if(rule.Components.Contains("Engine"))Add(gear,"engineforce","Engine Force");
            if(rule.Components.Contains("Pump"))Add(gear,"pumpflow","Pump Flow");
            if(rule.Components.Contains("Fabricator"))Add(gear,"fabricationspeed","Fabrication Speed");
            if(rule.Components.Contains("Deconstructor"))Add(gear,"deconstructionspeed","Deconstruction Speed");
            if(rule.Components.Contains("Sonar"))Add(gear,"sonarrange","Sonar Range");
            foreach(var light in item.Components.OfType<LightComponent>())
            {
                float baseline=EquipmentEffects.BaseLightRange(light);
                if(baseline>0)Add(100d*(light.Range/baseline-1),"lightrange","Light Range");
            }
            if(rule.Components.Contains("OxygenGenerator"))Add(gear,"oxygenoutput","Oxygen Output");
            if(rule.Components.Contains("Reactor")||rule.Components.Contains("ReactorBase")){Add(gear,"poweroutput","Power Output");Add(-100d*(1d-1d/Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q)),"fueluse","Fuel Consumption");}
            if(rule.Components.Contains("Repairable"))Add(-100d*(1d-1d/Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q)),"deterioration","Deterioration Rate");
            if(item.Components.OfType<Powered>().Any(c=>!(c is PowerContainer)&&!(c is PowerTransfer)&&c.PowerConsumption>0))Add(-100d*(1d-1d/Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q)),"poweruse","Power Consumption");
            var wearable=item.GetComponent<Wearable>();
            if(wearable?.PressureProtection>0)Add(gear,"pressureprotection","Pressure Protection");
            if(wearable!=null)
                foreach(var pair in wearable.WearableStatValues)
                    if(pair.Value>0&&!(pair.Key==StatTypes.StoreBuyMultiplier&&FreeholderCompatibility.OwnsOutfit(item))&&!FreeholderCorporateCompatibility.OwnsTooltip(item))
                    {
                        string label=pair.Key==StatTypes.SwimmingSpeed?"Swimming Speed":pair.Key==StatTypes.WalkingSpeed?"Walking Speed":System.Text.RegularExpressions.Regex.Replace(pair.Key.ToString(),"([a-z])([A-Z])","$1 $2");
                        text+=Bonus(100d*pair.Value*Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q),StatName("stattypenames."+pair.Key.ToString().ToLowerInvariant(),label)+" (while worn)");
                    }
            if(FreeholderCompatibility.UplinkFactor(item)>1)Add(gear,"uplinkrange","Radio and Remote Control Range");
            return text;
        }

        static void WearableSkills(Wearable thisWearable,ref IReadOnlyDictionary<Identifier,float> skillModifiers)
        {
            if(thisWearable==null||!Applies(thisWearable.Item))return;
            float factor=Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(thisWearable.Item));
            skillModifiers=skillModifiers.ToDictionary(p=>p.Key,p=>p.Value>0?Rules.Finite((double)p.Value*factor):p.Value);
        }
        internal static void Install(Harmony h)
        {
            DetailedTooltips.Install(h);
            MachineryPresentation.Install(h);
            var tooltip=AccessTools.Method(typeof(Inventory.SlotReference),"GetTooltip");
            h.Patch(tooltip,transpiler:new HarmonyMethod(typeof(QualityPresentation),nameof(TooltipCode)));
            h.Patch(AccessTools.Method(typeof(Quality),nameof(Quality.AddTooltipInfo)),prefix:new HarmonyMethod(typeof(QualityPresentation),nameof(NativeStats)));
            h.Patch(AccessTools.Method(typeof(Fabricator),"CreateSelectedItemUI"),transpiler:new HarmonyMethod(typeof(QualityPresentation),nameof(FabricatorCode)));
            h.Patch(AccessTools.Method(typeof(Inventory),"DrawSlot"),transpiler:new HarmonyMethod(typeof(QualityPresentation),nameof(SlotCode)));
            h.Patch(AccessTools.Method(typeof(Wearable),nameof(Wearable.AddTooltipInfo),new[]{typeof(Wearable),typeof(IReadOnlyList<DamageModifier>),typeof(IReadOnlyDictionary<Identifier,float>),typeof(LocalizedString).MakeByRefType()}),prefix:new HarmonyMethod(typeof(QualityPresentation),nameof(WearableSkills)));
        }
        static bool Call(CodeInstruction code,MethodInfo method)=>code.operand is MethodInfo actual&&actual==method;
        static void Replace(CodeInstruction code,string name){code.opcode=OpCodes.Call;code.operand=AccessTools.Method(typeof(QualityPresentation),name);}
        static readonly MethodInfo NameMethod=AccessTools.Method(typeof(TextManager),nameof(TextManager.GetWithVariable),new[]{typeof(string),typeof(string),typeof(LocalizedString),typeof(FormatCapitals)});
        static readonly MethodInfo TextMethod=AccessTools.Method(typeof(TextManager),nameof(TextManager.Get),new[]{typeof(string)});
        static IEnumerable<CodeInstruction> TooltipCode(IEnumerable<CodeInstruction> input)
        {
            var code=input.ToList();int descriptions=0,grades=0,gates=0,names=0;
            foreach(var op in code)
            {
                if(Call(op,AccessTools.PropertyGetter(typeof(Item),nameof(Item.Description)))&&descriptions==0){Replace(op,nameof(Description));descriptions++;}
                else if(Call(op,AccessTools.PropertyGetter(typeof(Item),nameof(Item.Quality)))){Replace(op,nameof(DisplayGrade));grades++;}
                else if(op.operand is MethodInfo m&&m.DeclaringType==typeof(Item)&&m.Name=="GetComponent"&&m.IsGenericMethod&&m.GetGenericArguments().SequenceEqual(new[]{typeof(Quality)})){Replace(op,nameof(BadgeComponent));gates++;}
                else if(Call(op,NameMethod)){Replace(op,nameof(QualityName));names++;}
            }
            if(descriptions!=1||grades!=1||gates!=1||names<2)throw new InvalidOperationException("Unexpected native item tooltip layout.");
            return code;
        }
        static IEnumerable<CodeInstruction> FabricatorCode(IEnumerable<CodeInstruction> input)
        {
            var code=input.ToList();int clamps=0,names=0,labels=0;
            var clamp=AccessTools.Method(typeof(Math),nameof(Math.Clamp),new[]{typeof(int),typeof(int),typeof(int)});
            foreach(var op in code)
            {
                if(Call(op,NameMethod)){Replace(op,nameof(QualityName));names++;}
                else if(Call(op,TextMethod)){Replace(op,nameof(QualityText));labels++;}
                else if(Call(op,clamp)){Replace(op,nameof(PreviewGrade));clamps++;}
            }
            if(clamps!=2||names<2||labels<2)throw new InvalidOperationException("Unexpected native fabrication quality preview.");
            return code;
        }
        static IEnumerable<CodeInstruction> SlotCode(IEnumerable<CodeInstruction> input)
        {
            var code=input.ToList();int colors=0;
            foreach(var op in code)
            {
                if(Call(op,AccessTools.PropertyGetter(typeof(Item),nameof(Item.Quality))))Replace(op,nameof(DisplayGrade));
                else if(Call(op,AccessTools.Method(typeof(GUIStyle),nameof(GUIStyle.GetQualityColor)))){Replace(op,nameof(GradeColor));colors++;}
            }
            if(colors!=2)throw new InvalidOperationException("Unexpected native quality border drawing.");
            return code;
        }
    }
}
