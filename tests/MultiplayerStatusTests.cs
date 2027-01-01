using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using HarmonyLib;

// Each side runs in a separate process. Exercise the shipped DLL, F3 dispatcher,
// native messages, registered LuaCs callbacks, sync ticks and real item modifiers.
// Files carry the message bytes instead of a Steam lobby. No player data or sockets.
public static partial class NativeTests
{
    static class Link
    {
        public static string Folder;
        public static INetworkingService Service;
        public static NetMessageReceived Handler;
        public static int Relays,Kicks;
        public static readonly Queue<byte[]> Sent=new Queue<byte[]>();
        public static bool Network(ref INetworkingService __result){__result=Service;return false;}
        public static bool Register(string __0,NetMessageReceived __1){Handler=__1;return false;}
        public static bool Start(ref IWriteMessage __result){__result=new ReadWriteMessage();return false;}
        public static bool Send(IWriteMessage __0)
        {
            Sent.Enqueue(__0.Buffer.Take(__0.LengthBytes).ToArray());return false;
        }
        public static bool Quiet()=>false;
        public static bool Relay(){Relays++;return false;}
        public static bool Kick(){Kicks++;return false;}
        public static void Write(string packet)
        {
            if(Sent.Count!=1)throw new Exception($"Expected one {packet} packet, got {Sent.Count}: {Status()}");
            WriteNext(packet);
        }
        public static void WriteNext(string packet)
        {
            string file=Path.Combine(Folder,packet);
            File.WriteAllBytes(file+".tmp",Sent.Dequeue());
            File.Move(file+".tmp",file);
        }
        public static byte[] Read(string packet)
        {
            string path=Path.Combine(Folder,packet);
            for(int n=0;n<2200;n++)
            {
                if(File.Exists(path))return File.ReadAllBytes(path);
                if(File.Exists(Path.Combine(Folder,"failed")))break;
                Thread.Sleep(25);
            }
            throw new Exception($"Peer stopped or timed out waiting for {packet}. {Status()}");
        }
        public static void Deliver(byte[] data,Client client=null)
        {
            var message=new ReadWriteMessage(data,0,data.Length*8,false);
#if CLIENT
            Handler(message);
#else
            Handler(message,client);
#endif
        }
        public static byte[] Change(byte[] original, string property, object value)
        {
            var payload=new ReadWriteMessage(original,0,original.Length*8,false);
            var obj=System.Text.Json.Nodes.JsonNode.Parse(payload.ReadString());
            obj[property]=System.Text.Json.Nodes.JsonValue.Create(value);
            var msg=new ReadWriteMessage();msg.WriteString(obj.ToJsonString());
            return msg.Buffer.Take(msg.LengthBytes).ToArray();
        }
        public static string Status(string name="qu_status")
        {
            var messages=DebugConsole.queuedMessages;
            messages.Clear();DebugConsole.ExecuteCommand(name);
            return string.Join("\n",messages.Select(m=>m.Text));
        }
        public static void Expect(params string[] parts)
        {
            var status=Status();
            if(!parts.All(part=>status.Contains(part)))throw new Exception("Expected "+string.Join(", ",parts)+" but got "+status);
            Check(true,"Local F3: "+string.Join(", ",parts));
        }
        public static void AddItem(Item item,ushort id)
        {
            Set(item,"ID",id);
            Entity.dictionary.Add(id,item);
            Barotrauma.Item.ItemList.Add(item);
        }
        public static Item Knife()
        {
            var knife=Item("<Item identifier='divingknife' tags='weapon'><MeleeWeapon/><Quality><QualityStat stattype='StrikingPowerMultiplier' value='0.1'/><QualityStat stattype='StrikingSpeedMultiplier' value='0.05'/></Quality></Item>");
            Set(knife.Prefab,"maxStackSize",1);
            AddItem(knife,713);
#if SERVER
            // Run the patched vanilla recipe calculation and the same quality setter as the spawn queue.
            var crafter=GenericHookTests.Person();
            var job=Bare<Job>();
            var skill=new Skill("weapons".ToIdentifier(),10000000);
            Set(job,"skills",new Dictionary<Identifier,Skill>{{skill.Identifier,skill}});
            crafter.Info.Job=job;
            ItemPrefab.Prefabs.Add(knife.Prefab,false);
            var recipe=new FabricationRecipe(new ContentXElement(null,XElement.Parse("<Fabricate requiredtime='5'><RequiredSkill identifier='weapons' level='30'/></Fabricate>")),knife.Prefab.Identifier);
            var quality=(Fabricator.QualityResult)AccessTools.Method(typeof(Fabricator),"GetFabricatedItemQuality").Invoke(null,new object[]{recipe,crafter});
            knife.Quality=quality.RollQuality();
#else
            // The spawn event initializes the item before writing vanilla's Q0-Q3 projection.
            Set(knife,"hasStatusEffectsOfType",new bool[Enum.GetValues<Barotrauma.ActionType>().Length]);
            AccessTools.Method(typeof(Item),"FinishInitialization").Invoke(knife,null);
            knife.Quality=3;
            Near(knife.GetQualityModifier(Quality.StatType.StrikingPowerMultiplier),.3f,"Before state delivery the new knife is native Q3");
            var slot=Bare<Inventory.SlotReference>();
            var inventory=Bare<CharacterInventory>();
            Set(inventory,"Owner",GenericHookTests.Person());
            Set(slot,"ParentInventory",inventory);
            Set(slot,"Item",knife);
            AccessTools.Field(typeof(Inventory),"selectedSlot").SetValue(null,slot);
#endif
            return knife;
        }
        public static void CheckKnife(Assembly dll,Item knife,string phase)
        {
            int grade=(int)AccessTools.Method(dll.GetType("QualityUnbound.GradeStore"),"Stored").Invoke(null,new object[]{knife});
            Check(grade==499997,phase+" exact extended Q499997");
            Check(knife.Quality==3,phase+" preserves vanilla wire grade");
            Near(knife.GetQualityModifier(Quality.StatType.StrikingPowerMultiplier),499997*.1f,phase+" Q499997 striking power");
            Near(knife.GetQualityModifier(Quality.StatType.StrikingSpeedMultiplier),499997*.05f,phase+" Q499997 striking speed");
        }
        public static Character Patient(out Affliction buff,out Affliction poison)
        {
            var patient=GenericHookTests.Person();Set(patient,"ID",(ushort)714);
            Entity.dictionary.Add(patient.ID,patient);Character.CharacterList.Add(patient);
            buff=Affliction("qu_sync_haste",true,2);
            poison=Affliction("qu_sync_poison",false,5);
            var active=(System.Collections.IDictionary)Field(typeof(CharacterHealth),"afflictions").GetValue(patient.CharacterHealth);
            active.Add(buff,null);
            active.Add(poison,null);
            return patient;
        }
        public static void CheckDose(Assembly dll,Affliction buff,string phase)
        {
            var state=AccessTools.Method(dll.GetType("QualityUnbound.BuffEffects"),"Get").Invoke(null,new object[]{buff});
            Check(state!=null,phase+" has medicine metadata");
            Near((float)Field(state.GetType(),"Potency").GetValue(state),4,phase+" potency");
            Near((float)Field(state.GetType(),"Duration").GetValue(state),3,phase+" duration multiplier");
            Near(buff.Strength,8,phase+" active buff strength");
        }
        public static void CheckDecay(Assembly dll,Affliction poison,float expected)
        {
            var decay=AccessTools.Method(dll.GetType("QualityUnbound.PoisonEffects"),"Decay");
            Near((float)decay.Invoke(null,new object[]{-3f,poison}),expected,"Poison-only persistence update");
        }
        public static Item Populate()
        {
            // Match the reported 1,495-item round, including a partially filled last batch.
            Item last=null;
            for(ushort id=1000;id<2493;id++)
            {
                last=Item("<Item identifier='qu_bulk' tags='tool'><RepairTool/><Quality><QualityStat stattype='RepairSpeed' value='0.1'/></Quality></Item>");
                AddItem(last,id);
#if SERVER
                last.Quality=id;
#else
                last.Quality=3;
#endif
            }
            return last;
        }
    }

