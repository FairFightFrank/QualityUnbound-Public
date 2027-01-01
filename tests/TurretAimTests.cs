using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

// Run in a fresh client or dedicated server test host with the production DLLs.
// Leave the native skill, aim, angle limits and integration code intact.
public static partial class TurretTests
{
    const string QU = "qualityunbound.prototype.v1", SU = "skillsunbound.progression.v1";
    static readonly MethodInfo Update = AccessTools.Method(typeof(Turret), nameof(Turret.Update));
    static void Owner(string expected)
    {
        var patches = Harmony.GetPatchInfo(Update)?.Transpilers
            .Where(p => p.owner == QU || p.owner == SU).Select(p => p.owner).ToArray() ?? Array.Empty<string>();
        Check(expected == null ? patches.Length == 0 : patches.SequenceEqual(new[]{expected}),
            $"Expected one owner {expected ?? "(none)"}, got {string.Join(",",patches)}");
    }

    public static void RunAim(string game, Assembly[] mods)
    {
        var fixture = new Harmony("unbound.tests.aim");
        var active = new List<(Assembly Assembly, Harmony Owner, object Instance)>();
        var native = new SkillSettings(XElement.Load(Path.Combine(game,"Content","SkillSettings.xml")),null);
        SkillSettings.Prefabs.Add(native,false);
        var id = "weapons".ToIdentifier();
        var user = GenericHookTests.Person();
        var job = Bare<Job>();
        Empty(job,"skills");
        Set(user.Info,"<ActualJob>k__BackingField",job);
        var skill = new Skill(id,100);
        ((Dictionary<Identifier,Skill>)Field(typeof(Job),"skills").GetValue(job)).Add(id,skill);
        var turret = Make(out _);
        Empty(turret,"RequiredSkills");
        var requirement = new Skill(id,50);
        turret.RequiredSkills.Add(requirement);
        Set(turret,"_user",user);
        Set(turret,"resetUserTimer",100000f);
        Set(turret,"minRotation",MathF.PI);
        Set(turret,"maxRotation",2*MathF.PI);
        float start = 1.5f*MathF.PI, goal = start+0.5f;
        Set(turret,"targetRotation",goal);
        var velocity = Field(typeof(Turret),"angularVelocity");
        var barrel = Field(typeof(Turret),"barrelRotation");
        void Preset(string name)
        {
            string file = name=="doublecoilgun" ? "coilgun" : name;
            var xml = XElement.Load(Path.Combine(game,"Content","Items","Weapons",file+".xml"));
            var component = xml.DescendantsAndSelf("Item").Single(x => (string)x.Attribute("identifier")==name).Element("Turret");
            foreach (string key in new[]{"SpringStiffness","SpringDamping","RotationSpeed"})
            foreach (string end in new[]{"LowSkill","HighSkill"})
                Set(turret,"<"+key+end+">k__BackingField",(float)component.Attribute((key+end).ToLowerInvariant()));
            requirement.Level = (float)component.Element("RequiredSkill").Attribute("level");
        }

        float[] Track(float level)
        {
            skill.Level=level;
            barrel.SetValue(turret,start);
            velocity.SetValue(turret,0f);
            var path=new float[600];
            for (int i=0; i<path.Length; i++)
            {
                turret.Update((float)Timing.Step,null);
                path[i]=(float)barrel.GetValue(turret)-goal;
            }
            Near(user.GetSkillLevel(id),level,"Actual Weapons skill preserved");
            Near(turret.DegreeOfSuccess(user),(100+level-requirement.Level)/200,"Raw score preserved");
            Check(path.All(float.IsFinite),"Nonfinite angle");
            return path;
        }

        void CheckDiagnostics()
        {
            var qu=active.FirstOrDefault(e=>e.Owner.Id==QU);
            if(qu.Assembly==null) return;
            var diagnostics=qu.Assembly.GetType("QualityUnbound.Diagnostics",true);
            diagnostics.GetMethod("CaptureHooks",F).Invoke(null,new object[]{qu.Owner});
            string Signature(bool ours)=>(string)diagnostics.GetMethod("Signature",F)
                .Invoke(null,new object[]{Update,ours});
            string expected=active.Any(e=>e.Owner.Id==SU) ? SU : QU;
            Check(Signature(true)=="transpiler:Unbound.TurretAim","Unexpected aiming health signature");
            Check(Signature(false).Contains("transpiler:"+expected+":"),"Actual aiming owner missing from diagnostics");
        }
        void Load(Assembly assembly)
        {
            bool quality=assembly.GetName().Name=="QualityUnbound";
            var plugin=assembly.GetType(quality?"QualityUnbound.QualityPlugin":"SkillsUnbound.Plugin",true);
            var hooks=quality ? plugin : assembly.GetType("SkillsUnbound.Progression",true);
            var owner=new Harmony(quality ? QU : SU);
            var instance=Activator.CreateInstance(plugin);
            plugin.GetField("harmony",F).SetValue(instance,owner);
            active.Add((assembly,owner,instance));
            hooks.GetMethod("Install",F).Invoke(null,new object[]{owner});
            plugin.GetField("Active",F).SetValue(null,true);
            Owner(active.Any(e=>e.Owner.Id==SU) ? SU : QU);
            CheckDiagnostics();
        }
        void Unload(int index)
        {
            var instance=active[index].Instance;
            active.RemoveAt(index);
            instance.GetType().GetMethod("Dispose",F).Invoke(instance,null);
            Owner(active.Count==0 ? null : active[0].Owner.Id);
            CheckDiagnostics();
        }
        try
        {
            var skip=new HarmonyMethod(typeof(TurretTests),nameof(Skip));
            fixture.Patch(AccessTools.Method(typeof(Barotrauma.Item),"SendSignal",new[]{typeof(string),typeof(string)}),prefix:skip);
            fixture.Patch(AccessTools.Method(typeof(CharacterInfo),nameof(CharacterInfo.ApplySkillGain)),prefix:skip);
#if CLIENT
            fixture.Patch(AccessTools.Method(typeof(Turret),"UpdateProjSpecific"),prefix:skip);
#endif
            Preset("coilgun");
            Owner(null);
            var controls=new[]{0,25,50,100,149,150}.ToDictionary(l=>l,l=>Track(l));
            var broken=Track(2400);
            Check(broken[^1]*broken[^2]<0 && Math.Abs(broken[^1])>0.6f,"Unpatched jitter control");
            foreach(var mod in mods) Load(mod);
            foreach(var control in controls)
                Check(Track(control.Key).SequenceEqual(control.Value),"Changed native trajectory at "+control.Key);
            var high=new[]{151,200,1000,2363,2364,2400,3000,10000,1000000};
            float peak=0;
            foreach(var name in new[]{"coilgun","doublecoilgun","railgun","pulselaser","chaingun","flakcannon"})
            {
                Preset(name);
                var endpoint=Track(requirement.Level+100);
                foreach(var level in high)
                {
                    var path=Track(level);
                    Check(path.SequenceEqual(endpoint),name+" high-skill curve at "+level);
                    peak=Math.Max(peak,path.Skip(480).Max(x=>Math.Abs(x)));
                }
            }
            Check(peak<0.00002f,"Tracking failed to settle");
            // A modded turret can have a different skill requirement and tuning.
            requirement.Level=400;
            Set(turret,"<SpringStiffnessHighSkill>k__BackingField",24f);
            Set(turret,"<RotationSpeedHighSkill>k__BackingField",1.5f);
            Check(!Track(150).SequenceEqual(Track(500)) && Track(500).SequenceEqual(Track(1000000)),
                "Expected the item's endpoint, not a fixed Weapons level");
            skill.Level=3000;
            skill.IncreaseSkill(1,false);
            bool ownsSkills=active.Any(e=>e.Owner.Id==SU);
            Check(skill.Level==(ownsSkills?3001:3000),"Only Skills Unbound should advance high skills");
            var qu=active.FirstOrDefault(e=>e.Owner.Id==QU).Assembly;
#if CLIENT
            if(qu!=null)
            {
                var notice=qu.GetType("QualityUnbound.SkillNotice",true);
                var marker=Path.GetRandomFileName();
                bool Needed()=>(bool)AccessTools.Method(notice,"Needed").Invoke(null,new object[]{marker});
                Check(Needed()==!ownsSkills,"Skills Unbound suppresses the split notice in either load order");
                if(ownsSkills)
                {
                    var plugin=active.Single(e=>e.Owner.Id==SU).Instance.GetType();
                    var settings=plugin.GetField("Local",F).GetValue(null);
                    var enabled=settings.GetType().GetProperty("EnableSkillUncap");
                    var limit=settings.GetType().GetProperty("MaximumSkillLevel");
                    enabled.SetValue(settings,false);
                    Check(Needed(),"Inactive uncapping leaves the notice available");
                    enabled.SetValue(settings,true);
                    limit.SetValue(settings,100);
                    Check(Needed(),"Skill cap set to 100 leaves the notice available");
                    limit.SetValue(settings,200);
                    Check(!Needed(),"Higher configured cap suppresses notice");
                    limit.SetValue(settings,0);
                }
            }
#endif
            if(qu!=null) Run(qu); // Includes actual projectile damage, burst and cooldown checks.
            Preset("coilgun");
            if(mods.Length==2)
            {
                Unload(1);
                Check(Track(2400).SequenceEqual(controls[150]),"Second mod unload");
                Load(mods[1]);
                Unload(0);
                Check(Track(2400).SequenceEqual(controls[150]),"First mod unload and handover");
            }
            Unload(0);
            Check(Track(2400).SequenceEqual(broken),"Vanilla restored after last unload");
            Check(AppDomain.CurrentDomain.GetData("Barotrauma.Unbound.TurretAim.v1")==null,"Lingering mod registration");
            Console.WriteLine($"{string.Join(" -> ",mods.Select(m=>m.GetName().Name))}: 54 high-skill paths and 6 control paths passed. Unpatched {Math.Abs(broken[^1])*180/MathF.PI:F3} deg, patched peak {peak*180/MathF.PI:F6} deg. Ownership and unload passed.");
        }
        finally
        {
            while(active.Count>0) Unload(0);
            fixture.UnpatchSelf();
        }
    }
}
