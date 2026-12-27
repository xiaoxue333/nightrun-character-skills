using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NightRunCharacterSkills
{
    internal enum FestivalTheme
    {
        Default,
        Christmas,
        SpringFestival,
        Halloween
    }

    internal static class FestivalHelper
    {
        private static readonly ChineseLunisolarCalendar Lunar = CreateLunar();

        private static ChineseLunisolarCalendar CreateLunar()
        {
            try
            {
                return new ChineseLunisolarCalendar();
            }
            catch (Exception ex)
            {
                ModEntry.Log("初始化农历失败：" + ex.Message);
                return null;
            }
        }

        internal static FestivalTheme GetTheme(DateTime now)
        {
            if (now.Month == 10 && now.Day == 31)
                return FestivalTheme.Halloween;
            if (now.Month == 12 && now.Day >= 24 && now.Day <= 26)
                return FestivalTheme.Christmas;
            if (IsSpringFestival(now))
                return FestivalTheme.SpringFestival;
            return FestivalTheme.Default;
        }

        // 春节期间：农历腊月初一至正月十五（元宵节）结束。
        private static bool IsSpringFestival(DateTime date)
        {
            if (Lunar == null)
                return false;
            try
            {
                int year = Lunar.GetYear(date);
                int rawMonth = Lunar.GetMonth(date);
                int leapMonth = Lunar.GetLeapMonth(year);
                int month = (leapMonth > 0 && rawMonth > leapMonth) ? rawMonth - 1 : rawMonth;
                int day = Lunar.GetDayOfMonth(date);
                return month == 12 || (month == 1 && day <= 15);
            }
            catch (Exception ex)
            {
                ModEntry.Log("计算农历日期失败：" + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// 快递员送达的快递：4×4 物资箱（基础价值 250），双击拆开后变为 8×8 容器，
    /// 正式池抽一把武器，合成测试池抽一整组材料。贴图按现实日期轮换，万圣节当天为逐帧动画。
    /// </summary>
    internal static class Parcel
    {
        internal const string ItemId = "nrcs_parcel";
        internal const int Value = 250;
        private const int GridSize = 4;
        private const int HalloweenFrameMs = 160;
        private const int HalloweenFrameCount = 5;
        private const int OpenFrameMs = 100;
        private const int OpenFrameCount = 9;
        private const int ContainerWidth = 8;
        private const int ContainerHeight = 8;
        private const string OpenSoundKey = "fx_parcel_open";

        // 合成测试期间每箱抽一组，发布前关闭测试池。
        private static readonly bool FusionTestMode = false;
        private static readonly string[][] FusionTestPool =
        {
            new[] { "nrcs_pistol_04", "nrcs_pistol_14" }, // 冰与火之鹰
            new[] { "nrcs_pistol_17", "nrcs_pistol_08" }, // 等离子之鹰
            new[] { "nrcs_pistol_01", "nrcs_pistol_01" }, // 双管手枪
            new[] { WornPistol.ItemId, WornPistol.ItemId, WornPistol.ItemId, WornPistol.ItemId },
            new[] { WornPistol.ItemId, WornPistol.ItemId, WornPistol.ItemId, "nrcs_pistol_10" }
        };

        // 已确认通过、正式加入随机池的武器。
        private static readonly string[] WeaponPool =
        {
            WornPistol.ItemId,
            "nrcs_pistol_01", // P250手枪
            "nrcs_pistol_02", // 先驱者
            "nrcs_pistol_03", // 冰与火之鹰
            "nrcs_pistol_04", // 冰霜之鹰
            "nrcs_pistol_05", // 剧毒之鹰
            "nrcs_pistol_06", // 双管手枪
            "nrcs_pistol_07", // 地下水（崭新出厂）
            "nrcs_pistol_08", // 外星之鹰
            "nrcs_pistol_09", // 妙妙枪
            "nrcs_pistol_10", // 崭新的手枪
            "nrcs_pistol_11", // 左轮手枪
            "nrcs_pistol_12", // 榴弹手枪
            "nrcs_pistol_13", // 漫游左轮
            "nrcs_pistol_14", // 火焰之鹰
            "nrcs_pistol_15", // Bug发射器
            "nrcs_pistol_16", // 等离子之鹰
            "nrcs_pistol_17", // 粒子之鹰
            "nrcs_pistol_18", // 罪恶克星
            "nrcs_pistol_19", // 罪恶克星（升级版）
            "nrcs_pistol_20", // 雪人之鹰
            "nrcs_pistol_21", // 黄金左轮
            "nrcs_pistol_22", // 黄金沙漠之鹰
            "nrcs_pistol_23", // 沙漠之鹰
            "nrcs_pistol_24", // 离子激发枪
            "nrcs_pistol_25"  // 离子聚变枪
        };

        private static readonly byte[] BoxShape =
        {
            1, 1, 1, 1,
            1, 1, 1, 1,
            1, 1, 1, 1,
            1, 1, 1, 1
        };

        // 贴图原图带较大透明留白，裁到箱体内容并居中到 4×4 占格（64×64px，每格 16 像素）。
        // 各主题按裁切框重算 PPU，使精灵显示大小正好 64×64px。
        internal static void EnsureSprites()
        {
            LoadedMod mod = ModLoader.Mods.Find(m => m != null && m.Manifest != null && m.Manifest.ID == ModEntry.ModId);
            if (mod == null)
                return;
            EnsureSprite(mod, "nrcs_parcel_knight", new Rect(40f, 0f, 160f, 160f), 250f);
            EnsureSprite(mod, "nrcs_parcel_christmas", new Rect(40f, 0f, 160f, 160f), 250f);
            EnsureSprite(mod, "nrcs_parcel_spring", new Rect(32f, 2f, 128f, 128f), 200f);
            EnsureSprite(mod, "nrcs_parcel_knight_u", new Rect(0f, 0f, 240f, 240f), 375f);
            EnsureSprite(mod, "nrcs_parcel_christmas_u", new Rect(0f, 0f, 240f, 240f), 375f);
            for (int i = 0; i < HalloweenFrameCount; i++)
                EnsureSprite(mod, HalloweenFramePrefix + i.ToString("00"), new Rect(42f, 0f, 108f, 108f), 168.75f);
            for (int i = 0; i < OpenFrameCount; i++)
                EnsureSprite(mod, OpenHalloweenFramePrefix + i.ToString("00"), new Rect(0f, 0f, 192f, 192f), 300f);
        }

        private static void EnsureSprite(LoadedMod mod, string key, Rect rect, float ppu)
        {
            Sprite old;
            if (!mod.Sprites.TryGetValue(key, out old) || old == null || old.texture == null)
                return;
            Texture2D tex = old.texture;
            if (old.rect == rect && Mathf.Abs(old.pixelsPerUnit - ppu) < 0.01f)
                return;
            if (rect.xMax > tex.width || rect.yMax > tex.height)
                return;
            Sprite sprite = Sprite.Create(tex, rect, new Vector2(0.5f, 0.5f), ppu);
            sprite.name = key;
            mod.Sprites[key] = sprite;
        }

        internal static GameItem CreateBaseItem()
        {
            FestivalTheme theme = FestivalHelper.GetTheme(DateTime.Now);
            string spriteKey = GetSpriteKey(theme);
            EnsureSprites();

            GameItem item = ItemDirectory.CreateEmptyItem()
                .SetName("快递")
                .SetSpriteAndShapeFromMod(ModEntry.ModId, spriteKey);
            item.SetShape(new GridShapeBuilder().SetData(BoxShape, GridSize));
            item.shortDescription = "快递员送来的包裹，双击拆开。";
            item.SetValue(Value);
            // 只挂「物资箱」一个类型标签：拆包后类型标签会随 RemoveGameItemType 一起消失，
            // 若同时挂 WEAPON 会留下一个孤零零的「武器」标签。
            item.SetGameItemType("SUPPLY_CRATE");
            // 预先挂好 8×8 空容器；未拆前不开放，拆开时再生成武器。
            EnsureContentWindow(item);

            if (theme == FestivalTheme.Halloween)
            {
                List<string> frames = new List<string>(HalloweenFrameCount);
                for (int i = 0; i < HalloweenFrameCount; i++)
                    frames.Add(HalloweenFramePrefix + i.ToString("00"));
                SpriteAnimationHelper.InitSpriteAnimation(item, frames, HalloweenFrameMs);
            }

            item.Validate();
            return item;
        }

        private const string HalloweenFramePrefix = "nrcs_parcel_halloween_";
        private const string OpenHalloweenFramePrefix = "nrcs_parcel_halloween_u_";

        // 兼容旧存档里尚未挂内容窗口的快递，首次点击时补建窗口。
        internal static void EnsureContentWindow(GameItem item)
        {
            if (item == null || item.identifier != ItemId || item.contentWindow != null)
                return;
            var container = DirectoryUtils.CreateInventoryWindow(ContainerWidth, ContainerHeight);
            item.SetContentWindow(container.Item1);
        }

        // 双击打开的入口：在物品真正显示容器前完成拆包、换图和放入武器。
        internal static void TryOpen(GameItem item)
        {
            if (item == null || item.identifier != ItemId || !item.IsGameItemType("SUPPLY_CRATE"))
                return;
            if (item.contentWindow == null || !(item.contentWindow.child is GameInventory))
                return;

            GameInventory inventory = (GameInventory)item.contentWindow.child;
            item.RemoveGameItemType("SUPPLY_CRATE");
            // 兼容旧存档里同时挂了 WEAPON 的快递，拆包时一并摘掉，避免留下「武器」标签。
            item.RemoveGameItemType("WEAPON");
            item.EnableTag("IMPORTANT_TAG");
            item.SetValue(15);
            item.shortDescription = FusionTestMode
                ? "已经拆开的快递盒，里面装着一组手枪合成材料。"
                : "已经拆开的快递盒，里面装着一件武器。";
            ContainerHelper.InitContainerItem(inventory, item);

            FestivalTheme theme = FestivalHelper.GetTheme(DateTime.Now);
            ApplyOpenedSprite(item, theme);

            string[] weapons = FusionTestMode
                ? FusionTestPool[UnityEngine.Random.Range(0, FusionTestPool.Length)]
                : new[] { WeaponPool[UnityEngine.Random.Range(0, WeaponPool.Length)] };
            foreach (string weaponId in weapons)
            {
                GameItem weapon = ModHelper.SpawnItem(weaponId);
                if (weapon != null)
                {
                    inventory.TryAcceptAll(weapon);
                    if (weapon.parentInventory != inventory)
                        ModEntry.Log("快递：武器 " + weaponId + " 未能放入箱内。");
                    else
                        ModEntry.Log("快递：拆开并生成了武器 " + weaponId + "。");
                }
                else
                {
                    ModEntry.Log("快递：武器 " + weaponId + " 生成失败。");
                }
            }

            AddGuaranteedLoot(inventory);

            ModHelper.PlaySound(ModEntry.ModId, OpenSoundKey);
            item.Validate();
        }

        // 按已解锁的触发条件追加对应必给物品；空位不足时能放几件放几件。
        private static void AddGuaranteedLoot(GameInventory inventory)
        {
            List<GameItem> rewards = new List<GameItem>();
            if (CourierNpc.IsUnlocked(CourierNpc.StampKey))
                rewards.Add(UnityEngine.Random.Range(0, 2) == 0 ? PreBuiltItemHelper.CreateRealStamp() : PreBuiltItemHelper.CreateFakeStamp());
            if (CourierNpc.IsUnlocked(CourierNpc.SentinelKey))
                rewards.Add(RandomImmunivax());
            if (CourierNpc.IsUnlocked(CourierNpc.SecKey))
            {
                GameItem injector = ModHelper.SpawnItem("pink_injector");
                if (injector != null)
                    StolenHelper.InitStolenItem(injector, UnityEngine.Random.Range(10, 41));
                rewards.Add(injector);
            }
            if (CourierNpc.IsUnlocked(CourierNpc.UnlockedKey))
                rewards.Add(ModHelper.SpawnItem(UnityEngine.Random.Range(0, 2) == 0 ? "scratcher" : "lottery_ticket"));
            if (CourierNpc.IsUnlocked(CourierNpc.CartelKey))
            {
                GameItem dust = ModHelper.SpawnItem("dream_dust");
                if (dust != null)
                {
                    int roll = UnityEngine.Random.Range(0, 3);
                    ItemCondition condition = roll == 0 ? ItemConditionList.CreateCutProduct()
                        : (roll == 1 ? ItemConditionList.CreateStreetStandard() : ItemConditionList.CreateNearPharma());
                    ChemicalProductHelper.SetPurityFeature(dust, condition);
                }
                rewards.Add(dust);
            }

            foreach (GameItem reward in rewards)
            {
                if (reward == null)
                    continue;
                inventory.TryAcceptAll(reward);
                if (reward.parentInventory != inventory)
                    ModEntry.Log("快递：附赠物品 " + reward.identifier + " 未能放入箱内。");
            }
        }

        private static GameItem RandomImmunivax()
        {
            int roll = UnityEngine.Random.Range(0, 3);
            if (roll == 0)
                return PreBuiltItemHelper.CreateRealGenuineInjector();
            if (roll == 1)
                return PreBuiltItemHelper.CreateRealExpiredInjector();
            return PreBuiltItemHelper.CreateRealCounterfeitInjector();
        }

        private static void ApplyOpenedSprite(GameItem item, FestivalTheme theme)
        {
            switch (theme)
            {
                case FestivalTheme.Christmas:
                    SetParcelSprite(item, "nrcs_parcel_christmas_u");
                    break;
                case FestivalTheme.SpringFestival:
                    SetParcelSprite(item, "nrcs_parcel_spring");
                    break;
                case FestivalTheme.Halloween:
                    SetParcelSprite(item, OpenHalloweenFramePrefix + "00");
                    List<string> frames = new List<string>(OpenFrameCount);
                    for (int i = 0; i < OpenFrameCount; i++)
                        frames.Add(OpenHalloweenFramePrefix + i.ToString("00"));
                    SpriteAnimationHelper.InitSpriteAnimation(item, frames, OpenFrameMs);
                    break;
                default:
                    SetParcelSprite(item, "nrcs_parcel_knight_u");
                    break;
            }
        }

        private static void SetParcelSprite(GameItem item, string spriteKey)
        {
            item.SetSpriteAndShapeFromMod(ModEntry.ModId, spriteKey);
            item.SetShape(new GridShapeBuilder().SetData(BoxShape, GridSize));
        }

        private static string GetSpriteKey(FestivalTheme theme)
        {
            switch (theme)
            {
                case FestivalTheme.Christmas:
                    return "nrcs_parcel_christmas";
                case FestivalTheme.SpringFestival:
                    return "nrcs_parcel_spring";
                case FestivalTheme.Halloween:
                    return HalloweenFramePrefix + "00";
                default:
                    return "nrcs_parcel_knight";
            }
        }
    }

    [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), "OpenContentAction")]
    internal static class ParcelOpenPatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("ItemMouseDoubleClickHandler:OpenContentAction", () => typeof(ItemMouseDoubleClickHandler).GetMethod("OpenContentAction", PatchGuard.AnyMethod));
        }
        private static void Prefix(GameItem newItem)
        {
            Parcel.TryOpen(newItem);
        }
    }

    [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), "ClickAction")]
    internal static class ParcelClickPreparePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("ItemMouseDoubleClickHandler:ClickAction", () => typeof(ItemMouseDoubleClickHandler).GetMethod("ClickAction", PatchGuard.AnyMethod));
        }
        private static void Prefix(GameItem newItem, bool interact)
        {
            if (interact)
                Parcel.EnsureContentWindow(newItem);
        }
    }
}
