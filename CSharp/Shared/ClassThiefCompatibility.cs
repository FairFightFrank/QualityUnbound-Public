using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Barotrauma;
using Barotrauma.LuaCs;
using HarmonyLib;
using MoonSharp.Interpreter;

namespace QualityUnbound
{
    // Adapt the reviewed Class Thief script after LuaCs has authorized and read it.
    // Workshop files, sandbox policy, pickup detection and probability rolls stay intact.
    internal static class ClassThiefCompatibility
    {
        internal const string ScriptHash="93357A71F4CB32BF413FBA657C8C11718BF2A453A819A411F4AB4AC30075696D";
        const string Bridge="__qualityunbound_class_thief_v1";
        static readonly List<(Table Table,DynValue Callback)> callbacks=new List<(Table,DynValue)>();
        internal static int AdaptedLoads { get; private set; }
        internal static bool Eligible(Item item)=>QualityPlugin.Enabled&&item!=null&&!item.Removed&&GradeStore.Rule(item).Eligible;
        internal static int Read(Item item)=>Eligible(item)?GradeStore.Stored(item):-1;
        internal static bool CanRaise(Item item)=>Eligible(item)&&QualityPlugin.Authority&&Read(item)<(QualityPlugin.Config.Mode=="Capped"?QualityPlugin.Config.MaximumQuality:int.MaxValue);
        internal static int Raise(Item item,double requested)
        {
            int current=Read(item);
            if(current<0||!QualityPlugin.Authority||!double.IsFinite(requested))return current;
            int next=Rules.Effective((int)Math.Clamp(Math.Floor(requested),0,int.MaxValue),QualityPlugin.Config);
            // A stored above-cap grade is never replaced by its effective cap.
            if(next>current)item.Quality=next;
            return Read(item);
        }
        internal static int Enhance(Item item)
        {
            int q=Read(item);if(q<0)return q;
            return Raise(item,QualityPlugin.Config.Mode=="Capped"?QualityPlugin.Config.MaximumQuality:Math.Max(5,2d*q));
        }
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(LuaScriptLoader),nameof(LuaScriptLoader.LoadFile)),postfix:new HarmonyMethod(typeof(ClassThiefCompatibility),nameof(Loaded)));
#if CLIENT
            h.Patch(AccessTools.PropertyGetter(typeof(TalentPrefab),nameof(TalentPrefab.Description)),postfix:new HarmonyMethod(typeof(ClassThiefCompatibility),nameof(Description)));
#endif
        }
#if CLIENT
        static void Description(TalentPrefab __instance,ref LocalizedString __result)
        {
            if(!QualityPlugin.Enabled||AdaptedLoads==0||__instance.Identifier!="predm_armor_burst".ToIdentifier())return;
            string upgrade=QualityPlugin.Config.Mode=="Capped"?"raise quality to Q"+QualityPlugin.Config.MaximumQuality:"double its quality, with a minimum of Q5";
            __result=(LocalizedString)("When picking up a qualifying stolen item: 20% chance to "+upgrade+". Never reduces an existing higher grade. Alternatively, a separate 20% outcome grants +30% melee damage and +15% movement speed while holding the item. Quality Unbound rules apply.");
        }
#endif
        static void Loaded(string file,Table globalContext,ref object __result)
        {
            if(!QualityPlugin.Active||!(__result is string source)||string.IsNullOrWhiteSpace(file))return;
            string path=Path.GetFullPath(file);
            bool target=ContentPackageManager.EnabledPackages.Regular.Any(p=>(p.NameMatches("Class Thief")||p.NameMatches("Zlodziej"))&&
                string.Equals(path,Path.GetFullPath(Path.Combine(p.Dir,"Lua","Autorun","Zlodziej.lua")),StringComparison.OrdinalIgnoreCase));
            if(!target)return;
            string adapted=Adapt(source); // Validate before registering any callback or returning modified text.
            var globals=globalContext??LuaCsSetup.Instance.Lua.Globals;
            var callback=DynValue.NewCallback((context,args)=>
            {
                string operation=args[0].String;
                Item item=args.Count>1&&args[1].Type==DataType.UserData?args[1].UserData.Object as Item:null;
                switch(operation)
                {
                    case "read":return DynValue.NewNumber(Read(item));
                    case "canraise":return DynValue.NewBoolean(CanRaise(item));
                    case "raise":return DynValue.NewNumber(Raise(item,args.Count>2&&args[2].Type==DataType.Number?args[2].Number:double.NaN));
                    case "enhance":return DynValue.NewNumber(Enhance(item));
                    default:throw new ScriptRuntimeException("Unknown Quality Unbound thief operation.");
                }
            });
            globals.Set(Bridge,callback);callbacks.Add((globals,callback));
            __result=adapted;AdaptedLoads++;
            LuaCsLogger.Log("[Quality Unbound] Class Thief 3.0.2 full-quality pickup adapter loaded.");
        }
        internal static string Adapt(string source)
        {
            source=source.Replace("\r\n","\n");
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
            if(hash!=ScriptHash)throw new InvalidOperationException("Quality Unbound: Class Thief script differs from the verified 3.0.2 build. Its script was not executed; update the compatibility adapter before using pickup upgrades.");
            void Replace(string before,string after,int expected=1)
            {
                if(source.Split(new[]{before},StringSplitOptions.None).Length-1!=expected)throw new InvalidOperationException("Class Thief quality adapter layout changed.");
                source=source.Replace(before,after);
            }
            Replace("    local ok, q = pcall(function() return item.Quality end)\n    return (ok and q ~= nil) and q or -1","    return quThief('read', item)");
            Replace("    pcall(function() item.Quality = q end)","    quThief('raise', item, q)");
            Replace("q >= 0 and q < 5","q >= 0 and quThief('canraise', item)",2);
            Replace("math.min(q + 2, 5)","q + 2");
            Replace("if getQ(item) >= 0 then setQ(item, 5) end","quThief('enhance', item)");
            Replace("if q < 3 then setQ(item, q + 1) end","if q >= 0 and quThief('canraise', item) then setQ(item, q + 1) end");
            Replace("pcall(function() ni.Quality = quality end)","pcall(function() quThief('raise', ni, quality) end)",2);
            Replace("q = orig.Quality","q = getQ(orig)");
            return "local quThief = "+Bridge+"\n"+source;
        }
        internal static void Clear()
        {
            foreach(var entry in callbacks)if(entry.Table.Get(Bridge)==entry.Callback)entry.Table.Set(Bridge,DynValue.Nil);
            callbacks.Clear();AdaptedLoads=0;
        }
    }
}
