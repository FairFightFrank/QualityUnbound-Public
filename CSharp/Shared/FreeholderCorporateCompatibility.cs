using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    // Freeholder 0.1.45 adds conditional effects outside Wearable.StatValue.
    internal static class FreeholderCorporateCompatibility
    {
        const string Suit="freeholder_executive_suit",Uniform="freeholder_company_uniform";
        static MethodInfo employeeUniform,living,worn;
        static FieldInfo employees;
        internal static bool Applies(Item item)=>QualityPlugin.Enabled&&FreeholderCompatibility.Available&&employeeUniform!=null&&item!=null&&GradeStore.Rule(item).Eligible;
        static float Factor(Item item)=>Applies(item)?Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(item)):1;
        internal static bool OwnsTooltip(Item item)=>Applies(item)&&item.Prefab.Identifier==Suit.ToIdentifier();
        internal static void Install(Harmony h,Type hr)
        {
            employeeUniform=AccessTools.Method(hr,"EmployeeUniform");
            if(employeeUniform==null)return; // Older Freeholder has no corporate clothing.
            living=AccessTools.Method(hr,"Living");worn=AccessTools.Method(hr,"Worn");employees=AccessTools.Field(hr,"Employees");
            h.Patch(AccessTools.Method(hr,"UniformProtection"),prefix:new HarmonyMethod(typeof(FreeholderCorporateCompatibility),nameof(Protection)));
            h.Patch(AccessTools.Method(hr,"Skill"),postfix:new HarmonyMethod(typeof(FreeholderCorporateCompatibility),nameof(Skill)));
            h.Patch(AccessTools.Method(hr,"WorkforceStat"),postfix:new HarmonyMethod(typeof(FreeholderCorporateCompatibility),nameof(Stat)));
            h.Patch(AccessTools.Method(hr,"CorporateReputation"),transpiler:new HarmonyMethod(typeof(FreeholderCorporateCompatibility),nameof(ReputationCode)));
            h.Patch(AccessTools.Method(typeof(CharacterInfo),"GiveExperience"),transpiler:new HarmonyMethod(typeof(FreeholderCorporateCompatibility),nameof(ExperienceCode)));
#if CLIENT
            h.Patch(AccessTools.Method(hr,"CorporateTooltip"),prefix:new HarmonyMethod(typeof(FreeholderCorporateCompatibility),nameof(Tooltip)));
#endif
        }
        static float UniformFactor(Character c)=>Factor((Item)employeeUniform.Invoke(null,new object[]{c}));
        internal static float ProtectionValue(Item item)=>Math.Min(1,FreeholderCompatibility.OutfitDiscount(GradeStore.Effective(item)));
        static bool Protection(Item __0,ref float __result){if(!Applies(__0))return true;__result=ProtectionValue(__0);return false;}
        static void Skill(Character __0,ref float __1)
        {if(QualityPlugin.Enabled&&FreeholderCompatibility.Available)__1=Rules.Finite(__1+25d*(UniformFactor(__0)-1));}
        static void Stat(Character __0,StatTypes __1,ref float __2)
        {
            if(!QualityPlugin.Enabled||!FreeholderCompatibility.Available)return;
            double amount=__1==StatTypes.ExperienceGainMultiplier?1:__1==StatTypes.MovementSpeed||__1==StatTypes.RepairSpeed?.5:0;
            if(amount!=0)__2=Rules.Finite(__2+amount*(UniformFactor(__0)-1));
        }
        static float ReputationFactor()
        {
            if(!QualityPlugin.Enabled||!FreeholderCompatibility.Available)return 1;
            float best=1;
            foreach(var info in (IEnumerable<CharacterInfo>)employees.GetValue(null))
                if((bool)living.Invoke(null,new object[]{info}))best=Math.Max(best,Factor((Item)worn.Invoke(null,new object[]{info.Character,Suit})));
            return best;
        }
        static float ReputationGain()=>Rules.Finite(1d+.05d*ReputationFactor());
        static float ReputationLoss()=>Rules.Finite(Math.Max(0,1d-.05d*ReputationFactor()));
        static int ExperienceAmount(float amount,CharacterInfo info)
        {
            if(info?.Character==null||!QualityPlugin.Enabled||!FreeholderCompatibility.Available||!Applies((Item)employeeUniform.Invoke(null,new object[]{info.Character})))return (int)amount;
            if(!(amount>0))return 0;
            return (int)Math.Min((double)amount,Math.Max(0L,(long)int.MaxValue-info.ExperiencePoints));
        }
        static IEnumerable<CodeInstruction> ExperienceCode(IEnumerable<CodeInstruction> input)
        {
            int matches=0;
            foreach(var op in input)
            {
                if(op.opcode==OpCodes.Conv_I4){op.opcode=OpCodes.Ldarg_0;op.operand=null;yield return op;yield return CodeInstruction.Call(typeof(FreeholderCorporateCompatibility),nameof(ExperienceAmount));matches++;}
                else yield return op;
            }
            if(matches!=1)throw new InvalidOperationException("Freeholder uniform XP conversion layout changed.");
        }
        static IEnumerable<CodeInstruction> ReputationCode(IEnumerable<CodeInstruction> input)
        {
            int matches=0;
            foreach(var op in input)
            {
                if(op.opcode==OpCodes.Ldc_R4&&(Equals(op.operand,1.05f)||Equals(op.operand,.95f)))
                {string method=Equals(op.operand,1.05f)?nameof(ReputationGain):nameof(ReputationLoss);op.opcode=OpCodes.Call;op.operand=AccessTools.Method(typeof(FreeholderCorporateCompatibility),method);matches++;}
                yield return op;
            }
            if(matches!=2)throw new InvalidOperationException("Freeholder corporate reputation layout changed.");
        }
#if CLIENT
        static string Value(double value)=>value.ToString("+#,0.##;-#,0.##;0",CultureInfo.InvariantCulture);
        static string Row(double amount,string label,bool percent=true)=>"\n  ‖color:gui.green‖"+Value(amount)+(percent?"%":"")+"‖color:end‖ "+label;
        static bool Tooltip(Wearable __0,ref LocalizedString __1)
        {
            var item=__0.Item;if(!Applies(item))return true;double f=Factor(item);string text;
            if(item.Prefab.Identifier==Suit.ToIdentifier())
                text=Row(-5*f,"Merchant Buying Prices (while worn; minimum price: 1 mark)")+Row(5*f,"Merchant Selling Prices (while worn)")+
                    Row(5*f,"Reputation Gained (strongest employed wearer)")+Row(-Math.Min(100,5*f),"Reputation Lost (strongest employed wearer)");
            else if(item.Prefab.Identifier==Uniform.ToIdentifier())
                text="\nWhile worn by an employed Assistant:"+Row(25*f,"All Skills",false)+Row(100*f,"Experience Gained")+Row(50*f,"Repair Speed")+
                    Row(50*f,"Movement Speed")+Row(-100d*ProtectionValue(item),"Damaging Affliction Strength");
            else return true;
            __1+=(LocalizedString)text;return false;
        }
#endif
        internal static void Clear(){employeeUniform=living=worn=null;employees=null;}
    }
}
