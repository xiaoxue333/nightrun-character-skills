using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace PigKeeperMod
{
    // 群u发电机：消耗食物（带卡路里）或老鼠屎（粪便）发电
    // 过夜结算：卡路里 → 电量 → 折算 credits，先抵消当晚电费，多余部分卖电赚钱
    // 与简易反应堆(makeshift_reactor)互斥（在 ModEntry 注册特性时声明 incompatiblePerks）
    public static class QunyuGenerator
    {
        public const string MOD_ID = "pig_keeper_mod";
        public const string ITEM_ID = "qunyu_generator";
        public const string TAG = "QUNYU_GENERATOR_TAG";

        // —— 发电数值（暂定，后续可调平衡）——
        // 粪便发电量按原版 organic_waste 含量比例 1:2:4 分档（彩蛋燃料，文案不写）
        public const int FECES_POWER_SMALL = 15;
        public const int FECES_POWER_MEDIUM = 30;
        public const int FECES_POWER_LARGE = 60;
        public const int KCAL_PER_POWER = 20;    // 每 20 卡路里 = 1 kJ
        public const string ENERGY_ARRAY_ITEM_ID = "powerblock"; // 原版「能量阵列」
        public const float ENERGY_ARRAY_BONUS = 0.25f; // 装入能量阵列后的额外发电效率
        public const string SPRITE_ON = "qunyu_generator";      // 通电：线缆亮蓝
        public const string SPRITE_OFF = "qunyu_generator_off"; // 断电：线缆暗色
        public const string FUEL_SIZE_TAG = "QUNYU_FUEL_SIZE_INT";
        public const string FUEL_KCAL_TAG = "QUNYU_FUEL_KCAL_INT";
        public const string JUNK_CONFIGURED_TAG = "QUNYU_JUNK_CONFIGURED_TAG";
        public const string JUNK_DEPOSIT_TAG = "QUNYU_JUNK_DEPOSIT_INT";
        public const int JUNK_UPGRADE_COST = 3;   // 垃圾扩容封顶：每个垃圾扩一格，最多 3 个
        public const int KCAL_PER_EXPANSION = 1000;
        public const int MAX_FUEL_SIZE = 6;

        // —— 松露（过夜搜寻彩蛋）——
        // 每消耗 100 千卡食物判定一次寻找，每次寻找 1% 概率挖到一颗松露
        // 保底：连续空手的夜晚每多一夜，次夜每次判定概率翻倍，命中后归零（类似明日方舟）
        public const string TRUFFLE_ID = "truffle";
        public const int TRUFFLE_VALUE = 325;
        public const int TRUFFLE_CALORIES = 79;
        public const int SEARCH_KCAL_STEP = 100;
        public const float SEARCH_CHANCE = 0.01f;
        public const string TRUFFLE_STREAK_TAG = "QUNYU_TRUFFLE_STREAK_INT";
        public const int TRUFFLE_STREAK_MAX = 8;   // 翻倍次数上限，防止概率溢出

        // 过夜发电量折算成的 credits 累加器（所有发电机共享）。
        // 每台发电机在 onCycleEndEarlySlotItemFunc 里累加，由 ModEntry 订阅的
        // OnHandlingNightlyServicesEarly 钩子统一结算后清零。
        public static int tonightCredits = 0;

        public static bool IsFuel(GameItem item)
        {
            if (item == null) return false;
            // 老鼠屎 / 任何粪便
            if (!string.IsNullOrEmpty(item.identifier) && item.identifier.StartsWith("feces"))
                return true;
            // 任何带卡路里属性的食物
            return item.IsTag("CALORIE_VALUE_TAG");
        }

        public static int GetEnergyFromFuel(GameItem fuel)
        {
            if (fuel == null) return 0;
            if (!string.IsNullOrEmpty(fuel.identifier) && fuel.identifier.StartsWith("feces"))
            {
                switch (fuel.identifier)
                {
                    case "feces_medium": return FECES_POWER_MEDIUM;
                    case "feces_large": return FECES_POWER_LARGE;
                    default: return FECES_POWER_SMALL; // feces_small 及未知粪便
                }
            }
            if (fuel.IsTag("CALORIE_VALUE_TAG"))
            {
                int kcal = fuel.GetTagReadonly("CALORIE_VALUE_TAG").GetInt();
                // 卡路里线性换算，不设上限，高卡食物收益按比例增长
                return Mathf.Max(1, kcal / KCAL_PER_POWER);
            }
            return 0;
        }

        // 在发电机的电池槽里找电流转换器；它是并网发电的必需设备
        private static GameItem FindConverter(GameSlotInventory powerInv)
        {
            return GraphUtils.FindChildType<GameItem>(powerInv, c => CurrentConverterHelper.IsCurrentConverter(c));
        }

        public static bool IsEnergyArray(GameItem item)
        {
            return item != null && item.identifier == ENERGY_ARRAY_ITEM_ID;
        }

        private static int GetFuelGridSize(GameItem machine)
        {
            return Mathf.Clamp(machine.ReadTagInt(FUEL_SIZE_TAG), 1, MAX_FUEL_SIZE);
        }

        private static int GetConsumedKcal(GameItem fuel)
        {
            if (fuel == null || !fuel.IsTag("CALORIE_VALUE_TAG")) return 0;
            return Mathf.Max(0, fuel.ReadTagInt("CALORIE_VALUE_TAG")) * Mathf.Max(1, fuel.unitCount);
        }

        private static void SetFuelGridSize(GameItem machine, GameGridInventory fuelGrid, int size)
        {
            size = Mathf.Clamp(size, 1, MAX_FUEL_SIZE);
            fuelGrid.SetShape(size, size);
            machine.ModifyTag(FUEL_SIZE_TAG, state => state.Enable().SetInt(size));
            machine.contentWindow?.Validate();
        }

        // 读档后物品先按默认尺寸创建，再由游戏加载完成钩子调用此方法恢复饲料栏
        public static void SyncFuelGridFromTags(GameItem machine)
        {
            if (machine == null || !machine.IsTag(TAG)) return;
            GameGridInventory fuelGrid = MachineHelper.GetModuleInv(machine);
            if (fuelGrid == null) return;
            int size = GetFuelGridSize(machine);
            if (fuelGrid.inventoryShape.width != size || fuelGrid.inventoryShape.height != size)
                fuelGrid.SetShape(size, size);
            machine.contentWindow?.Validate();
            RefreshMachineSprite(machine);
        }

        // 电池槽是否插着电流转换器决定贴图：通电亮蓝，断电变暗
        public static void RefreshMachineSprite(GameItem machine)
        {
            if (machine == null || !machine.IsTag(TAG)) return;
            GameSlotInventory powerInv = MachineHelper.GetBatterySlot(machine);
            bool powered = powerInv != null && FindConverter(powerInv) != null;
            machine.SetSpriteAndShapeFromMod(MOD_ID, powered ? SPRITE_ON : SPRITE_OFF);
            machine.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }, 4));
        }

        // 已投入的垃圾数量（0~3），每个垃圾独立判定并扩容一格
        private static int GetJunkCount(GameItem machine)
        {
            return Mathf.Clamp(machine.ReadTagInt(JUNK_DEPOSIT_TAG), 0, JUNK_UPGRADE_COST);
        }

        // 饲料栏目标尺寸 = 1 + 垃圾格数 + 千卡格数（垃圾封顶后才开始累计千卡）
        private static int GetTargetSize(GameItem machine)
        {
            int junk = GetJunkCount(machine);
            int kcalSteps = junk >= JUNK_UPGRADE_COST
                ? Mathf.Max(0, machine.ReadTagInt(FUEL_KCAL_TAG)) / KCAL_PER_EXPANSION
                : 0;
            return Mathf.Clamp(1 + junk + kcalSteps, 1, MAX_FUEL_SIZE);
        }

        // 仿照冰箱·金属锭扩容：每个垃圾单独拖入，各自判定、各扩一格
        private static bool CanUpgradeWithJunk(GameItem source, GameItem target)
        {
            return source != null && target != null
                && source.identifier == "junk"
                && target.IsTag(TAG)
                && GetJunkCount(target) < JUNK_UPGRADE_COST
                && GeneralHelper.IsItemOwned(source)
                && GeneralHelper.IsItemOwned(target);
        }

        // 原版垃圾的拖放判断会否决非反应堆目标，追加规则后仍保留原反应堆修复行为
        public static void ConfigureJunk(GameItem junk)
        {
            if (junk == null || junk.IsTag(JUNK_CONFIGURED_TAG)) return;
            junk.EnableTag(JUNK_CONFIGURED_TAG);
            junk.mayThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(
                junk.mayThisTargetItemFunc,
                (Func<GameItem, GameItem, bool>)((source, target) => CanUpgradeWithJunk(source, target)));
            junk.canThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(
                junk.canThisTargetItemFunc,
                (Func<GameItem, GameItem, bool>)((source, target) => CanUpgradeWithJunk(source, target)));
            junk.onThisTargetItemFunc = (Action<GameItem, GameItem>)Delegate.Combine(
                junk.onThisTargetItemFunc,
                (Action<GameItem, GameItem>)((source, target) => ApplyJunkUpgrade(source, target)));
        }

        private static void ConsumeOneJunk(GameItem source)
        {
            if (source.unitCount > 1)
                source.GetSplitItem(1).Destroy();
            else
                source.Destroy();
        }

        public static void ApplyJunkUpgrade(GameItem source, GameItem target)
        {
            if (!CanUpgradeWithJunk(source, target)) return;
            GameGridInventory grid = MachineHelper.GetModuleInv(target);
            if (grid == null)
            {
                Debug.LogWarning("[养猪人] 找不到饲料栏，垃圾扩容失败");
                return;
            }

            int junk = Mathf.Min(JUNK_UPGRADE_COST, GetJunkCount(target) + 1);
            ConsumeOneJunk(source);
            target.ModifyTag(JUNK_DEPOSIT_TAG, state => state.Enable().SetInt(junk));

            // 只增不减，避免旧存档的尺寸被公式算小
            int size = Mathf.Max(GetFuelGridSize(target), GetTargetSize(target));
            SetFuelGridSize(target, grid, size);
            if (junk >= JUNK_UPGRADE_COST)
                Debug.Log($"[养猪人] 垃圾投料 {junk}/{JUNK_UPGRADE_COST}，饲料栏扩为 {size}x{size}，此后改为消耗千卡扩容");
            else
                Debug.Log($"[养猪人] 垃圾投料 {junk}/{JUNK_UPGRADE_COST}，饲料栏扩为 {size}x{size}");
        }

        private static void AddConsumedKcal(GameItem machine, GameGridInventory fuelGrid, int kcal)
        {
            if (kcal <= 0) return;
            // 垃圾扩容封顶之后才开始按千卡扩容
            if (GetJunkCount(machine) < JUNK_UPGRADE_COST) return;

            int totalKcal = Mathf.Max(0, machine.ReadTagInt(FUEL_KCAL_TAG)) + kcal;
            machine.ModifyTag(FUEL_KCAL_TAG, state => state.Enable().SetInt(totalKcal));
            int targetSize = GetTargetSize(machine);
            if (targetSize > GetFuelGridSize(machine))
                SetFuelGridSize(machine, fuelGrid, targetSize);
        }

        // 仿原版冰箱：在物品详情里显示「升级」分区与进度方块
        public static void AppendTooltip(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null || !item.IsTag(TAG)) return;

            int size = GetFuelGridSize(item);
            int junk = GetJunkCount(item);
            int kcal = item.ReadTagInt(FUEL_KCAL_TAG);

            builder.AddLine(" ");
            builder.AddLine("升级", ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);
            builder.AddLine($"饲料栏  {size}×{size}", ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);

            // 垃圾阶段：每个垃圾扩一格，3 个封顶
            if (junk < JUNK_UPGRADE_COST)
            {
                builder.Add("扩容  ", RenderHandler.ColorPalette.LightCyan);
                builder.AddProgressBar(
                    (float)junk / JUNK_UPGRADE_COST,
                    JUNK_UPGRADE_COST,
                    RenderHandler.ColorPalette.LightCyan,
                    RenderHandler.ColorPalette.VeryDarkCyan,
                    null, " ");
                builder.AddLine($" {junk}/{JUNK_UPGRADE_COST} {LocHelper.GetLocalizedItem("item_junk_name")}",
                    color: RenderHandler.ColorPalette.LightCyan);
                return;
            }

            if (size >= MAX_FUEL_SIZE)
            {
                builder.AddLine("已达最大容量", ignoreEmpty: true, RenderHandler.ColorPalette.LightCyan);
                return;
            }

            // 千卡阶段：垃圾封顶后，每 1000 千卡扩一格
            int stageStart = (size - 1 - JUNK_UPGRADE_COST) * KCAL_PER_EXPANSION;
            int stageKcal = Mathf.Clamp(kcal - stageStart, 0, KCAL_PER_EXPANSION);
            builder.Add("扩容  ", RenderHandler.ColorPalette.LightCyan);
            builder.AddProgressBar(
                (float)stageKcal / KCAL_PER_EXPANSION,
                10,
                RenderHandler.ColorPalette.LightCyan,
                RenderHandler.ColorPalette.VeryDarkCyan,
                null, " ");
            builder.AddLine($" {stageKcal}/{KCAL_PER_EXPANSION} 千卡", color: RenderHandler.ColorPalette.LightCyan);
        }

        // 只识别原版能量阵列；它提供额外发电效率，不给电池充电
        private static float GetEnergyArrayMultiplier(GameGridInventory energyGrid)
        {
            GameItem energyArray = GraphUtils.FindChildType<GameItem>(energyGrid, IsEnergyArray);
            return energyArray == null ? 1f : 1f + ENERGY_ARRAY_BONUS;
        }

        // 装入能量阵列后，每夜给飞船/站点上所有电池和可充电机器补电（不限范围）。
        // 复刻原版能量阵列 powerblock 的效果，但把「贴边相邻」扩大为全船所有相关物品。
        // 文案不写出，仅静默生效。
        private static void PowerAdjacentFromEnergyArray(GameItem machine, GameGridInventory energyGrid)
        {
            if (machine == null || energyGrid == null) return;
            if (GraphUtils.FindChildType<GameItem>(energyGrid, IsEnergyArray) == null) return;
            if (PlayerStore.Instance == null || !PlayerStore.Instance.isPowerOn || HiddenStashHelper.IsInStash(machine)) return;

            int amount = 2;
            if (NetworkUpgrade.IsCommercialPowerUnlocked() || ReactorHelper.IsPowerOutputDoubled())
                amount = 4;

            // 全船所有物品：电池直接补，带电池槽的机器补其槽内电池。
            // 遍历根与原版 PlayerStore.FindAllItem 一致（EmporiumEntry 各库存窗口）；
            // 不能用 GameMaster.current.shipManager.ship —— 过夜时它可能为 null，曾在此抛空引用中断 EndNight。
            // 整段 try-catch 兜底：供电异常绝不允许中断过夜/保存。
            try
            {
                EmporiumEntry e = EmporiumEntry.Instance;
                if (e == null) return;
                List<GameItem> allItems = new List<GameItem>();
                if (e.invWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.invWindow));
                if (e.backInvWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.backInvWindow));
                if (e.frontInvWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.frontInvWindow));
                if (e.showcaseWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.showcaseWindow));
                if (e.hiddenWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.hiddenWindow));
                if (e.afterhourWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.afterhourWindow));
                if (e.vendingMachineWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.vendingMachineWindow));
                if (e.vendingFountainWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.vendingFountainWindow));
                if (e.trashInvWindow != null) allItems.AddRange(GraphUtils.FindAllChildrenType<GameItem>(e.trashInvWindow));
                foreach (GameItem other in allItems)
                {
                    if (other == null || other == machine) continue;
                    if (other.IsTag(PowerHelper.POWER_SOURCE_ITEM_TAG))
                        PowerHelper.ChargeBattery(other, amount);
                    else if (other.IsTag(MachineHelper.MACHINE_RECHARGABLE_TAG))
                        MachineHelper.RechargeMachineBattery(other, amount);
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[养猪人] 全船供电当夜跳过（不影响过夜保存）：" + ex.Message);
            }
        }

        // 松露：2×2 奢侈品食物，过夜搜寻有极小概率产出
        public static GameItem CreateTruffle()
        {
            GameItem truffle = ItemDirectory.CreateEmptyItem()
                .SetName("松露")
                .SetSpriteAndShapeFromMod(MOD_ID, "truffle");
            // 32×32 贴图对应 2×2；透明像素不参与形状，显式固定为完整 2×2
            truffle.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1, 1, 1 }, 2));

            truffle.shortDescription = "群u在饲料堆里翻出来的好东西，闻着就贵。";
            truffle.flavorText = "宇宙里怎么会有松露？别问，吃就完了。";
            truffle.unitValue = TRUFFLE_VALUE;
            truffle.SetGameItemType("LUXURY_ITEM");
            truffle.SetGameItemType("FOOD");
            GeneralHelper.SetItemOwned(truffle);
            AudioHelper.InitFoodAudio(truffle);
            FoodItemHelper.InitFoodItem(truffle, TRUFFLE_CALORIES, isCanned: false);
            return truffle;
        }

        // 过夜搜寻：每消耗 100 千卡判定一次，命中则把松露投进饲料输入栏
        // 连续空手的夜数记录在机器标签里，每空一夜次夜概率翻倍，命中后归零
        private static void RollForTruffle(GameItem machine, GameGridInventory fuelGrid, int consumedKcal)
        {
            int rolls = consumedKcal / SEARCH_KCAL_STEP;
            if (rolls <= 0) return;

            int streak = Mathf.Clamp(machine.ReadTagInt(TRUFFLE_STREAK_TAG), 0, TRUFFLE_STREAK_MAX);
            float chance = Mathf.Min(1f, SEARCH_CHANCE * Mathf.Pow(2f, streak));

            bool found = false;
            for (int i = 0; i < rolls; i++)
            {
                if (UnityEngine.Random.value >= chance) continue;

                // 必须走目录工厂实例化：原版 Directory.Create 会补上 identifier、
                // uniqueId 与 OnNewItemCreated，直接调 CreateTruffle() 得到的是没有
                // 物品身份的空壳，贴图能显示但拖不动
                GameItem truffle = ModHelper.SpawnItem(TRUFFLE_ID);
                if (truffle == null) continue;

                // TryAcceptAll 返回实际放入的数量，0 表示一个都没放进去
                bool delivered;
                if (GraphUtils.TryAcceptAll(fuelGrid, truffle) > 0)
                {
                    delivered = true;
                    Debug.Log($"[养猪人] 群u发电机在饲料栏里翻出了一颗松露！（本夜每次判定 {chance:P0}）");
                }
                else
                {
                    // 饲料栏塞不下 2×2 的松露，转送店铺库存避免丢失
                    ModHelper.MoveItemToInventory(truffle);
                    delivered = truffle.parentInventory != null;
                    if (delivered)
                        Debug.Log($"[养猪人] 群u发电机摸到一颗松露，但饲料栏放不下，已送入库存。（本夜每次判定 {chance:P0}）");
                    else
                        Debug.LogWarning("[养猪人] 松露无处安放（饲料栏与库存都满），已丢弃。");
                }

                // 兜底：两边都没接收就销毁，避免留下无法交互的贴图残留
                if (!delivered) truffle.Destroy();
                found |= delivered;
            }

            int nextStreak = found ? 0 : Mathf.Min(streak + 1, TRUFFLE_STREAK_MAX);
            machine.ModifyTag(TRUFFLE_STREAK_TAG, state => state.Enable().SetInt(nextStreak));
        }

        public static GameItem Create()
        {
            // —— 三个槽位（参考水分收集器布局）——
            GameSlotInventory powerInv = new GameSlotInventory();      // 左：电池槽（仅允许电流转换器）
            GameGridInventory fuelGrid = new GameGridInventory(1, 1);   // 中：燃料输入栏，初始 1×1
            GameGridInventory energyGrid = new GameGridInventory(2, 2); // 右：2x2 能量阵列（替换原水箱位置）

            // 燃料槽：只允许放入燃料
            fuelGrid.mayInventoryAddItemFunc = (GameItem item, GameInventory _) =>
                GeneralHelper.IsItemOwned(item) && IsFuel(item);

            // 右侧 2x2 区域只允许放入原版「能量阵列」(powerblock)，其 2x2 形状保证最多放一个
            energyGrid.mayInventoryAddItemFunc = (GameItem item, GameInventory _) =>
                GeneralHelper.IsItemOwned(item) && IsEnergyArray(item);

            // —— 组装机器窗口 ——
            PixelWindow window = MachineHelper.CreateMachineryWindow(
                canMove: true,
                MachineHelper.PowerPanel(powerInv),
                MachineHelper.Panel("饲料", fuelGrid, "module"),
                MachineHelper.Panel("能量阵列", energyGrid, "container"));

            GameItem machine = ItemDirectory.CreateEmptyItem()
                .SetContentWindow(window)
                .SetSpriteAndShapeFromMod(MOD_ID, SPRITE_OFF);

            // 64×64 贴图对应 4×4；显式固定形状，避免透明像素让自动识别出现缺格
            machine.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }, 4));

            machine.name = "群u发电机";
            machine.shortDescription = "把食物塞进群u嘴里发电，必须插入电流转换器。饲料栏越大能同时塞的饲料越多，右侧能量阵列可提升发电效率。";
            machine.flavorText = "群u今天也在努力发电。";
            machine.unitValue = 0L;

            machine.SetGameItemType("MACHINE");
            machine.EnableTag(ContainerHelper.CONTAINER_TAG);
            machine.EnableTag("manufacture");
            machine.EnableTag(MachineHelper.STANDARD_MACHINE_TAG);
            machine.EnableTag(TAG);

            AudioHelper.InitSmallMachine(machine);

            // 初始化电池槽（标准机器电池槽行为），随后覆盖过滤规则为「仅允许电流转换器」
            MachineHelper.SetupBatterySlot(powerInv, machine);
            powerInv.mayInventoryAddItemFunc = (GameItem item, GameInventory _) =>
                GeneralHelper.IsItemOwned(item) && CurrentConverterHelper.IsCurrentConverter(item);

            // 插拔电流转换器时切换通电/断电贴图
            // 用 End 回调：物品完全放入/取出后才触发，此时槽内状态已更新，
            // FindConverter 才能查到正确的通电状态（原版熔炉同样用 End 回调）
            powerInv.onSlotAddItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                powerInv.onSlotAddItemEndFunc,
                (Action<GameItem, GameInventory, SlotMarker>)((item, inv, s) => RefreshMachineSprite(machine)));
            powerInv.onSlotRemoveItemEndFunc = (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                powerInv.onSlotRemoveItemEndFunc,
                (Action<GameItem, GameInventory, SlotMarker>)((item, inv, s) => RefreshMachineSprite(machine)));
            RefreshMachineSprite(machine);

            // 首次扩容：逐个把垃圾拖到机器上，累计 2 个后解锁 2×2（实际处理在垃圾侧 ApplyJunkUpgrade）
            machine.mayItemTargetItemFunc = (GameItem source, GameItem target) => CanUpgradeWithJunk(source, target);
            machine.canItemTargetItemFunc = (GameItem source, GameItem target) => CanUpgradeWithJunk(source, target);

            // 过夜早期（扣费前）：仅在装有电流转换器时消耗燃料并发电；
            // 饲料栏内所有食物一次性全部吃光，能量阵列提高发电量，再按转换器费率折算 credits
            machine.onCycleEndEarlySlotItemFunc = (GameItem self, GameInventory parent, SlotMarker slot) =>
            {
                // 装入能量阵列时，每夜给周围一定范围内的电池/可充电机器补电（原版能量阵列功能，范围扩大）
                PowerAdjacentFromEnergyArray(machine, energyGrid);

                GameItem conv = FindConverter(powerInv);
                if (conv == null) return;

                List<GameItem> fuels = fuelGrid.childItems.FindAll(IsFuel);
                if (fuels.Count == 0) return;

                int energy = 0;
                int consumedKcal = 0;
                foreach (GameItem fuel in fuels)
                {
                    energy += GetEnergyFromFuel(fuel);
                    consumedKcal += GetConsumedKcal(fuel);
                }
                foreach (GameItem fuel in fuels)
                    fuel.Destroy();

                if (energy <= 0) return;

                int boostedEnergy = Mathf.RoundToInt(energy * GetEnergyArrayMultiplier(energyGrid));
                float rate = CurrentConverterHelper.GetRate(conv);
                tonightCredits += CurrentConverterHelper.ToCredits(boostedEnergy, rate);
                AddConsumedKcal(machine, fuelGrid, consumedKcal);
                RollForTruffle(machine, fuelGrid, consumedKcal);

                machine.Validate();
            };

            // 放/取燃料时刷新机器校验
            fuelGrid.onSlotAddItemEndFunc = (GameItem item, GameInventory parent, SlotMarker s) => machine.Validate();
            fuelGrid.onSlotRemoveItemEndFunc = (GameItem item, GameInventory parent, SlotMarker s) => machine.Validate();

            return machine;
        }
    }

    [HarmonyPatch(typeof(MaterialDirectory), "Junk")]
    internal static class JunkTargetPatch
    {
        private static void Postfix(GameItem __result)
        {
            QunyuGenerator.ConfigureJunk(__result);
        }
    }
}
