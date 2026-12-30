using Barotrauma;
using HarmonyLib;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Character = Barotrauma.Character;

#if CLIENT
const string Side="Client";
#else
const string Side="Server";
#endif
const string QU="qualityunbound.prototype.v1", SU="skillsunbound.progression.v1";
const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
var mode=args[1];
if(mode is not ("Solo" or "QualityFirst" or "SkillsFirst"))
    throw new ArgumentException("Choose Solo, QualityFirst or SkillsFirst.");
var both=mode is "QualityFirst" or "SkillsFirst";
int passed=0;
void Check(bool ok,string label) {
    if(!ok) throw new InvalidOperationException(label);
    passed++;
}
Check(File.Exists(Path.Combine(AppContext.BaseDirectory,"SkillsUnbound.dll"))==both,"mod isolation");
object Bare(Type t)=>RuntimeHelpers.GetUninitializedObject(t);
FieldInfo Field(Type t,string name)=>AccessTools.Field(t,name)??AccessTools.Field(t,"<"+name+">k__BackingField")??throw new MissingFieldException(t.Name,name);
void Set(object obj,string name,object value)=>Field(obj.GetType(),name).SetValue(obj,value);
void Init(object obj,params string[] names) {
    foreach(var name in names) {
        var f=Field(obj.GetType(),name);
        f.SetValue(obj,Activator.CreateInstance(f.FieldType));
    }
}
object Create(Type type,params object[] values)=>Activator.CreateInstance(type,All,null,values,null);
ContentXElement Content(XElement xml)=>new(null,xml);
Job Read(XElement xml)=>(Job)Create(typeof(Job),Content(XElement.Parse(xml.ToString())));
XElement Save(Job job)=>(XElement)typeof(Job).GetMethod("Save",All).Invoke(job,[new XElement("character")]);
CharacterInfo Crew(float level,string skill="mechanical") {
    var c=(Character)Bare(typeof(Character));
    var info=(CharacterInfo)Bare(typeof(CharacterInfo));
    var health=(CharacterHealth)Bare(typeof(CharacterHealth));
    Init(c,"statValues","wearableStatValues","wearableSkillModifiers","characterTalents","abilityResistances","Properties");
    Init(info,"SavedStatValues","UnlockedTalents");
    Init(health,"afflictions");
    Set(c,"info",info);
    Set(c,"CharacterHealth",health);
    Set(health,"Character",c);
    Set(health,"MaxVitality",100f);
    Set(health,"vitality",100f);
    Set(info,"character",c);
#if CLIENT
    Init(c,"guiMessages");
#else
    Init(info,"prevSentSkill");
#endif
    var xml=new XElement("job",new XAttribute("identifier","mechanic"),
        new XElement("skill",new XAttribute("identifier",skill),new XAttribute("level",level)));
    AccessTools.Property(typeof(CharacterInfo),"Job").SetValue(info,Read(xml));
    return info;
}
void Reload(CharacterInfo info)=>AccessTools.Property(typeof(CharacterInfo),"Job").SetValue(info,Read(Save(info.Job)));
float Level(CharacterInfo info,string name="mechanical")=>info.Job.GetSkillLevel(name.ToIdentifier());
void Earn(CharacterInfo info,int count,float award=40,string skill="mechanical") {
    for(int i=0;i<count;i++) info.ApplySkillGain(skill.ToIdentifier(),award);
}
var settingsType=typeof(CharacterInfo).Assembly.GetType("Barotrauma.SkillSettings",true);
var native=Create(settingsType,XElement.Load(args[0]),null);
var prefabs=Field(settingsType,"Prefabs").GetValue(null);
AccessTools.Method(prefabs.GetType(),"Add",new[]{settingsType,typeof(bool)}).Invoke(prefabs,[native,false]);
float NativeValue(string name)=>Convert.ToSingle(AccessTools.Property(settingsType,name)?.GetValue(native)??Field(settingsType,name).GetValue(native));
var mechanic=Content(XElement.Parse("<Job identifier='mechanic'><Skills><Skill identifier='mechanical' level='30' primary='true'/></Skills><ItemSet/></Job>"));
JobPrefab.Prefabs.Add((JobPrefab)Create(typeof(JobPrefab),mechanic,null),false);
var session=Bare(typeof(GameSession));
#if CLIENT
var campaign=Bare(typeof(CharacterInfo).Assembly.GetType("Barotrauma.SinglePlayerCampaign",true));
#else
var campaign=Bare(typeof(MultiPlayerCampaign));
#endif
Set(session,"GameMode",campaign);
#if CLIENT
AccessTools.Property(typeof(GameMain),"GameSession").SetValue(null,session);
#else
Field(typeof(GameMain),"GameSession").SetValue(null,session);
#endif
Check(NativeValue("SkillIncreasePerRepair")==40 && NativeValue("SkillIncreaseExponent")==1.5f,"campaign repair constants");
var qu=Assembly.Load("QualityUnbound").GetType("QualityUnbound.QualityPlugin",true);
var su=both?Assembly.Load("SkillsUnbound").GetType("SkillsUnbound.Plugin",true):null;
var config=qu.GetField("Config",All).GetValue(null);
var rates=su?.GetField("Local",All).GetValue(null);
void Configure(object obj,string key,object value)=>obj.GetType().GetProperty(key,All).SetValue(obj,value);
void Install(Type plugin) {
    var hooks=plugin==qu ? qu : plugin.Assembly.GetType("SkillsUnbound.Progression",true);
    hooks.GetMethod("Install",All).Invoke(null,[new Harmony(plugin==qu?QU:SU)]);
    plugin.GetField("Active",All).SetValue(null,true);
}
Configure(config,"EnableSkillUncap",true);
if(mode=="SkillsFirst") Install(su);
Install(qu);
if(mode=="QualityFirst") Install(su);
var c=Crew(10000);
Earn(c,10);
var halfway=Save(c.Job);
Reload(c);
Earn(c,10);
Console.WriteLine($"{Side} {mode}: 20 repair awards across save/load, 10000 -> {Level(c):R}, halfway {halfway.Element("skill")}");

