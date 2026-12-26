using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 快递员 NPC：使用房东宽恕后的第二天起每天刷新，并插队到客户队列首位。
    /// 立绘按现实日期轮换；首次出现三句特殊对话，之后固定一句，对话结束把快递放外柜台。
    /// </summary>
    internal static class CourierNpc
    {
        internal const string Identifier = "nrcs_courier";
        internal const string DisplayName = "快递员";

        internal const string UnlockedKey = "nrcs_courier_unlocked";
        internal const string StampKey = "nrcs_courier_stamp";
        internal const string SentinelKey = "nrcs_courier_sentinel";
        internal const string SecKey = "nrcs_courier_sec";
        internal const string CartelKey = "nrcs_courier_cartel";
        private const string StampSpentKey = "nrcs_courier_stamp_spent";
        private const int StampSpentTarget = 200;
        private const string IntroducedKey = "nrcs_courier_introduced";

        private const int KnightFrameMs = 100;
        private const int ChristmasFrameMs = 240;
        private const int SpringFrameMs = 240;

        private static readonly string[] KnightKeys = BuildKeys("nrcs_courier_knight", 6);
        private static readonly string[] ChristmasKeys = BuildKeys("nrcs_courier_christmas", 2);
        private static readonly string[] SpringKeys = BuildKeys("nrcs_courier_spring", 2);

        private static readonly Dictionary<string, Sprite[]> FrameCache = new Dictionary<string, Sprite[]>();
        private static readonly HashSet<Dialogue> TrackedDialogues = new HashSet<Dialogue>();

        internal static bool IsCourierDialog(Dialogue dialogue)
        {
            return dialogue != null && TrackedDialogues.Contains(dialogue);
        }

        private static string[] BuildKeys(string prefix, int count)
        {
            string[] keys = new string[count];
            for (int i = 0; i < count; i++)
                keys[i] = prefix + "_" + i.ToString("00");
            return keys;
        }

        // ---------- 状态（跟存档走） ----------

        private static bool IsFlagSet(string key)
        {
            return ModHelper.GetModData(ModEntry.ModId, key, "") == "1";
        }

        private static void SetFlag(string key)
        {
            ModHelper.SetModData(ModEntry.ModId, key, "1");
        }

        // 房东宽恕使用瞬间：OnRentNotPaid 在无宽恕（直接游戏结束）时也会被调用，
        // 必须在原方法把 state 置 1 之前判断 IsLandlordGraceUnlocked()。
        internal static void OnRentGraceUsed()
        {
            try
            {
                if (PlayerStore.Instance == null || !NetworkUpgrade.IsLandlordGraceUnlocked())
                    return;
                if (IsFlagSet(UnlockedKey))
                    return;
                SetFlag(UnlockedKey);
                ModEntry.Log("快递员：已使用房东宽恕，次日起每天刷新并插队到队首。");
            }
            catch (Exception ex)
            {
                ModEntry.Log("快递员：记录房东宽恕失败：" + ex.Message);
            }
        }

        // ---------- 其他触发条件 ----------

        internal static bool IsUnlocked(string key)
        {
            return IsFlagSet(key);
        }

        private static bool HasAnyUnlock()
        {
            return IsFlagSet(UnlockedKey) || IsFlagSet(StampKey) || IsFlagSet(SentinelKey)
                || IsFlagSet(SecKey) || IsFlagSet(CartelKey);
        }

        // 补给站购买成功时按扣减的食品券点数累计，达到 200 解锁。
        internal static void OnCommissarySpent(int creditBefore)
        {
            try
            {
                if (PlayerStore.Instance == null || PlayerStore.Instance.commissaryData == null)
                    return;
                int delta = creditBefore - PlayerStore.Instance.commissaryData.redeemedCredit;
                if (delta <= 0)
                    return;
                int total;
                int.TryParse(ModHelper.GetModData(ModEntry.ModId, StampSpentKey, "0"), out total);
                total += delta;
                ModHelper.SetModData(ModEntry.ModId, StampSpentKey, total.ToString());
                if (total >= StampSpentTarget && !IsFlagSet(StampKey))
                {
                    SetFlag(StampKey);
                    ModEntry.Log("快递员：补给站食品券累计消费达 " + total + "，解锁。");
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("快递员：记录食品券消费失败：" + ex.Message);
            }
        }

        // 每天刷新客户前同步哨兵损伤、治安调查与卡特尔声望。
        private static void RefreshConditions()
        {
            try
            {
                if (PlayerStore.Instance == null)
                    return;
                if (!IsFlagSet(SentinelKey) && HealthData.IsSentinel() && PlayerStore.Instance.healthData != null
                    && PlayerStore.Instance.healthData.sentinelPool >= 3)
                {
                    SetFlag(SentinelKey);
                    ModEntry.Log("快递员：哨兵损伤达到 3，解锁。");
                }
                if (!IsFlagSet(SecKey) && PlayerStore.Instance.secData != null
                    && PlayerStore.Instance.secData.evidenceLevel >= 50
                    && PlayerStore.Instance.secData.GetTotalCrimeValue() >= 300)
                {
                    SetFlag(SecKey);
                    ModEntry.Log("快递员：治安调查达到监禁级，解锁。");
                }
                if (!IsFlagSet(CartelKey) && StoreReputation.GetCartelReputation() < -50)
                {
                    SetFlag(CartelKey);
                    ModEntry.Log("快递员：卡特尔声望低于 -50，解锁。");
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("快递员：刷新触发条件失败：" + ex.Message);
            }
        }

        // ---------- 客户队列 ----------

        internal static void OnGenerateCustomerVeryLate(StoreClientManager manager)
        {
            try
            {
                if (manager == null || PlayerStore.Instance == null || StoreStation.Instance == null)
                    return;
                RefreshConditions();
                if (!HasAnyUnlock())
                    return;
                int day = StoreStation.Instance.dayCounter;
                if (day < 0)
                    return;
                if (manager.clientStack != null)
                {
                    foreach (StoreClient existing in manager.clientStack)
                    {
                        if (existing != null && existing.identifier == Identifier)
                            return;
                    }
                }
                StoreClient client = BuildClient();
                if (client == null)
                    return;
                manager.AddNextClient(client);
                ModEntry.Log("快递员：第 " + day + " 天加入客户队列队首（每日刷新）。");
            }
            catch (Exception ex)
            {
                ModEntry.Log("快递员：刷新失败：" + ex);
            }
        }

        private static StoreClient BuildClient()
        {
            FestivalTheme theme = FestivalHelper.GetTheme(DateTime.Now);
            string[] keys = CourierKeysOf(theme);
            EnsureRegistered();

            bool first = !IsFlagSet(IntroducedKey);
            StoreClient client = new StoreClient
            {
                identifier = Identifier,
                displayName = DisplayName,
                spriteName = keys[0],
                clientIntent = StoreClient.ClientIntent.DIALOGUE,
                dismissable = true,
                nonShootable = true,
                cooldown = 0
            };
            ModHelper.SetClientSource(client, ModEntry.ModId);

            Dialogue tail;
            if (first)
            {
                client.mainDialogue.SetText(DisplayName, "你似乎需要一些帮助？");
                tail = client.mainDialogue.NextDialogue();
                tail.SetText(DisplayName, "下周见");
                SetFlag(IntroducedKey);
            }
            else
            {
                client.mainDialogue.SetText(DisplayName, "这有一个包裹，请签收");
                tail = client.mainDialogue;
            }
            tail.SetEndAction(DeliverParcelAndLeave);
            for (Dialogue d = client.mainDialogue; d != null; d = d.nextDialogue)
                TrackedDialogues.Add(d);
            client.CompleteClientCreation(false);
            return client;
        }

        private static void DeliverParcelAndLeave()
        {
            try
            {
                GameItem parcel = ModHelper.SpawnItem(Parcel.ItemId);
                if (parcel == null || PlayerStore.Instance == null)
                {
                    ModEntry.Log("快递员：生成快递失败。");
                }
                else if (PlayerStore.Instance.TryAddDirectSellingItemToTable(parcel, true))
                {
                    ModEntry.Log("快递员：已把快递放到外柜台。");
                }
                else
                {
                    ModEntry.Log("快递员：外柜台放不下快递，尝试备用位置。");
                    parcel = ModHelper.SpawnItem(Parcel.ItemId);
                    bool placed = false;
                    if (parcel != null && EmporiumEntry.Instance != null)
                    {
                        GraphUtils.TryAcceptAll(EmporiumEntry.Instance.backInvinvElement, parcel);
                        placed = parcel.parentInventory != null;
                    }
                    if (placed)
                    {
                        ModEntry.Log("快递员：已把快递改放后台柜台。");
                    }
                    else if (parcel != null)
                    {
                        GraphUtils.EmporiumTryAdd(parcel);
                        placed = parcel.parentInventory != null;
                        if (placed)
                            ModEntry.Log("快递员：已把快递改放玩家库存。");
                    }
                    if (!placed)
                        ModEntry.Log("快递员：快递放置失败。");
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("快递员：交付快递失败：" + ex);
            }

            try
            {
                if (DialogUIManager.Instance != null)
                    DialogUIManager.Instance.CurrentClientLeave();
            }
            catch (Exception ex)
            {
                ModEntry.Log("快递员：送客失败：" + ex.Message);
            }
        }

        // ---------- 立绘与逐帧动画 ----------

        private static string[] CourierKeysOf(FestivalTheme theme)
        {
            switch (theme)
            {
                case FestivalTheme.Christmas:
                    return ChristmasKeys;
                case FestivalTheme.SpringFestival:
                    return SpringKeys;
                default:
                    // 万圣节没有快递员素材，用默认骑士之家。
                    return KnightKeys;
            }
        }

        private static int CourierFrameMsOf(FestivalTheme theme)
        {
            switch (theme)
            {
                case FestivalTheme.Christmas:
                    return ChristmasFrameMs;
                case FestivalTheme.SpringFestival:
                    return SpringFrameMs;
                default:
                    return KnightFrameMs;
            }
        }

        private static LoadedMod FindMod()
        {
            return ModLoader.Mods.Find(m => m != null && m.Manifest != null && m.Manifest.ID == ModEntry.ModId);
        }

        private static Sprite[] GetFrames(FestivalTheme theme)
        {
            string[] keys = CourierKeysOf(theme);
            string cacheKey = keys[0];
            Sprite[] cached;
            if (FrameCache.TryGetValue(cacheKey, out cached) && cached != null && cached.Length == keys.Length && cached[0] != null)
                return cached;

            LoadedMod mod = FindMod();
            if (mod == null)
                return null;
            Sprite[] frames = new Sprite[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                Sprite sprite;
                if (!mod.Sprites.TryGetValue(keys[i], out sprite) || sprite == null)
                {
                    ModEntry.Log("快递员：缺少立绘贴图 " + keys[i]);
                    return null;
                }
                frames[i] = sprite;
            }
            FrameCache[cacheKey] = frames;
            return frames;
        }

        // 把三套立绘帧注册进本体 SpriteDict，StoreClient.GetSprite() 通过 spriteName 取图。
        internal static void EnsureRegistered()
        {
            SpriteDict dict = SpriteDict.Instance;
            if (dict == null || dict.spriteDictionary == null)
                return;

            RegisterTheme(dict, FestivalTheme.Default);
            RegisterTheme(dict, FestivalTheme.Christmas);
            RegisterTheme(dict, FestivalTheme.SpringFestival);
        }

        private static void RegisterTheme(SpriteDict dict, FestivalTheme theme)
        {
            string[] keys = CourierKeysOf(theme);
            Sprite[] frames = GetFrames(theme);
            if (frames == null)
                return;
            for (int i = 0; i < keys.Length; i++)
                dict.spriteDictionary[keys[i]] = frames[i];
        }

        // 每帧挂在 StoreClientMono.Update 之后：当前显示的若是快递员帧，就按节日帧率循环换帧。
        internal static void TickPortrait(StoreClientMono mono)
        {
            if (mono == null || mono.image == null)
                return;
            Sprite current = mono.image.sprite;
            if (current == null)
                return;

            FestivalTheme[] themes = { FestivalTheme.Default, FestivalTheme.Christmas, FestivalTheme.SpringFestival };
            for (int t = 0; t < themes.Length; t++)
            {
                FestivalTheme theme = themes[t];
                Sprite[] frames = GetFrames(theme);
                if (frames == null)
                    continue;
                int currentIndex = -1;
                for (int i = 0; i < frames.Length; i++)
                {
                    if (frames[i] == current)
                    {
                        currentIndex = i;
                        break;
                    }
                }
                if (currentIndex < 0)
                    continue;

                int frameMs = Mathf.Max(1, CourierFrameMsOf(theme));
                int target = (int)(Time.unscaledTime * 1000f / frameMs) % frames.Length;
                if (target != currentIndex)
                    mono.image.sprite = frames[target];
                return;
            }
        }
    }

    [HarmonyPatch(typeof(CommissaryData), "BuyItem")]
    internal static class CommissaryPurchasePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("CommissaryData:BuyItem", () => typeof(CommissaryData).GetMethod("BuyItem", PatchGuard.AnyMethod));
        }
        private static void Prefix(out int __state)
        {
            __state = (PlayerStore.Instance != null && PlayerStore.Instance.commissaryData != null)
                ? PlayerStore.Instance.commissaryData.redeemedCredit
                : 0;
        }

        private static void Postfix(int __state)
        {
            CourierNpc.OnCommissarySpent(__state);
        }
    }

    [HarmonyPatch("PlayerStore", "OnRentNotPaid")]
    internal static class CourierGraceUsedPatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("PlayerStore:OnRentNotPaid", () => typeof(PlayerStore).GetMethod("OnRentNotPaid", PatchGuard.AnyMethod));
        }
        private static void Prefix()
        {
            CourierNpc.OnRentGraceUsed();
        }
    }

    [HarmonyPatch("StoreClientMono", "Update")]
    internal static class CourierPortraitAnimatorPatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("StoreClientMono:Update", () => typeof(StoreClientMono).GetMethod("Update", PatchGuard.AnyMethod));
        }
        private static void Postfix(StoreClientMono __instance)
        {
            CourierNpc.TickPortrait(__instance);
        }
    }

    // 快递员对话强制手动推进：即使玩家开启了自动下一句，也要按空格/点击才进入下一段。
    [HarmonyPatch("DialogUIManager", "OnCurrentTextDisplayed")]
    internal static class CourierManualAdvancePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("DialogUIManager:OnCurrentTextDisplayed", () => typeof(DialogUIManager).GetMethod("OnCurrentTextDisplayed", PatchGuard.AnyMethod));
        }
        private static void Prefix(DialogUIManager __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (__instance == null || EmporiumOption.Instance == null)
                    return;
                if (!CourierNpc.IsCourierDialog(__instance.currentDialog))
                    return;
                if (EmporiumOption.Instance.autoNextDialog)
                {
                    __state = true;
                    EmporiumOption.Instance.autoNextDialog = false;
                }
            }
            catch
            {
            }
        }

        private static void Postfix(bool __state)
        {
            if (!__state)
                return;
            try
            {
                if (EmporiumOption.Instance != null)
                    EmporiumOption.Instance.autoNextDialog = true;
            }
            catch
            {
            }
        }
    }
}
