using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using QualityUnbound;

public static partial class NativeTests
{
    static void DiagnosticLogging(Harmony harmony)
    {
        string root=Path.Combine(Environment.GetEnvironmentVariable("QU_TEST_PACKAGE"),".work","diagnostic-tests",Guid.NewGuid().ToString("N"));
        string folder=Path.Combine(root,"session");
        var original=QualityPlugin.Config;
        try
        {
            Diagnostics.Stop();Diagnostics.Configure(folder,_=>{});Diagnostics.SetEnabled(false);
            var item=Item("<Item identifier='qu_diagnostic_tool' tags='tool'><RepairTool/><Quality><QualityStat stattype='RepairSpeed' value='0.1'/></Quality></Item>");
            item.Quality=100;Diagnostics.Event("off","must not write");Diagnostics.Poll(true);
            Check(!Directory.Exists(folder),"Disabled diagnostics creates no folder or files");
            QualityPlugin.Config=new Settings{DiagnosticLogging=true};Diagnostics.Poll(true);
            Check(!Diagnostics.Enabled&&!Directory.Exists(folder),"Remote/gameplay rules cannot override the local logging opt-out");
            QualityPlugin.Config=original;Diagnostics.CaptureHooks(harmony);Diagnostics.SetEnabled(true);
            string Read()=>string.Join("\n",Directory.GetFiles(folder,"*.log").Select(File.ReadAllText));
            Check(Read().Contains("[session]")&&Read().Contains("plugin=True; effects=True"),"Enabled session captures build and active state");
            Check(Diagnostics.ObserverRunning,"Enabling diagnostics registers a native coroutine observer");
            QualityPlugin.Active=false;
            AccessTools.Field(typeof(Diagnostics),"nextPoll").SetValue(null,0d);
            for(int n=0;n<4;n++)CoroutineManager.Update(false,1.1f);
            Check(Read().Contains("plugin=False; effects=False; network=none"),"Native coroutine update records state changes without console commands or Harmony update hooks");
            QualityPlugin.Active=true;
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10,"Diagnostic observation preserves actual Q100 native effect");
            // Give the next batch its own rate window after the hook inventory.
            Diagnostics.SetEnabled(false);Diagnostics.SetEnabled(true);
            item.Quality=101;
            var saved=new XElement("Item");GradeStore.Write(item,saved);
            item.Quality=3;
            GradeStore.Read(item,saved);
            Diagnostics.Inspect(item,"fixture");
            string text=Read();
            Check(text.Contains("[grade-decreased]")&&text.Contains("101 -> 3")&&text.Contains("caller="),"Actual native grade setter downgrade logs old/new grades and caller");
            Check(text.Contains("[grade-save]")&&text.Contains("result=restored; savedQ=101"),"Native grade save and restore write diagnostic evidence");
            Check(text.Contains("storedQ=101; effectiveQ=101; nativeQ=3; tracked=True"),"Item diagnostic distinguishes full, effective and native grades");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10.1f,"Logged save/load retains actual Q101 effect");
            GradeStore.Read(item,new XElement("Item",new XAttribute("qualityunboundversion",1),new XAttribute("qualityunboundq","bad")));
            GradeStore.Read(item,new XElement("Item",new XAttribute("qualityunboundversion",9),new XAttribute("qualityunboundq",90)));
            Check(Read().Contains("invalid saved grade")&&Read().Contains("unsupported saved version"),"Corrupt or unsupported saved grades log a reason");
            QualityPlugin.Active=false;
            AccessTools.Method(typeof(QualityPlugin),"Loaded").Invoke(null,new object[]{new ContentXElement(null,saved),item});
            Diagnostics.Poll(true);
            Check(Read().Contains("load hook skipped: disabled")&&Read().Contains("plugin=False; effects=False"),"Disabled activation and skipped saved grades are observable");
            QualityPlugin.Active=true;
            var target=AccessTools.Method(typeof(Quality),nameof(Quality.GetValue));
            var patch=AccessTools.Method(typeof(QualityPlugin),"NativeModifier");
            harmony.Unpatch(target,patch);
            try
            {
                Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),.3f,"Deliberately removing quality hook reproduces actual lost bonus");
                Diagnostics.CaptureHooks(harmony);
                Diagnostics.Poll(true);Diagnostics.Inspect(item,"lost hook fixture");
                Check(Read().Contains("[hook-missing]")&&Read().Contains("Quality.GetValue"),"Removed Harmony effect hook is detected");
                Check(Read().Contains("expected=10.1 actual=0.3"),"Diagnostic probe measures missing native effect against expected contribution");
            }
            finally{harmony.Patch(target,postfix:new HarmonyMethod(patch));}
            Diagnostics.Poll(true);
            Check(Read().Contains("missing/changed=0"),"Hook inventory reports restoration");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10.1f,"Restored hook returns Q101 native bonus");
            GradeStore.Clear();
            Check(Read().Contains("[cache-clear]")&&Read().Contains("grades and prefab rules"),"Grade cache clearing records lifecycle evidence");
            for(int n=0;n<10000;n++)Diagnostics.Event("storm","bounded detail");
            Diagnostics.Poll(true);
            Check(Read().Split("[storm]").Length<=121&&Read().Contains("rateLimitedEvents="),"Repeated events are rate limited and suppression counted");
            Diagnostics.Inspect(item,"qu_inspect");
            Check(Read().Contains("qu_inspect; id="),"Explicit item inspection still records evidence after the automatic detail budget is exhausted");
            Diagnostics.SetEnabled(false);string stopped=Read();
            Check(!Diagnostics.ObserverRunning,"Disabling diagnostics unregisters its native observer");
            item.Quality=100;Diagnostics.Event("after-off","not written");Diagnostics.Poll(true);
            Check(Read()==stopped,"Turning logging off stops writes immediately while native effects remain active");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10,"Logging off preserves actual bonus");
            var rotation=new BoundedDiagnosticLog(Path.Combine(root,"rotation","diagnostics.log"),limit:8192);
            for(int n=0;n<200;n++)rotation.Write("rotation",n+" "+new string('x',1800));
            var files=Directory.GetFiles(Path.Combine(root,"rotation"),"*.log");
            Check(files.Length==BoundedDiagnosticLog.FileCount&&files.All(f=>new FileInfo(f).Length<=8192),"Repeated rotations retain exactly three bounded files");
            Check(File.ReadAllText(rotation.Path).Contains("199 ")&&!string.Join("",files.Select(File.ReadAllText)).Contains("[rotation] 0 "),"Rotation retains newest records and discards oldest");
            var restarted=new BoundedDiagnosticLog(rotation.Path,limit:8192);restarted.Write("restart","next session");
            Check(Directory.GetFiles(Path.Combine(root,"rotation")).Length==3&&File.ReadAllText(rotation.Path).Contains("next session"),"Fresh logger instances append across restart without growing the file count");
            string blocked=Path.Combine(root,"blocked");File.WriteAllText(blocked,"not a directory");int notices=0;
            var broken=new BoundedDiagnosticLog(Path.Combine(blocked,"log.log"),_=>notices++);
            broken.Write("failure","cannot create directory");broken.Write("failure","must not retry every event");
            Check(broken.Faulted&&notices==1,"Filesystem failure disables writer with one warning and no exception");
        }
        finally{Diagnostics.Stop();QualityPlugin.Config=original;QualityPlugin.Active=true;GradeStore.Clear();}
    }
}
