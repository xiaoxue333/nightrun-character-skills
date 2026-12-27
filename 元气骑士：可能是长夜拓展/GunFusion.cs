using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 手枪拖动合成：把一把枪拖到另一把枪上完成合成。
    /// 走游戏原生的「以物对物」目标系统（GameItem.MayTarget / CanTarget / Target），
    /// 只在物品实例上挂委托，不改原版方法体：
    ///   冰霜之鹰 + 火焰之鹰 → 冰与火之鹰
    ///   粒子之鹰 + 外星之鹰 → 等离子之鹰
    ///   2 把 P250手枪 → 双管手枪
    ///   4 把破旧的手枪，或 3 把破旧的手枪 + 1 把崭新的手枪 → 妙妙枪
    /// 多材料配方按「目标物品所在容器」内的同类件数判定（被拖动的那把也算在内）。
    /// </summary>
    internal static class GunFusion
    {
        private const string IceEagle = "nrcs_pistol_04";
        private const string FireEagle = "nrcs_pistol_14";
        private const string IceFireEagle = "nrcs_pistol_03";
        private const string ParticleEagle = "nrcs_pistol_17";
        private const string AlienEagle = "nrcs_pistol_08";
        private const string PlasmaEagle = "nrcs_pistol_16";
        private const string P250 = "nrcs_pistol_01";
        private const string DoubleBarrel = "nrcs_pistol_06";
        private const string Worn = "nrcs_worn_pistol";
        private const string BrandNew = "nrcs_pistol_10";
        private const string Miaomiao = "nrcs_pistol_09";

        private sealed class Ingredient
        {
            internal readonly string Id;
            internal readonly int Count;

            internal Ingredient(string id, int count)
            {
                Id = id;
                Count = count;
            }
        }

        private sealed class Recipe
        {
            internal readonly string OutputId;
            internal readonly Ingredient[][] Sets;

            internal Recipe(string outputId, params Ingredient[][] sets)
            {
                OutputId = outputId;
                Sets = sets;
            }
        }

        // Sets 为可互相替代的配方集合；每个集合内的材料必须同时满足。
        private static readonly Recipe[] Recipes =
        {
            new Recipe(IceFireEagle, new[] { new Ingredient(IceEagle, 1), new Ingredient(FireEagle, 1) }),
            new Recipe(PlasmaEagle, new[] { new Ingredient(ParticleEagle, 1), new Ingredient(AlienEagle, 1) }),
            new Recipe(DoubleBarrel, new[] { new Ingredient(P250, 2) }),
            new Recipe(Miaomiao,
                new[] { new Ingredient(Worn, 4) },
                new[] { new Ingredient(Worn, 3), new Ingredient(BrandNew, 1) })
        };

        private static readonly HashSet<string> IngredientIds = BuildIngredientIds();

        private static FieldInfo _selectedItemsField;

        private static HashSet<string> BuildIngredientIds()
        {
            HashSet<string> ids = new HashSet<string>();
            for (int r = 0; r < Recipes.Length; r++)
            {
                Ingredient[][] sets = Recipes[r].Sets;
                for (int s = 0; s < sets.Length; s++)
                {
                    for (int i = 0; i < sets[s].Length; i++)
                        ids.Add(sets[s][i].Id);
                }
            }
            return ids;
        }

        /// <summary>给一把模组手枪挂上合成判定与合成回调。</summary>
        internal static void Attach(GameItem item)
        {
            if (item == null)
                return;
            Func<GameItem, GameItem, bool> may = PartnerCheck;
            item.mayThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(item.mayThisTargetItemFunc, may);
            item.mayItemTargetThisFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(item.mayItemTargetThisFunc, may);
            item.canThisTargetItemFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(item.canThisTargetItemFunc, may);
            item.canItemTargetThisFunc = (Func<GameItem, GameItem, bool>)Delegate.Combine(item.canItemTargetThisFunc, may);
            item.onItemTargetItemFunc = (Action<GameItem, GameItem>)Delegate.Combine(item.onItemTargetItemFunc, (Action<GameItem, GameItem>)OnTarget);
        }

        /// <summary>当前两件物品是否真的可以合成（供拖拽高亮与提示框使用）。</summary>
        internal static bool CanFuseNow(GameItem source, GameItem target)
        {
            if (!PairEligible(source, target))
                return false;
            Recipe recipe;
            List<GameItem> victims;
            return TryPlan(source, target, out recipe, out victims);
        }

        /// <summary>可合成时返回成品名，否则返回 null。</summary>
        internal static string OutputName(GameItem source, GameItem target)
        {
            Recipe recipe;
            List<GameItem> victims;
            if (!PairEligible(source, target) || !TryPlan(source, target, out recipe, out victims))
                return null;
            PistolBatch.Def def = PistolBatch.Find(recipe.OutputId);
            return def != null ? def.Name : recipe.OutputId;
        }

        private static bool PairEligible(GameItem source, GameItem target)
        {
            if (source == null || target == null || ReferenceEquals(source, target))
                return false;
            if (!IngredientIds.Contains(source.identifier) || !IngredientIds.Contains(target.identifier))
                return false;
            // 战斗中没有「合成」的语境，避免战斗中拖枪误触发。
            return GameMaster.current == null || !GameMaster.current.InCombat();
        }

        private static bool PartnerCheck(GameItem source, GameItem target)
        {
            return CanFuseNow(source, target);
        }

        private static GameItem _pendingSource;
        private static GameItem _pendingTarget;
        // 预留材料至下一帧结算，防止框选拖动时同一次松手重复触发。
        private static readonly HashSet<GameItem> Reserved = new HashSet<GameItem>();

        private static void OnTarget(GameItem source, GameItem target)
        {
            if (source == null || target == null)
                return;
            // Target() 会同时调用双方物品的同名委托，同一对只处理一次。
            if (ReferenceEquals(_pendingSource, source) && ReferenceEquals(_pendingTarget, target))
                return;
            if (!PairEligible(source, target))
                return;
            Recipe recipe;
            List<GameItem> victims;
            if (!TryPlan(source, target, out recipe, out victims))
                return;
            for (int i = 0; i < victims.Count; i++)
            {
                if (Reserved.Contains(victims[i]))
                    return;
            }
            for (int i = 0; i < victims.Count; i++)
                Reserved.Add(victims[i]);

            GameInventory home = target.parentInventory;
            _pendingSource = source;
            _pendingTarget = target;
            // 等原版拖拽处理器结束后再临时移出材料，避免松手时被当作无主物品销毁。
            LetterboxManager.RunNextUpdate(() => Execute(recipe, victims, home));
        }

        private static void Execute(Recipe recipe, List<GameItem> victims, GameInventory home)
        {
            _pendingSource = null;
            _pendingTarget = null;
            try
            {
                if (!TryPlaceResult(recipe.OutputId, victims, home))
                {
                    ModEntry.Log("合成失败：所有容器都放不下 " + recipe.OutputId + "。");
                    SplashTextManager.Instance.DisplayFloatText("合成失败：空间不足");
                    return;
                }

                foreach (GameItem item in victims)
                    item.Destroy();
                ModEntry.Log("合成：" + recipe.OutputId + "（消耗 " + victims.Count + " 件材料）");
                AudioManager.Instance.Play3("battery_insert");
            }
            catch (Exception ex)
            {
                ModEntry.Log("合成出错：" + ex);
            }
            finally
            {
                foreach (GameItem item in victims)
                    Reserved.Remove(item);
            }
        }

        private static bool TryPlaceResult(string outputId, List<GameItem> victims, GameInventory home)
        {
            var slots = new SlotMarker[victims.Count];
            for (int i = 0; i < victims.Count; i++)
            {
                GameItem item = victims[i];
                SlotMarker slot = item.GetIncompleteSlotInInventory();
                if (slot == null || slot.index < 0 || (item is GameItemElement element && element.IsDestroyed()))
                    throw new InvalidOperationException("合成材料已不在原容器中：" + item.identifier);
                // 原槽位引用的是物品当前形状，单独保存坐标、旋转和镜像。
                slot.itemGridShape = slot.itemGridShape.Clone();
                slots[i] = slot;
            }

            GameItem result = ModHelper.SpawnItem(outputId);
            if (result == null)
                throw new InvalidOperationException("无法生成合成品：" + outputId);

            bool placed = false;
            try
            {
                foreach (SlotMarker slot in slots)
                {
                    if (!slot.inventory.Expel(slot.item))
                        throw new InvalidOperationException("无法移出合成材料：" + slot.item.identifier);
                }

                GraphUtils.TryAcceptAll(home, result);
                if (result.parentInventory == null)
                    GraphUtils.EmporiumTryAdd(home, result);
                if (result.parentInventory == null)
                    return false;

                result.Validate();
                placed = true;
                return true;
            }
            finally
            {
                if (!placed)
                    Rollback(result, slots);
            }
        }

        private static void Rollback(GameItem result, SlotMarker[] slots)
        {
            // 原版溢出链耗尽时已销毁成品；入库中途异常则由这里清理。
            try
            {
                if (!(result is GameItemElement element && element.IsDestroyed()))
                    result.Destroy();
            }
            catch (Exception ex)
            {
                ModEntry.Log("清理未完成的合成品出错：" + ex);
            }

            foreach (SlotMarker slot in slots)
            {
                if (slot.item.parentInventory != null)
                    continue;
                try
                {
                    if (slot.AcceptUnchecked() == 0)
                        ModEntry.Log("合成材料未能放回原位：" + slot.item.identifier);
                }
                catch (Exception ex)
                {
                    ModEntry.Log("放回合成材料出错：" + slot.item.identifier + "，" + ex);
                }
            }
        }

        private static bool TryPlan(GameItem source, GameItem target, out Recipe recipe, out List<GameItem> victims)
        {
            recipe = null;
            victims = null;
            if (source == null || target == null || ReferenceEquals(source, target))
                return false;

            List<GameItem> pool = CollectPool(target, source);
            for (int r = 0; r < Recipes.Length; r++)
            {
                Recipe candidate = Recipes[r];
                for (int s = 0; s < candidate.Sets.Length; s++)
                {
                    Ingredient[] set = candidate.Sets[s];
                    if (!CoversPair(set, source.identifier, target.identifier))
                        continue;

                    List<GameItem> picked = new List<GameItem>(4);
                    bool ok = true;
                    for (int i = 0; i < set.Length; i++)
                    {
                        List<GameItem> part = Pick(pool, set[i].Id, set[i].Count, source, target);
                        if (part == null)
                        {
                            ok = false;
                            break;
                        }
                        for (int j = 0; j < part.Count; j++)
                        {
                            if (!picked.Contains(part[j]))
                                picked.Add(part[j]);
                        }
                    }
                    if (!ok || picked.Count < 2)
                        continue;

                    recipe = candidate;
                    victims = picked;
                    return true;
                }
            }
            return false;
        }

        // 拖动的两件物品必须都能被同一个配方集合覆盖（例如破旧 + 崭新 满足「破旧3 + 崭新1」）。
        private static bool CoversPair(Ingredient[] set, string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return false;
            int requiredA = CountInSet(set, a);
            if (a == b)
                return requiredA >= 2;
            return requiredA >= 1 && CountInSet(set, b) >= 1;
        }

        private static int CountInSet(Ingredient[] set, string id)
        {
            int total = 0;
            for (int i = 0; i < set.Length; i++)
            {
                if (set[i].Id == id)
                    total += set[i].Count;
            }
            return total;
        }

        private static List<GameItem> CollectPool(GameItem target, GameItem source)
        {
            List<GameItem> pool = GraphUtils.FindAllChildrenType<GameItem>(target.parentInventory);
            if (source != null && !pool.Contains(source))
                pool.Add(source);
            AddGroupSelection(pool);
            return pool;
        }

        // 框选拖动时，选中的物品也算材料（原版多选拖到同一件物品上会逐个触发 Target）。
        private static void AddGroupSelection(List<GameItem> pool)
        {
            ItemMultiSelectHandler handler = ItemMultiSelectHandler.current;
            if (handler == null || !handler.IsGroupDragging)
                return;
            if (_selectedItemsField == null)
                _selectedItemsField = typeof(ItemMultiSelectHandler).GetField("selectedItems", BindingFlags.Instance | BindingFlags.NonPublic);
            List<GameItemElement> selected = _selectedItemsField?.GetValue(handler) as List<GameItemElement>;
            if (selected == null)
                return;
            for (int i = 0; i < selected.Count; i++)
            {
                GameItemElement element = selected[i];
                if (element != null && !element.IsDestroyed() && !pool.Contains(element))
                    pool.Add(element);
            }
        }

        // 先取被拖动的那把、再取目标那把，最后从同容器里补足；凑不齐返回 null。
        private static List<GameItem> Pick(List<GameItem> pool, string id, int count, GameItem source, GameItem target)
        {
            if (count <= 0)
                return new List<GameItem>();
            List<GameItem> picked = new List<GameItem>(count);
            if (source != null && source.identifier == id)
            {
                picked.Add(source);
                count--;
            }
            if (count > 0 && target != null && !ReferenceEquals(target, source) && target.identifier == id)
            {
                picked.Add(target);
                count--;
            }
            for (int i = 0; i < pool.Count && count > 0; i++)
            {
                GameItem candidate = pool[i];
                if (candidate == null || ReferenceEquals(candidate, source) || ReferenceEquals(candidate, target))
                    continue;
                if (candidate.identifier != id)
                    continue;
                picked.Add(candidate);
                count--;
            }
            return count <= 0 ? picked : null;
        }
    }

    /// <summary>可合成时让原版显示自定义提示（而不是通用的「使用 X 于 Y」）。</summary>
    [HarmonyPatch(typeof(TooltipUseHelper), "HasUseTooltip")]
    internal static class FusionTooltipPatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("TooltipUseHelper:HasUseTooltip", () => typeof(TooltipUseHelper).GetMethod("HasUseTooltip", PatchGuard.AnyMethod));
        }
        private static void Postfix(GameItem sourceItem, GameItem targetItem, ref bool __result)
        {
            if (__result)
                return;
            try
            {
                __result = GunFusion.CanFuseNow(sourceItem, targetItem);
            }
            catch (Exception ex)
            {
                ModEntry.Log("合成提示判定出错：" + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(TooltipUseHelper), "HandleUseTooltip")]
    internal static class FusionTooltipLinePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("TooltipUseHelper:HandleUseTooltip", () => typeof(TooltipUseHelper).GetMethod("HandleUseTooltip", PatchGuard.AnyMethod));
        }
        private static void Postfix(GameItem sourceItem, GameItem targetItem, RichTextBuilder customBuilder)
        {
            try
            {
                string name = GunFusion.OutputName(sourceItem, targetItem);
                if (name != null && customBuilder != null)
                    customBuilder.AddLine("合成：" + name, ignoreEmpty: true, RenderHandler.ColorPalette.LightGreen);
            }
            catch (Exception ex)
            {
                ModEntry.Log("合成提示绘制出错：" + ex.Message);
            }
        }
    }
}
