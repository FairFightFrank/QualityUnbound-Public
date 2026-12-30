using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    // No persistent handles, background tasks, or unbounded queues. A failed logger
    // disables itself; diagnostic failures must never change item/game behavior.
    internal sealed class BoundedDiagnosticLog
    {
        internal const int FileLimit=1024*1024, FileCount=3;
        readonly object gate=new object();
        readonly int limit;
        readonly Action<string> warning;
        internal string Path { get; }
        internal bool Faulted { get; private set; }
        internal BoundedDiagnosticLog(string path,Action<string> warning=null,int limit=FileLimit)
        { Path=path;this.warning=warning;this.limit=limit; }
        internal void Write(string kind,string detail)
        {
            lock(gate)
            {
                if(Faulted)return;
                try
                {
                    detail=(detail??"").Replace("\r"," ").Replace("\n"," | ");
                    if(detail.Length>2000)detail=detail.Substring(0,2000)+" [truncated]";
                    var bytes=Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" ["+kind+"] "+detail+Environment.NewLine);
                    if(bytes.Length>limit)return;
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                    if(File.Exists(Path)&&new FileInfo(Path).Length+bytes.Length>limit)
                    {
                        for(int n=FileCount-1;n>=1;n--)
                        {
                            string from=n==1?Path:Archive(n-1),to=Archive(n);
                            if(File.Exists(from))File.Move(from,to,true);
                        }
                    }
                    using(var stream=new FileStream(Path,FileMode.Append,FileAccess.Write,FileShare.Read))stream.Write(bytes,0,bytes.Length);
                }
                catch(Exception ex)
                {
                    Faulted=true;
                    try{warning?.Invoke("Diagnostic file logging stopped: "+ex.GetType().Name+". Check the Logs folder permissions/free space, then toggle diagnostics off/on to retry.");}catch{}
                }
            }
        }
        string Archive(int n)=>System.IO.Path.ChangeExtension(Path,null)+"."+n+".log";
    }

    internal static class Diagnostics
    {
        static readonly object gate=new object();
        static readonly Dictionary<MethodBase,string> expected=new Dictionary<MethodBase,string>();
        static readonly Dictionary<MethodBase,string> observed=new Dictionary<MethodBase,string>();
        static readonly List<WeakReference<Item>> samples=new List<WeakReference<Item>>();
        static BoundedDiagnosticLog log;
        static CoroutineHandle observer;
        static string directory,owner,lastState;
        static Action<string> warning;
        static bool requested;
        static double nextPoll,nextSummary,window;
        static int events,warnings;
        static long suppressed,stores,loads,saves,skipped,down;
        static double Now=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        internal static bool Enabled=>requested&&log!=null&&!log.Faulted;
        internal static bool ObserverRunning=>observer!=null&&CoroutineManager.IsCoroutineRunning(observer);
        internal static string Status=>!requested?"off":log?.Faulted==true?"file error (toggle off/on to retry)":"on: "+log?.Path;
#if CLIENT
        const string Target="client";
#else
        const string Target="server";
#endif
        internal static void Configure(string folder,Action<string> notify)
        {lock(gate){directory=folder;warning=notify;}}
        internal static void SetEnabled(bool enabled)
        {
            lock(gate)
            {
                if(!enabled){if(Enabled){Summary("logging disabled");log.Write("logging","disabled by local option");}requested=false;StopObserver();samples.Clear();return;}
                if(Enabled)return;
                requested=true;events=warnings=0;suppressed=stores=loads=saves=skipped=down=0;
                window=Now;nextPoll=nextSummary=0;lastState=null;observed.Clear();
                log=new BoundedDiagnosticLog(System.IO.Path.Combine(directory??System.IO.Path.Combine("Data","Mods","QualityUnbound","Logs"),"diagnostics-"+Target+".log"),warning);
                log.Write("session","build="+SyncService.Build+"; target="+Target+"; game="+typeof(Item).Assembly.GetName().Version+"; max=3 x 1 MiB per target; UTC timestamps; enabled locally");
                Safe(()=>Event("rules",System.Text.Json.JsonSerializer.Serialize(QualityPlugin.Config)));
                Safe(()=>
                {
                    foreach(var package in ContentPackageManager.EnabledPackages.All)
                        Event("package",package.Name+"; version="+package.ModVersion);
                    foreach(var item in Item.ItemList.Where(i=>!i.Removed&&GradeStore.Stored(i)>0).Take(16))samples.Add(new WeakReference<Item>(item));
                });
                Safe(()=>{StopObserver();if(Enabled)observer=CoroutineManager.StartCoroutine(Observe(),"QualityUnbound.Diagnostics");});
                Poll(true);
            }
        }
        // Capture even while disabled, so enabling mid-round can find lost hooks.
        internal static void CaptureHooks(Harmony harmony)
        {
            Safe(()=>
            {
                lock(gate)
                {
                    owner=harmony.Id;
                    foreach(var method in Harmony.GetAllPatchedMethods().ToArray())
                    {
                        string signature=Signature(method,true);
                        if(signature.Length>0)expected[method]=string.Join(";",(expected.GetValueOrDefault(method,"")+";"+signature).Split(';').Where(s=>s.Length>0).Distinct().OrderBy(s=>s,StringComparer.Ordinal));
                    }
                    Event("hooks-baseline","expected methods="+expected.Count);
                }
            });
        }
        static string Signature(MethodBase method,bool ours)
        {
            var info=Harmony.GetPatchInfo(method);
            if(info==null)return "";
            // Count the shared aiming patch as one requirement through handovers.
            // The full hook inventory still reports each actual owner and method.
            bool SharedAim(HarmonyLib.Patch p) => ours && method.DeclaringType==typeof(Turret)
                && method.Name==nameof(Turret.Update) && p.PatchMethod.Name=="LimitAim"
                && ((p.owner==owner && p.PatchMethod.DeclaringType==typeof(TurretAim))
                 || (p.owner=="skillsunbound.progression.v1" && p.PatchMethod.DeclaringType?.FullName=="SkillsUnbound.TurretAim"));
            return string.Join(";",new[]{("prefix",info.Prefixes),("postfix",info.Postfixes),("transpiler",info.Transpilers),("finalizer",info.Finalizers)}
                .SelectMany(group=>group.Item2.Where(p=>!ours||p.owner==owner||SharedAim(p))
                    .Select(p=>group.Item1+":"+(SharedAim(p)?"Unbound.TurretAim":p.owner+":"+p.PatchMethod.DeclaringType?.FullName+"."+p.PatchMethod.Name+":priority="+p.priority+":before="+string.Join(",",p.before)+":after="+string.Join(",",p.after)))).OrderBy(s=>s,StringComparer.Ordinal));
        }
        internal static string State()=>"plugin="+QualityPlugin.Active+"; effects="+QualityPlugin.Enabled+"; network="+(GameMain.NetworkMember==null?"none":GameMain.NetworkMember.IsClient?"client":"server")+
            "; syncReady="+SyncService.Ready+"; authority="+QualityPlugin.Authority+"; mode="+QualityPlugin.Config.Mode+"; cap="+QualityPlugin.Config.MaximumQuality+
            "; allowUnverified="+QualityPlugin.Config.AllowUnverifiedMultiplayer+"; level="+(Level.Loaded!=null)+"; session="+(GameMain.GameSession!=null)+"; observer="+ObserverRunning;
        // Use the native coroutine queue rather than a patched Update call: the
        // game loop may already have inlined that call before mods initialize.
        static IEnumerable<CoroutineStatus> Observe()
        {
            while(Enabled){Poll();yield return new WaitForSeconds(1f);}
            yield return CoroutineStatus.Success;
        }
        static void StopObserver(){if(observer!=null){CoroutineManager.StopCoroutines(observer);observer=null;}}
        internal static void Poll(bool force=false)
        {
            if(!Enabled||(!force&&Now<nextPoll))return;
            Safe(()=>
            {
                lock(gate)
                {
                    nextPoll=Now+10;
                    string state=State();
                    if(force||state!=lastState){Event("state",state,true);lastState=state;}
                    int missing=0;
                    foreach(var pair in expected)
                    {
                        string own=Signature(pair.Key,true),all=Signature(pair.Key,false);
                        bool changed=own!=pair.Value;if(changed)missing++;
                        bool baseline=!observed.TryGetValue(pair.Key,out string previous);
                        if(baseline||previous!=all)
                        {
                            // The finite startup inventory must not spend the
                            // gameplay event budget. Later changes stay limited.
                            string kind=changed?"hook-missing":"hook-owners",detail=pair.Key.DeclaringType?.FullName+"."+pair.Key.Name+"; "+all;
                            if(baseline)log.Write(kind,detail);else Event(kind,detail,changed);
                            observed[pair.Key]=all;
                        }
                    }
                    if(force||Now>=nextSummary)
                    {
                        nextSummary=Now+60;
                        log.Write("hook-health","expected methods="+expected.Count+"; missing/changed="+missing+"; "+state);
                        Summary("heartbeat");
                        foreach(var sample in samples.ToArray())if(sample.TryGetTarget(out var item)&&!item.Removed)Inspect(item,"sample");
                        samples.RemoveAll(s=>!s.TryGetTarget(out var i)||i.Removed);
                    }
                }
            });
        }
        internal static void Event(string kind,string detail,bool important=false,bool manual=false)
        {
            if(!Enabled)return;
            lock(gate)
            {
                if(Now-window>=60){window=Now;events=warnings=0;}
                if(!manual&&(important?warnings++>=40:events++>=120)){suppressed++;return;}
                log.Write(kind,detail);
            }
        }
        internal static void Error(string stage,Exception ex)=>Event("error",stage+"; "+ex,true);
        internal static void GradeChanged(Item item,int before,int after)
        {
            if(!Enabled)return;
            Safe(()=>
            {
                lock(gate)
                {
                    stores++;
                    if(after>0&&samples.Count<16&&!samples.Any(s=>s.TryGetTarget(out var i)&&ReferenceEquals(i,item)))samples.Add(new WeakReference<Item>(item));
                    if(after<before){down++;Event("grade-decreased",ItemLabel(item)+"; "+before+" -> "+after+"; caller="+Caller(),true);}
                    else if(after>3)Event("grade-set",ItemLabel(item)+"; "+before+" -> "+after);
                }
            });
        }
        internal static void Saved(Item item,int q){if(!Enabled)return;lock(gate){saves++;Event("grade-save",ItemLabel(item)+"; fullQ="+q);}}
        internal static void NativeOnly(Item item){if(Enabled&&item.Quality>0)Event("grade-native-only",ItemLabel(item)+"; nativeQ="+item.Quality+"; no full-grade metadata (normal for vanilla items)");}
        internal static void Loaded(Item item,string result,string raw)
        {
            if(!Enabled)return;
            Safe(()=>
            {
                lock(gate)
                {
                    if(result=="restored")loads++;else skipped++;
                    Event("grade-load",ItemLabel(item)+"; result="+result+"; savedQ="+raw+"; "+State(),result!="restored");
                }
            });
        }
        internal static void Inspect(Item item,string reason)
        {
            if(!Enabled||item==null)return;
            Safe(()=>
            {
                var rule=GradeStore.Rule(item);
                bool manual=reason=="qu_inspect";
                Event("item",reason+"; "+ItemLabel(item)+"; storedQ="+GradeStore.Stored(item)+"; effectiveQ="+GradeStore.Effective(item)+"; nativeQ="+item.Quality+"; tracked="+GradeStore.HasGrade(item)+"; eligible="+rule.Eligible+"; reason="+rule.Reason,manual:manual);
                if(!QualityPlugin.Enabled||!rule.Eligible)return;
                foreach(string name in rule.Native.Keys.Concat(rule.Additions).Distinct(StringComparer.OrdinalIgnoreCase).Take(12))
                    if(Enum.TryParse(name,true,out Quality.StatType stat))
                    {
                        float coefficient=rule.Native.TryGetValue(name,out float native)?native:QualityPlugin.Config.NewStatPerQuality;
                        float wanted=stat==Quality.StatType.Condition&&rule.SuppressCondition?0:Rules.Contribution(coefficient,GradeStore.Effective(item));
                        float actual=item.GetQualityModifier(stat);
                        Event("effect",ItemLabel(item)+"; "+name+" expected="+wanted.ToString("R",CultureInfo.InvariantCulture)+" actual="+actual.ToString("R",CultureInfo.InvariantCulture)+"; other mods may also adjust this getter",!float.IsFinite(actual)||Math.Abs(actual-wanted)>Math.Max(.001f,Math.Abs(wanted)*.001f),manual);
                    }
            });
        }
        internal static void Clearing(string what){if(Enabled)Event("cache-clear",what+"; "+State()+"; caller="+Caller(),true);}
        internal static void Stop()
        {
            lock(gate){if(Enabled){Summary("plugin disposed");log.Write("lifecycle","disposed");}requested=false;StopObserver();samples.Clear();expected.Clear();observed.Clear();}
        }
        static void Summary(string reason)=>log.Write("summary",reason+"; gradeChanges="+stores+"; decreases="+down+"; restored="+loads+"; skippedSavedGrades="+skipped+"; saves="+saves+"; rateLimitedEvents="+suppressed);
        static string ItemLabel(Item item)=>"id="+item?.ID+"; prefab="+item?.Prefab?.Identifier;
        static string Caller()=>string.Join(" <- ",new StackTrace(false).GetFrames().Skip(2).Take(8).Select(f=>f.GetMethod()?.DeclaringType?.FullName+"."+f.GetMethod()?.Name));
        static void Safe(Action action){try{action();}catch(Exception ex){Error("diagnostic observation",ex);}}
    }
}
