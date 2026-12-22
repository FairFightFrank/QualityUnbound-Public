using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace QualityUnbound
{
    // A read-only view of an individual item's effects. Does not apply status
    // effects, instantiate game entities, register doses, or change prefabs.
    internal static class EffectiveStats
    {
        internal sealed class Row
        {
            internal string Key,Label,Group="",Unit="",Note="",Hint="";
            internal double Value,Duration;
            internal double? BaseValue,BaseDuration;
            internal string DeltaUnit;
            internal bool Good=true,Advanced,Rate;
        }
        internal sealed class Preview
        {
            internal readonly List<Row> Rows=new List<Row>();
            internal bool Medicine,Combat;
            internal string Summary="";
        }
        static readonly FieldInfo SetValue=AccessTools.Field(typeof(StatusEffect),"setValue");
        static readonly FieldInfo DisableDelta=AccessTools.Field(typeof(StatusEffect),"disableDeltaTime");
        static readonly FieldInfo Explosions=AccessTools.Field(typeof(StatusEffect),"explosions");
        sealed class AmmoDefinition { internal Attack Impact; internal readonly List<Attack> Blasts=new List<Attack>(); }
        static readonly ConditionalWeakTable<ItemPrefab,AmmoDefinition> ammoDefinitions=new ConditionalWeakTable<ItemPrefab,AmmoDefinition>();
        internal static string AfflictionName(Identifier id)
        {
            if(AfflictionPrefab.Prefabs.TryGet(id,out var prefab)&&!string.IsNullOrEmpty(prefab.Name?.Value))return prefab.Name.Value;
            return TextManager.Get("afflictionname."+id).Fallback(id.Value).Value;
        }
        internal static IEnumerable<StatusEffect> Effects(Item item)
        {
            var seen=new HashSet<StatusEffect>();
            foreach(var component in item.Components)
                foreach(var effect in component.GetAllStatusEffects())
                    if(effect!=null&&!effect.Disabled&&seen.Add(effect))yield return effect;
        }
        internal static List<Row> Medicine(Item item,IEnumerable<StatusEffect> effects)
        {
            var rows=new List<Row>();var rule=GradeStore.Rule(item);
            if(!rule.Medical)return rows;
            int q=GradeStore.Effective(item);
            float p=MedicalEffects.Potency(rule,q),d=MedicalEffects.Persistence(rule,q),delivery=rule.Food?1:d;
            int index=0;
            foreach(var e in effects)
            {
                if(e.Afflictions.Count==0&&e.ReduceAffliction.Count==0)continue;
                // Runtime adapters deliberately skip custom StatusEffect subclasses.
                bool supported=e.GetType()==typeof(StatusEffect)||e.GetType().FullName=="Barotrauma.DelayedEffect";
                string action=e.Type.ToString();
                string group=action+(e.HasConditions?" (conditional)":"");
                bool advanced=e.Type==ActionType.OnFailure||e.Type==ActionType.OnImpact;
                bool perSecond=e.Duration>0&&!(bool)SetValue.GetValue(e)&&!(bool)DisableDelta.GetValue(e);
                string note="",hint="";
                if(e.Duration>0&&!perSecond)note=hint="per update";
                if(e.GetType().FullName=="Barotrauma.DelayedEffect")
                {
                    var delay=AccessTools.Field(e.GetType(),"delay");
                    if(delay?.GetValue(e) is float seconds&&seconds>0){string timing="delay "+Number(seconds)+" s";note=Join(note,timing);hint=Join(hint,timing);}
                }
                if(!e.Stackable)note=Join(note,e.ResetDurationWhenReapplied?"refreshes; does not stack":"does not stack");
                foreach(var reduction in e.ReduceAffliction)
                {
                    bool scale=supported&&!rule.Poison&&reduction.ReduceAmount>0;
                    rows.Add(new Row{Key="medical."+index+".reduce."+reduction.AfflictionIdentifier,Label=AfflictionName(reduction.AfflictionIdentifier)+" recovery",Group=group,
                        Value=MedicalEffects.PayloadAmount(reduction.ReduceAmount,scale?p:1),BaseValue=reduction.ReduceAmount,Duration=MedicalEffects.PayloadDuration(e,scale,delivery),BaseDuration=e.Duration,Rate=perSecond,Good=reduction.ReduceAmount>0,Advanced=advanced,Note=note,Hint=hint});
                }
                foreach(var a in e.Afflictions)
                {
                    bool scale=supported&&MedicalEffects.ScaledPayload(e,a,rule.Poison);
                    string extra=note,shortNote=hint;
                    if(a.Probability<1)extra=Join(extra,Number(a.Probability*100)+"% chance");
                    if(a.Probability<1)shortNote=Join(shortNote,Number(a.Probability*100)+"% chance");
                    if(rule.Poison&&scale)extra=Join(extra,"severity cap "+Number(a.Prefab.MaxStrength)+"; natural recovery ÷"+Number(d));
                    if(rule.Poison&&scale)shortNote=Join(shortNote,"cap "+Number(a.Prefab.MaxStrength));
                    if(a.Prefab.IsBuff&&a.Prefab.Duration>0)
                    {
                        string timer="buff lasts "+Number(a.Prefab.Duration)+(scale&&d!=1?" -> "+Number(a.Prefab.Duration*d):"")+" s";
                        extra=Join(extra,timer);shortNote=Join(shortNote,timer);
                    }
                    if(a.Prefab.IsBuff&&scale)extra=Join(extra,"buff potency ×"+Number(p)+"; duration ×"+Number(d));
                    rows.Add(new Row{Key="medical."+index+".affliction."+a.Identifier,Label=AfflictionName(a.Identifier)+" dose",Group=group,
                        Value=MedicalEffects.PayloadAmount(a.NonClampedStrength,scale?p:1),BaseValue=a.NonClampedStrength,Duration=MedicalEffects.PayloadDuration(e,scale,delivery),BaseDuration=e.Duration,Rate=perSecond,Good=a.Prefab.IsBuff||a.Strength<0,Advanced=advanced,Note=extra,Hint=shortNote});
                    if(rule.Food&&a.Prefab.IsBuff)FoodEffects.Preview(rows,a,e,scale?p:1,scale?d:1,group,advanced,perSecond);
                    if(a.Prefab.IsBuff&&e.Duration<=0)BuffRows(rows,a,scale?p:1,scale?d:1,group,advanced);
                }
                index++;
            }
            return rows;
        }
        internal static void BuffRows(List<Row> rows,Affliction a,float potency,float duration,string group,bool advanced)
        {
            // Read the unmodified payload's native getters. Do not instantiate,
            // mark or apply a dose just to render a tooltip.
            var effect=a.GetActiveEffect();if(effect==null)return;
            string name=AfflictionName(a.Identifier),key="buff."+a.Identifier+".";
            void Add(string id,string label,double native,double value,string unit="",string note="at initial dose; changes as the buff fades")
            {rows.Add(new Row{Key=key+id,Label=name+": "+label,Group=group,BaseValue=native,Value=value,Unit=unit,Note=note,Advanced=advanced});}
            float speed=a.GetSpeedMultiplier(),skill=a.GetSkillMultiplier();
            if(speed!=1)Add("speed","movement multiplier",speed,speed>1?1d+(speed-1d)*potency:speed,"×");
            if(skill!=1)Add("skill","skill multiplier",skill,skill>1?1d+(skill-1d)*potency:skill,"×");
            foreach(var stat in effect.AfflictionStatValues.Keys)
            {
                double value=a.GetStatValue(stat);if(value==0)continue;
                bool percent=stat==StatTypes.SwimmingSpeed||stat==StatTypes.WalkingSpeed||stat==StatTypes.MeleeAttackSpeed;
                string label=System.Text.RegularExpressions.Regex.Replace(stat.ToString(),"([a-z])([A-Z])","$1 $2");
                if(percent)value*=100;
                Add(stat.ToString(),label+" bonus",value,value*potency,percent?"%":"");
            }
            // Only a single constant-decay band has a predictable fade time
            // without simulating a patient, resistances or other treatments.
            if(a.Prefab.Duration<=0&&effect.StrengthChange<0&&a.Prefab.Effects.Count()==1)
                Add("fade","natural fade time",a.Strength/-effect.StrengthChange,a.Strength/-effect.StrengthChange*duration,"s","without other buffs / treatments");
        }
        internal static Preview Read(Item item,bool includeParts=true)
        {
            var result=new Preview();if(!QualityPlugin.Enabled||item==null||!GradeStore.Rule(item).Eligible)return result;
            var rule=GradeStore.Rule(item);int q=GradeStore.Effective(item);
            if(rule.UpgradeKit)
            {
                result.Summary=q>0?TextManager.Get("qualityunbound.upgrade.preview").Fallback("Installs Q[quality] on lower-quality machinery.").Value.Replace("[quality]",q.ToString()):
                    TextManager.Get("qualityunbound.upgrade.zero").Fallback("Q0 cannot improve machinery. Craft at higher skill or with quality talents.").Value;
                return result;
            }
            var effects=Effects(item).ToArray();
            result.Rows.AddRange(Medicine(item,effects));result.Medicine=result.Rows.Count>0;
            void Add(string key,string label,double value,string unit="",string note="",bool advanced=false,double? baseValue=null)
            {if(double.IsFinite(value))result.Rows.Add(new Row{Key=key,Label=label,Value=value,Unit=unit,Note=note,Advanced=advanced,BaseValue=baseValue});}
            float Modifier(Quality.StatType type)=>item.GetQualityModifier(type);
            float gear=Rules.Factor(QualityPlugin.Config.EquipmentPerQuality,q);
            if(ProstheticEffects.Parent(item)!=null&&rule.Additions.Contains("RepairSpeed"))Add("tool.machinerepair","Machine repair speed",1d+Modifier(Quality.StatType.RepairSpeed),"×","before skill, talents and machine modifiers",baseValue:1);
            foreach(var effect in effects)
                foreach(var property in effect.PropertyEffects)
                    if((property.value is float||property.value is int)&&new[]{"pressureprotection","speedmultiplier","decreasedoxygenconsumption"}.Contains(property.propertyName.Value.ToLowerInvariant()))
                    {
                        string name=property.propertyName.Value.ToLowerInvariant();
                        string label=name=="pressureprotection"?"Pressure protection":name=="speedmultiplier"?"Movement multiplier":"Oxygen consumption reduction";
                        bool supported=effect.GetType()==typeof(StatusEffect)||effect.GetType().FullName=="Barotrauma.DelayedEffect";
                        Add("property."+name,label,EquipmentEffects.PropertyValue(name,Convert.ToSingle(property.value),supported?gear:1),name=="pressureprotection"?"m":"",effect.Type+(effect.HasConditions?"; conditional":""),baseValue:Convert.ToDouble(property.value));
                    }
            if(rule.Native.ContainsKey("Condition")||rule.Additions.Contains("Condition"))Add("condition","Maximum condition / capacity",item.MaxCondition,baseValue:item.MaxCondition/(1d+Modifier(Quality.StatType.Condition)));
            foreach(var c in item.Components)
            {
                if(c is RangedWeapon gun&&!rule.Medical)
                {
                    result.Combat=true;
                    double weaponFactor=1d+Modifier(Quality.StatType.FirepowerMultiplier);
                    Add("weapon.damage","Weapon damage multiplier",gun.WeaponDamageModifier*weaponFactor,"×","multiplies ammunition damage",baseValue:gun.WeaponDamageModifier);
                    Add("weapon.reload","Shot interval",gun.Reload/(1d+Modifier(Quality.StatType.FiringRateMultiplier)),"s","at required skill; before talents / dual wielding",baseValue:gun.Reload);
                    Add("weapon.spread","Spread",Rules.ImproveCost(gun.Spread,QualityPlugin.Config.NewStatPerQuality,q),"°","at required skill",baseValue:gun.Spread);
                    Add("weapon.unskilledspread","Unskilled spread",Rules.ImproveCost(gun.UnskilledSpread,QualityPlugin.Config.NewStatPerQuality,q),"°","before character modifiers",true);
                    if(gun.Penetration!=0)Add("weapon.penetration","Weapon penetration",100d*gun.Penetration,"%","added to ammunition",true);
                    var bullet=item.ContainedItems.SelectMany(i=>new[]{i}.Concat(i.ContainedItems)).FirstOrDefault(i=>i.GetComponent<Projectile>()!=null);
                    if(bullet!=null)
                    {
                        var ammo=AmmoEffects.PreviewShot(bullet,bullet.Container);
                        double baseFactor=gun.WeaponDamageModifier*ammo.Factor;
                        AttackRows(result,bullet.GetComponent<Projectile>().Attack,baseFactor*weaponFactor,"Loaded "+bullet.Name+" (Q"+ammo.Q+")",false,baseFactor,true);
                    }
                }
                if(c is Turret turret)
                {
                    result.Combat=true;
                    double damageFactor=TurretEffects.Factor(turret,Quality.StatType.FirepowerMultiplier),speedFactor=TurretEffects.Factor(turret,Quality.StatType.FiringRateMultiplier);
                    if(!turret.LaunchWithoutProjectile)Add("turret.damage","Projectile damage multiplier",turret.DamageMultiplier,"×","before tinkering and ammunition damage",baseValue:turret.DamageMultiplier/damageFactor);
                    Add("turret.reload","Shot interval",turret.Reload,"s","before ammunition, talents and tinkering",baseValue:turret.Reload*speedFactor);
                    if(turret.DelayBetweenBursts>0)Add("turret.burst","Extra delay between bursts",turret.DelayBetweenBursts,"s",baseValue:turret.DelayBetweenBursts*speedFactor);
                    if(turret.MaxChargeTime>0)Add("turret.charge","Charge-up time",turret.MaxChargeTime,"s","before ammunition modifiers",baseValue:turret.MaxChargeTime*speedFactor);
                    Add("turret.power","Firing power requirement",turret.GetPowerRequiredToShoot(),"kW","instantaneous capacitor draw; current ammunition and operator",baseValue:turret.GetPowerRequiredToShoot()*gear);
                    var feed=TurretEffects.ActiveAmmo(turret);
                    var bullet=feed?.GetComponent<Projectile>()??feed?.ContainedItems.Select(i=>i.GetComponent<Projectile>()).FirstOrDefault(p=>p!=null);
                    if(bullet?.Attack!=null)
                    {
                        var ammo=AmmoEffects.PreviewShot(bullet.Item,bullet.Item.Container);
                        AttackRows(result,bullet.Attack,turret.DamageMultiplier*ammo.Factor,"Loaded turret ammunition",false,turret.DamageMultiplier/damageFactor*ammo.Factor,true);
                    }
                }
                if(c is MeleeWeapon melee&&!rule.Medical)
                {
                    result.Combat=true;
                    Add("melee.reload","Swing interval",melee.Reload/(1d+Modifier(Quality.StatType.StrikingSpeedMultiplier)),"s","before character attack speed",baseValue:melee.Reload);
                    AttackRows(result,melee.Attack,1d+Modifier(Quality.StatType.StrikingPowerMultiplier),"Per hit",false,perHit:true,includesLauncher:true);
                }
                if(c is Projectile projectile&&!rule.Medical)
                {
                    result.Combat=true;
                    var shot=AmmoEffects.PreviewShot(item,item.Container);
                    AttackRows(result,projectile.Attack,shot.Factor,"Projectile",false);
                }
                if(c is RepairTool tool)
                {
                    result.Combat=true;
                    Add("tool.range","Tool reach",tool.Range,"px",baseValue:tool.Range/Rules.Factor(QualityPlugin.Config.NewStatPerQuality,q));
                    var kind=tool.StructureFixAmount>=0?Quality.StatType.RepairToolStructureRepairMultiplier:Quality.StatType.RepairToolStructureDamageMultiplier;
                    Add("tool.work",tool.StructureFixAmount>=0?"Hull repair":"Hull damage",Math.Abs(tool.StructureFixAmount)*(1d+Modifier(kind)),"/s","before skill, talents and target modifiers",baseValue:Math.Abs(tool.StructureFixAmount));
                    if(tool.DeattachSpeed>0)Add("tool.detach","Mineral detachment speed",tool.DeattachSpeed*(1d+Modifier(Quality.StatType.RepairToolDeattachTimeMultiplier)),"×",baseValue:tool.DeattachSpeed);
                    if(ProstheticEffects.Applies(item))
                    {
                        float toolFactor=ProstheticEffects.ToolDamageFactor(item);
                        if(tool.LevelWallFixAmount<0)Add("tool.terrain","Terrain damage",-tool.LevelWallFixAmount,"/s",baseValue:-tool.LevelWallFixAmount/toolFactor);
                        if(tool.TargetForce!=0)Add("tool.push","Target push",Math.Abs(tool.TargetForce),"force",baseValue:Math.Abs(tool.TargetForce)/toolFactor);
                        int hit=0;
                        foreach(var effect in tool.GetAllStatusEffects().Where(e=>e.HasTargetType(StatusEffect.TargetType.Limb)||e.HasTargetType(StatusEffect.TargetType.UseTarget)))
                        {
                            foreach(var a in effect.Afflictions)
                            {
                                double baseAmount=a.NonClampedStrength*(a.Prefab.AffectedByAttackMultipliers?effect.AttackMultiplier:1);
                                double factor=a.Prefab.AffectedByAttackMultipliers?ProstheticEffects.ToolDamageFactor(item):1;
                                result.Rows.Add(new Row{Key="tool.hit."+hit+"."+a.Identifier,Label=AfflictionName(a.Identifier),Group="Tool hit"+(effect.HasConditions?" (conditional)":""),BaseValue=baseAmount,Value=baseAmount*factor,Rate=!(bool)DisableDelta.GetValue(effect),Duration=effect.Duration,BaseDuration=effect.Duration,Good=true,Note="before target resistance"});
                            }
                            hit++;
                        }
                    }
                }
                if(c is PowerContainer battery){Add("battery.capacity","Battery capacity",battery.GetCapacity(),"kW·min",baseValue:battery.GetCapacity()/Rules.Factor(QualityPlugin.Config.NewStatPerQuality,q));Add("battery.output","Maximum power output",battery.MaxOutPut,"kW",baseValue:battery.MaxOutPut/gear);}
                if(c is PowerTransfer transfer&&transfer.CanBeOverloaded&&item.Repairables.Any())Add("grid.overload","Overload threshold",GridEffects.Threshold(transfer,transfer.OverloadVoltage),"× load","supply / demand ratio",baseValue:GridEffects.Threshold(transfer,transfer.OverloadVoltage/gear));
                if(c is RelayComponent relay&&relay.MaxPower>0)Add("relay.capacity","Maximum power transfer",relay.MaxPower,"kW",baseValue:relay.MaxPower/gear);
                if(c is Engine engine)Add("engine.force","Maximum engine force",engine.MaxForce,baseValue:engine.MaxForce/gear);
                if(c is Pump pump)Add("pump.flow","Maximum pump flow",pump.MaxFlow,baseValue:pump.MaxFlow/gear);
                if(c is Fabricator fabricator)Add("fabricator.speed","Fabrication speed",fabricator.FabricationSpeed,"×",baseValue:fabricator.FabricationSpeed/gear);
                if(c is Deconstructor deconstructor)Add("deconstructor.speed","Deconstruction speed",deconstructor.DeconstructionSpeed,"×",baseValue:deconstructor.DeconstructionSpeed/gear);
                if(c is Sonar sonar)Add("sonar.range","Sonar range",sonar.Range,"px",baseValue:sonar.Range/gear);
                if(c is LightComponent light&&light.Range>0)Add("light.range","Light range",light.Range,"px",baseValue:EquipmentEffects.BaseLightRange(light));
                if(c is OxygenGenerator oxygen)Add("oxygen.output","Oxygen output",oxygen.GeneratedAmount,baseValue:oxygen.GeneratedAmount/gear);
                if(c is Propulsion propulsion&&ProstheticEffects.Applies(item))
                {
                    float f=ProstheticEffects.Factor(item);string environment=propulsion.UsableIn.ToString().ToLowerInvariant();
                    Add("thrust."+environment,"Thrust ("+environment+")",Math.Abs(propulsion.Force),"force",baseValue:Math.Abs(propulsion.Force)/f);
                    Add("lift."+environment,"Vertical thrust ("+environment+")",propulsion.FixedForce.Y,"force",baseValue:propulsion.FixedForce.Y/f);
                    Add("velocity."+environment,"Propulsion speed limit ("+environment+")",propulsion.MaxVelocity,"m/s",baseValue:propulsion.MaxVelocity/f);
                }
#if CLIENT
                if(c is StatusHUD hud&&ProstheticEffects.Applies(item))Add("sensor.range","Sensor range",hud.Range/100d,"m",baseValue:hud.Range/(100d*ProstheticEffects.Factor(item)));
#endif
                if(c is Wearable wearable)
                {
                    foreach(var stat in wearable.WearableStatValues)
                        if(stat.Value>0&&!FreeholderCorporateCompatibility.OwnsTooltip(item)&&!(stat.Key==StatTypes.StoreBuyMultiplier&&FreeholderCompatibility.OwnsOutfit(item)))
                        {
                            bool percent=stat.Key==StatTypes.SwimmingSpeed||stat.Key==StatTypes.WalkingSpeed||stat.Key==StatTypes.MovementSpeed||stat.Key==StatTypes.MeleeAttackSpeed||stat.Key==StatTypes.RangedAttackSpeed||stat.Key==StatTypes.RepairSpeed||stat.Key==StatTypes.PropulsionSpeed;
                            string label=stat.Key==StatTypes.SwimmingSpeed?"Swimming speed":stat.Key==StatTypes.WalkingSpeed?"Walking speed":System.Text.RegularExpressions.Regex.Replace(stat.Key.ToString(),"([a-z])([A-Z])","$1 $2");
                            Add("wearable."+stat.Key,label,stat.Value*gear*(percent?100d:1d),percent?"%":"","while worn",baseValue:stat.Value*(percent?100d:1d));
                        }
                    foreach(var armor in wearable.DamageModifiers)
                    {
                        float raw=(float)AccessTools.Field(typeof(DamageModifier),"<DamageMultiplier>k__BackingField").GetValue(armor);
                        double protection=100d*(1d-armor.DamageMultiplier);
                        string names=string.Join(", ",(armor.AfflictionIdentifiers+","+armor.AfflictionTypes).Split(',').Where(s=>!string.IsNullOrWhiteSpace(s)).Select(s=>AfflictionName(s.Trim().ToIdentifier())));
                        if(protection!=0)result.Rows.Add(new Row{Key="armor."+names,Label=names+" protection",Value=protection,BaseValue=FreeholderCompatibility.OwnsOutfit(item)?null:(double?)(100d*(1d-raw)),Unit="%",DeltaUnit="pp",Note="on covered body parts"});
                    }
                }
                if(c is Repairable repairable)Add("deterioration","Deterioration rate",repairable.DeteriorationSpeed,"/s","when active",true,baseValue:repairable.DeteriorationSpeed>0?repairable.DeteriorationSpeed*gear:repairable.DeteriorationSpeed);
                if(c is ReactorBase reactor){Add("reactor.output","Rated reactor output",reactor.MaxPowerOutput*gear,"kW","before operating state",baseValue:reactor.MaxPowerOutput);Add("reactor.fuel","Rated fuel consumption",reactor.FuelConsumptionRate/gear,"","before operating state",true,baseValue:reactor.FuelConsumptionRate);}
                if(c is Powered powered&&!(c is PowerContainer)&&!(c is PowerTransfer)&&!(c is Turret)&&powered.PowerConsumption>0)Add("power.rated","Rated power consumption",powered.PowerConsumption/gear,"kW","before load and operating state",true,baseValue:powered.PowerConsumption);
            }
            if(FreeholderCompatibility.OwnsUplink(item))Add("uplink.range","Radio / control range",350d*FreeholderCompatibility.UplinkFactor(item),"m","requires a powered eligible helm",baseValue:350d);
            if(!rule.Medical)
            {
                if(rule.Ammunition&&item.GetComponent<Projectile>()==null)FeedRows(result,item,q);
                int index=0;
                foreach(var e in effects)
                    if(Explosions.GetValue(e) is IEnumerable<Explosion> blasts)
                        foreach(var explosion in blasts)
                        {
                            result.Combat=true;
                            var shot=rule.Ammunition?AmmoEffects.PreviewShot(item,item.Container):null;
                            double factor=shot==null?1d+Modifier(Quality.StatType.ExplosionDamage):(1d+shot.ExplosionDamage)*shot.BlastFactor;
                            string group="Explosion ("+e.Type+(e.HasConditions?", conditional":"")+")";
                            AttackRows(result,explosion.Attack,factor,group,true);
                            Add("blast."+(index++)+".radius","Explosion radius",explosion.Attack.Range*(1d+(shot?.ExplosionRadius??Modifier(Quality.StatType.ExplosionRadius))),"px","before launcher / character bonuses and distance falloff",baseValue:explosion.Attack.Range);
                        }
            }
            if(includeParts)
            {
                var parts=ProstheticEffects.Parts(item);int mode=ProstheticEffects.Mode(item);
                if(parts.Count>0)result.Summary="Built-in tools use this limb's quality; Shift shows all modes.";
                for(int i=0;i<parts.Count;i++)
                {
                    if(parts[i]==item||ProstheticEffects.Parent(parts[i])!=item)continue;
                    var part=Read(parts[i],false);result.Combat|=part.Combat;
                    foreach(var row in part.Rows)
                    {
                        row.Key="builtin."+i+"."+row.Key;
                        row.Group="Built-in: "+parts[i].Name+(string.IsNullOrEmpty(row.Group)?"":" / "+row.Group);
                        row.Advanced|=mode!=i+1;result.Rows.Add(row);
                    }
                }
            }
            return result;
        }
        static void FeedRows(Preview preview,Item feed,int q)
        {
            var loaded=feed.ContainedItems.FirstOrDefault(i=>i.GetComponent<Projectile>()!=null);
            if(loaded!=null)
            {
                preview.Combat=true;
                var shot=AmmoEffects.PreviewShot(loaded,feed);
                AttackRows(preview,loaded.GetComponent<Projectile>().Attack,shot.Factor,"Loaded "+loaded.Name,false);
                foreach(var e in Effects(loaded))if(Explosions.GetValue(e) is IEnumerable<Explosion> blasts)
                    foreach(var blast in blasts)AttackRows(preview,blast.Attack,(1d+shot.ExplosionDamage)*shot.BlastFactor,"Loaded ammunition explosion",true);
                return;
            }
            // Empty feeds often spawn their bolt only when fired. Resolve the
            // active prefab definition without spawning an item into the world.
            var ids=feed.Components.OfType<ItemContainer>().SelectMany(c=>c.ContainableItemIdentifiers).Distinct();
            foreach(var id in ids)
            {
                if(!ItemPrefab.Prefabs.TryGet(id,out var prefab))continue;
                var projectile=prefab.ConfigElement.Elements().FirstOrDefault(e=>e.Name.ToString().Equals("Projectile",StringComparison.OrdinalIgnoreCase));
                if(projectile==null)continue;
                var definition=ammoDefinitions.GetValue(prefab,p=>
                {
                    var d=new AmmoDefinition();var impact=projectile.GetChildElement("Attack");
                    if(impact!=null)d.Impact=new Attack(impact,"Quality tooltip ammunition");
                    foreach(var xml in projectile.Element.Descendants().Where(e=>e.Name.LocalName.Equals("Explosion",StringComparison.OrdinalIgnoreCase)))
                        d.Blasts.Add(new Attack(new ContentXElement(p.ContentPackage,xml),"Quality tooltip blast"));
                    return d;
                });
                var feedRule=GradeStore.Rule(feed);var childRule=GradeStore.Rule(prefab);
                double factor=Rules.Factor(AmmoEffects.DamageCoefficient(feedRule),q);
                preview.Combat=true;
                AttackRows(preview,definition.Impact,factor,prefab.Name.Value+" per projectile",false);
                if(childRule.Native.TryGetValue("ExplosionDamage",out float k)||feedRule.Native.TryGetValue("ExplosionDamage",out k))factor=Rules.Factor(k,q);
                foreach(var blast in definition.Blasts)AttackRows(preview,blast,factor,prefab.Name.Value+" explosion",true);
            }
        }
        static void AttackRows(Preview preview,Attack attack,double factor,string group,bool explosion,double baseFactor=1,bool includesLauncher=false,bool perHit=false)
        {
            if(attack==null)return;
            // Use unmodified definition values: a projectile may already have a
            // launch snapshot, and explosions reuse their Attack between blasts.
            double Raw(string field)=>Convert.ToDouble(AccessTools.Field(typeof(Attack),field).GetValue(attack),CultureInfo.InvariantCulture);
            void Add(string key,string label,double value,string note="")
            {if(value!=0&&double.IsFinite(value))preview.Rows.Add(new Row{Key=group+"."+key,Group=group,Label=label,Value=value,BaseValue=factor!=0?value/factor*baseFactor:value,Rate=!perHit&&attack.Duration>0,Note=note});}
            string qualifier=explosion?" / distance falloff":includesLauncher?"":" / launcher";
            Add("item","Item damage",Raw("_itemDamage")*factor,"before target resistance"+qualifier);
            Add("structure","Structure damage",Raw("_structureDamage")*factor,"before target modifiers"+qualifier);
            foreach(var a in attack.Afflictions.Keys)
                Add(a.Identifier.Value,AfflictionName(a.Identifier),a.NonClampedStrength*factor,"before target resistance"+qualifier);
            if(attack.Penetration!=0)preview.Rows.Add(new Row{Key=group+".penetration",Group=group,Label="Penetration",Value=attack.Penetration*100d,Unit="%",Advanced=true});
        }
        internal static string Number(double value)
        {
            if(value==0)return "0";
            return Math.Abs(value)>=1e7||Math.Abs(value)<.001?value.ToString("0.###E+0",CultureInfo.InvariantCulture):value.ToString("#,0.###",CultureInfo.InvariantCulture);
        }
        static string Join(string a,string b)=>string.IsNullOrEmpty(a)?b:a+"; "+b;
    }
}
