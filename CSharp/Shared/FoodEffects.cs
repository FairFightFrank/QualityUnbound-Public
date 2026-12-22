using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    internal static class FoodEffects
    {
        static readonly MethodInfo Clone=AccessTools.Method(typeof(object),"MemberwiseClone");
        internal static readonly Identifier Farming="farming".ToIdentifier();
        internal static void Install(Harmony h)=>h.Patch(AccessTools.Method(typeof(Fabricator),"GetFabricatedItemQuality"),prefix:new HarmonyMethod(typeof(FoodEffects),nameof(CookingSkill)));
        static void CookingSkill(ref FabricationRecipe fabricatedItem)
        {
            if(!QualityPlugin.Enabled||!QualityPlugin.Config.EnableExtendedCrafting||fabricatedItem.Quality.HasValue||!GradeStore.Rule(fabricatedItem.TargetItem).Food)return;
            // Only the quality calculation receives this copy. Recipe costs,
            // availability, crafting time and other mods' shared XML stay intact.
            fabricatedItem=(FabricationRecipe)Clone.Invoke(fabricatedItem,null);
            AccessTools.Field(typeof(FabricationRecipe),"RequiredSkills").SetValue(fabricatedItem,ImmutableArray.Create(new Skill(Farming,20)));
        }
        internal static int ChefQuality(float skill)
        {
            int native=skill>=75?2:skill>=50?1:0;
            return Rules.Effective(Rules.AddGrade(native,Rules.SkillBonus(skill)),QualityPlugin.Config);
        }
        internal static void Preview(List<EffectiveStats.Row> rows,Affliction a,StatusEffect delivery,float potency,float persistence,string group,bool advanced,bool perSecond)
        {
            // A precise standalone meal estimate is possible for a single,
            // constant-decay buff band. Never register a dose while hovering.
            var bands=a.Prefab.Effects.ToArray();
            if(bands.Length!=1||bands[0].StrengthChange>=0||a.Prefab.Duration>0)return;
            var band=bands[0];
            double window=perSecond?delivery.Duration:0;
            double supplied=a.NonClampedStrength*(perSecond?window:1);
            double BaseEnd(double duration)=>Math.Clamp(supplied+band.StrengthChange*window/duration,0,a.Prefab.MaxStrength);
            float baseline=(float)BaseEnd(1),effective=(float)BaseEnd(persistence);
            float b=band.GetStrengthFactor(baseline),v=band.GetStrengthFactor(effective);
            string prefix="food."+a.Identifier+".",note="one serving from no existing buff; natural decay included; before character modifiers, other food or treatments";
            void Add(string key,string label,double original,double value,string unit="%")=>rows.Add(new EffectiveStats.Row{Key=prefix+key,Label=label,BaseValue=original,Value=value,Unit=unit,Group=group,Advanced=advanced,Note=note});
            if(band.AfflictionStatValues.TryGetValue(StatTypes.MaximumHealthMultiplier,out var health))
                Add("health","Health bonus (one serving)",100d*MathHelper.Lerp(health.MinValue,health.MaxValue,b),100d*MathHelper.Lerp(health.MinValue,health.MaxValue,v)*potency);
            if(band.MaxSkillMultiplier>1)
                Add("skills","Skill bonus (one serving)",100d*(MathHelper.Lerp(band.MinSkillMultiplier,band.MaxSkillMultiplier,b)-1),100d*(MathHelper.Lerp(band.MinSkillMultiplier,band.MaxSkillMultiplier,v)-1)*potency);
            foreach(var id in band.ResistanceFor)
                Add("resist."+id,(id=="drunk"?"Alcohol":EffectiveStats.AfflictionName(id))+" resistance (one serving)",100d*MathHelper.Lerp(band.MinResistance,band.MaxResistance,b),100d*MathHelper.Lerp(band.MinResistance,band.MaxResistance,v)*potency);
            Add("remaining","Buff remaining after serving",baseline/-band.StrengthChange,effective/-band.StrengthChange*persistence,"s");
        }
    }
}
