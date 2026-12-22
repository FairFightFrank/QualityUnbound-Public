using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Barotrauma;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class DetailedTooltips
    {
        const string WorkshopId="3647060108";
        static readonly Regex Markup=new Regex("‖[^‖]*‖",RegexOptions.Compiled);
        sealed class Stamp { internal int Grade,Effective; internal string Description; internal bool Left,Right; internal long Time; }
        static ConditionalWeakTable<Inventory.SlotReference,Stamp> stamps=new ConditionalWeakTable<Inventory.SlotReference,Stamp>();
        static readonly HashSet<string> warned=new HashSet<string>();
        internal static bool MoreInfoEnabled()=>ContentPackageManager.EnabledPackages.All.Any(p=>p.UgcId.ToString().Contains(WorkshopId)||p.Name=="More Informative Descriptions");
        internal static string Compose(Item item,string description,bool expanded,bool moreInfo)
        {
            try{return ComposeCore(item,description,expanded,moreInfo);}
            catch(Exception error)
            {
                string id=item?.Prefab?.Identifier.Value??"unknown";
                if(warned.Add(id))LuaCsLogger.Log("[Quality Unbound] Detailed tooltip unavailable for "+id+": "+error.Message);
                return description+QualityPresentation.Stats(item)+"\nDetailed preview unavailable for this item.";
            }
        }
        static string ComposeCore(Item item,string description,bool expanded,bool moreInfo)
        {
            var preview=EffectiveStats.Read(item);
            string reference;
            description=AdaptMoreInfo(description,preview,moreInfo,out reference);
            string detail=Render(preview,expanded);
            // Keep the existing green bonus summary, Freeholder adapters and
            // vanilla protection/skill rows; append item-specific absolute values.
            return description+QualityPresentation.Stats(item)+detail+
                (expanded&&!string.IsNullOrEmpty(reference)&&!preview.Medicine?"\n\nDefinition reference (before quality):\n"+reference:"");
        }
        internal static string AdaptMoreInfo(string description,EffectiveStats.Preview preview,bool enabled,out string reference)
        {
            reference="";
            if(!enabled||string.IsNullOrEmpty(description)||(!preview.Medicine&&!preview.Combat))return description;
            // MID 0.0.89 places an identifier marker before its generated recipe,
            // price and stat sections. Never rewrite a hand-written description.
            int marker=description.IndexOf(" [id: ",StringComparison.Ordinal);
            if(marker<0)return description;
            int end=description.IndexOf(']',marker);if(end<0)return description;
            var labels=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Success","Failure","Drink/Eat"};
            var fields=new List<string>{"tMedS","tMedF","tDrink"};
            if(preview.Combat)
            {
                labels.UnionWith(new[]{"Damage","Reload","Spread","Unskilled spread","Penetration","Damage modifier","Explosion","StatusEffect"});
                fields.AddRange(new[]{"tDmg","tRel","tSp","tUSp","tPen","tWDM"});
            }
            // Read MID's current localized labels if its code is present. No
            // compile-time dependency, patching, or writes to Workshop files.
            var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("ExampleNamespace.ExampleMod",false)).FirstOrDefault(t=>t!=null);
            if(type!=null)foreach(string name in fields)
                if(type.GetField(name,BindingFlags.Static|BindingFlags.Public)?.GetValue(null) is string label&&!string.IsNullOrEmpty(label))labels.Add(label);
            int position=description.IndexOf('\n',end);
            while(position>=0&&position<description.Length)
            {
                int next=description.IndexOf('\n',position+1);
                string line=Markup.Replace(description.Substring(position+1,(next<0?description.Length:next)-position-1),"").Trim();
                line=Regex.Replace(line,@"\s+:",":");
                if(labels.Any(label=>line.StartsWith(label+":",StringComparison.OrdinalIgnoreCase)||line.StartsWith(label+" (",StringComparison.OrdinalIgnoreCase)))
                {reference=description.Substring(position+1);return description.Substring(0,position).TrimEnd();}
                position=next;
            }
            return description;
        }
        internal static string Render(EffectiveStats.Preview preview,bool expanded)
        {
            // Collapse repeated component readouts, not distinct effect payloads.
            var rows=preview.Rows.Where(r=>expanded||!r.Advanced)
                .Where(r=>r.Value!=0||r.BaseValue.GetValueOrDefault()!=0||r.Duration>0)
                .GroupBy(r=>new{r.Key,r.Label,r.Group,r.Value,r.BaseValue,r.Duration,r.BaseDuration,r.Rate,r.Unit,r.Note,r.Hint,r.Good})
                .Select(g=>g.First()).ToArray();if(rows.Length==0)return string.IsNullOrEmpty(preview.Summary)?"":"\n\n"+preview.Summary;
            // The vanilla font does not reliably include the Unicode arrow.
            var text=new StringBuilder("\n\nBase -> Effective");
            if(!string.IsNullOrEmpty(preview.Summary))text.Append('\n').Append(preview.Summary);
            string group=null;
            foreach(var row in rows)
            {
                if(!string.IsNullOrEmpty(row.Group)&&row.Group!=group)
                    text.Append("\n").Append(ActionName(row.Group));
                group=row.Group;
                text.Append("\n  ").Append(row.Label).Append(": ");
                bool changed=row.BaseValue.HasValue&&Math.Abs(row.Value-row.BaseValue.Value)>Math.Max(.000001,Math.Abs(row.Value)*.000001);
                if(changed)text.Append(EffectiveStats.Number(row.BaseValue.Value)).Append(" -> ");
                text.Append(row.Good?"‖color:gui.green‖":"‖color:gui.orange‖")
                    .Append(EffectiveStats.Number(row.Value));
                if(row.Rate||row.Unit=="/s")text.Append("/s");else if(!string.IsNullOrEmpty(row.Unit))text.Append(" ").Append(row.Unit);
                if(row.Duration>0){text.Append(" for ");if(row.BaseDuration.HasValue&&Math.Abs(row.Duration-row.BaseDuration.Value)>.0001)text.Append(EffectiveStats.Number(row.BaseDuration.Value)).Append(" -> ");text.Append(EffectiveStats.Number(row.Duration)).Append(" s");}
                text.Append("‖color:end‖");
                if(!expanded&&!string.IsNullOrEmpty(row.Hint))text.Append(" (").Append(row.Hint).Append(')');
            }
            // Vanilla supplies the Shift prompt. Put shared qualifications once
            // in expanded details instead of repeating them after every number.
            if(expanded)
            {
                text.Append("\n\nDetails: before character and target modifiers.");
                foreach(string note in rows.Select(r=>r.Note).Where(n=>!string.IsNullOrEmpty(n)).Distinct())text.Append("\n  ").Append(note);
            }
            return text.ToString();
        }
        static string ActionName(string group)=>group.Replace("OnSuccess","Successful use").Replace("OnFailure","Failed use").Replace("OnUse","On use").Replace("OnImpact","On impact").Replace("OnWearing","While worn");
        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Inventory.SlotReference),"TooltipNeedsRefresh"),postfix:new HarmonyMethod(typeof(DetailedTooltips),nameof(NeedsRefresh)));
            harmony.Patch(AccessTools.Method(typeof(Inventory.SlotReference),"RefreshTooltip"),postfix:new HarmonyMethod(typeof(DetailedTooltips),nameof(Refreshed)));
        }
        static Stamp Current(Item item)=>new Stamp{Grade=GradeStore.Stored(item),Effective=GradeStore.Effective(item),Description=item.Description,Time=Environment.TickCount64,
            Left=PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.LeftShift),Right=PlayerInput.KeyDown(Microsoft.Xna.Framework.Input.Keys.RightShift)};
        static void NeedsRefresh(Inventory.SlotReference __instance,ref bool __result)
        {
            if(__result||!QualityPlugin.Enabled||__instance.Item==null||!GradeStore.Rule(__instance.Item).Eligible)return;
            var now=Current(__instance.Item);
            __result=!stamps.TryGetValue(__instance,out var old)||old.Grade!=now.Grade||old.Effective!=now.Effective||old.Description!=now.Description||old.Left!=now.Left||old.Right!=now.Right||now.Time-old.Time>=500;
        }
        static void Refreshed(Inventory.SlotReference __instance)
        {if(QualityPlugin.Enabled&&__instance.Item!=null){stamps.Remove(__instance);stamps.Add(__instance,Current(__instance.Item));}}
    }
}