const string attr="suRemainder";
void Eq(double actual,double expected,string label,double tolerance=0)=>Check(Math.Abs(actual-expected)<=tolerance,
    $"{label}, expected {expected:R}, got {actual:R}");
XElement Row(XElement xml,string skill="mechanical")=>xml.Elements("skill").Single(e=>(string)e.Attribute("identifier")==skill);
double Rest(XElement xml,string skill="mechanical")=>(double?)Row(xml,skill).Attribute(attr)??0;
Skill SkillOf(Job job,string skill="mechanical")=>(Skill)AccessTools.Method(typeof(Job),"GetSkill",new[]{typeof(Identifier)}).Invoke(job,[skill.ToIdentifier()]);
void Add(Job job,float gain,bool talent=false,string skill="mechanical")=>SkillOf(job,skill).IncreaseSkill(gain,talent);
// One in-memory balance per skill even when the two job serializers coexist.
bool Tracked(Type owner,string name,Skill skill) {
    var table=owner.GetField(name,All).GetValue(null);
    return (bool)table.GetType().GetMethod("TryGetValue").Invoke(table,[skill,null]);
}
void CheckOwner(Job job) {
    var skill=SkillOf(job);
    Check(Tracked(qu,"skillFractions",skill)==!both,"Quality Unbound accounting owner");
    if(both) Check(Tracked(su.Assembly.GetType("SkillsUnbound.Progression",true),"fractions",skill),"Skills Unbound accounting owner");
}
CheckOwner(c.Job);
CheckOwner(Read(halfway));
float step=40f/MathF.Pow(10000,1.5f);
Eq(Rest(halfway),10d*step,"ten sub-steps saved once");
Eq(Level(c),MathF.BitIncrement(10000),"twenty repairs produce one visible step");
Eq(Rest(Save(c.Job)),13d*step+7d*(40f/MathF.Pow(Level(c),1.5f))-(Level(c)-10000),"rounded excess carried back");
var unsplit=Crew(10000);
Earn(unsplit,20);
Check(XNode.DeepEquals(Row(Save(c.Job)),Row(Save(unsplit.Job))),"split and continuous XP match");
Reload(c);
Earn(c,20);
Eq(Level(c),(float)(10000d+40d*step),"continued progression");
var large=Crew(50000);
Earn(large,1200);
Eq(Level(large),MathF.BitIncrement(50000),"1200 repairs");
Console.WriteLine($"1200 repairs at 50000 -> {Level(large):R}");
var normal=Crew(100);
Earn(normal,1);
Eq(Level(normal),100.04f,"ordinary campaign gain at 100");
var friend=Crew(10000);
Eq(Rest(Save(friend.Job)),0,"crew independent");
foreach(string name in new[]{"mechanical","helm","weapons","electrical","medical","farming","hospitality","customskill"}) {
    var actor=Crew(1000000,name);
    Earn(actor,5,40,name);
    var xml=Save(actor.Job);
    Eq(Level(actor,name),1000000,name+" below displayed precision");
    Eq(Rest(xml,name),5d*(40f/MathF.Pow(1000000,1.5f)),name+" proportional XP",1e-12);
    Reload(actor);
    Eq(Rest(Save(actor.Job),name),Rest(xml,name),name+" save reload");
}
var high=Crew(1000000);
for(int i=0;i<1000;i++) Add(high.Job,0.0001f);
Eq(Level(high),1000000.125f,"sub-step increments round both ways");
Eq(Rest(Save(high.Job)),1000d*.0001f-.125d,"negative rounding debt");
Reload(high);
Add(high.Job,-1);
Eq(Level(high),999999.125f,"real loss");
Eq(Rest(Save(high.Job)),0,"negative change clears previous fraction");
var changed=Crew(10000);
Earn(changed,10);
AccessTools.Property(typeof(Skill),"Level").SetValue(SkillOf(changed.Job),20000f);
Eq(Rest(Save(changed.Job)),0,"external level change invalidates old remainder");
Add(changed.Job,.0003f);
Eq(Rest(Save(changed.Job)),(double).0003f,"fresh remainder after reset");
var malformed=Save(friend.Job);
foreach(string invalid in new[]{"NaN","Infinity","invalid","-1","0.0005"}) {
    Row(malformed).SetAttributeValue(attr,invalid);
    var clean=Read(malformed);
    Eq(Rest(Save(clean)),0,"bad save ignored "+invalid);
}
var edge=Crew(10000);
Add(edge.Job,.0004f);
foreach(float v in new[]{0f,float.NaN,float.PositiveInfinity,float.NegativeInfinity}) Add(edge.Job,v);
Eq(Rest(Save(edge.Job)),(double).0004f,"no-op awards preserve carry");
var lower=Crew(1);
Add(lower.Job,-10);
Eq(Level(lower),0,"skill loss floor");
var threshold=Crew(MathF.BitDecrement(120f));
for(int i=0;i<5;i++) Add(threshold.Job,.000001f);
Eq(Level(threshold),120,"cross crafting threshold");
var bonus=qu.Assembly.GetType("QualityUnbound.Rules").GetMethod("SkillBonus",All);
Eq((int)bonus.Invoke(null,[Level(threshold)]),1,"quality bonus once at 120");

