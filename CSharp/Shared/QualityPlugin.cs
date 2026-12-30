using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace QualityUnbound
{
    public sealed class QualityPlugin : Barotrauma.LuaCs.IAssemblyPlugin
    {
        internal static Settings Config = new Settings();
        internal static bool Active;
        public Barotrauma.LuaCs.IConfigService ConfigService { get; set; }
        public Barotrauma.LuaCs.IPluginManagementService PluginService { get; set; }
        private SettingsMenu settingsMenu;
        private Harmony harmony;
        private readonly List<DebugConsole.Command> commands=new List<DebugConsole.Command>();
        internal static bool Enabled => Active && (GameMain.NetworkMember == null || Config.AllowUnverifiedMultiplayer || SyncService.Ready);
        internal static bool Authority => GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient;
        // Development installs ship a local config. Workshop packages have no
        // writable state in their upload or subscription directory.
        internal static string SettingsDirectory(string packageDir)
            =>File.Exists(Path.Combine(packageDir,"Config.json"))&&Directory.Exists(Path.Combine(packageDir,"CSharp"))
                ?packageDir:Path.Combine("Data","Mods","QualityUnbound");
        public void PreInitPatching() { }
        public void OnLoadCompleted() { try{FreeholderCompatibility.Install(harmony);FoodOutposts.Install(harmony);OutpostStock.Install(harmony,()=>Config.OutpostStockLimit);Diagnostics.CaptureHooks(harmony);Diagnostics.Event("lifecycle","load completed; optional adapters installed");Diagnostics.Poll(true);}catch(Exception ex){Diagnostics.Error("load completed",ex);Dispose();throw;} }
        public void Initialize()
        {
            if(Active) throw new InvalidOperationException("Quality Unbound is already loaded.");
            if(ConfigService==null||PluginService==null||!PluginService.TryGetPackageForPlugin<QualityPlugin>(out ContentPackage package))
                throw new InvalidOperationException("LuaCs did not provide the Quality Unbound settings services.");
            var data=SettingsDirectory(package.Dir);
            var path=Path.Combine(data,"Config.json");
            Config=File.Exists(path)?JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))??throw new InvalidDataException("Empty quality config."):new Settings();
            Diagnostics.Configure(Path.Combine(data,"Logs"),message=>LuaCsLogger.Log("[Quality Unbound] "+message));
            Diagnostics.SetEnabled(Config.DiagnosticLogging);
            harmony=new Harmony("qualityunbound.prototype.v1");
            string stage="validate config";
            try
            {
                Config.Validate();stage="settings services";
                settingsMenu=SettingsMenu.Open(name=>ConfigService.TryGetConfig<Barotrauma.LuaCs.Data.ISettingBase>(package,name,out var setting)?setting:null,
                    Config,path,message=>LuaCsLogger.Log("[Quality Unbound] "+message));
                stage="gameplay hooks";Install(harmony);Diagnostics.CaptureHooks(harmony);
                Active=true;
                // Explicitly expose only the read-only preview API to sandboxed
                // Lua integrations; they need not register arbitrary mod types.
                MoonSharp.Interpreter.UserData.RegisterType(typeof(QualityTooltipApi));
                stage="commands";RegisterCommands();
                stage="network service";SyncService.Start(harmony,package.Dir);Diagnostics.CaptureHooks(harmony);
                Diagnostics.Event("lifecycle","initialized");Diagnostics.Poll(true);
                LuaCsLogger.Log("[Quality Unbound] "+SyncService.Build+" loaded. Mode="+Config.Mode+". Multiplayer requires matching builds and server rules.");
            }
            catch(Exception ex) { Diagnostics.Error("initialize: "+stage,ex);Dispose();throw; }
        }
        internal static void Install(Harmony h)
        {
            Patch(h,AccessTools.PropertySetter(typeof(Item),nameof(Item.Quality)),nameof(BeforeItemGrade),nameof(AfterItemGrade));
            Patch(h,AccessTools.Method(typeof(Quality),nameof(Quality.GetValue)),null,nameof(NativeModifier));
            Patch(h,AccessTools.Method(typeof(Item),nameof(Item.GetQualityModifier)),null,nameof(AdditionalModifier));
            Patch(h,AccessTools.Method(typeof(Item),nameof(Item.Save)),null,nameof(Saved));
            Patch(h,AccessTools.Method(typeof(Item),nameof(Item.Load)),null,nameof(Loaded));
            Patch(h,AccessTools.Method(typeof(Inventory.ItemSlot),nameof(Inventory.ItemSlot.CanBePut)),nameof(BeforeStack));
            Patch(h,AccessTools.Method(typeof(Item),nameof(Item.Combine)),nameof(BeforeCombine));
            Patch(h,AccessTools.Method(typeof(Skill),nameof(Skill.IncreaseSkill)),nameof(SkillGain));
            Patch(h,AccessTools.Method(typeof(Job),nameof(Job.Save)),null,nameof(SaveSkillFractions));
            Patch(h,AccessTools.Constructor(typeof(Job),new[]{typeof(ContentXElement)}),null,nameof(LoadSkillFractions));
            Patch(h,AccessTools.Method(typeof(Fabricator),"GetFabricatedItemQuality"),null,nameof(CraftQuality));
            h.Patch(AccessTools.Method(typeof(Fabricator),"GetFabricatedItemQuality"),transpiler:new HarmonyMethod(typeof(QualityPlugin),nameof(AllowFunctionalCrafting)));
            FoodEffects.Install(h);
            Patch(h,AccessTools.Method(typeof(RangedWeapon),"GetSpread"),null,nameof(WeaponSpread));
            Patch(h,AccessTools.PropertyGetter(typeof(RepairTool),nameof(RepairTool.Range)),null,nameof(ToolRange));
            AmmoEffects.Install(h);
            MedicalEffects.Install(h);
            EquipmentEffects.Install(h);
            GridEffects.Install(h);
            TurretEffects.Install(h);
            UpgradeKits.Install(h);
            ProstheticEffects.Install(h);
            LootGeneration.Install(h);
            ClassThiefCompatibility.Install(h);
#if CLIENT
            QualityPresentation.Install(h);
            // F3 checks the local allow-list separately from the relay flag.
            // This hook never runs on the server or grants console permissions.
            Patch(h,AccessTools.Method(typeof(DebugConsole),"IsCommandPermitted",new[]{typeof(Identifier),typeof(Barotrauma.Networking.GameClient)}),
                null,nameof(LocalStatusAllowed));
#endif
        }
        internal static void Patch(Harmony h,MethodBase target,string prefix=null,string postfix=null)
        {
            if(target==null)throw new MissingMethodException("A required installed-game hook was not found.");
            h.Patch(target,prefix==null?null:new HarmonyMethod(typeof(QualityPlugin),prefix),postfix==null?null:new HarmonyMethod(typeof(QualityPlugin),postfix));
        }
        static void BeforeItemGrade(Item __instance,ref int value,out float __state)
        {
            __state=-1;
            if(!Enabled||!GradeStore.Rule(__instance).Eligible)return;
            if(!Authority&&SyncService.HasGrade(__instance)){value=Rules.Project(GradeStore.Effective(__instance));return;}
            __state=__instance.ConditionPercentage/100f;
            value=LootGeneration.GradeNewItem(__instance,value);
            GradeStore.Store(__instance,Rules.Effective(value,Config));
            value=Rules.Project(GradeStore.Effective(__instance));
        }
        static void AfterItemGrade(Item __instance,float __state)
        {
            if(__state<0)return;
            __instance.RecalculateConditionValues();
            __instance.Condition=__instance.MaxCondition*Math.Clamp(__state,0,1);
            ProstheticEffects.GradeChanged(__instance);
        }
        static void NativeModifier(Quality __instance,Quality.StatType statType,Dictionary<Quality.StatType,float> ___statValues,ref float __result)
        {
            if(!Enabled||!GradeStore.Rule(__instance.Item).Eligible)return;
            if(statType==Quality.StatType.Condition&&GradeStore.Rule(__instance.Item).SuppressCondition){__result=0;return;}
            if(___statValues.TryGetValue(statType,out float k))__result=Rules.Contribution(k,GradeStore.Effective(__instance.Item));
        }
        static void AdditionalModifier(Item __instance,Quality.StatType statType,ref float __result)
        {
            if(!Enabled)return;
            var rule=GradeStore.Rule(__instance);
            if(rule.Eligible&&statType==Quality.StatType.Condition&&rule.SuppressCondition){__result=0;return;}
            if(!rule.Eligible||rule.Native.ContainsKey(statType.ToString())||!rule.Additions.Contains(statType.ToString()))return;
            __result+=Rules.Contribution(Config.NewStatPerQuality,GradeStore.Effective(__instance));
        }
        static void Saved(Item __instance,XElement __result)=>GradeStore.Write(__instance,__result);
        static void Loaded(ContentXElement element,Item __result)
        {
            if(!Enabled||__result==null)
            {
                XElement savedXml=element;
                string saved=(string)savedXml?.Attribute("qualityunboundq");
                if(saved!=null)Diagnostics.Loaded(__result,"load hook skipped: disabled or null item",saved);
                return;
            }
            GradeStore.Read(__result,element);
            if(GradeStore.Rule(__result).Eligible)LootGeneration.Load(__result,element);
        }
        static bool BeforeStack(Inventory.ItemSlot __instance,Item item,ref bool __result)
        {
            if(Enabled&&item!=null&&__instance.Items.Count>0&&GradeStore.Rule(item).Eligible&&GradeStore.Stored(item)!=GradeStore.Stored(__instance.Items[0])){__result=false;return false;}
            return true;
        }
        static bool BeforeCombine(Item __instance,Item item,ref bool __result)
        {
            if(Enabled&&item!=null&&__instance.Prefab==item.Prefab&&GradeStore.Rule(item).Eligible&&GradeStore.Stored(item)!=GradeStore.Stored(__instance)){__result=false;return false;}
            return true;
        }
        // Use the same optional job attribute as Skills Unbound so a saved crew
        // can change progression owners without rounding away their last award.
        const string SkillRemainder = "suRemainder";
        sealed class SkillFraction
        {
            internal float Level;
            internal double Remainder;
        }
        static readonly ConditionalWeakTable<Skill,SkillFraction> skillFractions=new();

        static bool SkillGain(Skill __instance,float value,bool __runOriginal)
        {
            // HarmonyX can run this prefix after Skills Unbound has consumed the
            // increment. Leave the award and its fractional balance to that owner.
            if(!__runOriginal) return true;
            if(!Enabled||!Authority||!Config.EnableSkillUncap)return true;
            float level=__instance.Level;
            if(!float.IsFinite(value)||!float.IsFinite(level)||value==0)return false;
            if(value<0)
            {
                skillFractions.Remove(__instance);
                __instance.Level=Math.Max(0,level+value);
                return false;
            }
            if(level>=float.MaxValue)return false;

            var part=skillFractions.GetOrCreateValue(__instance);
            // Accumulate the difference in double precision. Subtract only what
            // actually moved on the float, including a negative carry on round-up.
            double delta=value+(part.Level==level ? part.Remainder : 0d);
            float next=Math.Max(0,Rules.Finite(level+delta));
            __instance.Level=next;
            part.Level=next;
            part.Remainder=next>=float.MaxValue ? 0 : delta-((double)next-level);
            return false;
        }

        static bool OwnsSkillSave(MethodBase method) =>
            Enabled && Authority && Config.EnableSkillUncap &&
            Harmony.GetPatchInfo(method)?.Postfixes.Any(p=>p.owner=="skillsunbound.progression.v1")!=true;

        static void SaveSkillFractions(Job __instance,XElement __result,MethodBase __originalMethod)
        {
            if(__result==null||!OwnsSkillSave(__originalMethod))return;
            foreach(var node in __result.Elements("skill"))
            {
                var skill=__instance.GetSkill(((string)node.Attribute("identifier")??"").ToIdentifier());
                if(skill!=null && skillFractions.TryGetValue(skill,out var part) &&
                   part.Level==skill.Level && part.Remainder!=0)
                    node.SetAttributeValue(SkillRemainder,part.Remainder);
            }
        }

        static void LoadSkillFractions(Job __instance,ContentXElement __0,MethodBase __originalMethod)
        {
            if(__0==null||!OwnsSkillSave(__originalMethod))return;
            foreach(var node in __0.Elements())
            {
                if(node.NameAsIdentifier()!="skill" ||
                   !double.TryParse(node.GetAttributeString(SkillRemainder,""),NumberStyles.Float,
                       CultureInfo.InvariantCulture,out var rest) || !double.IsFinite(rest) || rest==0) continue;
                var skill=__instance.GetSkill(node.GetAttributeIdentifier("identifier",""));
                if(skill==null || !float.IsFinite(skill.Level) || skill.Level<0 || skill.Level==float.MaxValue ||
                   Math.Abs(rest)>(MathF.BitIncrement(skill.Level)-skill.Level)*0.5d) continue;
                var part=skillFractions.GetOrCreateValue(skill);
                part.Level=skill.Level;
                part.Remainder=rest;
            }
        }
        static void CraftQuality(FabricationRecipe fabricatedItem,Character user,ref Fabricator.QualityResult __result)
        {
            if(!Enabled||!Config.EnableExtendedCrafting||user?.Info==null||fabricatedItem.Quality.HasValue||!GradeStore.Rule(fabricatedItem.TargetItem).Eligible)return;
            int bonus=fabricatedItem.RequiredSkills.Any()?Rules.SkillBonus(fabricatedItem.RequiredSkills.Min(s=>user.GetSkillLevel(s.Identifier))):0;
            __result=new Fabricator.QualityResult(Rules.Effective(Rules.AddGrade(__result.Quality,bonus),Config),__result.HasRandomQuality,__result.PlusOnePercentage,__result.PlusTwoPercentage);
        }
        static IEnumerable<CodeInstruction> AllowFunctionalCrafting(IEnumerable<CodeInstruction> instructions)
        {
            var code=instructions.ToList();int replaced=0;
            for(int i=1;i<code.Count;i++)
                if(code[i-1].opcode==OpCodes.Ldstr&&(string)code[i-1].operand=="Quality"&&code[i].operand is MethodInfo method&&method.Name=="GetChildElement")
                {
                    code[i].opcode=OpCodes.Call;code[i].operand=AccessTools.Method(typeof(QualityPlugin),nameof(CraftingQualityElement));replaced++;
                }
            if(replaced!=1)throw new InvalidOperationException("Unexpected fabrication quality gate; expected one native Quality lookup.");
            return code;
        }
        static ContentXElement CraftingQualityElement(ContentXElement element,string name)
        {
            var found=element.GetChildElement(name);
            if(found!=null||!Enabled||!Config.EnableExtendedCrafting||!ItemRule.FromXml(element,Config).Eligible)return found;
            // A query result only: no component is added to a prefab or item.
            return new ContentXElement(element.ContentPackage,new XElement("Quality"));
        }
        static void WeaponSpread(RangedWeapon __instance,ref float __result)
        {
            if(Enabled&&GradeStore.Rule(__instance.Item).Eligible)__result=Rules.ImproveCost(__result,Config.NewStatPerQuality,GradeStore.Effective(__instance.Item));
        }
        static void ToolRange(RepairTool __instance,ref float __result)
        {
            if(Enabled&&GradeStore.Rule(__instance.Item).Eligible)__result=Rules.Finite((double)__result*Rules.Factor(Config.NewStatPerQuality,GradeStore.Effective(__instance.Item)));
        }
        internal static string Describe(Item item)
        {
            var rule=GradeStore.Rule(item);
            if(!rule.Eligible)return "Quality Unbound: excluded — "+rule.Reason;
            int q=GradeStore.Stored(item),effective=GradeStore.Effective(item);
            string text="Quality Unbound: Q"+q+(q>3?" (Masterwork +"+(q-3)+")":"")+(q!=effective?"; effective Q"+effective:"");
            foreach(string stat in rule.Native.Keys.Concat(rule.Additions).Distinct(StringComparer.OrdinalIgnoreCase))
                if(Enum.TryParse(stat,true,out Quality.StatType parsed))text+="\n  "+stat+": "+(100*item.GetQualityModifier(parsed)).ToString("+0.##;-0.##;0",CultureInfo.InvariantCulture)+"%";
            if(rule.Medical)text+="\n  "+(rule.Poison?"Poison dose":"Medical potency")+": ×"+Rules.Factor(Config.MedicalPotencyPerQuality,effective).ToString("0.###",CultureInfo.InvariantCulture)+"; "+(rule.Poison?"application duration / natural persistence":"beneficial duration")+": ×"+Rules.Factor(Config.MedicalDurationPerQuality,effective).ToString("0.###",CultureInfo.InvariantCulture)+(rule.Poison?"; native affliction caps retained":"");
            if(rule.Ammunition&&!rule.Medical)text+="\n  Ammunition impact/beam damage: ×"+Rules.Factor(AmmoEffects.DamageCoefficient(rule),effective).ToString("0.###",CultureInfo.InvariantCulture)+"; secondary blasts use their native coefficient or this factor once.";
            text+=EquipmentEffects.Describe(item);
            return text;
        }
