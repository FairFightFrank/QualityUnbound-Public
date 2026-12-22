using System.Linq;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Barotrauma;

namespace QualityUnbound
{
    // Optional read-only integration for Lua/C# tooltip mods and effect probes.
    // Returns the same values used by our own UI; never applies an effect.
    public static class QualityTooltipApi
    {
        static readonly JsonSerializerOptions json=new JsonSerializerOptions{Encoder=JavaScriptEncoder.Create(UnicodeRanges.All)};
        public static string GetStatsJson(Item item)=>JsonSerializer.Serialize(new{
            Build=SyncService.Build,Quality=GradeStore.Stored(item),EffectiveQuality=GradeStore.Effective(item),
            Rows=EffectiveStats.Read(item).Rows.Select(r=>new{r.Key,r.Label,r.Group,r.Value,r.BaseValue,r.Duration,r.BaseDuration,r.Rate,r.Unit,r.Note,r.Hint,r.Advanced})},json);
#if CLIENT
        public static string GetText(Item item,bool expanded=false)=>item==null?"":DetailedTooltips.Compose(item,FreeholderCompatibility.Description(item,item.Description),expanded,DetailedTooltips.MoreInfoEnabled());
#endif
    }
}
