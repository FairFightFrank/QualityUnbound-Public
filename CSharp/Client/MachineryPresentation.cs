using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace QualityUnbound
{
    internal static class MachineryPresentation
    {
        static readonly HashSet<string> Keys=new(){"condition","engine.force","pump.flow","battery.capacity","battery.output","grid.overload","relay.capacity","fabricator.speed","deconstructor.speed","sonar.range","light.range","oxygen.output","reactor.output","reactor.fuel","power.rated","deterioration","turret.damage","turret.reload","turret.burst","turret.charge","turret.power"};
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(Item),nameof(Item.GetHUDTexts)),postfix:new HarmonyMethod(typeof(MachineryPresentation),nameof(Hover)));
            h.Patch(AccessTools.Method(typeof(StatusHUD),nameof(StatusHUD.DrawHUD)),postfix:new HarmonyMethod(typeof(MachineryPresentation),nameof(Goggles)));
            h.Patch(AccessTools.Method(typeof(CharacterHUD),nameof(CharacterHUD.Draw)),postfix:new HarmonyMethod(typeof(MachineryPresentation),nameof(WallHover)));
        }
        internal static bool Floating=>SyncService.LocalSettings.MachineryDisplay!="Electrician goggles";
        internal static bool GoggleDisplay=>SyncService.LocalSettings.MachineryDisplay!="Floating labels";
        internal static bool WornGoggles(StatusHUD hud,Character character)=>hud!=null&&hud.DebugWiring&&character?.Inventory!=null&&ReferenceEquals(character.Inventory.GetItemInLimbSlot(InvSlotType.Head),hud.Item);
        internal static string GradeText(Item item)=>"+"+GradeStore.Stored(item).ToString("N0",CultureInfo.InvariantCulture);
        internal static string StatText(EffectiveStats.Row row)
        {
            bool changed=row.BaseValue.HasValue&&Math.Abs(row.Value-row.BaseValue.Value)>Math.Max(.000001,Math.Abs(row.Value)*.000001);
            return row.Label+": "+(changed?EffectiveStats.Number(row.BaseValue.Value)+" -> ":"")+EffectiveStats.Number(row.Value)+
                (row.Rate||row.Unit=="/s"?"/s":string.IsNullOrEmpty(row.Unit)?"":" "+row.Unit);
        }
        internal static List<ColoredText> Compose(Item item,IReadOnlyList<ColoredText> original,bool expanded,Item heldKit=null,bool showCondition=false)
        {
            // Copy the native cached lines. Never put our suffix or live values
            // into Item.texts: that would duplicate or stale them after upgrades.
            var result=original.ToList();if(!QualityPlugin.Enabled||result.Count==0)return result;
            bool supported=UpgradeKits.Supported(item);
            if(!supported&&!VendorPresentation.InstalledPart(item))return result;
            int stored=GradeStore.Stored(item),effective=GradeStore.Effective(item);
            if(supported)result[0]=new ColoredText(result[0].Text+" "+GradeText(item),stored>0?(Color)QualityPresentation.GradeColor(stored):result[0].Color,false,false);
            var details=new List<ColoredText>();
            if(supported&&stored!=effective)details.Add(new ColoredText(TextManager.Get("qualityunbound.machine.cap").Fallback("Effective quality: +[quality] (capped)").Value.Replace("[quality]",effective.ToString("N0",CultureInfo.InvariantCulture)),Color.Orange,false,false));
            if(showCondition)details.Add(new ColoredText(TextManager.Get("qualityunbound.machine.condition").Fallback("Condition: [current] / [maximum] ([percent]%)").Value
                .Replace("[current]",EffectiveStats.Number(item.Condition)).Replace("[maximum]",EffectiveStats.Number(item.MaxCondition)).Replace("[percent]",EffectiveStats.Number(item.ConditionPercentage)),item.ConditionPercentage<25?Color.Orange:Color.LightGray,false,false));
            var rows=EffectiveStats.Read(item).Rows.Where(r=>(Keys.Contains(r.Key)||r.Key.StartsWith("Loaded turret ammunition.",StringComparison.Ordinal))&&(r.Value!=0||r.BaseValue.GetValueOrDefault()!=0))
                .GroupBy(r=>new{r.Key,r.Value,r.BaseValue}).Select(g=>g.First())
                .OrderBy(r=>r.Key=="deterioration"?3:r.Key=="power.rated"?2:r.Key=="condition"?1:0).ToArray();
            foreach(var row in rows.Take(expanded?rows.Length:4))details.Add(new ColoredText(StatText(row),effective>0?Color.LightGreen:Color.LightGray,false,false));
            VendorPresentation.Append(details,item,expanded);
            if(supported&&heldKit!=null&&UpgradeKits.IsKit(heldKit))
            {
                int kitGrade=GradeStore.Effective(heldKit);
                string message=kitGrade>stored?TextManager.Get("qualityunbound.machine.apply").Fallback("Upgrade to +[quality]: [InputType.Aim] + [InputType.Use]").Value:
                    TextManager.Get("qualityunbound.upgrade.noimprovement").Fallback("The kit must have higher quality than the machine.").Value;
                details.Add(new ColoredText(TextManager.ParseInputTypes(message.Replace("[quality]",kitGrade.ToString("N0",CultureInfo.InvariantCulture))).Value,Color.Cyan,false,false));
            }
            result.InsertRange(1,details);return result;
        }
        static void Hover(Item __instance,Character character,ref List<ColoredText> __result)
        {
            if(!QualityPlugin.Enabled||!Floating||!Inspectable(__instance))return;
            __result=Compose(__instance,__result,PlayerInput.KeyDown(InputType.ContextualCommand),character?.HeldItems.FirstOrDefault(UpgradeKits.IsKit),showCondition:true);
        }
        static void Goggles(StatusHUD __instance,SpriteBatch spriteBatch,Character character)
        {
            if(!QualityPlugin.Enabled||!GoggleDisplay||character!=Character.Controlled||!WornGoggles(__instance,character))return;
            Item item=Inspectable(character.FocusedItem)?character.FocusedItem:character.SelectedItem;
            if(!Inspectable(item)||!UpgradeKits.Nearby(character,item))return;
            var lines=Compose(item,new[]{new ColoredText(RichString.Rich(item.Name).SanitizedValue,GUIStyle.TextColorNormal,false,false)},true,character.HeldItems.FirstOrDefault(UpgradeKits.IsKit),showCondition:true);
            DrawPanel(spriteBatch,lines);
        }
        static bool Inspectable(Item item)=>UpgradeKits.Supported(item)||VendorPresentation.InstalledPart(item);
        // Structures never go through Item.GetHUDTexts. Give focused items
        // and interaction prompts priority over the wall behind them.
        internal static Structure WallAt(Vector2 cursor,Vector2 player)
        {
            if(Vector2.DistanceSquared(player,cursor)>UpgradeKits.Reach*UpgradeKits.Reach)return null;
            foreach(var wall in Structure.WallList)
                if(!wall.Removed&&VendorPresentation.HasUpgrades(wall)&&wall.IsMouseOn(cursor))return wall;
            return null;
        }
        static void WallHover(SpriteBatch spriteBatch,Character character,Camera cam)
        {
            if(!QualityPlugin.Enabled||character==null||character!=Character.Controlled||GUI.DisableHUD||GUI.DisableItemHighlights||
                CharacterHUD.HideHUD||CharacterHUD.IsCampaignInterfaceOpen||Character.IsMouseOnUI||Inventory.DraggingItemToWorld||
                character.IsIncapacitated||character.Stun>0||character.ShowInteractionLabels||character.FocusedItem!=null||
                character.FocusedCharacter!=null||character.SelectedItem!=null||character.DisableFocusingOnEntities||
                (character.ViewTarget!=null&&character.ViewTarget!=character))return;
            var head=character.Inventory?.GetItemInLimbSlot(InvSlotType.Head);
            bool goggles=GoggleDisplay&&WornGoggles(head?.GetComponent<StatusHUD>(),character);
            if(!Floating&&!goggles)return;
            var cursor=PlayerInput.MousePosition;
            var wall=WallAt(cam.ScreenToWorld(cursor),character.WorldPosition);
            if(wall==null)return;
            var lines=new List<ColoredText>{new ColoredText(wall.Name,GUIStyle.TextColorNormal,false,false)};
            VendorPresentation.Append(lines,wall,true);
            if(goggles)DrawPanel(spriteBatch,lines);
            if(!Floating)return;
            float step=GUIStyle.SmallFont.MeasureString("Ag").Y+GUI.IntScale(4);
            float width=lines.Max(line=>GUIStyle.SmallFont.MeasureString(line.Text).X);
            float x=Math.Max(0,Math.Min(cursor.X+GUI.IntScale(16),GameMain.GraphicsWidth-width-GUI.IntScale(8)));
            float y=Math.Max(0,cursor.Y-step*lines.Count-GUI.IntScale(12));
            foreach(var line in lines)
            {
                GUI.DrawString(spriteBatch,new Vector2(x,y),line.Text,line.Color,Color.Black*.7f,2,GUIStyle.SmallFont);
                y+=step;
            }
        }
        static void DrawPanel(SpriteBatch spriteBatch,List<ColoredText> lines)
        {
            float padding=GUI.IntScale(14),step=GUIStyle.SmallFont.MeasureString("Ag").Y+GUI.IntScale(5);
            float width=Math.Max(GUI.IntScale(330),lines.Select((l,i)=>(i==0?GUIStyle.SubHeadingFont:GUIStyle.SmallFont).MeasureString(l.Text).X).Max()+padding*2);
            width=Math.Min(width,GameMain.GraphicsWidth*.48f);
            int height=(int)(padding*2+step*(lines.Count+1));
            int top=Math.Max(GUI.IntScale(8),Math.Min((int)(GameMain.GraphicsHeight*.36f),GameMain.GraphicsHeight-height-GUI.IntScale(12)));
            var rect=new Rectangle((int)(GameMain.GraphicsWidth-width-GUI.IntScale(24)),top,(int)width,height);
            GUI.DrawRectangle(spriteBatch,rect,new Color(8,16,18,235),true);
            GUI.DrawRectangle(spriteBatch,rect,new Color(100,135,120),false);
            var position=new Vector2(rect.X+padding,rect.Y+padding);
            for(int i=0;i<lines.Count;i++)
            {
                var line=lines[i];
                GUI.DrawString(spriteBatch,position,line.Text,line.Color,Color.Black*.6f,1,i==0?GUIStyle.SubHeadingFont:GUIStyle.SmallFont);
                position.Y+=step;
            }
        }
    }
}
