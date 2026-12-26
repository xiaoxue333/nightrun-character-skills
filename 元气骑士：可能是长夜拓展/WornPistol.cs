namespace NightRunCharacterSkills
{
    /// <summary>
    /// 快递随机武器池示例：3×2 的低阶手枪「破旧的手枪」。
    /// 元气骑士原设：白色品质、攻击力 3、能量消耗 0、暴击率 0、攻击偏移 5、掉落等级 3、
    /// 基础价格 4coin，锻造需 1 铁矿 + 1 齿轮 + 1 木材。长夜数值另行调整（收藏/售卖定位）。
    /// </summary>
    internal static class WornPistol
    {
        internal const string ItemId = "nrcs_worn_pistol";

        internal static GameItem CreateBaseItem()
        {
            GameItem item = ItemDirectory.CreateEmptyItem()
                .SetName("破旧的手枪")
                .SetSpriteAndShapeFromMod(ModEntry.ModId, ItemId);
            // 贴图 48×32（图案 48×32 满幅），占格 3×2（原版 1 格 = 16px）。
            item.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1, 1, 1, 1, 1 }, 3));
            item.shortDescription = "一把不知被用了多久的旧手枪，勉强还算可靠。";
            item.flavorText = "枪管里还残留着火药味，像是刚被人丢下不久。";
            // 基础值 53，经破旧（-25%）结算后约为 40。
            item.SetValue(53);
            WeaponSetup.Apply(item, ItemFeatureList.EquipmentCondition.Poor);
            GunFusion.Attach(item);
            return item;
        }
    }
}
