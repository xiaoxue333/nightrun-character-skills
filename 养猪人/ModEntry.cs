using System;
using UnityEngine;

namespace PigKeeperMod
{
    public class ModEntry : IMod
    {
        private ModLog log;

        public const string PERK_ID = "pig_keeper";
        public const string PERK_ICON = "pig_keeper_mod:pig_perk_icon";

        public void Init(ModManifest manifest)
        {
            log = new ModLog(manifest);
            log.Log("PigKeeperMod initializing...");

            // 1. 注册「群u发电机」与「松露」物品
            ModHook.OnModItemDirectoryInit += (ModItemDirectory dir) =>
            {
                dir.Add(QunyuGenerator.ITEM_ID, QunyuGenerator.Create);
                dir.Add(QunyuGenerator.TRUFFLE_ID, QunyuGenerator.CreateTruffle);
            };

            // 2. 注册中性天赋「养猪人」：消耗 0 点，+1 特性栏位
            ModHelper.AddStartingPerk(
                modId: QunyuGenerator.MOD_ID,
                id: PERK_ID,
                cost: 0,
                type: StartingPerk.StartingPerkType.NEUTRAL,
                name: () => "养猪人",
                description: () => "开局获得一台群u发电机。装入电流转换器后，过夜把食物转换成电力，抵扣电费、盈余可卖钱。饲料栏可用垃圾和消耗的卡路里逐步扩容，能量阵列可提升效率。与简易反应堆互斥。",
                iconKey: PERK_ICON,
                incompatiblePerks: new[] { "makeshift_reactor" },
                extraPerkSlots: 1,
                mindEditable: false);

            // 3. 勾选养猪人 → 开局发放一台群u发电机
            ModHook.OnNewGameStarted += (string scenarioId) =>
            {
                if (ModHelper.IsStartingPerkActive(PERK_ID))
                {
                    GameItem gen = ModHelper.SpawnItem(QunyuGenerator.ITEM_ID);
                    if (gen != null)
                    {
                        ModHelper.MoveItemToInventory(gen);
                        log.Log("养猪人：群u发电机已发放到库存。");
                    }
                    else
                    {
                        log.Log("养猪人：生成群u发电机失败！");
                    }

                    // 开局附赠一颗松露，方便直接查看物品效果
                    GameItem truffle = ModHelper.SpawnItem(QunyuGenerator.TRUFFLE_ID);
                    if (truffle != null)
                    {
                        ModHelper.MoveItemToInventory(truffle);
                        log.Log("养猪人：附赠松露已发放到库存。");
                    }
                }
            };

            // 4. 读档后恢复饲料栏尺寸；同时给已存在的垃圾补上扩容判定（补丁生效前的实例）
            ModHook.OnGameLoadedLate += () =>
            {
                foreach (GameItem item in PlayerStore.Instance.FindAllItem(false))
                {
                    if (item.IsTag(QunyuGenerator.TAG))
                        QunyuGenerator.SyncFuelGridFromTags(item);
                    else if (item.identifier == "junk")
                        QunyuGenerator.ConfigureJunk(item);
                }
            };

            // 5. 物品详情里显示「升级」分区（仿原版冰箱的进度方块）
            ModHook.OnCreateTooltipLate += (RichTextBuilder builder, GameItem item) =>
            {
                QunyuGenerator.AppendTooltip(builder, item);
            };

            // 6. 过夜结算：统计群u发电机当晚发电量，先抵消电费，多余部分卖电赚钱
            //    （扣费已在本钩子触发前完成，此处以返还现金 + 夜日志的形式结算）
            ModHook.OnHandlingNightlyServicesEarly += () =>
            {
                if (QunyuGenerator.tonightCredits <= 0) return;

                int cost = 0;
                StoreService power = StoreService.GetPowerService();
                if (power != null && power.unlocked && power.isUsing)
                    cost = power.cost;

                int refund = Mathf.Min(QunyuGenerator.tonightCredits, cost);
                int profit = QunyuGenerator.tonightCredits - refund;

                PlayerStore.Instance.playerCash += QunyuGenerator.tonightCredits;
                PlayerStore.Instance.AddNightLog(
                    $"群u发电机：发电抵扣电费 {refund}¤，卖电盈余 {profit}¤（合计 {QunyuGenerator.tonightCredits}¤）。");

                QunyuGenerator.tonightCredits = 0;
            };

            log.Log("PigKeeperMod initialized.");
        }

        public void OnEnable() { }
        public void OnDisable() { }
    }
}