void NetworkRole() {
#if CLIENT
    // Even if the plugin is enabled, a remote client must leave XP to the host.
    Configure(config,"AllowUnverifiedMultiplayer",true);
    var member=Field(typeof(GameMain),"Client");
#else
    var member=Field(typeof(GameMain),"Server");
    var running=qu.Assembly.GetType("QualityUnbound.SyncService",true).GetField("running",All);
    running.SetValue(null,true);
#endif
    try {
        member.SetValue(null,Bare(member.FieldType));
        var job=Read(halfway);
#if CLIENT
        Eq(Rest(Save(job)),0,"client does not own save fractions");
        Add(job,.0004f);
        Eq(Rest(Save(job)),0,"remote client records no fraction");
#else
        Eq(Rest(Save(job)),10d*step,"host kept saved fraction");
        Add(job,.0004f);
        Eq(SkillOf(job).Level,MathF.BitIncrement(10000f),"host applied saved fraction");
#endif
    } finally {
        member.SetValue(null,null);
#if CLIENT
        Configure(config,"AllowUnverifiedMultiplayer",false);
#else
        running.SetValue(null,false);
#endif
    }
}
NetworkRole();
void QualityOnly() {
    Configure(config,"EnableSkillUncap",false);
    var vanilla=Crew(99);
    Add(vanilla.Job,2);
    Eq(Level(vanilla),100,"disabled uses native cap");
    Add(vanilla.Job,1,true);
    Eq(Level(vanilla),101,"native talent still works");
    Eq(Rest(Save(Read(halfway))),0,"disabled skips serialized carry");
    Configure(config,"EnableSkillUncap",true);
    var after=Crew(10000);
    Earn(after,20);
    Eq(Level(after),MathF.BitIncrement(10000f),"quality owns tiny gains");
    var enormous=Crew(1e20f);
    Add(enormous.Job,.00001f);
    Eq(Rest(Save(enormous.Job)),(double).00001f,"award below double precision retained");
    var max=Crew(float.MaxValue/2);
    Add(max.Job,float.MaxValue);
    Eq(Level(max),float.MaxValue,"positive overflow saturates");
    Eq(Rest(Save(max.Job)),0,"saturated level has no carry");
}
if(both) {
    var skillOwner=su.Assembly.GetType("SkillsUnbound.Progression",true);
    Check((bool)skillOwner.GetProperty("QualityPresent",All).GetValue(null),"companion recognized QU");
    Configure(rates,"DiminishingReturns",false);
    Configure(rates,"GlobalMultiplier",2f);
    foreach(bool qualityOn in new[]{false,true}) {
        Configure(config,"EnableSkillUncap",qualityOn);
        // Keep the native notification delta below 0.1 in this disconnected host.
        var paired=Crew(200);
        Earn(paired,1,.03125f);
        Eq(Level(paired),200.0625f,"multiplier exactly once");
        Configure(rates,"EnableSkillUncap",false);
        Earn(paired,1);
        Eq(Level(paired),200.0625f,"SU disabled overrides QU");
        Configure(rates,"EnableSkillUncap",true);
        Configure(rates,"MaximumSkillLevel",201);
        paired=Crew(200.9375f);
        Earn(paired,1);
        Eq(Level(paired),201,"SU cap overrides QU");
        Configure(rates,"MaximumSkillLevel",0);
        var precise=Crew(10000);
        Earn(precise,1,.0001f);
        Eq(Rest(Save(precise.Job)),2d*.0001f,"one scaled residual");
        Reload(precise);
        Earn(precise,2,.0001f);
        Eq(Level(precise),MathF.BitIncrement(10000f),"SU fractional gain after reload");
    }
    Configure(rates,"GlobalMultiplier",0f);
    var zero=Crew(10000);
    Earn(zero,10);
    Eq(Level(zero),10000,"zero XP rate");
    Eq(Rest(Save(zero.Job)),0,"zero XP rate no debt");
    // A new job loaded under the remaining mod must understand the same XML.
    su.GetField("Active",All).SetValue(null,false);
    var owner=new Harmony(SU);
    su.Assembly.GetType("SkillsUnbound.TurretAim",true).GetMethod("Release",All).Invoke(null,[owner]);
    owner.UnpatchSelf();
    var transferred=Read(halfway);
    Eq(Rest(Save(transferred)),10d*step,"QU reads companion XML");
    Add(transferred,.0004f);
    Eq(SkillOf(transferred).Level,MathF.BitIncrement(10000f),"QU after companion unload");
    var standaloneXml=Save(transferred);
    Install(su);
    var back=Read(standaloneXml);
    CheckOwner(back);
    Eq(Rest(Save(back)),Rest(standaloneXml),"Skills Unbound reads QU XML");
    su.GetField("Active",All).SetValue(null,false);
    su.Assembly.GetType("SkillsUnbound.TurretAim",true).GetMethod("Release",All).Invoke(null,[owner]);
    owner.UnpatchSelf();
}
QualityOnly();
Console.WriteLine($"PASS {Side} {mode}: {passed} checks");
