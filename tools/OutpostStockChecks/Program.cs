using Barotrauma;
using HarmonyLib;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

#if CLIENT
const string Side="Client";
#else
const string Side="Server";
#endif
const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
if(args.Length<2 || args.Length>3 || args.Skip(1).Distinct().Count()!=args.Length-1 ||
   args.Skip(1).Any(m=>m!="QualityUnbound" && m!="SkillsUnbound"))
    throw new ArgumentException("Pass the Home & Harbor Content folder and one or both distinct mod names.");
var mods=args.Skip(1).Select(n=>(Name:n,Stock:Assembly.Load(n).GetType(n+".OutpostStock",true),Owner:new Harmony("checks."+n))).ToArray();
var limits=mods.ToDictionary(m=>m.Name,_=>100);
// With no DLC present the adapters must leave no participants or patch state.
foreach(var mod in mods) {
    Func<int> read=()=>limits[mod.Name];
    mod.Stock.GetMethod("Install",All).Invoke(null,[mod.Owner,read]);
}
if(AppDomain.CurrentDomain.GetData("Barotrauma.Unbound.OutpostStock.v1")!=null)
    throw new InvalidOperationException("Unexpected stock coordinator without DLC");
var dlc=Assembly.Load("HomeAndHarbor"+Side);
Type Native(string name)=>dlc.GetType("HomeAndHarbor."+name,true);
var item=Native("Resources.ItemResource");
var manager=Native("ResourceManager");
var prefab=Native("ResourcePrefab");
var row=Native("ResourceGenerator+ProducedResource");
var generator=Native("ResourceGenerator");

