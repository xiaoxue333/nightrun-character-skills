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
            // 长夜目标的补丁逐条手工挂载：单条失败只跳过该补丁，不会让整包 Init 失败。
            PatchRegistry.ApplyAll();
            // 注册三技能「蜜汁饮剂」生成的炼金药剂物品。
            ModHook.OnModItemDirectoryInit += dir => dir.Add(HoneyBrew.ItemId, HoneyBrew.CreateBaseItem);
            // 注册快递物品、快递武器池示例与快递员刷新。
            ModHook.OnModItemDirectoryInit += dir => dir.Add(Parcel.ItemId, Parcel.CreateBaseItem);
            ModHook.OnModItemDirectoryInit += dir => dir.Add(WornPistol.ItemId, WornPistol.CreateBaseItem);
            // 批量登记手枪类武器（数值统一沿用长夜本体手工手枪）。
            for (int i = 0; i < PistolBatch.Definitions.Length; i++)
            {
                string id = PistolBatch.Definitions[i].Id;
                ModHook.OnModItemDirectoryInit += dir => dir.Add(id, () => PistolBatch.CreateBaseItem(id));
            }
            // 击杀事件改吃长夜的 downed 时机（登记要在这里做，玩家在房间里时不受理）：
            // 持续型技能击杀延长持续时间 + 暗影之刃击杀刷新冷却。
            ModHook.OnModItemDirectoryInit += dir => SkillRuntime.InstallKillMoment();
            ModHook.OnGenerateCustomerVeryLate += CourierNpc.OnGenerateCustomerVeryLate;
            Log("角色技能框架已初始化。");
        }

        public void OnEnable()
        {
            try
            {
                CourierNpc.EnsureRegistered();
                Parcel.EnsureSprites();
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
                ChristmasBgm.Stop();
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