#if CLIENT
        static DebugConsole.Command localStatus;
        static void LocalStatusAllowed(Identifier __0,ref bool __result)
        {
            if(__result || !Active || localStatus==null || __0!="qu_status")return;
            // Only allow our own read-only handler. Fail closed on a name collision.
            bool ours=false;
            foreach(var candidate in DebugConsole.Commands)
            {
                if(!candidate.Names.Contains(__0))continue;
                if(!ReferenceEquals(candidate,localStatus))return;
                ours=true;
            }
            __result=ours;
        }
#endif
        void RegisterCommands()
        {
            var status=AddCommand("qu_status","qu_status: show local activation and multiplayer sync details",args=>
            {
                Diagnostics.Poll(true);
                DebugConsole.NewMessage("Quality Unbound "+SyncService.Build+"; active="+Enabled+"; "+Diagnostics.State(),Color.LightGreen);
                string statusLine=SyncService.Describe();
                DebugConsole.NewMessage("Sync ["+SyncService.BuildId+"]: "+statusLine,Color.LightGreen);
                Diagnostics.Event("sync-status",statusLine,true);
                DebugConsole.NewMessage("Rules: skill uncap="+Config.EnableSkillUncap+
                    "; test commands="+Config.EnableAdminCommands+"; Class Thief adapter="+(ClassThiefCompatibility.AdaptedLoads>0?"loaded":"not loaded")+
                    "; diagnostics="+(Diagnostics.Enabled?"on":Diagnostics.Status)+
                    ". Options: Settings > Mod Gameplay Settings. Diagnostics apply immediately; other changes need a restart.",Color.LightGreen);
            });
#if CLIENT
            status.RelayToServer=false;
            localStatus=status;
#endif
            if(Config.EnableAdminCommands)AddCommand("qu_give","qu_give <prefab> <Q> [character ID]: create a playtest item",args=>
            {
                if(!Enabled||!Authority)throw new InvalidOperationException("Only the local/server authority can create items.");
                if(args.Length<2||!int.TryParse(args[1],out int q)||q<0)throw new ArgumentException("Use qu_give <prefab> <Q> [character ID].");
                var target=args.Length>2&&ushort.TryParse(args[2],out ushort id)?Entity.FindEntityByID(id) as Character:Character.Controlled;
                if(target?.Inventory==null||Entity.Spawner==null)throw new InvalidOperationException("Start a round and select a character, or supply their entity ID.");
                var prefab=ItemPrefab.Find(string.Empty,args[0].ToIdentifier());
                if(prefab==null||!GradeStore.Rule(prefab).Eligible)throw new ArgumentException("Unknown or excluded item prefab.");
                Entity.Spawner.AddItemToSpawnQueue(prefab,target.Inventory,quality:Rules.Effective(q,Config));
            },()=>new[]{ItemPrefab.Prefabs.Where(p=>GradeStore.Rule(p).Eligible).Select(p=>p.Identifier.Value).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id=>id,StringComparer.OrdinalIgnoreCase).ToArray()});
            AddCommand("qu_preview","qu_preview <prefab identifier> <character ID>: inspect the native crafting result",args=>
            {
                if(args.Length!=2||!ushort.TryParse(args[1],out ushort id)||!(Entity.FindEntityByID(id) is Character character))throw new ArgumentException("Use qu_preview <prefab identifier> <character ID>.");
                var prefab=ItemPrefab.Find(string.Empty,args[0].ToIdentifier());
                var recipe=prefab?.FabricationRecipes.Values.FirstOrDefault();
                if(recipe==null)throw new ArgumentException("No fabrication recipe found.");
                var result=(Fabricator.QualityResult)AccessTools.Method(typeof(Fabricator),"GetFabricatedItemQuality").Invoke(null,new object[]{recipe,character});
                DebugConsole.NewMessage("Quality Unbound crafting: "+args[0]+" base Q"+result.Quality+"; +1 roll="+result.PlusOnePercentage+"; +2 roll="+result.PlusTwoPercentage,Color.LightGreen);
            });
            AddCommand("qu_inspect","qu_inspect <entity ID>: inspect quality and implemented contributions",args=>
            {
                if(args.Length!=1||!ushort.TryParse(args[0],out ushort id)||!(Entity.FindEntityByID(id) is Item item))throw new ArgumentException("Use qu_inspect <item entity ID>.");
                DebugConsole.NewMessage(Describe(item),Color.LightGreen);
                Diagnostics.Inspect(item,"qu_inspect");
            });
            if(Config.EnableAdminCommands)AddCommand("qu_setgrade","qu_setgrade <entity ID> <Q>: local/server-console test command",args=>
            {
                if(!Enabled||!Authority)throw new InvalidOperationException("Grade changes require the local authority; multiplayer is gated.");
                if(args.Length!=2||!ushort.TryParse(args[0],out ushort id)||!(Entity.FindEntityByID(id) is Item item)||!int.TryParse(args[1],out int q)||q<0)throw new ArgumentException("Use qu_setgrade <item entity ID> <nonnegative Q>.");
                if(!GradeStore.Rule(item).Eligible)throw new InvalidOperationException("Excluded item: "+GradeStore.Rule(item).Reason);
                item.Quality=q;
                DebugConsole.NewMessage(Describe(item),Color.LightGreen);
            });
        }
        DebugConsole.Command AddCommand(string name,string help,Action<string[]> action,Func<string[][]> getValidArgs=null)
        {
            var command=new DebugConsole.Command(name,help,args=>{try{action(args);}catch(Exception ex){Diagnostics.Error("command "+name,ex);DebugConsole.NewMessage("[Quality Unbound] "+ex.Message,Color.Orange);}},getValidArgs);
            commands.Add(command);DebugConsole.Commands.Add(command);return command;
        }
        public void Dispose()
        {
            Diagnostics.Event("lifecycle","disposing; "+Diagnostics.State(),true);
            Active=false;
            // Remove derived runtime values while our getters already expose
            // their native bases, before removing the refresh hooks.
            foreach(var item in Item.ItemList)
            {
                GridEffects.Restore(item);
#if CLIENT
                LampEffects.RefreshItem(item);
#endif
            }
            MoonSharp.Interpreter.UserData.UnregisterType(typeof(QualityTooltipApi));
            settingsMenu?.Dispose();settingsMenu=null;
            OutpostStock.Release(harmony);
            skillFractions.Clear();
            TurretAim.Release(harmony);
            harmony?.UnpatchSelf();harmony=null;
#if CLIENT
            if(commands.Contains(localStatus))localStatus=null;
#endif
            foreach(var command in commands)DebugConsole.Commands.Remove(command);
            commands.Clear();SyncService.Stop();GradeStore.Clear();AmmoEffects.Clear();MedicalEffects.Clear();EquipmentEffects.Clear();ProstheticEffects.Clear();LootGeneration.Clear();FreeholderCompatibility.Clear();ClassThiefCompatibility.Clear();FoodOutposts.Clear();
            UpgradeKits.Clear();Diagnostics.Stop();
        }
    }

    internal static class GradeStore
    {
        sealed class Grade { public int Q; }
        static ConditionalWeakTable<Item,Grade> grades=new ConditionalWeakTable<Item,Grade>();
        static ConditionalWeakTable<ItemPrefab,ItemRule> rules=new ConditionalWeakTable<ItemPrefab,ItemRule>();
        internal static ItemRule Rule(Item item)=>item?.Prefab==null?new ItemRule{Reason="Missing prefab"}:Rule(item.Prefab);
        internal static ItemRule Rule(ItemPrefab prefab)=>rules.GetValue(prefab,p=>ItemRule.FromXml(p.ConfigElement,QualityPlugin.Config));
        internal static int Stored(Item item)=>item!=null&&grades.TryGetValue(item,out var g)?g.Q:item?.Quality??0;
        internal static bool HasGrade(Item item)=>item!=null&&grades.TryGetValue(item,out _);
        internal static int Effective(Item item)=>Rules.Effective(Stored(item),QualityPlugin.Config);
        internal static void Store(Item item,int q)
        {
            if(!Rule(item).Eligible)return;
            var grade=grades.GetOrCreateValue(item);int next=Math.Max(0,q);
            if(grade.Q!=next){int before=grade.Q;grade.Q=next;Diagnostics.GradeChanged(item,before,next);SyncService.Changed(item);}
        }
        internal static void Write(Item item,XElement xml)
        {
            if(!QualityPlugin.Enabled||xml==null)
            {
                if(xml!=null&&Stored(item)>3)Diagnostics.Event("save-skipped","quality metadata not written; prefab="+item?.Prefab?.Identifier+"; storedQ="+Stored(item)+"; "+Diagnostics.State(),true);
                return;
            }
            xml.Attribute("qualityunboundq")?.Remove();xml.Attribute("qualityunboundversion")?.Remove();
            if(!Rule(item).Eligible)return;
            LootGeneration.Save(item,xml);
            EquipmentEffects.Save(item,xml);
            int q=Stored(item);
            if(q<=0)return;
            xml.SetAttributeValue("qualityunboundversion",1);xml.SetAttributeValue("qualityunboundq",q);
            Diagnostics.Saved(item,q);
        }
        internal static void Read(Item item,XElement xml)
        {
            string raw=(string)xml.Attribute("qualityunboundq");
            if(!Rule(item).Eligible){if(raw!=null)Diagnostics.Loaded(item,"excluded: "+Rule(item).Reason,raw);return;}
            if((string)xml.Attribute("qualityunboundversion")!="1"){if(raw!=null)Diagnostics.Loaded(item,"unsupported saved version",raw);else Diagnostics.NativeOnly(item);return;}
            if(!int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out int q)||q<0){Diagnostics.Loaded(item,"invalid saved grade",raw);return;}
            float fraction=item.ConditionPercentage/100f;
            float batteryFraction=EquipmentEffects.BatteryFraction(item);
            Store(item,q);
            var quality=item.GetComponent<Quality>();
            if(quality!=null)quality.QualityLevel=Rules.Project(Effective(item));
            item.RecalculateConditionValues();item.Condition=item.MaxCondition*Math.Clamp(fraction,0,1);
            EquipmentEffects.Restore(item,xml,batteryFraction);
            LootGeneration.Load(item,xml);
            ProstheticEffects.GradeChanged(item);
            Diagnostics.Loaded(item,"restored",raw);
        }
        internal static void Clear(){Diagnostics.Clearing("grades and prefab rules");grades=new ConditionalWeakTable<Item,Grade>();rules=new ConditionalWeakTable<ItemPrefab,ItemRule>();}
        internal static void ClearRules(){Diagnostics.Clearing("prefab rules");rules=new ConditionalWeakTable<ItemPrefab,ItemRule>();}
    }
}
