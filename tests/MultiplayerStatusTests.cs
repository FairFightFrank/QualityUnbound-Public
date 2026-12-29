using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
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
            string file=Path.Combine(Folder,packet);
            if(Sent.Count!=1)throw new Exception($"Expected one {packet} packet, got {Sent.Count}: {Status()}");
            File.WriteAllBytes(file+".tmp",Sent.Dequeue());
            File.Move(file+".tmp",file);
        }
        public static byte[] Read(string packet)
        {
            string path=Path.Combine(Folder,packet);
            for(int n=0;n<800;n++)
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
            State("nextTick").SetValue(null,0d);
            CoroutineManager.Update(false,1f/60);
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
            var playtests=config.GetType().GetProperty("EnableAdminCommands");
            playtests.SetValue(config,false);
            AccessTools.Method(plugin,"Install").Invoke(null,new object[]{h});
            AccessTools.Field(plugin,"Active").SetValue(null,true);
            AccessTools.Method(plugin,"RegisterCommands").Invoke(instance,null);
            AccessTools.Method(service,"Start").Invoke(null,new object[]{h,root});
            Link.Expect("network=none","No server sync needed");
            var item=Item("<Item identifier='qu_sync_tool' tags='tool'><RepairTool/><Quality><QualityStat stattype='RepairSpeed' value='0.1'/></Quality></Item>");
            Set(item,"ID",(ushort)712);
            Entity.dictionary.Add(item.ID,item);Barotrauma.Item.ItemList.Add(item);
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
            State("started").SetValue(null,0d);
            Link.Expect("active=False","No reply","request attempts: 1");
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
            Link.Deliver(rules);Link.Expect("awaiting server receipt","active=True");
            Link.Write("ack");var receipt=Link.Read("ready");
            Link.Deliver(Link.Change(receipt,"Epoch","stale"));Link.Expect("awaiting server receipt");
            Link.Deliver(receipt);
            Link.Expect("Server confirmed","syncReady=True","Items 0/1");
            Check(!Link.Status().Contains("Last issue"),"Valid config clears old error");
            Tick();Link.Write("bind");Link.Deliver(Link.Read("state"));
            Link.Expect("Items 1/1");
            Near(item.GetQualityModifier(Quality.StatType.RepairSpeed),10,"Client applied authoritative Q100");
            Link.Deliver(Link.Read("next-config"));Link.Expect("awaiting server receipt");
            Link.Deliver(receipt);Link.Expect("awaiting server receipt");
            Link.Write("next-ack");Link.Deliver(Link.Read("next-ready"));Link.Expect("Server confirmed");
            State("lastTick").SetValue(null,-10d);Link.Expect("No network update");
            Link.Deliver(Link.Read("timeout"));Link.Expect("Timed out waiting for the client","active=False");
            GameMain.Client=Bare<GameClient>();Tick();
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
            var peers=(System.Collections.IDictionary)State("peers").GetValue(null);
            void Expire(Client c)=>Set(peers[c],"Seen",-60d);
            Expire(peer);
            State("level").SetValue(null,new object());Tick();Link.Expect("confirm server rules");
            Check(Link.Kicks==1,"New round starts a fresh confirmation timeout");
            Link.Write("next-config");
            Link.Deliver(ack,peer);Link.Expect("0/1 clients ready");
            var nextAck=Link.Read("next-ack");Link.Deliver(nextAck,peer);Link.Expect("1/1 clients ready");
            Link.Write("next-ready");
            var silent=Bare<Client>();clients.Add(silent);Tick();
            Link.Expect("1/2 clients ready","Waiting for first message");
            Expire(silent);Tick();Link.Expect("Timed out waiting for the client's first message");
            clients.Remove(silent);Tick();
            State("level").SetValue(null,new object());Tick();
            Link.Sent.Clear();Expire(peer);Tick();Link.Expect("Timed out waiting for the client to confirm");
            Link.Write("timeout");
            clients.Clear();Tick();clients.Add(peer);Tick();
            Link.Deliver(Link.Read("hello"),peer);Link.Sent.Clear();
            var currentAck=Link.Change(nextAck,"Epoch",State("epoch").GetValue(null));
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