var constructor=item.GetConstructor(All,null,new[]{prefab,manager,typeof(XElement)},null);
var hooks=new Dictionary<MethodBase,string[]> {
    [constructor]=["LoadCarry"],
    [item.GetMethod("Save",All)]=["SaveCarry"],
    [item.GetMethod("GetTargetItemAmount",All)]=["VisibleTarget"],
    [item.GetMethod("SetItemsToMatchResources",All)]=["BeforeEntry","AfterEntry"],
    [item.GetMethod("SetResourceToMatchItems",All)]=["BeforeCount","AfterCount","CountFailed"],
    [generator.GetMethod("Tick",All)]=["LimitProduction"]
};
int checks=1;
bool foodInstalled=false;
void FoodAdapter(int index,bool install) {
    var mod=mods[index];
    if(mod.Name!="QualityUnbound") return;
    var food=mod.Stock.Assembly.GetType("QualityUnbound.FoodOutposts",true);
    if(install) food.GetMethod("Install",All).Invoke(null,[mod.Owner]);
    else {
        mod.Owner.UnpatchSelf();
        food.GetMethod("Clear",All).Invoke(null,null);
    }
    foodInstalled=install;
}
void Expect(bool pass,string label) {
    if(!pass) throw new InvalidOperationException(label);
    checks++;
}
void Hooks(string owner) {
    foreach(var (method,expected) in hooks) {
        var info=Harmony.GetPatchInfo(method);
        var actual=info==null ? [] : info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers).ToArray();
        var owned=actual.Where(x=>x.owner=="unbound.outpoststock.v1").ToArray();
        var food=actual.Where(x=>x.PatchMethod.DeclaringType.FullName=="QualityUnbound.FoodOutposts").ToArray();
        int expectedFood=method.Name switch { "Tick"=>2, "GetTargetItemAmount"=>0, _=>1 };
        Expect(food.Length==(foodInstalled ? expectedFood : 0),method.Name+" food adapter coexistence");
        Expect(actual.Length==owned.Length+food.Length && (owner==null ? owned.Length==0 :
            owned.Length==expected.Length && expected.All(n=>owned.Count(p=>p.PatchMethod.Name==n &&
            p.PatchMethod.DeclaringType.FullName==owner+".OutpostStock")==1)),method.Name+" patch count / owner");
    }
}
foreach(var mod in mods) {
    Func<int> read=()=>limits[mod.Name];
    FoodAdapter(Array.IndexOf(mods,mod),true);
    for(int j=0;j<2;j++) mod.Stock.GetMethod("Install",All).Invoke(null,[mod.Owner,read]);
    Hooks(mods[0].Name);
}
var active=mods[0].Stock;
object Run(string name,params object[] parameters)=>active.GetMethod(name,All).Invoke(null,parameters);
foreach(var modName in new[]{"QualityUnbound","SkillsUnbound"}) {
    Expect(File.Exists(Path.Combine(AppContext.BaseDirectory,modName+".dll"))==limits.ContainsKey(modName),modName+" disk isolation");
    Expect(AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name==modName)==limits.ContainsKey(modName),modName+" load isolation");
}
var sub=(Submarine)Empty(typeof(Submarine));
var definitions=XElement.Load(Path.Combine(args[0],"Economy","Resources.xml"));
var stations=XElement.Load(Path.Combine(args[0],"Items","Workstations.xml"));
FieldInfo Field(object source,string name)=>AccessTools.Field(source.GetType(),name)??AccessTools.Field(source.GetType(),"<"+name+">k__BackingField")??throw new MissingFieldException(name);
void Set(object source,string field,object value)=>Field(source,field).SetValue(source,value);
object Empty(Type type)=>RuntimeHelpers.GetUninitializedObject(type);
object ReadRow(string id) {
    var element=stations.Descendants("ProducedResource").First(n=>n.Elements("ItemResourceItem").Any(e=>(string)e.Attribute("item")==id));
    return row.GetMethod("FromXml",All).Invoke(null,[element,"checks"]);
}
object Load(string group,XElement saved) {
    // The normal constructor needs a live game service registry. Supply only the native
    // fields used by stock accounting and pass the XML to the actual load postfix.
    var def=Empty(prefab);
    Set(def,"Identifier",group.ToIdentifier());
    var element=definitions.Elements("ItemResource").First(n=>(string)n.Attribute("identifier")==group);
    Set(def,"OriginalElement",new ContentXElement(null,new XElement(element)));
    var m=Empty(manager);
    var resources=(IDictionary)Activator.CreateInstance(Field(m,"ResourcesByIdentifier").FieldType);
    Set(m,"ResourcesByIdentifier",resources);
    Set(m,"Location",Empty(typeof(Location)));
    var stock=Empty(item);
    Set(stock,"Prefab",def);
    Set(stock,"Manager",m);
    foreach(string field in new[]{"generatedItems","allowedItems","ItemsThatDidntFitInContainers"}) Set(stock,field,Activator.CreateInstance(Field(stock,field).FieldType));
    Set(stock,"SerializableProperties",Activator.CreateInstance(Field(stock,"SerializableProperties").FieldType));
    Set(stock,"ItemRatio",(float)element.Attribute("itemratio"));
    Set(stock,"itemAmountsByIdentifier",saved.Elements("AccumulatedItem").ToDictionary(e=>((string)e.Attribute("identifier")).ToIdentifier(),e=>(float)e.Attribute("amount")));
    resources.Add(group.ToIdentifier(),stock);
    Run("LoadCarry",stock,saved);
    return stock;
}
XElement Save(object stock)=>(XElement)item.GetMethod("Save",All).Invoke(stock,null);

object Station(params object[] outputs) {
    var instance=Empty(generator);
    var list=(IList)Activator.CreateInstance(Field(instance,"ProducedResourcesList").FieldType);
    foreach(var x in outputs) list.Add(x);
    Set(instance,"ProducedResourcesList",list);
    return instance;
}
object Stock(string group,params (string id,float units)[] amounts)=>
    Load(group,new XElement("ItemResource",new XAttribute("identifier",group),
        amounts.Select(a=>new XElement("AccumulatedItem",new XAttribute("identifier",a.id),new XAttribute("amount",a.units)))));
