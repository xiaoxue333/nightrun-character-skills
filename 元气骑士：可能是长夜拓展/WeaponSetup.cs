using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace NightRunCharacterSkills
{
    /// <summary>元气骑士品质，决定提示框标题文字颜色。</summary>
    internal enum WeaponQuality
    {
        White,
        Green,
        Blue,
        Purple,
        Orange,
        Red
    }

    /// <summary>
    /// 模组武器提示框标题按品质着色：原版 GameItemElement.GetTooltipBasic 把标题写死为白色（White），
    /// 用 Transpiler 把该方法里前两处白色调色板参数替换为按物品查询的颜色。
    /// </summary>
    internal static class WeaponNameColor
    {
        internal static RenderHandler.ColorPalette ColorFor(GameItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.identifier))
                return RenderHandler.ColorPalette.White;
            if (item.identifier == WornPistol.ItemId)
                return ToPalette(WeaponQuality.White);
            PistolBatch.Def def = PistolBatch.Find(item.identifier);
            if (def == null)
                return RenderHandler.ColorPalette.White;
            return ToPalette(def.Quality);
        }

        private static RenderHandler.ColorPalette ToPalette(WeaponQuality quality)
        {
            switch (quality)
            {
                case WeaponQuality.Green:
                    return RenderHandler.ColorPalette.LightGreen;
                case WeaponQuality.Blue:
                    return RenderHandler.ColorPalette.LightBlue;
                case WeaponQuality.Purple:
                    return RenderHandler.ColorPalette.LightPurple;
                case WeaponQuality.Orange:
                    return RenderHandler.ColorPalette.Orange;
                case WeaponQuality.Red:
                    return RenderHandler.ColorPalette.Red;
                default:
                    return RenderHandler.ColorPalette.White;
            }
        }
    }

    [HarmonyPatch("GameItemElement", "GetTooltipBasic")]
    internal static class WeaponNameColorPatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("GameItemElement:GetTooltipBasic", () => typeof(GameItemElement).GetMethod("GetTooltipBasic", PatchGuard.AnyMethod));
        }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> list = new List<CodeInstruction>(instructions);
            MethodInfo colorFor = typeof(WeaponNameColor).GetMethod("ColorFor", BindingFlags.Static | BindingFlags.NonPublic);
            int replaced = 0;
            for (int i = 0; i < list.Count && replaced < 2; i++)
            {
                if (list[i].opcode != OpCodes.Ldc_I4)
                    continue;
                if (!(list[i].operand is int) || (int)list[i].operand != (int)RenderHandler.ColorPalette.White)
                    continue;
                list[i] = new CodeInstruction(OpCodes.Ldarg_0);
                list.Insert(i + 1, new CodeInstruction(OpCodes.Call, colorFor));
                i++;
                replaced++;
            }
            ModEntry.Log("武器名称颜色补丁注入：" + replaced + "/2");
            return list;
        }
    }

    /// <summary>
    /// 模组武器通用配置：仅保留 WEAPON / FIREARM 标签，默认改装窗口只开放 1 个特殊改造槽。
    /// allowMods=false（红色品质）时不设 MODDABLE 且不创建改装窗口，无法安装任何配件。
    /// 数值统一套用长夜本体手工手枪（handmade_pistol）：火力20/风格15/可靠30/后坐65/人机50/命中30/口径22/可维修100。
    /// </summary>
    internal static class WeaponSetup
    {
        internal static GameItem Apply(GameItem item, ItemFeatureList.EquipmentCondition condition, bool allowMods = true)
        {
            item.SetGameItemType("WEAPON");
            item.SetGameItemType("FIREARM");
            AudioHelper.InitPistol(item);
            GunHelper.InitGun(item, 20, 15, 30, 65, 50, 30, 22, 100, allowMods);
            if (allowMods)
                SetupSingleSpecialSlot(item);
            GunHelper.SetEquipmentCondition(item, condition);
            return item;
        }

        private static void SetupSingleSpecialSlot(GameItem gun)
        {
            GameSlotInventory slot = new GameSlotInventory();
            slot.slotPriorityFunc = (GameItem _, GameInventory _, SlotMarker _) => 2;

            GridPixelElement element = new GridPixelElement(1, 1);
            element.Attach(new MachineryIntake(slot), 0, 0, 0, 0);
            MachineryPanel panel = new MachineryPanel(
                LocHelper.GetLocalizedMechanic("mech_gun_tag_special1"),
                element,
                "mech_gun_tag_special1");

            PixelWindow window = MachineHelper.CreateMachineryWindow(true, panel);
            MachineryPanelRow row = window.childElement as MachineryPanelRow;
            if (row != null)
                row.SetColumns(1);

            GunModHelper.EnableSpecialSlot(slot);
            gun.SetContentWindow(window);
        }
    }
}
