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

    // 保留原生「外观」按钮（RunSession.OpenLook 不再拦截）；另在目标板追加「角色」入口。
    [HarmonyPatch("NightRun.RunSession", "BoardExtras")]
    internal static class BoardExtrasCharacterPatch
    {
        private static void Postfix(NightRun.BoardSide side)
        {
            try
            {
                if (side == null)
                    return;
                NightRun.BoardItem item = NightRun.BoardItem.Btn("角色", OpenCharacterWindow, "选择角色与主动技能");
                if (side.Blocks.Count > 0)
                    side.Blocks[0].Add(item);
                else
                    side.Blocks.Add(new NightRun.BoardBlock("角色").Add(item));
            }
            catch (Exception ex)
            {
                ModEntry.Log("添加角色按钮失败：" + ex);
            }
        }

        private static void OpenCharacterWindow()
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
        }
    }
}