Dictionary<Identifier,float> Amounts(object stock)=>(Dictionary<Identifier,float>)Field(stock,"itemAmountsByIdentifier").GetValue(stock);
List<Item> Room(object stock)=>(List<Item>)Field(stock,"ItemsThatDidntFitInContainers").GetValue(stock);
Item Make(string id) {
    var p=Empty(typeof(ItemPrefab));
    Set(p,"Identifier",id.ToIdentifier());
    Set(p,"tags",System.Collections.Immutable.ImmutableHashSet<Identifier>.Empty);
    var x=(Item)Empty(typeof(Item));
    Set(x,"Prefab",p);
    Set(x,"condition",100f);
    Set(x,"MaxCondition",100f);
    return x;
}
float Target(object stock,string id,bool remove=false)=>(float)item.GetMethod("GetTargetItemAmount",All).Invoke(stock,
    [id.ToIdentifier(),Amounts(stock)[id.ToIdentifier()],true,remove,true]);
object Visit(object stock,params object[] stations)=>Run("BeginVisit",stock,sub,stations);
void Finish(object stock,object window) {
    var error=(Exception)Run("AfterEntry",stock,sub,window,null);
    if(error!=null) throw error;
}
const string supply="workstation_goods", saline="antibloodloss1", oxygen="oxygentank", essentials="goods_essentials";
var med=ReadRow(saline);
var gas=ReadRow(oxygen);
var station=Station(med,gas);

const string fish="ferrulusflesh", squid="illusoroidmantle", catchGroup="rawfish";
var fishing=ReadRow(fish);
var mining=ReadRow("quartz");
void Equal(double actual,double expected,string label) =>
    Expect(actual==expected,$"{label}: expected {expected}, got {actual}");
object Context(object stock)=>Field(stock,"Manager").GetValue(stock);
float Scaled(object output,object stock,float skill)=>
    (float)row.GetMethod("GetScaledAmount",All).Invoke(output,[skill,Context(stock)]);
