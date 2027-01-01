using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Barotrauma;
using Barotrauma.Steam;
using HarmonyLib;

namespace QualityUnbound
{
    internal static class SkillNotice
    {
        // Shared locally across updates. Never put acknowledgements in a campaign,
        // Workshop package or server-synchronized rules.
        static readonly string marker=Path.Combine("Data","Mods","QualityUnbound","skills-split-0.3.seen");
        static CoroutineHandle pending;
        static GUIMessageBox box;
        static bool acknowledged;

        internal static bool Needed(string path)
        {
            if(acknowledged||File.Exists(path))return false;
            // The companion installs its hook even when progression is disabled.
            // Check its active local rules at the menu, without a DLL dependency.
            try
            {
                var patch=Harmony.GetPatchInfo(AccessTools.Method(typeof(Skill),nameof(Skill.IncreaseSkill)))?
                    .Prefixes.FirstOrDefault(p=>p.owner=="skillsunbound.progression.v1");
                var plugin=patch?.PatchMethod.DeclaringType?.Assembly.GetType("SkillsUnbound.Plugin");
                if(plugin==null||AccessTools.Field(plugin,"Active")?.GetValue(null) is not true)return true;
                var local=AccessTools.Field(plugin,"Local")?.GetValue(null);
                if(local==null)return true;
                object Read(string name)=>local.GetType().GetProperty(name)?.GetValue(local);
                return Read("EnableSkillUncap") is not true||Read("MaximumSkillLevel") is not int cap||
                    (cap!=0&&cap<=100)||Read("Above100Multiplier") is 0f||Read("GlobalMultiplier") is 0f;
            }
            catch(Exception ex){Diagnostics.Error("check optional skill mod",ex);return true;}
        }

        internal static void Schedule()
        {
            if(pending!=null||box!=null||acknowledged||File.Exists(marker))return;
            try{pending=CoroutineManager.StartCoroutine(WaitForMenu(),"QualityUnbound.SkillNotice");}
            catch(Exception ex){Diagnostics.Error("schedule skill notice",ex);}
        }

        static bool AtMenu()=>GameMain.Instance!=null&&!GameMain.Instance.LoadingScreenOpen&&
            GameMain.MainMenuScreen!=null&&Screen.Selected==GameMain.MainMenuScreen&&
            GameMain.MainMenuScreen.selectedTab==MainMenuScreen.Tab.Empty&&
            GameMain.NetworkMember==null&&GameMain.Instance.ConnectCommand.IsNone();

        static IEnumerable<CoroutineStatus> WaitForMenu()
        {
            // Wait for all plugins to finish loading regardless of load order.
            do { yield return new WaitForSeconds(.5f); }
            while(!AtMenu()||GUIMessageBox.VisibleBox!=null);
            try
            {
                if(QualityPlugin.Active&&Needed(marker))Show();
            }
            catch(Exception ex){Diagnostics.Error("show skill notice",ex);}
            while(box!=null&&!box.Closed&&GUIMessageBox.MessageBoxes.Contains(box)&&AtMenu())
                yield return CoroutineStatus.Running;
            // The native Escape handler closes a verification prompt directly.
            if(box?.Closed==true&&!acknowledged)Acknowledge(marker);
            if(box!=null&&!box.Closed)box.Close();
            box=null;
            pending=null;
            yield return CoroutineStatus.Success;
        }

        static void Show()
        {
            LocalizedString Label(string key,string fallback)=>TextManager.Get("qualityunbound.skillsplit."+key).Fallback(fallback);
            var notice=new GUIMessageBox(Label("title","Want to keep learning past 100?"),
                Label("body","Quality Unbound still uses your full crafting skills. To keep gaining skills above 100, use Skills Unbound or another mod that raises the skill cap."),
                new[]{Label("view","View Skills Unbound"),Label("dismiss","Got it")});
            box=notice;
            notice.UserData="verificationprompt";
            notice.Buttons[0].OnClicked=(button,data)=>{
                try
                {
                    if(SteamManager.IsInitialized&&Steamworks.SteamUtils.IsOverlayEnabled&&
                        SteamManager.OverlayCustomUrl(new SteamWorkshopId(3864187358UL).ToWorkshopURL()))return true;
                }
                catch(Exception ex){Diagnostics.Error("open skill mod page",ex);}
                button.Text=Label("offline","Search Workshop for Skills Unbound");
                return true;
            };
            void Dismiss(){if(!notice.Closed){Acknowledge(marker);notice.Close();}}
            notice.Buttons[1].OnClicked=(button,data)=>{Dismiss();return true;};
            notice.OnEnterPressed=Dismiss;
        }

        internal static void Acknowledge(string path)
        {
            acknowledged=true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,"0.3.0");
            }
            catch(Exception ex){Diagnostics.Error("remember skill notice",ex);}
        }

        internal static void Cancel()
        {
            if(pending!=null){CoroutineManager.StopCoroutines(pending);pending=null;}
            if(box!=null&&!box.Closed)box.Close();
            box=null;
        }
    }
}
