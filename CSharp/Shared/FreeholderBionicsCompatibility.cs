using System;
using System.Globalization;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    // Freeholder 0.1.70 supplies vanilla-quality fallbacks plus Researcher
    // talents. QU owns quality; the original talent/fuel hooks stay active.
    internal static class FreeholderBionicsCompatibility
    {
#if CLIENT
        static MethodInfo equipped,action,fuel,copies;
#endif
        static bool Owns(Item item)=>FreeholderCompatibility.Available&&ProstheticEffects.Applies(item)&&ProstheticEffects.IsLimb(item);
        internal static void Install(Harmony h,Assembly assembly)
        {
            var type=assembly.GetType("Freeholder.Bionics");if(type==null)return;
            var managed=AccessTools.Method(type,"Managed");var proxy=AccessTools.Method(type,"ProxyQuality");
            if(managed==null||proxy==null)throw new MissingMethodException("Freeholder bionic quality API changed.");
            h.Patch(managed,postfix:new HarmonyMethod(typeof(FreeholderBionicsCompatibility),nameof(Managed)));
            h.Patch(proxy,prefix:new HarmonyMethod(typeof(FreeholderBionicsCompatibility),nameof(Proxy)));
#if CLIENT
            equipped=AccessTools.Method(type,"Equipped");action=AccessTools.Method(type,"ActionMultiplier");fuel=AccessTools.Method(type,"FuelMultiplier");
            copies=AccessTools.Method(assembly.GetType("Freeholder.ResearcherFour"),"Copies");
            h.Patch(AccessTools.Method(type,"Tooltip"),prefix:new HarmonyMethod(typeof(FreeholderBionicsCompatibility),nameof(Tooltip)));
#endif
        }
        static void Managed(Item __0,ref bool __result){if(Owns(__0))__result=false;}
        static bool Proxy(Item __0,Item __1,ref float __result)
        {if(!Owns(__1))return true;__result=0;return false;}
#if CLIENT
        static bool Tooltip(Wearable __0,ref LocalizedString __1)
        {
            var item=__0.Item;if(!Owns(item))return true;
            object[] args={item,null};if(!(bool)equipped.Invoke(null,args))return false;
            var wearer=(Character)args[1];string text="";
            void Add(string label,float value)
            {if(value!=0)text+="\n  ‖color:gui.green‖"+(100d*value).ToString("+0.##;-0.##;0",CultureInfo.InvariantCulture)+"%‖color:end‖ "+label;}
            Add("Researcher prosthetic action bonus",(float)action.Invoke(null,new object[]{item})-1);
            Add("Researcher passive bonus",.5f*(int)copies.Invoke(null,new object[]{wearer,"freeholder_re_the_perfect_specimen"}));
            Add("Researcher prosthetic fuel use",(float)fuel.Invoke(null,new object[]{item})-1);
            __1+=(LocalizedString)text;return false;
        }
#endif
        internal static void Clear()
        {
#if CLIENT
            equipped=action=fuel=copies=null;
#endif
        }
    }
}