float Bounded(float units,object output,object stock)=>(float)Run("LimitBatch",units,output,stock);
void Production() {
    var a=Stock(supply,(saline,0));
    var b=Stock(essentials,(oxygen,0));
    var c=Stock(catchGroup,(fish,0));
    var d=Stock("goods_mining",("quartz",0));
    var high=Scaled(med,a,1000000);
    var tanks=Scaled(gas,b,1000000);
    Equal(high,25000.5,"saline original");
    Equal(tanks*2,60002,"oxygen original");
    Equal(Bounded(high,med,a),12,"medical row");
    Equal(Bounded(tanks,gas,b)*2,16,"tank row");
    Equal(Bounded(Scaled(fishing,c,300000000),fishing,c),100,"fish group");
    Equal(Bounded(Scaled(mining,d,300000000),mining,d)*.5,100,"miner group");
    Equal(Bounded(Scaled(med,a,50),med,a),1.75,"ordinary production");
    Equal(Bounded(.125f,med,a),.125,"diminished production");
    Equal(Bounded(-1,med,a),-1,"consumption");
    Equal(Bounded(float.NaN,med,a),0,"invalid amount");
    Equal(Bounded(float.PositiveInfinity,med,a),12,"overflow");
    Equal((float)Run("Batch",high,med,new object()),high,"non-item production");
    Equal((float)Run("Batch",high,med,a),high,"no player outpost");
    object[] detached=[a,sub,null,null];
    Run("BeforeEntry",detached);
    Expect(detached[3]==null,"detached resource guard");
    Amounts(a)[saline.ToIdentifier()]=11;
    Equal(Bounded(high,med,a),1,"11 saline already present");
    Amounts(b)[oxygen.ToIdentifier()]=7.5f;
    Equal(Bounded(tanks,gas,b)*2,1,"15 tanks already present");
    Amounts(c)[squid.ToIdentifier()]=97;
    Equal(Bounded(200000,fishing,c),3,"mixed fish");
    Amounts(c)[fish.ToIdentifier()]=3;
    Equal(Bounded(20,fishing,c),0,"full group");
    Amounts(a)[saline.ToIdentifier()]=25000;
    Equal(Bounded(high,med,a),0,"oversized reserve blocks new production");
    Set(c,"ItemRatio",.00001f);
    Equal(Bounded(float.PositiveInfinity,fishing,c),10000,"custom ratio loop bound");
    Set(c,"ItemRatio",0f);
    Equal(Bounded(100,fishing,c),0,"invalid ratio");
}
void Capture(object stock)=>item.GetMethod("SetResourceToMatchItems",All).Invoke(stock,[sub,false]);
void Populate(object stock,string id,int expected) {
    var target=Target(stock,id);
    Equal(target,expected,id+" spawn pass");
    Expect(expected<=1000,"fixture materialization budget");
    int already=Room(stock).Count(i=>i.Prefab.Identifier==id);
    for(int i=already;i<expected;i++) Room(stock).Add(Make(id));
}
double Total(XElement xml,string id) {
    var entry=xml.Elements("AccumulatedItem").Single(e=>(string)e.Attribute("identifier")==id);
    return (double)(float)entry.Attribute("amount")+((double?)entry.Attribute("unboundStockRemainder")??0);
}
object Reload(object stock,string group)=>Load(group,XElement.Parse(Save(stock).ToString(SaveOptions.DisableFormatting)));
void VisitAndTake(string group,string id,float starting,int visible,double scale,object producer) {
    var stock=Stock(group,(id,starting));
    double total=starting;
    for(int i=0;i<4;i++) {
        Equal(Target(stock,id),Amounts(stock)[id.ToIdentifier()]*scale,"outside window");
        var w=Visit(stock,producer);
        Equal(Target(stock,id,true),Amounts(stock)[id.ToIdentifier()]*scale,"removal pass");
        Populate(stock,id,visible);
        Finish(stock,w);
        Equal(Total(Save(stock),id),total,"opening did not consume reserve");
        Room(stock).RemoveAt(0);
        total-=1/scale;
        Capture(stock);
        Equal(Total(Save(stock),id),total,id+" remove one");
        Capture(stock);
        Equal(Total(Save(stock),id),total,id+" repeated capture");
        if(i==2) {
            Room(stock).Add(Make(id));
            total+=1/scale;
            Capture(stock);
            Equal(Total(Save(stock),id),total,id+" return one");
        }
        stock=Reload(stock,group);
        Equal(Total(Save(stock),id),total,id+" XML round trip");
    }
}
Production();
VisitAndTake(supply,saline,25000.5f,12,1,station);
VisitAndTake(essentials,oxygen,30001,16,2,station);
VisitAndTake("goods_mining","quartz",500000,100,.5,Station(mining));
VisitAndTake(catchGroup,fish,24000004,100,1,Station(fishing));


