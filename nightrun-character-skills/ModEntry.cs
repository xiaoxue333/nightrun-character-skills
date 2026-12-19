using System;
using HarmonyLib;

namespace NightRunCharacterSkills
{
    public sealed class ModEntry : IMod
    {
        public const string ModId = "nightrun_character_skills";

        private static ModLog _log;

        public void Init(ModManifest manifest)
        {
            _log = new ModLog(manifest);
            // 注册三技能「蜜汁饮剂」生成的炼金药剂物品。
            ModHook.OnModItemDirectoryInit += dir => dir.Add(HoneyBrew.ItemId, HoneyBrew.CreateBaseItem);
            Log("角色技能框架已初始化。");
        }

        public void OnEnable()
        {
            try
            {
                Log("角色入口与选择界面已启用。");
            }
            catch (Exception ex)
            {
                Log("启用失败：" + ex);
            }
        }

        public void OnDisable()
        {
            try
            {
                CharacterWindow.Close();
                SkillHud.Close();
            }
            catch (Exception ex)
            {
                Log("关闭角色窗口时出错：" + ex.Message);
            }
        }

        internal static void Log(string message)
        {
            if (_log != null)
                _log.Log("[角色技能] " + message);
        }
    }

    // 目标板仍由「角色」按钮进入角色页面；原生外观窗口改在角色页面内通过「外观」按钮打开。
    [HarmonyPatch("NightRun.RunSession", "OpenLook")]
    internal static class OpenCharacterWindowPatch
    {
        private static bool Prefix()
        {
            try
            {
                CharacterWindow.Open();
            }
            catch (Exception ex)
            {
                ModEntry.Log("打开角色窗口失败：" + ex);
                CharacterWindow.Close();
            }
            return false;
        }
    }

    [HarmonyPatch("NightRun.Rules.Loc", "T")]
    internal static class ReplaceLookLabelPatch
    {
        private static void Postfix(string key, ref string __result)
        {
            if (key == "nightrun.look.open")
                __result = "角色";
            else if (key == "nightrun.look.open_tip")
                __result = "选择角色与主动技能";
        }
    }
}
