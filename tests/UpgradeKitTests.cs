using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

// Native item use/quality/resource methods; input and world access are fixture
// stubs here. The initialized-game probe separately tests physical interaction.
public static partial class UpgradeKitTests
{
    const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    static readonly List<string> checks=new();
    static bool aim,reach;
    static T Bare<T>()=>(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static FieldInfo Field(Type t,string n){for(;t!=null;t=t.BaseType){var f=t.GetField(n,F|BindingFlags.DeclaredOnly);if(f!=null)return f;}throw new Exception(n);}
    static void Set(object o,string n,object v)=>Field(o.GetType(),n).SetValue(o,v);
    static void Empty(object o,string n){var f=Field(o.GetType(),n);f.SetValue(o,Activator.CreateInstance(f.FieldType));}
    static void Check(bool yes,string label){if(!yes)throw new Exception(label);checks.Add("PASS: "+label);}
    static void Near(float a,float b,string label)=>Check(float.IsFinite(a)&&Math.Abs(a-b)<Math.Max(.001,Math.Abs(b)*.0001),label+" expected="+b+" actual="+a);
    static Item Item(string xml,int q=0){var i=(Item)typeof(NativeTests).GetMethod("Item",F).Invoke(null,new object[]{xml});i.Quality=q;return i;}
    static void Add(Item i,ItemComponent c){i.Components.Add(c);var types=(Dictionary<Type,List<ItemComponent>>)Field(typeof(Item),"componentsByType").GetValue(i);for(var t=c.GetType();typeof(ItemComponent).IsAssignableFrom(t);t=t.BaseType)types[t]=new(){c};}
    static T Component<T>(Item i) where T:ItemComponent{var c=Bare<T>();Set(c,"item",i);Add(i,c);return c;}
    static Character Person(Item held)
    {
        var c=(Character)typeof(GenericHookTests).GetMethod("Person",F).Invoke(null,null);
        Hands(c,held,held);return c;
    }
    static void Hands(Character c,Item right,Item left)
    {
        var inv=Bare<CharacterInventory>();Set(inv,"Owner",c);Set(c,"<Inventory>k__BackingField",inv);
        var types=new[]{InvSlotType.RightHand,InvSlotType.LeftHand};var items=new[]{right,left};var slots=new Inventory.ItemSlot[2];var map=new Dictionary<InvSlotType,List<Inventory.ItemSlot>>();
        for(int n=0;n<2;n++){slots[n]=new Inventory.ItemSlot(inv);((List<Item>)Field(slots[n].GetType(),"items").GetValue(slots[n])).Add(items[n]);Set(items[n],"parentInventory",inv);map[types[n]]=new(){slots[n]};}
        Set(inv,"capacity",2);Set(inv,"slots",slots);Set(inv,"slotsByType",map);Set(inv,"<SlotTypes>k__BackingField",types);
    }
    static bool Yes(ref bool __result){__result=true;return false;}
    static bool No(ref bool __result){__result=false;return false;}
    static bool Input(InputType inputType,ref bool __result){__result=aim&&inputType==InputType.Aim;return false;}
    static bool Access(ref bool __result){__result=reach;return false;}
    public static string[] Run(Assembly quality,string root)
    {
        checks.Clear();aim=reach=true;
        var plugin=quality.GetType("QualityUnbound.QualityPlugin",true);var configField=plugin.GetField("Config",F);var old=configField.GetValue(null);var settings=Activator.CreateInstance(quality.GetType("QualityUnbound.Settings",true));
        settings.GetType().GetProperty("EquipmentPerQuality").SetValue(settings,.1f);configField.SetValue(null,settings);
        var store=quality.GetType("QualityUnbound.GradeStore",true);int Q(Item i)=>(int)store.GetMethod("Stored",F).Invoke(null,new object[]{i});
        var kits=quality.GetType("QualityUnbound.UpgradeKits",true);var apply=kits.GetMethod("Apply",F);bool Supported(Item i)=>(bool)kits.GetMethod("Supported",F).Invoke(null,new object[]{i});
        string Apply(Item k,Character c,Item t)=>(string)apply.Invoke(null,new object[]{k,c,t}).ToString();
        var fixtures=new Harmony("qualityunbound.tests.kits.environment");var oldSpawner=Entity.Spawner;
        fixtures.Patch(AccessTools.PropertyGetter(typeof(Character),nameof(Character.CanInteract)),prefix:new HarmonyMethod(typeof(UpgradeKitTests),nameof(Yes)));
        fixtures.Patch(AccessTools.PropertyGetter(typeof(Character),nameof(Character.IsUnconscious)),prefix:new HarmonyMethod(typeof(UpgradeKitTests),nameof(No)));
        fixtures.Patch(AccessTools.Method(typeof(Character),nameof(Character.IsKeyDown)),prefix:new HarmonyMethod(typeof(UpgradeKitTests),nameof(Input)));
        fixtures.Patch(kits.GetMethod("Nearby",F),prefix:new HarmonyMethod(typeof(UpgradeKitTests),nameof(Access)));
        Entity.Spawner=Bare<EntitySpawner>();Empty(Entity.Spawner,"spawnOrRemoveQueue");
        var xml=XDocument.Load(Path.Combine(root,"Content/Items/UpgradeKit.xml")).Root.Element("Item");
        Item Kit(int q){var i=Item(xml.ToString(),q);Set(i,"hasStatusEffectsOfType",new bool[Enum.GetValues<ActionType>().Max(a=>(int)a)+1]);var holdable=new Holdable(i,i.Prefab.ConfigElement.GetChildElement("Holdable"));Add(i,holdable);return i;}
        try
        {
            foreach(int q in new[]{0,20,100,1000000})
            {
                var kit=Kit(q);var c=Person(kit);var machine=Item("<Item identifier='qu_kit_engine'><Engine/><Repairable/></Item>");var engine=Component<Engine>(machine);engine.MaxForce=100;machine.Condition=40;c.FocusedItem=machine;
                Check(Supported(machine),"Engine is eligible for kits");
                // Aiming uses SecondaryUse before normal Use in the real frame.
                // Also exercise a legacy saved kit retaining the old flag.
                kit.GetComponent<Holdable>().DeleteOnUse=true;
                kit.SecondaryUse(.016f,c);kit.SecondaryUse(.016f,c);
                var aimQueue=Field(typeof(EntitySpawner),"spawnOrRemoveQueue").GetValue(Entity.Spawner);
                Near((int)aimQueue.GetType().GetProperty("Count").GetValue(aimQueue),0,"Repeated aim never queues kit removal Q"+q);
                Near(kit.Condition,100,"Aiming retains full kit condition Q"+q);
                kit.Use(.016f,c);Near(Q(machine),q,"Native Item.Use installs full kit quality Q"+q);Near(machine.ConditionPercentage,40,"Upgrade preserves damage fraction Q"+q);
                Near(engine.MaxForce,100*(1+.1f*q),"Native thrust after upgrade Q"+q);Near(kit.Condition,q>0?0:100,"Kit consumed only for an improvement Q"+q);
                var queue=Field(typeof(EntitySpawner),"spawnOrRemoveQueue").GetValue(Entity.Spawner);int queued=(int)queue.GetType().GetProperty("Count").GetValue(queue);Near(queued,q>0?1:0,"Native successful-use removal queued Q"+q);
                kit.Use(.016f,c);Near((int)queue.GetType().GetProperty("Count").GetValue(queue),queued,"Held input cannot reuse spent kit Q"+q);queue.GetType().GetMethod("Clear").Invoke(queue,null);
                var saved=new XElement("Item");store.GetMethod("Write",F).Invoke(null,new object[]{machine,saved});Check(q==0||saved.Attribute("qualityunboundq")?.Value==q.ToString(),"Upgraded machine writes full save grade Q"+q);
            }
            var batteryItem=Item("<Item identifier='qu_kit_battery'><PowerContainer/></Item>");var battery=Component<PowerContainer>(batteryItem);Set(battery,"capacity",1000f);Set(battery,"adjustedCapacity",1000f);Set(battery,"charge",250f);
            var chargedKit=Kit(100);Check(Apply(chargedKit,Person(chargedKit),batteryItem)=="Success","Battery upgrade succeeds");Near(battery.GetCapacity(),6000,"Native battery capacity after Q100 kit");Near(battery.Charge,1500,"Battery retains 25 percent charge");
            var same=Kit(100);Check(Apply(same,Person(same),batteryItem)=="NoImprovement","Equal grade refused");Near(same.Condition,100,"Equal-grade refusal retains kit");
            settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");settings.GetType().GetProperty("MaximumQuality").SetValue(settings,20);
            var capKit=Kit(100);var normal=Item("<Item identifier='qu_kit_pump'><Pump/></Item>");Component<Pump>(normal).MaxFlow=80;
            Check(Apply(capKit,Person(capKit),normal)=="Success","Capped kit upgrade succeeds");Near(Q(normal),20,"New upgrade respects Q20 cap");
            var capped=Kit(20);Check(Apply(capped,Person(capped),batteryItem)=="NoImprovement","Capped mode cannot downgrade stored Q100");Near(Q(batteryItem),100,"Higher stored grade retained");
            settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");
            var fresh=Kit(100);var user=Person(fresh);aim=false;Check(Apply(fresh,user,normal)=="Aim","Deliberate aiming required");aim=true;reach=false;Check(Apply(fresh,user,normal)=="OutOfReach","Inaccessible machine refused");reach=true;
            Check(Apply(fresh,user,null)=="NoTarget","No target refused");Check(Apply(fresh,null,normal)=="HoldKit","Missing user refused");
            var other=Kit(100);Check(Apply(other,user,normal)=="HoldKit","Another kit outside the user's hands cannot be spent");
            Check(fresh.GetComponent<Holdable>().AllowedSlots.Contains(InvSlotType.RightHand|InvSlotType.LeftHand)&&!fresh.GetComponent<Holdable>().AllowedSlots.Contains(InvSlotType.RightHand)&&!fresh.GetComponent<Holdable>().AllowedSlots.Contains(InvSlotType.LeftHand),"Native kit equipment requires both hands");
            var dualLow=Kit(20);var dualHigh=Kit(100);var dual=Person(dualLow);
            Hands(dual,dualLow,dualHigh);
            var unmodified=Item("<Item identifier='qu_dual_engine'><Engine/></Item>");Component<Engine>(unmodified).MaxForce=100;dual.FocusedItem=unmodified;
            dualLow.Use(.016f,dual);dualHigh.Use(.016f,dual);
            Near(Q(unmodified),0,"Legacy two-kit input cannot upgrade twice");Near(dualLow.Condition,100,"Legacy lower kit is retained");Near(dualHigh.Condition,100,"Legacy higher kit is retained");
            Check(Apply(dualLow,dual,unmodified)=="HoldKit"&&Apply(dualHigh,dual,unmodified)=="HoldKit","Both legacy one-handed attempts return an equip notification");
            foreach(string component in new[]{"Wearable","MeleeWeapon","Projectile","Holdable","PowerTransfer"})
            {var i=Item("<Item identifier='qu_kit_reject_"+component+"'><"+component+"/></Item>");Check(!Supported(i),"Unsupported fixture rejected: "+component);}
            var excluded=Item("<Item identifier='qu_kit_ore' tags='ore'><LightComponent/></Item>");Check(!Supported(excluded),"Materials remain excluded");
            var relayItem=Item("<Item identifier='qu_kit_relay'><RelayComponent/></Item>");var relay=Component<RelayComponent>(relayItem);relay.MaxPower=1000;
            Check(Supported(relayItem),"Positive-capacity relay qualifies without Repairable");var relayKit=Kit(100);
            Check(Apply(relayKit,Person(relayKit),relayItem)=="Success","Native kit application upgrades relay");Near(relay.MaxPower,11000,"Upgraded relay gains real transfer capacity");
            Near(fresh.Condition,100,"Rejected attempts never consume a kit");
            var preview=quality.GetType("QualityUnbound.EffectiveStats").GetMethod("Read",F).Invoke(null,new object[]{fresh,true});Check(((string)Field(preview.GetType(),"Summary").GetValue(preview)).Contains("Installs Q100"),"Built-in preview states the installed quality");
#if CLIENT
            fixtures.Patch(AccessTools.Method(typeof(PlayerInput),nameof(PlayerInput.KeyDown),new[]{typeof(InputType)}),prefix:new HarmonyMethod(typeof(UpgradeKitTests),nameof(No)));
#endif
            VendorUpgrades(quality,settings);
#if CLIENT
            var hovered=Item("<Item identifier='qu_hover_engine'><Engine/><Repairable/></Item>");Component<Engine>(hovered).MaxForce=100;
            var nativeLines=new List<ColoredText>{new ColoredText("Engine",Microsoft.Xna.Framework.Color.White,false,false),new ColoredText("Native instruction",Microsoft.Xna.Framework.Color.Cyan,false,false)};
            Set(hovered,"texts",nativeLines);
            foreach(int grade in new[]{0,2,20,100})
            {
                hovered.Quality=grade;hovered.Condition=hovered.MaxCondition*.4f;var lines=hovered.GetHUDTexts(null,false);
                Check(lines[0].Text=="Engine +"+grade,"Native cached hover displays full +level "+grade);
                string expected=grade==0?"100":"100 -> "+(100+grade*10).ToString("N0",System.Globalization.CultureInfo.InvariantCulture);
                Check(lines.Any(l=>l.Text=="Maximum engine force: "+expected),"Hover numbers match actual native engine force Q"+grade);
                Check(lines.Any(l=>l.Text=="Condition: "+(40+grade*2)+" / "+(100+grade*5)+" (40%)"),"Native hover shows current/max condition at Q"+grade);
                Check(nativeLines.Count==2&&nativeLines[0].Text=="Engine","Hover never changes native cached lines Q"+grade);
                Check(hovered.GetHUDTexts(null,false).Count==lines.Count,"Repeated hover never accumulates rows Q"+grade);
            }
            settings.GetType().GetProperty("Mode").SetValue(settings,"Capped");var limited=hovered.GetHUDTexts(null,false);
            Check(limited[0].Text=="Engine +100"&&limited.Any(l=>l.Text.Contains("+20 (capped)")),"Capped hover distinguishes stored and effective grade");
            Check(limited.Any(l=>l.Text=="Maximum engine force: 100 -> 300"),"Capped hover matches actual Q20 force");
            settings.GetType().GetProperty("Mode").SetValue(settings,"Unlimited");
            Check(hovered.GetHUDTexts(null,false).Any(l=>l.Text=="Maximum engine force: 100 -> 1,100"),"Unlimited hover refreshes without native cache reset");
            foreach(string mode in new[]{"Electrician goggles","Both","Floating labels"})
            {
                settings.GetType().GetProperty("MachineryDisplay").SetValue(settings,mode);
                Check(hovered.GetHUDTexts(null,false)[0].Text==(mode=="Electrician goggles"?"Engine":"Engine +100"),"Floating display follows selected mode: "+mode);
                Check(hovered.GetHUDTexts(null,false).Count(l=>l.Text.StartsWith("Condition: "))==(mode=="Electrician goggles"?0:1),"Live condition follows floating display mode without duplicate rows: "+mode);
            }
            var glasses=Item("<Item identifier='electriciansgoggles'><Wearable/><StatusHUD debugwiring='true'/></Item>");var hud=Component<StatusHUD>(glasses);hud.DebugWiring=true;var wearer=Person(glasses);
            var worn=quality.GetType("QualityUnbound.MachineryPresentation",true).GetMethod("WornGoggles",F);
            Check(!(bool)worn.Invoke(null,new object[]{hud,wearer}),"Goggles carried in a hand do not enable panel");
            typeof(GenericHookTests).GetMethod("Equip",F).Invoke(null,new object[]{wearer,InvSlotType.Head,glasses});
            Check((bool)worn.Invoke(null,new object[]{hud,wearer}),"Worn native wiring goggles enable panel");
            hud.DebugWiring=false;Check(!(bool)worn.Invoke(null,new object[]{hud,wearer}),"Unrelated StatusHUD does not enable machinery panel");
            var compose=quality.GetType("QualityUnbound.MachineryPresentation",true).GetMethod("Compose",F);
            hovered.Condition=hovered.MaxCondition*.4f;
            var damaged=(List<ColoredText>)compose.Invoke(null,new object[]{hovered,nativeLines,true,null,true});
            Check(damaged.Any(l=>l.Text=="Condition: 240 / 600 (40%)"),"Goggles display actual damaged and maximum condition");
            hovered.Condition=60;
            var damagedAgain=(List<ColoredText>)compose.Invoke(null,new object[]{hovered,nativeLines,true,null,true});
            Check(damagedAgain.Any(l=>l.Text=="Condition: 60 / 600 (10%)"&&l.Color==Microsoft.Xna.Framework.Color.Orange),"Goggles refresh condition and highlight critical damage without a reload");
            Check(hovered.GetHUDTexts(null,false).Any(l=>l.Text=="Condition: 60 / 600 (10%)"&&l.Color==Microsoft.Xna.Framework.Color.Orange),"Native hover refreshes critical current/max condition without a cache reset or reload");
#endif
            var authority=AccessTools.PropertyGetter(plugin,"Authority");var guard=new Harmony("qualityunbound.tests.kits.authority");
            try
            {
                guard.Patch(authority,prefix:new HarmonyMethod(typeof(UpgradeKitTests),nameof(No)));user.FocusedItem=normal;
                Check(Apply(fresh,user,normal)=="Unavailable","Non-authority application refused");fresh.Use(.016f,user);
                Near(Q(normal),20,"Non-authority native use cannot change machine grade");Near(fresh.Condition,100,"Non-authority native use cannot spend kit");
            }
            finally{guard.UnpatchSelf();}
            settings.GetType().GetProperty("ExcludedIdentifiers").SetValue(settings,new[]{"qualityunbound_upgradekit"});
            var disabled=Kit(1);Check(Apply(disabled,Person(disabled),normal)=="Unavailable","Explicit kit opt-out prevents application");Near(disabled.Condition,100,"Excluded kit is retained");
        }
        finally{Entity.Spawner=oldSpawner;fixtures.UnpatchSelf();configField.SetValue(null,old);}
        return checks.ToArray();
    }
}