void MixedAndExisting() {
    var mixed=Stock(catchGroup,(fish,63),(squid,900000));
    var w=Visit(mixed);
    Populate(mixed,fish,63);
    Populate(mixed,squid,37);
    Finish(mixed,w);
    Room(mixed).RemoveAt(0);
    Room(mixed).RemoveAt(Room(mixed).Count-1);
    Capture(mixed);
    Equal(Total(Save(mixed),fish),62,"mixed first stack");
    Equal(Total(Save(mixed),squid),899999,"mixed reserved stack");
    var hidden=Stock(catchGroup,(fish,150000),(squid,900000));
    w=Visit(hidden);
    Populate(hidden,fish,100);
    Populate(hidden,squid,0);
    Finish(hidden,w);
    Room(hidden).Clear();
    Capture(hidden);
    Equal(Total(Save(hidden),fish),149900,"full window withdrawn");
    Equal(Total(Save(hidden),squid),900000,"completely hidden item retained");
    var legacy=Stock(supply,(saline,25000));
    w=Visit(legacy);
    Populate(legacy,saline,100);
    Finish(legacy,w);
    w=Visit(legacy,station);
    Equal(Target(legacy,saline,true),25000,"pre-existing removal pass");
    Populate(legacy,saline,100);
    Finish(legacy,w);
    Capture(legacy);
    Equal(Total(Save(legacy),saline),25000,"pre-existing items retained");
    var partial=Stock(supply,(saline,25000.5f));
    for(int i=0;i<11;i++) Room(partial).Add(Make(saline));
    w=Visit(partial,station);
    Populate(partial,saline,12);
    Finish(partial,w);
    Room(partial).Clear();
    Capture(partial);
    Equal(Total(Save(partial),saline),24988.5,"empty room retained reserve");
    var mirror=Stock(supply,(oxygen,60002),(saline,25000));
    w=Visit(mirror,station);
    Populate(mirror,oxygen,16);
    Populate(mirror,saline,12);
    Finish(mirror,w);
    var normal=Stock(supply,(saline,5));
    w=Visit(normal,station);
    Populate(normal,saline,5);
    Finish(normal,w);
    Room(normal).RemoveAt(0);
    Capture(normal);
    Equal(Total(Save(normal),saline),4,"ordinary inventory");
    var small=Stock(supply,(saline,13));
    w=Visit(small,station);
    Populate(small,saline,12);
    Finish(small,w);
    Room(small).RemoveRange(0,3);
    Capture(small);
    small=Reload(small,supply);
    w=Visit(small,station);
    Populate(small,saline,10);
    Finish(small,w);
    Capture(small);
    Equal(Total(Save(small),saline),10,"reserve exhausted");
    var fuel=Stock("basicfuel",("fuelrod",200));
    Expect(Visit(fuel,station)==null,"unrelated fuel resources");
}
void Safeguards() {
    var huge=Stock(catchGroup,(fish,3_000_000_000f));
    var w=Visit(huge);
    Equal(Target(huge,fish,true),2147483520,"removal conversion safe");
    Equal(Target(huge,fish),100,"over int.MaxValue");
    var error=new InvalidOperationException("simulated interrupt");
    Expect(ReferenceEquals(Run("AfterEntry",huge,sub,w,error),error),"entry failure propagated");
    Equal(Target(huge,fish),3_000_000_000f,"entry state cleared");
    var interrupted=Stock(catchGroup,(fish,24000004));
    w=Visit(interrupted);
    Populate(interrupted,fish,100);
    Finish(interrupted,w);
    object[] state=[interrupted,null];
    Run("BeforeCount",state);
    Equal(Amounts(interrupted)[fish.ToIdentifier()],100,"capture exposed window");
    Expect(ReferenceEquals(Run("CountFailed",interrupted,state[1],error),error),"capture failure propagated");
    Equal(Total(Save(interrupted),fish),24000004,"failed capture rolled back");
    var raw=Save(interrupted);
    foreach(var value in new[]{"NaN","Infinity","1.5","-5","n/a"}) {
        raw.Element("AccumulatedItem").SetAttributeValue("unboundStockRemainder",value);
        Equal(Total(Save(Load(catchGroup,raw)),fish),24000004,"ignored bad remainder");
    }
    raw.Element("AccumulatedItem").SetAttributeValue("unboundStockRemainder",-1);
    Equal(Total(Save(Load(catchGroup,raw)),fish),24000003,"accepted real remainder");
#if CLIENT
    var client=AccessTools.Field(typeof(GameMain),"Client")??AccessTools.Field(typeof(GameMain),"<Client>k__BackingField");
    try {
        client.SetValue(null,Empty(client.FieldType));
        Equal(Total(Save(Load(catchGroup,raw)),fish),24000004,"remote client ignores reserve accounting");
        Equal((float)Run("Batch",1e6f,fishing,interrupted),1e6f,"remote client does not run server limits");
    } finally { client.SetValue(null,null); }
#else
    var server=AccessTools.Field(typeof(GameMain),"Server")??AccessTools.Field(typeof(GameMain),"<Server>k__BackingField");
    try {
        server.SetValue(null,Empty(server.FieldType));
        var hostStock=Load(catchGroup,raw);
        Equal(Total(Save(hostStock),fish),24000003,"dedicated host keeps reserve accounting");
        var window=Visit(hostStock);
        Populate(hostStock,fish,100);
        Finish(hostStock,window);
        Room(hostStock).RemoveAt(0);
        Capture(hostStock);
        Equal(Total(Save(hostStock),fish),24000002,"host capture");
    } finally { server.SetValue(null,null); }
#endif
}
MixedAndExisting();
Safeguards();