    public static string[] RunSync(Assembly production,string root,string folder)
    {
        Results.Clear();Link.Folder=folder;
        var plugin=production.GetType("QualityUnbound.QualityPlugin",true);
        var service=production.GetType("QualityUnbound.SyncService",true);
        var instance=Activator.CreateInstance(plugin);
        var h=new Harmony("qualityunbound.tests.connection");
        void Replace(MethodBase m,string method)=>h.Patch(m,prefix:new HarmonyMethod(typeof(Link),method));
        FieldInfo State(string name)=>AccessTools.Field(service,name);
        void Tick()
        {
            // Poll the real game hook. Never advance, replace or reset the mod's clock.
            double previous=(double)State("lastTick").GetValue(null);
            var wait=Stopwatch.StartNew();
            while(wait.Elapsed.TotalSeconds<3)
            {
                CoroutineManager.Update(false,1f/60);
                if((double)State("lastTick").GetValue(null)>previous)return;
                Thread.Sleep(16);
            }
            throw new Exception("Sync did not tick again within three real seconds. "+Link.Status());
        }
        try
        {
            var network=typeof(INetworkingService).Assembly.GetType("Barotrauma.LuaCs.NetworkingService",true);
            Link.Service=(INetworkingService)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(network);
            Replace(AccessTools.PropertyGetter(service,"Network"),nameof(Link.Network));
            Replace(AccessTools.Method(network,"Receive",new[]{typeof(string),typeof(NetMessageReceived)}),nameof(Link.Register));
            Replace(AccessTools.Method(network,"Start",new[]{typeof(string)}),nameof(Link.Start));
            Replace(AccessTools.Method(network,"Send"),nameof(Link.Send));
            Replace(AccessTools.Method(typeof(LuaCsLogger),"Log"),nameof(Link.Quiet));
#if CLIENT
            Replace(AccessTools.Method(typeof(GameClient),"SendConsoleCommand"),nameof(Link.Relay));
#else
            Replace(AccessTools.Method(typeof(GameServer),"KickClient",new[]{typeof(Client),typeof(string),typeof(bool)}),nameof(Link.Kick));
#endif
            var config=AccessTools.Field(plugin,"Config").GetValue(null);
#if SERVER
            config.GetType().GetProperty("MedicalDurationPerQuality").SetValue(config,.02f);
#else
            config.GetType().GetProperty("EnableExplosionRadiusScaling").SetValue(config,true);
#endif
            var playtests=config.GetType().GetProperty("EnableAdminCommands");
            playtests.SetValue(config,false);
            AccessTools.Method(plugin,"Install").Invoke(null,new object[]{h});
            AccessTools.Field(plugin,"Active").SetValue(null,true);
            AccessTools.Method(plugin,"RegisterCommands").Invoke(instance,null);
            AccessTools.Method(service,"Start").Invoke(null,new object[]{h,root});
            Link.Expect("network=none","No server sync needed");
            Tick();
            var timer=Stopwatch.StartNew();
            Tick();
            Check(timer.Elapsed.TotalSeconds>=.45,"Recurring half-second game hook, elapsed ms="+timer.ElapsedMilliseconds);
            var item=Item("<Item identifier='qu_sync_tool' tags='tool'><RepairTool/><Quality><QualityStat stattype='RepairSpeed' value='0.1'/></Quality></Item>");
            Link.AddItem(item,712);
#if CLIENT
            GameMain.Client=Bare<GameClient>();
            Link.Expect("Waiting for the first network update","test commands=False");
            Check(!DebugConsole.Commands.Any(c=>c.Names.Contains("qu_give".ToIdentifier())),"Test commands are off by default");
            var commands=(List<DebugConsole.Command>)AccessTools.Field(plugin,"commands").GetValue(instance);
            foreach(var command in commands)DebugConsole.Commands.Remove(command);
            commands.Clear();playtests.SetValue(config,true);
            AccessTools.Method(plugin,"RegisterCommands").Invoke(instance,null);
            Link.Expect("test commands=True");
            Check(Link.Status("QU_STATUS").Contains("network=client"),"Uppercase status resolves locally");
            foreach(var cmd in new[]{"qu_give","qu_setgrade","qu_inspect","qu_preview","spawnitem"})
                Check(Link.Status(cmd).Contains("not permitted"),"Guest still denied "+cmd);
            var duplicate=new DebugConsole.Command("qu_status","collision",args=>throw new Exception("wrong handler"));
            DebugConsole.Commands.Add(duplicate);
            Check(Link.Status().Contains("not permitted"),"Duplicate handler fails closed");
            DebugConsole.Commands.Remove(duplicate);
            Set(GameMain.Client,"permissions",ClientPermissions.ConsoleCommands);
            Set(GameMain.Client,"permittedConsoleCommands",new List<Identifier>{"qu_status".ToIdentifier()});
            Link.Expect("network=client");
            Check(Link.Relays==0,"No status command sent to the server, even for authorized clients");
            GameMain.Client=Bare<GameClient>();
            var hash=State("hash").GetValue(null);
            State("hash").SetValue(null,"wrong-build");Tick();
            Link.Expect("active=False","request attempts: 1");
            Link.Write("mismatch");Link.Deliver(Link.Read("rejected"));
            Link.Expect("builds differ","syncReady=False");
            State("hash").SetValue(null,hash);
            GameMain.Client=null;Tick();Link.Expect("Previous connection","builds differ");
            GameMain.Client=Bare<GameClient>();Tick();
            Check(!Link.Status().Contains("builds differ"),"Reconnect discards previous rejection");
            Link.Write("hello");
            var rules=Link.Read("config");
            Link.Deliver(Link.Change(rules,"Session","stale"));Link.Expect("Waiting for server rules");
            Link.Deliver(Link.Change(rules,"Records",null));Link.Expect("Malformed sync message");
            Link.Deliver(Link.Change(rules,"Version",999));Link.Expect("Incompatible sync protocol");
            Link.Deliver(Link.Change(rules,"Digest","invalid"));Link.Expect("settings did not match");
            Link.Deliver(Link.Change(rules,"BuildHash","different"));Link.Expect("builds differ");
            Link.Deliver(Link.Change(rules,"Rules",null));Link.Expect("Invalid server rules");
            var unknown=Link.Change(Link.Change(rules,"Kind","error"),"Error","client should never display this");
            Link.Deliver(unknown);Link.Expect("Server rejected sync");
            Check(!Link.Status().Contains("client should never display this"),"Peer text does not reach console output");
            Link.Deliver(rules);Link.Expect("awaiting server receipt","active=True","explosion radius scaling=False");
            Link.Write("ack");var receipt=Link.Read("ready");
            Link.Deliver(Link.Change(receipt,"Epoch","stale"));Link.Expect("awaiting server receipt");
            Link.Deliver(receipt);
            Link.Expect("Server confirmed","syncReady=True","Items 0/1");
            Check(!Link.Status().Contains("Last issue"),"Valid config clears old error");
            Tick();Link.Write("bind");
            var originalState=Link.Read("state");
            var delayed=Stopwatch.StartNew();
            while(delayed.Elapsed.TotalSeconds<6.1)Tick();
            Link.Expect("Item sync stalled","Items 0/1");
            Link.Deliver(originalState);
            Check(!Link.Status().Contains("Item sync stalled"),"Initial state clears the stalled-item warning");
            Link.Expect("Items 1/1");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10,"Client applied authoritative Q100");
            Link.Deliver(Link.Read("upgrade"));
            Link.Deliver(originalState);
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),12,"Older packet cannot undo live equipment upgrade");
            var knife=Link.Knife();
            Link.Patient(out var buff,out var poison);
            Tick();Link.Write("new-bind");Link.Deliver(Link.Read("new-state"));
            Link.Expect("Items 2/2, characters 1/1");
            Link.CheckKnife(production,knife,"Fresh craft");
            Check(Inventory.SelectedSlot.ForceTooltipRefresh,"Hover text invalidated when full grade arrives");
            Link.Deliver(Link.Read("medicine"));Link.CheckDose(production,buff,"New dose");
            Near(buff.Duration,6,"Two-second dose lasts six seconds");
            Link.Deliver(Link.Read("countdown"));Link.CheckDose(production,buff,"Later update");
            float beforeDisconnect=buff.Duration;
            Check(beforeDisconnect>0 && beforeDisconnect<6,"Received ticking duration "+beforeDisconnect);
            GameMain.Client=null;Tick();Link.Expect("network=none","explosion radius scaling=True");
            GameMain.Client=Bare<GameClient>();Tick();Link.Write("reconnect");
            Link.Deliver(Link.Read("reconfig"));Link.Write("reack");Link.Deliver(Link.Read("reready"));
            Link.Deliver(originalState);Link.Expect("Server confirmed","Items 0/2, characters 0/1","explosion radius scaling=False");
            Tick();Link.Write("rebind");Link.Deliver(Link.Read("restored"));
            Link.Expect("Items 2/2, characters 1/1");
            Link.CheckKnife(production,knife,"Reconnected");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),15,"Reconnected equipment catches up");
            Link.CheckDose(production,buff,"Reconnected dose");
            Check(buff.Duration>0 && buff.Duration<beforeDisconnect,"Dose continued while disconnected, remaining "+buff.Duration);
            Link.Deliver(Link.Read("expired"));Near(buff.Strength,0,"Expired buff removed on client");
            Link.Deliver(Link.Read("poison"));Link.CheckDecay(production,poison,-1);
            Link.Deliver(Link.Read("cleared"));Link.CheckDecay(production,poison,-3);
            var last=Link.Populate();
            Link.Deliver(Link.Read("next-config"));Link.Expect("awaiting server receipt");
            Link.Deliver(receipt);Link.Expect("awaiting server receipt");
            Link.Write("next-ack");Link.Deliver(Link.Read("next-ready"));Link.Expect("Server confirmed");
            var batchWatch=Stopwatch.StartNew();
            int batches=0;
            while(batches<38)
            {
                Tick();
                Check(Link.Sent.Count is >0 and <=4,"Batched progress at packet "+batches);
                int first=batches;
                while(Link.Sent.Count>0)Link.WriteNext("batch-"+batches++);
                for(int i=first;i<batches;i++)Link.Deliver(Link.Read("response-"+i));
            }
            Link.Expect("Items 1495/1495, characters 1/1");
            Check(!Link.Status().Contains("stalled"),"All 1495 items synchronized in "+batchWatch.ElapsedMilliseconds+" ms");
            Near(last.GetQualityModifier(Quality.StatType.RepairSpeed),249.2f,"Final partial batch matches the server");
            Link.CheckKnife(production,knife,"Round change");
            Thread.Sleep(5200);Link.Expect("No network update");
            Link.Deliver(Link.Read("timeout"));Link.Expect("Timed out waiting for the client","active=False");
            GameMain.Client=Bare<GameClient>();Tick();
            var missing=Stopwatch.StartNew();
            while(Link.Sent.Count<3 && missing.Elapsed.TotalSeconds<9)Tick();
            Link.Expect("No reply","request attempts: 3");
            GameMain.Client=null;Tick();Link.Expect("Disconnected before receiving valid server rules");
            Check(Link.Relays==0,"Guest diagnostics never relayed");
