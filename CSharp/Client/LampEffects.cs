using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class LampEffects
    {
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(LightComponent),nameof(LightComponent.Update)),prefix:new HarmonyMethod(typeof(LampEffects),nameof(Refresh)));
            h.Patch(AccessTools.Method(typeof(LightComponent),nameof(LightComponent.OnItemLoaded)),postfix:new HarmonyMethod(typeof(LampEffects),nameof(Refresh)));
            h.Patch(AccessTools.Constructor(typeof(LightComponent),new[]{typeof(Item),typeof(ContentXElement)}),postfix:new HarmonyMethod(typeof(LampEffects),nameof(Refresh)));
            h.Patch(AccessTools.PropertySetter(typeof(LightComponent),nameof(LightComponent.Range)),postfix:new HarmonyMethod(typeof(LampEffects),nameof(Refresh)));
        }
        internal static void RefreshItem(Item item){foreach(var light in item.GetComponents<LightComponent>())Refresh(light);}
        static void Refresh(LightComponent __instance)
        {
            var light=__instance.Light;if(light==null)return;
            float range=__instance.Range;if(light.Range==range)return;
            // The shared component getter already caps quality at the native
            // radius. Leave all renderer setters and geometry unmodified.
            light.Range=range;
            __instance.Item.ResetCachedVisibleSize();
        }
    }
}