void VerifySettings() {
    foreach(var mod in mods) {
        var type=mod.Stock.Assembly.GetType(mod.Name+".Settings",true);
        var settings=Activator.CreateInstance(type,true);
        var prop=type.GetProperty("OutpostStockLimit",All);
        Equal((int)prop.GetValue(settings),100,"default physical item limit");
        foreach(int n in new[]{0,1,10000,10001}) {
            prop.SetValue(settings,n);
            bool accepted=true;
            try { type.GetMethod("Validate",All).Invoke(settings,null); }
            catch(TargetInvocationException e) when (e.InnerException is ArgumentOutOfRangeException) { accepted=false; }
            Expect(accepted==(n>=1 && n<=10000),"validated setting "+n);
        }
    }
}
void CheckLimit(int expected) {
    var raw=Stock(catchGroup,(fish,100000));
    var w=Visit(raw);
    Equal(Target(raw,fish),expected,"active configured limit");
    Finish(raw,w);
    Equal(Bounded(20000,fishing,Stock(catchGroup,(fish,0))),expected,"active production limit");
}
void Release(int i) {
    mods[i].Stock.GetMethod("Release",All).Invoke(null,[mods[i].Owner]);
    FoodAdapter(i,false);
}
void Rejoin(int i) {
    FoodAdapter(i,true);
    var mod=mods[i];
    Func<int> read=()=>limits[mod.Name];
    mod.Stock.GetMethod("Install",All).Invoke(null,[mod.Owner,read]);
}
VerifySettings();
limits[mods[0].Name]=48;
CheckLimit(48);
if(mods.Length==2) {
    var first=mods[0];
    var second=mods[1];
    limits[second.Name]=7;
    CheckLimit(7);
    Release(1);
    Hooks(first.Name);
    CheckLimit(48);
    Rejoin(1);
    Hooks(first.Name);
    CheckLimit(7);
    limits[first.Name]=5;
    CheckLimit(5);
    var stock=Stock(catchGroup,(fish,24000004));
    var w=Visit(stock);
    Populate(stock,fish,5);
    Finish(stock,w);
    Room(stock).RemoveAt(0);
    Capture(stock);
    Equal(Total(Save(stock),fish),24000003,"before ownership transfer");
    Release(0);
    active=second.Stock;
    Hooks(second.Name);
    CheckLimit(7);
    Equal(Total(Save(stock),fish),24000003,"shared remainder");
    Room(stock).RemoveAt(0);
    Capture(stock);
    Equal(Total(Save(stock),fish),24000002,"after ownership transfer");
    limits[second.Name]=100;
    Production();
    Release(1);
} else {
    Release(0);
}
Hooks(null);
Expect(AppDomain.CurrentDomain.GetData("Barotrauma.Unbound.OutpostStock.v1")==null &&
       AppDomain.CurrentDomain.GetData("Barotrauma.Unbound.OutpostStock.v1.stock")==null,"shared state released");
Rejoin(0);
Hooks(mods[0].Name);
Release(0);
Hooks(null);
Console.WriteLine($"PASS {Side} {string.Join(" then ",args.Skip(1))}: {checks} assertions");
