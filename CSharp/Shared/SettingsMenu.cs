using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Barotrauma;
using Barotrauma.LuaCs;
using Barotrauma.LuaCs.Data;

namespace QualityUnbound
{
    // Keep gameplay rules stable. Local diagnostics alone can change immediately.
    // JSON remains authoritative, including existing installations and headless use.
    internal sealed class SettingsMenu : IDisposable
    {
        readonly List<Action> unsubscribe = new List<Action>();
        Settings pending;
        string path;
        Action<string> notify;
        bool suppress;

        internal static SettingsMenu Open(Func<string,ISettingBase> lookup, Settings current, string path, Action<string> notify)
        {
            var menu = new SettingsMenu { pending=Clone(current), path=path, notify=notify };
            try
            {
                menu.Bind(lookup,"Mode",s=>s.Mode,(s,v)=>s.Mode=v);
                menu.Bind(lookup,"MachineryDisplay",s=>s.MachineryDisplay,(s,v)=>s.MachineryDisplay=v);
                menu.Bind(lookup,"MaximumQuality",s=>s.MaximumQuality,(s,v)=>s.MaximumQuality=v);
                menu.Bind(lookup,"OutpostStockLimit",s=>s.OutpostStockLimit,(s,v)=>s.OutpostStockLimit=v);
                menu.Bind(lookup,"EnableExplosionRadiusScaling",s=>s.EnableExplosionRadiusScaling,(s,v)=>s.EnableExplosionRadiusScaling=v);
                menu.Bind(lookup,"EnableExtendedCrafting",s=>s.EnableExtendedCrafting,(s,v)=>s.EnableExtendedCrafting=v);
                menu.Bind(lookup,"EnableRareLoot",s=>s.EnableRareLoot,(s,v)=>s.EnableRareLoot=v);
                menu.Bind(lookup,"ExperimentalDisableEffectCaps",s=>s.ExperimentalDisableEffectCaps,(s,v)=>s.ExperimentalDisableEffectCaps=v);
                menu.Bind(lookup,"EnableAdminCommands",s=>s.EnableAdminCommands,(s,v)=>s.EnableAdminCommands=v);
                menu.Bind(lookup,"DiagnosticLogging",s=>s.DiagnosticLogging,(s,v)=>s.DiagnosticLogging=v);
                menu.BindRate(lookup,"NewStatPerQuality",s=>s.NewStatPerQuality,(s,v)=>s.NewStatPerQuality=v);
                menu.BindRate(lookup,"MedicalPotencyPerQuality",s=>s.MedicalPotencyPerQuality,(s,v)=>s.MedicalPotencyPerQuality=v);
                menu.BindRate(lookup,"MedicalDurationPerQuality",s=>s.MedicalDurationPerQuality,(s,v)=>s.MedicalDurationPerQuality=v);
                menu.BindRate(lookup,"FoodPotencyPerQuality",s=>s.FoodPotencyPerQuality,(s,v)=>s.FoodPotencyPerQuality=v);
                menu.BindRate(lookup,"FoodDurationPerQuality",s=>s.FoodDurationPerQuality,(s,v)=>s.FoodDurationPerQuality=v);
                menu.BindRate(lookup,"EquipmentPerQuality",s=>s.EquipmentPerQuality,(s,v)=>s.EquipmentPerQuality=v);
                return menu;
            }
            catch { menu.Dispose(); throw; }
        }

        static Settings Clone(Settings source)=>JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(source));

        // LuaCs float controls display one decimal place. Use its text editor only
        // for rates, keeping the original numeric JSON and multiplayer settings.
        void BindRate(Func<string,ISettingBase> lookup,string name,Func<Settings,float> read,Action<Settings,float> write)
        {
            Bind<string>(lookup,name,s=>read(s).ToString("R",CultureInfo.InvariantCulture),(s,text)=>
            {
                // Accept either decimal separator, never thousands separators.
                if(!float.TryParse(text?.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out float rate)
                    || !float.IsFinite(rate) || rate<0)
                    throw new FormatException("Enter a nonnegative rate such as 0.01 for 1% per quality.");
                write(s,rate);
            });
        }

        void Bind<T>(Func<string,ISettingBase> lookup,string name,Func<Settings,T> read,Action<Settings,T> write)
            where T:IEquatable<T>,IConvertible
        {
            if(!(lookup(name) is ISettingBase<T> setting))throw new InvalidDataException("Missing LuaCs setting: "+name);
            T existing=read(pending);
            if(!existing.Equals(setting.Value)&&!setting.TrySetValue(existing))throw new InvalidDataException("Cannot initialize setting: "+name);
            Action<ISettingBase> changed = _ =>
            {
                if(suppress)return;
                try
                {
                    var next=Clone(pending);
                    write(next,setting.Value);
                    next.Validate();
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                    string temp=path+".tmp";
                    File.WriteAllText(temp,JsonSerializer.Serialize(next,new JsonSerializerOptions{WriteIndented=true}));
                    File.Move(temp,path,true);
                    pending=next;
                    if(name=="DiagnosticLogging")
                    {
                        Diagnostics.SetEnabled(next.DiagnosticLogging);
                        notify?.Invoke("Diagnostic logging: "+Diagnostics.Status+". Applied immediately; no restart needed.");
                    }
                    else if(name=="MachineryDisplay")
                    {
                        SyncService.LocalSettings.MachineryDisplay=next.MachineryDisplay;
                        notify?.Invoke("Machinery display: "+next.MachineryDisplay+". Applied immediately; no restart needed.");
                    }
                    else notify?.Invoke("Saved "+name+". Restart Barotrauma to apply Quality Unbound settings.");
                }
                catch(Exception ex)
                {
                    suppress=true;
                    try { setting.TrySetValue(read(pending)); }
                    finally { suppress=false; }
                    notify?.Invoke("Could not save "+name+": "+ex.Message);
                }
            };
            setting.OnValueChanged+=changed;
            unsubscribe.Add(()=>setting.OnValueChanged-=changed);
        }

        public void Dispose(){foreach(var action in unsubscribe)action();unsubscribe.Clear();}
    }
}