#else
            GameMain.Server=Bare<GameServer>();
            var clients=new List<Client>();Set(GameMain.Server,"connectedClients",clients);
            Tick();Link.Expect("network=server","No clients connected","test commands=False");
            var peer=Bare<Client>();Set(peer,"<Connection>k__BackingField",Bare<PipeConnection>());
            clients.Add(peer);Tick();Link.Expect("0/1 clients ready","Waiting for first message");
            Link.Deliver(Link.Read("mismatch"),peer);Link.Expect("builds differ","Rejected: 1");
            Link.Write("rejected");Check(Link.Kicks==1,"Mismatched client rejected");
            clients.Clear();Tick();GameMain.Server=null;Tick();
            GameMain.Server=Bare<GameServer>();Set(GameMain.Server,"connectedClients",clients);
            clients.Add(peer);Tick();
            item.Quality=100;Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10,"Server Q100 effect");
            Link.Deliver(Link.Read("hello"),peer);Link.Expect("0/1 clients ready","confirm server rules");
            Link.Write("config");
            var ack=Link.Read("ack");
            Link.Deliver(Link.Change(ack,"Epoch","stale"),peer);Link.Expect("0/1 clients ready");
            Link.Deliver(ack,peer);Link.Expect("1/1 clients ready");
            Link.Write("ready");
            Link.Deliver(Link.Read("bind"),peer);Link.Write("state");
            item.Quality=120;Tick();Link.Write("upgrade");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),12,"Server regraded existing equipment");
            var knife=Link.Knife();Link.CheckKnife(production,knife,"Server fabricated");
            var patient=Link.Patient(out var native,out var poison);
            Tick();
            Link.Deliver(Link.Read("new-bind"),peer);Link.Write("new-state");
            var source=StatusEffect.Load(new ContentXElement(null,XElement.Parse("<StatusEffect type='OnUse' target='UseTarget' duration='2'/>")),"sync dose");
            source.Afflictions.Add(native);
            var prepare=AccessTools.Method(production.GetType("QualityUnbound.MedicalEffects"),"Prepare",new[]{typeof(StatusEffect),typeof(int)});
            var dose=(StatusEffect)prepare.Invoke(null,new object[]{source,100});
            var buff=dose.Afflictions.Single();buff.Duration=dose.Duration;
            var active=(System.Collections.IDictionary)Field(typeof(CharacterHealth),"afflictions").GetValue(patient.CharacterHealth);
            active.Remove(native);active.Add(buff,null);
            Link.CheckDose(production,buff,"Server dose");Near(dose.Duration,6,"Q100 dose duration");
            Tick();Link.Write("medicine");
            // The fixture has no world loop. Supply the native health timer with measured elapsed seconds.
            var doseClock=Stopwatch.StartNew();
            void DecayDose()
            {
                buff.Duration=Math.Max(0,dose.Duration-(float)doseClock.Elapsed.TotalSeconds);
                if(buff.Duration<=0)buff.SetStrength(0);
            }
            Thread.Sleep(300);DecayDose();Tick();Link.Write("countdown");
            clients.Clear();Tick();item.Quality=150;Tick();
            peer=Bare<Client>();Set(peer,"<Connection>k__BackingField",Bare<PipeConnection>());clients.Add(peer);Tick();
            Link.Deliver(Link.Read("reconnect"),peer);Link.Write("reconfig");
            Link.Deliver(ack,peer);Link.Expect("0/1 clients ready");
            Link.Deliver(Link.Read("reack"),peer);Link.Write("reready");
            var rebind=Link.Read("rebind");DecayDose();
            Link.Deliver(rebind,peer);Link.Write("restored");
            while(buff.Strength>0)
            {
                DecayDose();Tick();
                if(buff.Strength>0)Link.Sent.Clear();
            }
            Check(doseClock.Elapsed.TotalSeconds>=6,"Dose expired after "+doseClock.ElapsedMilliseconds+" ms");
            Link.Write("expired");
            Tick();Check(Link.Sent.Count==0,"No repeated updates for inactive buffs");
            var poisonEffects=production.GetType("QualityUnbound.PoisonEffects");
            AccessTools.Method(poisonEffects,"Mark").Invoke(null,new object[]{poison,3f});
            Link.CheckDecay(production,poison,-1);Tick();Link.Write("poison");
            AccessTools.Method(poisonEffects,"Forget").Invoke(null,new object[]{poison});
            Link.CheckDecay(production,poison,-3);Tick();Link.Write("cleared");
            var last=Link.Populate();
            State("level").SetValue(null,new object());Tick();Link.Expect("confirm server rules");
            Check(Link.Kicks==1,"New round starts a fresh confirmation timeout");
            Link.Write("next-config");
            Link.Deliver(ack,peer);Link.Expect("0/1 clients ready");
            var nextAck=Link.Read("next-ack");Link.Deliver(nextAck,peer);Link.Expect("1/1 clients ready");
            Link.Write("next-ready");
            for(int i=0;i<38;i++)
            {
                Link.Deliver(Link.Read("batch-"+i),peer);
                Link.Write("response-"+i);
            }
            Near(last.GetQualityModifier(Quality.StatType.RepairSpeed),249.2f,"Server final partial batch");
            var silent=Bare<Client>();clients.Add(silent);
            State("level").SetValue(null,new object());Tick();
            Link.Expect("0/2 clients ready","Waiting for first message","confirm server rules");
            Link.Sent.Clear();
            var timeout=Stopwatch.StartNew();
            while(Link.Kicks<3 && timeout.Elapsed.TotalSeconds<35)Tick();
            Check(Link.Kicks==3 && timeout.Elapsed.TotalSeconds>=29.9,"Real server timeouts for missing hello and ack after "+timeout.ElapsedMilliseconds+"ms");
            Link.Write("timeout");
            clients.Clear();Tick();clients.Add(peer);Tick();
            Link.Deliver(Link.Read("hello"),peer);Link.Sent.Clear();
            var currentAck=Link.Change(ack,"Epoch",State("epoch").GetValue(null));
            Link.Deliver(Link.Change(currentAck,"Digest","different"),peer);Link.Expect("0/1 clients ready","settings did not match");
            Check(Link.Kicks==4,"Two timeouts and wrong rules rejected in addition to build mismatch");
#endif
            return Results.ToArray();
        }
        catch
        {
            File.WriteAllText(Path.Combine(folder,"failed"),"test stopped");throw;
        }
        finally
        {
            h.UnpatchSelf();
        }
    }
}
