using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Barotrauma;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using HarmonyLib;

namespace QualityUnbound
{
    // Native quality/health wire fields remain unchanged. Client-issued instance
    // nonces reject responses belonging to a previous local entity lifetime.
    internal static class SyncService
    {
        const string Channel="qualityunbound.sync.v1";
        const int Protocol=1, BatchSize=40, MaxBindings=16000;
        internal const string Build="0.2.31";
        internal sealed class Packet
        {
            public string Kind{get;set;} public int Version{get;set;}=Protocol;
            public string BuildHash{get;set;} public string Epoch{get;set;} public string Session{get;set;}
            public string Rules{get;set;} public string Digest{get;set;} public string Error{get;set;}
            public List<Record> Records{get;set;}=new List<Record>();
        }
        internal sealed class Record
        {
            public string Kind{get;set;} public ushort Id{get;set;} public string Prefab{get;set;}
            public string Nonce{get;set;} public string Life{get;set;} public int Revision{get;set;}
            public int Grade{get;set;} public float Condition{get;set;} public float Charge{get;set;}=-1;
            public List<Buff> Buffs{get;set;}=new List<Buff>();
        }
        internal sealed class Buff
        {
            public bool Poison{get;set;}
            public string Id{get;set;} public int Limb{get;set;}
            public float Strength{get;set;} public float Potency{get;set;} public float DurationFactor{get;set;} public float Remaining{get;set;}
        }
        sealed class Revision { internal readonly string Life=Guid.NewGuid().ToString("N"); internal int Number; }
        sealed class Binding { internal Entity Entity; internal string Nonce,Life; internal int Revision=-1; internal bool HasBuffs; internal Record Last; internal double QueuedAt; }
        sealed class Peer
        {
            internal string Session;internal bool Ready,Rejected;internal double Seen=Now;
            internal readonly Dictionary<ushort,Binding> Items=new Dictionary<ushort,Binding>();
            internal readonly Dictionary<ushort,Binding> Characters=new Dictionary<ushort,Binding>();
        }
        static bool running,clientReady,applying,confirmed;
        // Only fixed local messages go into F3. Never display arbitrary peer text,
        // network identifiers, player names, exception details or full settings.
        const string DifferentBuild="Quality Unbound builds differ. Install the same package on server and client.";
        const string DifferentRules="Quality Unbound server settings did not match.";
        const string NoHello="Timed out waiting for the client's first message. Check LuaCs, C# and Quality Unbound on that client.";
        const string NoAck="Timed out waiting for the client to confirm the server rules.";
        const string BadSession="Invalid Quality Unbound session. Reconnect.";
        const string BadRules="Invalid server rules. Check the host's Quality Unbound settings.";
        const string BadPacket="Malformed sync message. Check both mod versions and the F3 log.";
        const string BadVersion="Incompatible sync protocol. Update Quality Unbound on both ends.";
        internal static string BuildId=>hash?.Length>=8 ? hash.Substring(0,8) : "unavailable";
        static double started,lastTick,lastIssueAt,lastItemProgress;
        static int attempts;
        static string lastIssue;
        static string Ago(double since)=>((int)Math.Max(0,Now-since))+"s";
        static void Issue(string reason)
        {
            lastIssue=reason;lastIssueAt=Now;
            Diagnostics.Event("sync-issue",reason,true);
        }
        static string KnownReason(string reason)=>reason switch
        {
            DifferentBuild or DifferentRules or NoHello or NoAck or BadSession or BadVersion => reason,
            _ => "Server rejected sync. Check the server console."
        };
        internal static string Describe()
        {
            var current=GameMain.NetworkMember;
            if(current==null)return "Offline / single-player. No server sync needed."+
                (lastIssue==null?"":" Previous connection: "+lastIssue);
            if(!running)return "Network service stopped. Check the first Quality Unbound error in F3.";
            if(!ReferenceEquals(current,member))return "Waiting for the first network update. If this persists, check LuaCs and the F3 log.";
            string progress;
            if(current.IsServer)
            {
                int ready=0,hello=0,ack=0,rejected=0;
                var clients=current.ConnectedClients;
                foreach(var client in clients)
                {
                    if(!peers.TryGetValue(client,out var peer))hello++;
                    else if(peer.Rejected)rejected++;
                    else if(peer.Session==null)hello++;
                    else if(!peer.Ready)ack++;
                    else ready++;
                }
                progress=$"Server: {ready}/{clients.Count} clients ready.";
                if(clients.Count==0)progress+=" No clients connected.";
                if(rejected>0)progress+=$" Rejected: {rejected}.";
                if(hello>0)progress+=$" Waiting for first message from {hello}. Check client mods and C#.";
                if(ack>0)progress+=$" Waiting for {ack} to confirm server rules.";
            }
            else if(clientReady)
            {
                progress=confirmed?"Server confirmed the rules.":"Rules verified locally. Confirmation sent, awaiting server receipt.";
                int received=localItems.Values.Count(b=>b.Revision>=0);
                progress+=$" Items {received}/{localItems.Count}, characters {localCharacters.Values.Count(b=>b.Revision>=0)}/{localCharacters.Count} updated.";
                if(received<localItems.Count)
                {
                    double since=Math.Max(lastItemProgress,localItems.Values.Where(b=>b.Revision<0).Min(b=>b.QueuedAt));
                    if(Now-since>6)progress+=$" Item sync stalled for {Ago(since)}. Pending items may show vanilla quality. Check both F3 logs.";
                }
            }
            else if(attempts==0)progress="Waiting to send the first request.";
            else progress=$"Waiting for server rules ({Ago(started)}, request attempts: {attempts})."+
                (Now-started<6 || lastIssue!=null?"":" No reply. Check the host has LuaCs, C# and the same Quality Unbound build enabled.");
            if(lastIssue!=null)progress+=$" Last issue ({Ago(lastIssueAt)} ago): {lastIssue}";
            if(Now-lastTick>5)progress+=$" No network update for {Ago(lastTick)}. Check for loading or a stalled update loop.";
            return progress;
        }
        static Settings localSettings;
        internal static Settings LocalSettings=>localSettings??QualityPlugin.Config;
        static NetworkMember member;static object level;static string epoch,session,hash,rules,digest;
        static double nextTick,nextHello;
        static readonly Dictionary<Client,Peer> peers=new Dictionary<Client,Peer>();
        static readonly Dictionary<ushort,Binding> localItems=new Dictionary<ushort,Binding>(),localCharacters=new Dictionary<ushort,Binding>();
        static readonly HashSet<Item> dirty=new HashSet<Item>();
        static readonly Queue<Record> requests=new Queue<Record>();
        static ConditionalWeakTable<Entity,Revision> revisions=new ConditionalWeakTable<Entity,Revision>();
        static INetworkingService Network=>LuaCsSetup.Instance.NetworkingService;
        // Read the monotonic clock on every check, including after a reconnect.
        static double Now=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        internal static bool Ready=>running&&(GameMain.NetworkMember?.IsServer==true||(clientReady&&ReferenceEquals(member,GameMain.NetworkMember)));
        internal static bool HasGrade(Item item)=>clientReady&&localItems.TryGetValue(item.ID,out var b)&&ReferenceEquals(b.Entity,item)&&b.Revision>=0;
        internal static void Start(Harmony h,string packageDir)
        {
            hash=PackageHash(packageDir);localSettings=QualityPlugin.Config;running=true;
            Diagnostics.Event("sync-start","buildHash="+hash);
            // LuaCs client callbacks omit the server-side Client argument.
            var callbackType=typeof(NetMessageReceived);
            var parameters=callbackType.GetMethod("Invoke").GetParameters().Select(p=>Expression.Parameter(p.ParameterType,p.Name)).ToArray();
            var callback=Expression.Lambda(callbackType,Expression.Call(AccessTools.Method(typeof(SyncService),nameof(Receive)),parameters[0],parameters.Length>1?(Expression)parameters[1]:Expression.Constant(null,typeof(Client))),parameters).Compile();
            typeof(INetworkingService).GetMethod("Receive",new[]{typeof(string),callbackType}).Invoke(Network,new object[]{Channel,callback});
            h.Patch(AccessTools.Method(typeof(CoroutineManager),nameof(CoroutineManager.Update)),postfix:new HarmonyMethod(typeof(SyncService),nameof(Tick)));
            h.Patch(AccessTools.Method(typeof(Item),"FinishInitialization"),postfix:new HarmonyMethod(typeof(SyncService),nameof(ItemCreated)));
            h.Patch(AccessTools.Method(typeof(Item),nameof(Item.Remove)),prefix:new HarmonyMethod(typeof(SyncService),nameof(ItemRemoved)));
            var read=AccessTools.Method(typeof(CharacterHealth),"ClientRead");
            if(read!=null)h.Patch(read,prefix:new HarmonyMethod(typeof(SyncService),nameof(BeforeHealthRead)),postfix:new HarmonyMethod(typeof(SyncService),nameof(HealthRead)));
            var serverType=typeof(NetworkMember).Assembly.GetType("Barotrauma.Networking.GameServer");
            var start=serverType==null?null:AccessTools.Method(serverType,"TryStartGame");
            if(start!=null)h.Patch(start,prefix:new HarmonyMethod(AccessTools.Method(typeof(SyncService),nameof(StartGuard)).MakeGenericMethod(start.ReturnType)));
        }
        // The same two binaries ship on both sides. Workshop IDs, directory
        // names, personal settings and Steam's rewritten manifest vary locally.
        internal static string PackageHash(string packageDir)
        {
            string Binary(string side)
            {
                using var stream=File.OpenRead(Path.Combine(packageDir,"bin",side,"QualityUnbound.dll"));
                return Convert.ToHexString(SHA256.HashData(stream));
            }
            return Hash(Build+"|"+Binary("Client")+"|"+Binary("Server"));
        }
        internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        internal static bool Valid(Packet p)
        {
            if(p==null||p.Version!=Protocol||p.Kind==null||p.Kind.Length>16||p.Records==null||p.Records.Count>BatchSize)return false;
            foreach(var r in p.Records)
            {
                if(r==null||(r.Kind!="item"&&r.Kind!="character")||r.Grade<0||r.Revision<0||r.Prefab==null||r.Prefab.Length>128||r.Nonce?.Length!=32||r.Buffs==null||r.Buffs.Count>128||!float.IsFinite(r.Condition)||r.Condition<0||r.Condition>100||!float.IsFinite(r.Charge)||r.Charge< -1||r.Charge>1)return false;
                foreach(var b in r.Buffs)if(b==null||b.Id==null||b.Id.Length>128||b.Limb< -1||b.Limb>255||!float.IsFinite(b.Strength)||b.Strength<0||!float.IsFinite(b.Potency)||b.Potency<1||!float.IsFinite(b.DurationFactor)||b.DurationFactor<1||!float.IsFinite(b.Remaining))return false;
            }
            return true;
        }
        static void Send(Packet p,Client client=null)
        {
            p.Version=Protocol;p.Epoch??=epoch;p.Session??=client==null?session:peers.GetValueOrDefault(client)?.Session;
            string json=JsonSerializer.Serialize(p);if(Encoding.UTF8.GetByteCount(json)>60000)throw new InvalidDataException("Quality sync batch exceeds its size limit.");
            var connection=client==null?null:AccessTools.Property(client.GetType(),"Connection")?.GetValue(client) as NetworkConnection;
            var message=Network.Start(Channel);message.WriteString(json);
            var send=Network.GetType().GetMethods().First(m=>m.Name=="Send"&&m.GetParameters().Length==(GameMain.NetworkMember.IsServer?3:2));
            send.Invoke(Network,GameMain.NetworkMember.IsServer?new object[]{message,connection,DeliveryMethod.Reliable}:new object[]{message,DeliveryMethod.Reliable});
        }
        static void Receive(IReadMessage message,Client client)
        {
            if(!running)return;
            try
            {
                string json=message.ReadString();if(json.Length>60000)throw new InvalidDataException("Oversized quality message.");
                var p=JsonSerializer.Deserialize<Packet>(json);
                if(p!=null && p.Version!=Protocol){Issue(BadVersion);return;}
                if(!Valid(p)){Issue(BadPacket);return;}
                if(GameMain.NetworkMember?.IsServer==true){if(client!=null)ServerReceive(p,client);}else ClientReceive(p);
            }
            catch(Exception ex)
            {
                Issue(ex is JsonException or InvalidDataException ? BadPacket : "Sync receive failed. Check F3 or enable diagnostic logging.");
                Diagnostics.Error("sync receive",ex);LuaCsLogger.Log("[Quality Unbound sync] Rejected message: "+ex.Message);
            }
        }
        static void ServerReceive(Packet p,Client client)
        {
            if(!peers.TryGetValue(client,out var peer)){peer=new Peer();peers[client]=peer;}
            if(p.Kind=="hello")
            {
                if(p.Session?.Length!=32){Reject(client,BadSession);return;}
                // A rejected first hello must still identify the requesting session.
                if(p.BuildHash!=hash){Reject(client,DifferentBuild,p.Session);return;}
                peer.Session=p.Session;peer.Rejected=false;
                SendRules(client,peer);return;
            }
            if(peer.Rejected||peer.Session==null||p.Session!=peer.Session||p.Epoch!=epoch)return;
            if(p.Kind=="ack")
            {
                peer.Ready=p.Digest==digest;
                if(!peer.Ready){Reject(client,DifferentRules);return;}
                // An informational receipt. Existing grade and gameplay gates stay unchanged.
                Send(new Packet{Kind="ready",Digest=digest},client);
                return;
            }
            if(p.Kind!="bind"||!peer.Ready)return; // Clients never submit grades or buff state.
            var response=new Packet{Kind="state"};
            foreach(var r in p.Records)
            {
                var entity=Entity.FindEntityByID(r.Id);
                if(r.Kind=="item"&&entity is Item item&&item.Prefab.Identifier.ToString()==r.Prefab&&GradeStore.Rule(item).Eligible&&peer.Items.Count<MaxBindings)
                {var b=new Binding{Entity=item,Nonce=r.Nonce};peer.Items[r.Id]=b;response.Records.Add(ItemRecord(item,b));}
                else if(r.Kind=="character"&&entity is Character character&&character.CharacterHealth!=null&&character.SpeciesName.ToString()==r.Prefab&&peer.Characters.Count<2048)
                {var b=new Binding{Entity=character,Nonce=r.Nonce};peer.Characters[r.Id]=b;response.Records.Add(CharacterRecord(character,b));}
            }
            if(response.Records.Count>0)Send(response,client);
        }
        static void ClientReceive(Packet p)
        {
            if(GameMain.NetworkMember?.IsClient!=true||session==null||p.Session!=session)return;
            if(p.Kind=="error")
            {
                clientReady=confirmed=false;Issue(KnownReason(p.Error));
                LuaCsLogger.Log("[Quality Unbound] "+lastIssue);return;
            }
            if(p.Kind=="config")
            {
                clientReady=confirmed=false;
                if(p.BuildHash!=hash){Issue(DifferentBuild);return;}
                if(p.Epoch?.Length!=32){Issue(BadSession);return;}
                if(p.Rules==null||p.Rules.Length>12000){Issue(BadRules);return;}
                if(Hash(p.Rules)!=p.Digest){Issue(DifferentRules);return;}
                Settings settings;
                try
                {
                    settings=JsonSerializer.Deserialize<Settings>(p.Rules)??throw new JsonException();
                    settings.Validate();
                }
                catch(Exception ex) when(ex is ArgumentException or JsonException)
                { Issue(BadRules);Diagnostics.Error("sync settings",ex);return; }
                QualityPlugin.Config=settings;GradeStore.ClearRules();epoch=p.Epoch;digest=p.Digest;
                localItems.Clear();localCharacters.Clear();requests.Clear();
                Diagnostics.Event("sync-config","accepted server gameplay rules; local diagnostic option unchanged; "+JsonSerializer.Serialize(settings));
                Send(new Packet{Kind="ack",Digest=p.Digest});
                clientReady=true;lastIssue=null;
                foreach(var item in Item.ItemList.ToArray())Queue(item);
                foreach(var character in Character.CharacterList.ToArray())Queue(character);
                LuaCsLogger.Log("[Quality Unbound] Server rules verified; synchronizing extended items and medicines.");return;
            }
            if(p.Kind=="ready")
            {
                if(clientReady && p.Epoch==epoch && p.Digest==digest)confirmed=true;
                return;
            }
            if(!clientReady||p.Kind!="state"||p.Epoch!=epoch)return;
            foreach(var r in p.Records)
            {
                var map=r.Kind=="item"?localItems:localCharacters;
                if(!map.TryGetValue(r.Id,out var b)||!AcceptRecord(r,b.Nonce,b.Life,b.Revision)||b.Entity.Removed||!ReferenceEquals(Entity.FindEntityByID(r.Id),b.Entity))continue;
                if(b.Entity is Item item)
                {
                    ApplyItem(item,r);
                    if(b.Revision<0)lastItemProgress=Now;
                }
                else if(b.Entity is Character character)ApplyCharacter(character,r);
                b.Life=r.Life;b.Revision=r.Revision;b.Last=r;
            }
        }
        internal static bool AcceptRecord(Record row,string nonce,string life,int revision)
            =>row.Nonce==nonce&&row.Life?.Length==32&&(life==null||life==row.Life)&&row.Revision>=revision;
        static void ApplyItem(Item item,Record r)
        {
            applying=true;
            try
            {
                GradeStore.Store(item,r.Grade);
                var native=item.GetComponent<Barotrauma.Items.Components.Quality>();if(native!=null)native.QualityLevel=Rules.Project(GradeStore.Effective(item));
                item.RecalculateConditionValues();item.Condition=Rules.Finite((double)item.MaxCondition*Math.Clamp(r.Condition/100f,0,1));
                EquipmentEffects.RefreshBattery(item,r.Charge);
#if CLIENT
                // A hovered slot normally refreshes only for condition or Shift changes.
                if(Inventory.SelectedSlot is { } slot && ReferenceEquals(slot.Item,item))slot.ForceTooltipRefresh=true;
#endif
                (item.GetRootInventoryOwner() as Character)?.OnWearablesChanged();
            }
            finally{applying=false;}
        }
        static void ApplyCharacter(Character character,Record r)
        {
            var health=character.CharacterHealth;if(health==null)return;
            var existing=BuffEffects.Entries(health).ToArray();
            foreach(var entry in existing)
            {
                if(BuffEffects.Get(entry.Affliction)!=null&&!r.Buffs.Any(b=>!b.Poison&&b.Limb==entry.Limb&&b.Id==entry.Affliction.Identifier.ToString()))entry.Affliction.SetStrength(0);
                if(PoisonEffects.Get(entry.Affliction)!=null&&!r.Buffs.Any(b=>b.Poison&&b.Limb==entry.Limb&&b.Id==entry.Affliction.Identifier.ToString()))PoisonEffects.Forget(entry.Affliction);
            }
            foreach(var row in r.Buffs)
            {
                var affliction=existing.FirstOrDefault(e=>e.Limb==row.Limb&&e.Affliction.Identifier.ToString()==row.Id).Affliction;
                if(affliction==null)
                {
                    var prefab=AfflictionPrefab.Prefabs.Find(a=>a.Identifier==row.Id);if(prefab==null||prefab.IsBuff==row.Poison)continue;
                    var source=prefab.Instantiate(row.Poison?Math.Min(row.Strength,prefab.MaxStrength):row.Strength);
                    if(row.Poison)PoisonEffects.Mark(source,row.DurationFactor);else BuffEffects.Mark(source,row.Potency,row.DurationFactor);
                    var limb=row.Limb<0?null:character.AnimController.Limbs.FirstOrDefault(l=>l.HealthIndex==row.Limb);
                    if(row.Limb>=0&&limb==null)continue;
                    health.ApplyAffliction(limb,source,false,true,false);
                    affliction=BuffEffects.Entries(health).FirstOrDefault(e=>e.Limb==row.Limb&&e.Affliction.Identifier.ToString()==row.Id).Affliction;
                }
                if(affliction!=null&&affliction.Prefab.IsBuff!=row.Poison)
                {
                    affliction.SetStrength(row.Poison?Math.Min(row.Strength,affliction.Prefab.MaxStrength):row.Strength);
                    if(row.Poison)PoisonEffects.Mark(affliction,row.DurationFactor);else BuffEffects.Mark(affliction,row.Potency,row.DurationFactor);
                    affliction.Duration=Math.Max(0,row.Remaining);
                }
            }
        }
        static Record ItemRecord(Item item,Binding b)
        {
            var revision=revisions.GetOrCreateValue(item);
            return new Record{Kind="item",Id=item.ID,Prefab=item.Prefab.Identifier.ToString(),Nonce=b.Nonce,Life=revision.Life,Revision=revision.Number,Grade=GradeStore.Stored(item),Condition=item.ConditionPercentage,Charge=EquipmentEffects.BatteryFraction(item)};
        }
        static Record CharacterRecord(Character character,Binding b)
        {
            var revision=revisions.GetOrCreateValue(character);
            var r=new Record{Kind="character",Id=character.ID,Prefab=character.SpeciesName.ToString(),Nonce=b.Nonce,Life=revision.Life,Revision=revision.Number++};
            foreach(var entry in BuffEffects.Entries(character.CharacterHealth))
            {
                var s=BuffEffects.Get(entry.Affliction);var poison=PoisonEffects.Get(entry.Affliction);if(s==null&&poison==null||entry.Affliction.Strength<=0)continue;
                r.Buffs.Add(new Buff{Poison=poison!=null,Id=entry.Affliction.Identifier.ToString(),Limb=entry.Limb,Strength=entry.Affliction.Strength,Potency=s?.Potency??1,DurationFactor=s?.Duration??poison.Duration,Remaining=entry.Affliction.Duration});
            }
            b.HasBuffs=r.Buffs.Count>0;return r;
        }
        static void Queue(Entity entity)
        {
            if(!clientReady||entity.Removed||requests.Count>=MaxBindings)return;
            string kind,prefab;Dictionary<ushort,Binding> map;
            if(entity is Item item){if(!GradeStore.Rule(item).Eligible)return;kind="item";prefab=item.Prefab.Identifier.ToString();map=localItems;}
            else if(entity is Character character&&character.CharacterHealth!=null){kind="character";prefab=character.SpeciesName.ToString();map=localCharacters;}else return;
            if(map.TryGetValue(entity.ID,out var existing)&&ReferenceEquals(existing.Entity,entity))return;
            var b=new Binding{Entity=entity,Nonce=Guid.NewGuid().ToString("N"),QueuedAt=Now};map[entity.ID]=b;
            requests.Enqueue(new Record{Kind=kind,Id=entity.ID,Prefab=prefab,Nonce=b.Nonce});
        }
        static void ItemCreated(Item __instance){if(!QualityPlugin.Authority)Queue(__instance);}
        static void ItemRemoved(Item __instance){dirty.Remove(__instance);if(localItems.TryGetValue(__instance.ID,out var b)&&ReferenceEquals(b.Entity,__instance))localItems.Remove(__instance.ID);foreach(var p in peers.Values)p.Items.Remove(__instance.ID);}
        internal static void Changed(Item item){if(!running||applying||!QualityPlugin.Authority)return;revisions.GetOrCreateValue(item).Number++;dirty.Add(item);}
        static void BeforeHealthRead(CharacterHealth __instance,out Record __state)
        {
            __state=null;
            if(!clientReady||!localCharacters.TryGetValue(__instance.Character.ID,out var b)||!ReferenceEquals(b.Entity,__instance.Character)||b.Last==null)return;
            // Preserve locally elapsed timers/decay across vanilla's bounded health
            // update. The next custom server snapshot remains authoritative.
            __state=CharacterRecord(__instance.Character,b);
        }
        static void HealthRead(CharacterHealth __instance,Record __state)
        {if(__state!=null)ApplyCharacter(__instance.Character,__state);}
        static bool StartGuard<T>(ref T __result) where T:struct
        {
            if(!running||GameMain.NetworkMember?.IsServer!=true)return true;
            if(GameMain.NetworkMember.ConnectedClients.All(c=>peers.TryGetValue(c,out var p)&&p.Ready))return true;
            LuaCsLogger.Log("[Quality Unbound] Waiting for matching client builds and server-settings acknowledgement before starting.");
            __result=(T)Enum.ToObject(typeof(T),4);return false;
        }
        static void SendRules(Client client,Peer peer)
        {
            peer.Ready=false;peer.Items.Clear();peer.Characters.Clear();peer.Seen=Now;
            Send(new Packet{Kind="config",BuildHash=hash,Rules=rules,Digest=digest},client);
        }
        static void Reject(Client client,string reason,string replySession=null)
        {
            Issue(reason);
            var peer=peers[client];
            peer.Ready=false;peer.Rejected=true;
            try
            {
                if(replySession!=null || peer.Session!=null)
                    Send(new Packet{Kind="error",Error=reason,Session=replySession??peer.Session},client);
            }
            catch(Exception ex){Diagnostics.Error("sync rejection delivery",ex);}
            AccessTools.Method(GameMain.NetworkMember.GetType(),"KickClient",new[]{typeof(Client),typeof(string),typeof(bool)})?.Invoke(GameMain.NetworkMember,new object[]{client,reason,false});
        }
        static void Tick()
        {
            if(!running||Now<nextTick)return;nextTick=Now+.5;
            try
            {
                var current=GameMain.NetworkMember;
                lastTick=Now;
                if(!ReferenceEquals(member,current))
                {
                    if(current==null && member?.IsClient==true && attempts>0 && !confirmed && lastIssue==null)
                        Issue(clientReady ? "Disconnected before the server confirmed the rules." : "Disconnected before receiving valid server rules.");
                    Reset();member=current;
                    if(current==null)return;
                    lastIssue=null;started=Now;
                    session=Guid.NewGuid().ToString("N");epoch=Guid.NewGuid().ToString("N");
                    rules=JsonSerializer.Serialize(QualityPlugin.Config);digest=Hash(rules);
                }
                if(current==null)return;
                if(current.IsClient)
                {
                    if(!clientReady)
                    {
                        if(Now>=nextHello){nextHello=Now+3;attempts++;Send(new Packet{Kind="hello",BuildHash=hash});}
                        return;
                    }
                    foreach(var c in Character.CharacterList.ToArray())Queue(c);
                    for(int n=0;n<4&&requests.Count>0;n++){var p=new Packet{Kind="bind"};while(requests.Count>0&&p.Records.Count<BatchSize)p.Records.Add(requests.Dequeue());Send(p);}return;
                }
                if(!ReferenceEquals(level,Level.Loaded))
                {
                    level=Level.Loaded;epoch=Guid.NewGuid().ToString("N");
                    foreach(var pair in peers)
                        if(!pair.Value.Rejected && pair.Value.Session!=null && current.ConnectedClients.Contains(pair.Key))SendRules(pair.Key,pair.Value);
                }
                foreach(var disconnected in peers.Keys.Where(c=>!current.ConnectedClients.Contains(c)).ToArray())peers.Remove(disconnected);
                foreach(var client in current.ConnectedClients.ToArray())
                {
                    if(!peers.TryGetValue(client,out var peer)){peers[client]=new Peer();continue;}
                    if(peer.Rejected)continue;
                    if(!peer.Ready){if(Now-peer.Seen>30)Reject(client,peer.Session==null?NoHello:NoAck);continue;}
                    var pending=new List<Record>();
                    foreach(var item in dirty)if(!item.Removed&&peer.Items.TryGetValue(item.ID,out var binding)&&ReferenceEquals(item,binding.Entity))pending.Add(ItemRecord(item,binding));
                    foreach(var pair in peer.Characters.ToArray())
                    {
                        var c=pair.Value.Entity as Character;if(c==null||c.Removed){peer.Characters.Remove(pair.Key);continue;}
                        // Send one final empty record on expiry, including for poison-only doses.
                        if(c.CharacterHealth!=null && (pair.Value.HasBuffs || BuffEffects.Entries(c.CharacterHealth).Any(e=>
                            e.Affliction.Strength>0 && (BuffEffects.Get(e.Affliction)!=null || PoisonEffects.Get(e.Affliction)!=null))))
                            pending.Add(CharacterRecord(c,pair.Value));
                    }
                    for(int offset=0;offset<pending.Count;offset+=BatchSize)Send(new Packet{Kind="state",Records=pending.Skip(offset).Take(BatchSize).ToList()},client);
                }
                dirty.Clear();
            }
            catch(Exception ex)
            {
                Issue(member?.IsClient==true && !clientReady
                    ? "Could not request server rules. Check LuaCs and the first error in F3."
                    : "Sync update failed. Check F3 or enable diagnostic logging.");
                Diagnostics.Error("sync tick",ex);LuaCsLogger.Log("[Quality Unbound sync] "+ex.Message);
            }
        }
        static void Reset()
        {
            if(localSettings!=null){QualityPlugin.Config=localSettings;GradeStore.ClearRules();}
            attempts=0;clientReady=confirmed=false;
            peers.Clear();localItems.Clear();localCharacters.Clear();requests.Clear();dirty.Clear();
            revisions=new ConditionalWeakTable<Entity,Revision>();level=null;nextHello=0;
        }
        internal static void Stop(){running=false;Reset();member=null;session=null;lastIssue=null;nextTick=0;}
    }
}
