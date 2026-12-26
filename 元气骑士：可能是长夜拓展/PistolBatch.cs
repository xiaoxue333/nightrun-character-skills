using System.Collections.Generic;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 元气骑士手枪类武器批量登记。
    /// 数值统一套用长夜本体手工手枪；Quality 为元气骑士品质，用于提示框名字着色。
    /// </summary>
    internal static class PistolBatch
    {
        internal sealed class Def
        {
            internal readonly string Id;
            internal readonly string Name;
            internal readonly int Width;
            internal readonly int Height;
            internal readonly WeaponQuality Quality;
            internal readonly int Value;

            internal Def(string id, string name, int width, int height, WeaponQuality quality, int value)
            {
                Id = id;
                Name = name;
                Width = width;
                Height = height;
                Quality = quality;
                Value = value;
            }
        }

        // Value 为不含任何标签/成色加价的基础价值；后续未定价占位统一使用 50。
        // 地下水 07 的 3280 已含全新 +25%，故基础值为 2624；黄金版本按对应原版价值 +25%。
        // 崭新的手枪基础值由破旧的手枪 40 ÷ 0.75 反推为 53，再经全新 +25% 结算约 66。
        // 罪恶克星升级版=54×4/3=72；离子聚变枪=55×4/3≈73。
        internal static readonly Def[] Definitions =
        {
            new Def("nrcs_pistol_01", "P250手枪", 3, 2, WeaponQuality.White, 100),
            new Def("nrcs_pistol_02", "先驱者", 3, 2, WeaponQuality.White, 120),
            new Def("nrcs_pistol_03", "冰与火之鹰", 4, 2, WeaponQuality.Blue, 300),
            new Def("nrcs_pistol_04", "冰霜之鹰", 4, 2, WeaponQuality.Green, 200),
            new Def("nrcs_pistol_05", "剧毒之鹰", 4, 2, WeaponQuality.Green, 200),
            new Def("nrcs_pistol_06", "双管手枪", 4, 2, WeaponQuality.White, 180),
            new Def("nrcs_pistol_07", "地下水（崭新出厂）", 4, 3, WeaponQuality.White, 2624),

            new Def("nrcs_pistol_08", "外星之鹰", 4, 2, WeaponQuality.Green, 180),
            new Def("nrcs_pistol_09", "妙妙枪", 6, 4, WeaponQuality.Red, 500),
            new Def("nrcs_pistol_10", "崭新的手枪", 4, 2, WeaponQuality.Green, 53),
            new Def("nrcs_pistol_11", "左轮手枪", 4, 2, WeaponQuality.White, 160),
            new Def("nrcs_pistol_12", "榴弹手枪", 4, 2, WeaponQuality.Green, 220),
            new Def("nrcs_pistol_13", "漫游左轮", 6, 3, WeaponQuality.Orange, 321),
            new Def("nrcs_pistol_14", "火焰之鹰", 4, 2, WeaponQuality.Green, 200),
            new Def("nrcs_pistol_15", "Bug发射器", 4, 3, WeaponQuality.Blue, 203),
            new Def("nrcs_pistol_16", "等离子之鹰", 4, 2, WeaponQuality.Blue, 260),
            new Def("nrcs_pistol_17", "粒子之鹰", 4, 2, WeaponQuality.Green, 200),
            new Def("nrcs_pistol_18", "罪恶克星", 4, 3, WeaponQuality.White, 54),
            new Def("nrcs_pistol_19", "罪恶克星（升级版）", 5, 3, WeaponQuality.Green, 72),
            new Def("nrcs_pistol_20", "雪人之鹰", 4, 2, WeaponQuality.Red, 418),
            new Def("nrcs_pistol_21", "黄金左轮", 4, 2, WeaponQuality.Blue, 200),
            new Def("nrcs_pistol_22", "黄金沙漠之鹰", 4, 2, WeaponQuality.White, 150),
            new Def("nrcs_pistol_23", "沙漠之鹰", 4, 2, WeaponQuality.White, 120),
            new Def("nrcs_pistol_24", "离子激发枪", 3, 2, WeaponQuality.White, 55),
            new Def("nrcs_pistol_25", "离子聚变枪", 3, 2, WeaponQuality.Green, 73)
        };

        internal static Def Find(string id)
        {
            for (int i = 0; i < Definitions.Length; i++)
            {
                if (Definitions[i].Id == id)
                    return Definitions[i];
            }
            return null;
        }

        internal static GameItem CreateBaseItem(string id)
        {
            Def def = Find(id);
            if (def == null)
                return null;

            GameItem item = ItemDirectory.CreateEmptyItem()
                .SetName(def.Name)
                .SetSpriteAndShapeFromMod(ModEntry.ModId, def.Id);

            byte[] shape = new byte[def.Width * def.Height];
            for (int i = 0; i < shape.Length; i++)
                shape[i] = 1;
            // 地下水（崭新出厂）：挖去左下角和右下角两个空占位（底排首尾两格）。
            if (def.Id == "nrcs_pistol_07")
            {
                shape[(def.Height - 1) * def.Width] = 0;
                shape[def.Height * def.Width - 1] = 0;
            }
            // 妙妙枪：6×4 挖去四个角落格。
            else if (def.Id == "nrcs_pistol_09")
            {
                shape[0] = 0;
                shape[def.Width - 1] = 0;
                shape[(def.Height - 1) * def.Width] = 0;
                shape[def.Height * def.Width - 1] = 0;
            }
            // 漫游左轮：6×3 挖去底排最右两格。
            else if (def.Id == "nrcs_pistol_13")
            {
                int lastRow = (def.Height - 1) * def.Width;
                shape[lastRow + def.Width - 1] = 0;
                shape[lastRow + def.Width - 2] = 0;
            }
            // 罪恶克星（升级版）：5×3 挖去底排最右两格。
            else if (def.Id == "nrcs_pistol_19")
            {
                int lastRow = (def.Height - 1) * def.Width;
                shape[lastRow + def.Width - 1] = 0;
                shape[lastRow + def.Width - 2] = 0;
            }
            item.SetShape(new GridShapeBuilder().SetData(shape, def.Width));

            item.shortDescription = "来自另一个世界的收藏品手枪，数值沿用长夜手工手枪。";
            item.flavorText = "来自另一个世界的收藏品。";
            item.SetValue(def.Value);
            // 只有「破旧的手枪」带破旧（-25%）标签；地下水（崭新出厂）为全新（+25%），其余默认良好。
            ItemFeatureList.EquipmentCondition condition = def.Id == "nrcs_pistol_07"
                ? ItemFeatureList.EquipmentCondition.New
                : ItemFeatureList.EquipmentCondition.Good;
            // 红色品质不可安装任何配件：不挂 MODDABLE，也不创建改装窗口。
            WeaponSetup.Apply(item, condition, def.Quality != WeaponQuality.Red);
            // 规则：名称以「黄金」开头 → 奢侈品（LUXURY_ITEM）；
            // 品质 → 违禁品等级：红=高危级(4)，橙=高级(3)，紫=中级(2)，蓝=低级(1)；
            // 持有对应类型与等级的许可证后由原版 PermitHelper 自动转换为同级管制。
            if (def.Name.StartsWith("黄金"))
                item.SetGameItemType("LUXURY_ITEM");
            switch (def.Quality)
            {
                case WeaponQuality.Red:
                    ContrabandHelper.InitContrabandItem(item, 4);
                    break;
                case WeaponQuality.Orange:
                    ContrabandHelper.InitContrabandItem(item, 3);
                    break;
                case WeaponQuality.Purple:
                    ContrabandHelper.InitContrabandItem(item, 2);
                    break;
                case WeaponQuality.Blue:
                    ContrabandHelper.InitContrabandItem(item, 1);
                    break;
            }
            GunFusion.Attach(item);
            return item;
        }

        internal static List<string> AllIds()
        {
            List<string> ids = new List<string>(Definitions.Length);
            for (int i = 0; i < Definitions.Length; i++)
                ids.Add(Definitions[i].Id);
            return ids;
        }
    }
}
