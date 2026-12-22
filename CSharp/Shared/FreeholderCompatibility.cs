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
    // Optional integration with the installed Freeholder 0.1.44/0.1.45 equipment APIs.
    // Freeholder remains responsible for permissions, mode switching and talents.
    internal static class FreeholderCompatibility
    {
        const string Outfit="freeholder_proprietor_outfit",Uplink="freeholder_sovereign_command_uplink";
        static FieldInfo active;
        static MethodInfo refresh;
        static bool installed;
        internal static bool Available=>installed&&active?.GetValue(null) is bool running&&running;
        internal static bool OwnsOutfit(Item item)=>QualityPlugin.Enabled&&Available&&item?.Prefab.Identifier==Outfit.ToIdentifier()&&GradeStore.Rule(item).Eligible;
        internal static bool OwnsUplink(Item item)=>QualityPlugin.Enabled&&Available&&item?.Prefab.Identifier==Uplink.ToIdentifier()&&GradeStore.Rule(item).Eligible;
        internal static bool OwnsHarness(Item item)=>QualityPlugin.Enabled&&Available&&item?.Prefab.Identifier=="freeholder_abyssal_cargo_harness".ToIdentifier()&&GradeStore.Rule(item).Eligible;
        internal static void Install(Harmony h)
        {
            if(h==null||installed)return;
            var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetType("Freeholder.OutfitQuality")!=null);
            if(assembly==null)return;
            var outfit=assembly.GetType("Freeholder.OutfitQuality");
            active=AccessTools.Field(assembly.GetType("Freeholder.TerritoryPlugin"),"Active");
            var modifiers=AccessTools.Method(outfit,"Modifiers");
            var eligible=AccessTools.Method(assembly.GetType("Freeholder.UplinkController"),"Eligible");
            if(active==null||modifiers==null||eligible==null)throw new MissingMethodException("Freeholder equipment integration API changed.");
            h.Patch(modifiers,prefix:new HarmonyMethod(typeof(FreeholderCompatibility),nameof(OutfitModifiers)));
            h.Patch(eligible,transpiler:new HarmonyMethod(typeof(FreeholderCompatibility),nameof(UplinkCode)));
#if CLIENT
            h.Patch(AccessTools.Method(outfit,"Tooltip"),prefix:new HarmonyMethod(typeof(FreeholderCompatibility),nameof(OutfitTooltip)));
#endif
            FreeholderCorporateCompatibility.Install(h,assembly.GetType("Freeholder.HumanResources"));
            FreeholderBionicsCompatibility.Install(h,assembly);
            refresh=AccessTools.Method(outfit,"RefreshExisting");installed=true;
            refresh.Invoke(null,null);
        }
        internal static float OutfitDiscount(int q)=>Rules.Finite(.05d+.01d*q);
        internal static float OutfitDamage(int q)=>Rules.Finite(Math.Max(0,.9d-.02d*q));
        static bool OutfitModifiers(Wearable __0,IEnumerable<DamageModifier> __1)
        {
            if(!OwnsOutfit(__0.Item))return true;
            int q=GradeStore.Effective(__0.Item);
            __0.WearableStatValues[StatTypes.StoreBuyMultiplier]=OutfitDiscount(q);
            float damage=OutfitDamage(q);
            foreach(var modifier in __1)modifier.DamageMultiplier=damage;
            return false;
        }
#if CLIENT
        static bool OutfitTooltip(Wearable __0,ref LocalizedString __1)
        {
            // These Freeholder branches otherwise append fixed XML/base values
            // after our effective rows. Keep its storage information only.
            if(OwnsUplink(__0.Item))return false;
            if(OwnsHarness(__0.Item))
            {
                var container=__0.Item.GetComponent<ItemContainer>();
                string harnessInfo="";
                void Info(string amount,string key,string fallback)
                {
                    harnessInfo+="\n  ‖color:gui.green‖"+amount+"‖color:end‖ "+TextManager.Get("freeholder.gear."+key).Fallback(fallback).Value;
                }
                if(container?.Inventory!=null)
                {
                    Info(container.Inventory.Capacity.ToString(),"storageslots","Storage slots");
                    Info(container.GetMaxStackSize(0).ToString(),"stacklimit","Stack limit (stackable items)");
                }
                __1+=(LocalizedString)(harnessInfo+"\n"+TextManager.Get("freeholder.gear.cargoslowdown").Fallback("Stored cargo does not slow you down.").Value);
                return false;
            }
            if(!OwnsOutfit(__0.Item))return true;
            float discount=OutfitDiscount(GradeStore.Effective(__0.Item));
            if(!string.IsNullOrWhiteSpace(__1?.Value))__1+=(LocalizedString)'\n';
            __1+=(LocalizedString)("  ‖color:gui.green‖-"+(100d*discount).ToString("0.##",CultureInfo.InvariantCulture)+"%‖color:end‖ "+
                TextManager.Get("freeholder.outfit.buyingprices").Fallback("Merchant buying prices (while worn)").Value+
                (discount>=1?" (minimum price: 1 mark)":""));
            return false;
        }
#endif
        internal static float UplinkFactor(Item item)=>OwnsUplink(item)?
            Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,GradeStore.Effective(item)):1;
        internal static float UplinkRangeSquared(Character wearer)
        {
            float factor=UplinkFactor(wearer?.Inventory?.GetItemInLimbSlot(InvSlotType.Headset));
            return Rules.Finite(35000d*35000d*factor*factor);
        }
        static IEnumerable<CodeInstruction> UplinkCode(IEnumerable<CodeInstruction> input)
        {
            int replaced=0;
            foreach(var instruction in input)
            {
                if(instruction.opcode==OpCodes.Ldc_R4&&Equals(instruction.operand,35000f*35000f))
                {
                    instruction.opcode=OpCodes.Ldarg_1;instruction.operand=null;yield return instruction;
                    yield return CodeInstruction.Call(typeof(FreeholderCompatibility),nameof(UplinkRangeSquared));replaced++;
                }
                else yield return instruction;
            }
            if(replaced!=1)throw new InvalidOperationException("Freeholder uplink range layout changed.");
        }
        internal static void Range(ItemComponent __instance,ref float __result)=>__result=Rules.Finite((double)__result*UplinkFactor(__instance.Item));
        internal static string Description(Item item,string original)
        {
            if(!QualityPlugin.Enabled||GradeStore.Effective(item)==0)return original;
            if(item.Prefab.Identifier=="freeholder_abyssal_cargo_harness".ToIdentifier())
                return original.Replace("While worn: +50% swimming speed and +25% walking speed.","Movement bonuses while worn are listed below.");
            if(UplinkFactor(item)>1)
                return original.Replace("within 350 metres","within "+(350d*UplinkFactor(item)).ToString("#,0.##",CultureInfo.InvariantCulture)+" metres");
            return original;
        }
        internal static void Clear(){if(Available&&!QualityPlugin.Active)refresh?.Invoke(null,null);installed=false;active=null;refresh=null;FreeholderCorporateCompatibility.Clear();}
    }
}
