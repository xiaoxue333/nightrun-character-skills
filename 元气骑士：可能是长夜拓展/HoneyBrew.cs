using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NightRun.Rules;
using TMPro;
using UnityEngine;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 炼金术士三技能「蜜汁饮剂」：
    /// 最多储存 4 次、不耗行动点、每 4 行动点恢复 1 次；点按消耗全部储存，
    /// 在地面放置一瓶 2×2 饮剂。瓶内平均分四层，每层用 4 种随机颜色中的一种纯色填充，
    /// 每消耗 1 次储存填一层并抽取一条食物词条；无论抽到什么，作为饮品始终能补充水分，价值恒为 0。
    /// </summary>
    internal static class HoneyBrew
    {
        internal const string ItemId = "nrcs_honey_brew";
        internal const string BaseSpriteKey = "nrcs_brew_bottle";
        internal const string DynamicPrefix = "nrcs_brewmix_";
        internal const string TraitTag = "nrcs_brew_traits";
        internal const string LayerTag = "nrcs_brew_layers";
        internal const string SeedTag = "nrcs_brew_seed";

        internal const int MaxLayers = 4;
        internal const int Kcal = 100;
        // 36×42 原图通过 PPU 缩到宽 28（约 28×33）显示，配合 2×2 占格。
        private const float SpritePpu = 128.5714f;

        // 鸡尾酒分层色板：每瓶按种子随机取其中 4 种不同颜色，每层纯色。
        private static readonly Color32[] CocktailPalette =
        {
            new Color32(224, 54, 54, 255),
            new Color32(242, 124, 40, 255),
            new Color32(244, 204, 64, 255),
            new Color32(132, 214, 72, 255),
            new Color32(48, 190, 120, 255),
            new Color32(54, 196, 214, 255),
            new Color32(64, 142, 236, 255),
            new Color32(132, 100, 230, 255),
            new Color32(214, 88, 196, 255),
            new Color32(240, 120, 152, 255),
            new Color32(180, 116, 64, 255),
            new Color32(232, 232, 232, 255)
        };

        internal static readonly string[] TraitNames =
        {
            "甜", "多汁", "高蛋白", "热乎", "美味", "冰镇",
            "冷冻", "奢侈", "咸", "油腻", "难以下咽"
        };

        private static Color32[] _basePixels;
        private static int _baseWidth;
        private static int _baseHeight;

        // 喝完/收到饮剂的单位，在头顶显示 (TДT) 1.5 秒。
        private const float KaomojiSeconds = 1.5f;
        private static readonly Dictionary<int, float> KaomojiUntil = new Dictionary<int, float>();
        internal static GameItem PendingItem;
        internal static bool PendingApplied;

        internal static void Reset()
        {
            KaomojiUntil.Clear();
            PendingItem = null;
            PendingApplied = false;
        }

        internal static void MarkKaomoji(int unitId)
        {
            KaomojiUntil[unitId] = Time.unscaledTime + KaomojiSeconds;
            ModEntry.Log("蜜汁饮剂：单位 " + unitId + " 头顶出现 (TДT) 1.5 秒。");
        }

        private static bool IsKaomojiActive(int unitId)
        {
            float until;
            if (!KaomojiUntil.TryGetValue(unitId, out until))
                return false;
            if (Time.unscaledTime >= until)
            {
                KaomojiUntil.Remove(unitId);
                return false;
            }
            return true;
        }

        // ---------- 技能施放 ----------

        internal static bool TryCast(Battle battle, ActiveSkillDefinition skill)
        {
            if (battle == null || battle.Player == null || skill == null)
                return false;

            int charges = RogueSkills.ChargesRemaining(skill);
            int layers = Math.Min(MaxLayers, Math.Max(0, charges));
            if (layers <= 0)
            {
                ModEntry.Log("蜜汁饮剂：没有可用储存次数。");
                return false;
            }

            GameItem bottle = CreateBottle(layers);
            if (bottle == null)
            {
                ModEntry.Log("蜜汁饮剂：生成饮剂失败。");
                return false;
            }

            bool placed = PlaceOnGround(bottle);
            if (!placed)
            {
                ModEntry.Log("蜜汁饮剂：地面放不下，未消耗储存次数。");
                return false;
            }

            RogueSkills.ConsumeCharges(skill, layers);
            ModEntry.Log("蜜汁饮剂：消耗全部 " + layers + " 次储存，在地面放置 2×2 饮剂，词条："
                + DescribeTraits(bottle) + "。");
            ModHelper.Delay(ModEntry.ModId, 0.02f, AlchemistSkills.RefreshBattleView);
            return true;
        }

        // ---------- 物品创建 ----------

        internal static GameItem CreateBaseItem()
        {
            GameItem item = ItemDirectory.CreateEmptyItem()
                .SetName("蜜汁饮剂")
                .SetSpriteAndShapeFromMod(ModEntry.ModId, BaseSpriteKey);
            // 贴图 36×42，占格固定为 2×2。
            item.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1, 1, 1 }, 2));
            item.shortDescription = "一瓶随机词条的炼金药剂，始终能补充水分。";
            item.flavorText = "炼金术士随手调配的饮剂，喝下去之前谁也不知道会中什么。";
            ZeroValue(item);
            item.SetGameItemType("FOOD");
            item.SetGameItemType("BREVAGE");
            FoodItemHelper.InitFoodItem(item, Kcal, isCanned: false);
            return item;
        }

        internal static GameItem CreateBottle(int layers)
        {
            layers = Mathf.Clamp(layers, 1, MaxLayers);
            GameItem item = ModHelper.SpawnItem(ItemId);
            if (item == null)
                return null;

            List<int> traits = new List<int>(layers);
            for (int i = 0; i < layers; i++)
                traits.Add(UnityEngine.Random.Range(0, TraitNames.Length));

            int seed = UnityEngine.Random.Range(1, int.MaxValue);
            string spriteKey = DynamicPrefix + seed + "_" + layers;
            EnsureSprite(spriteKey);

            item.SetSpriteAndShapeFromMod(ModEntry.ModId, spriteKey);
            item.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1, 1, 1 }, 2));
            ZeroValue(item);
            item.ModifyTag(LayerTag, state => state.Enable().SetInt(layers));
            item.ModifyTag(SeedTag, state => state.Enable().SetInt(seed));
            item.ModifyTag(TraitTag, state => state.Enable().SetString(string.Join(",", traits)));
            item.Validate();
            return item;
        }

        // 走 ModHelper 公开 API 放到地面，避免直接引用运行时 internal 的 GameBridge。
        private static bool PlaceOnGround(GameItem item)
        {
            try
            {
                ModHelper.MoveItemToAfterhours(item);
                return item.parentInventory != null;
            }
            catch (Exception ex)
            {
                ModEntry.Log("蜜汁饮剂：放置地面失败：" + ex.Message);
                return false;
            }
        }

        private static void ZeroValue(GameItem item)
        {
            item.unitValue = 0L;
            item.unitBaseValue = 0L;
            item.lateUnitValue = 0L;
            item.backupUnitValue = 0L;
        }

        internal static string DescribeTraits(GameItem item)
        {
            string raw = item != null ? item.ReadTagString(TraitTag) : "";
            if (string.IsNullOrEmpty(raw))
                return "无";
            List<string> names = new List<string>();
            foreach (string part in raw.Split(','))
            {
                if (!int.TryParse(part, out int trait) || trait < 0 || trait >= TraitNames.Length)
                    continue;
                names.Add(TraitNames[trait]);
            }
            return names.Count > 0 ? string.Join("、", names) : "无";
        }

        // ---------- 动态贴图：瓶内空像素按高度分四层，从下往上随机填色 ----------

        internal static void EnsureSprite(string key)
        {
            if (string.IsNullOrEmpty(key) || !key.StartsWith(DynamicPrefix, StringComparison.Ordinal))
                return;

            LoadedMod mod = FindMod();
            if (mod == null || mod.Sprites.ContainsKey(key))
                return;

            string rest = key.Substring(DynamicPrefix.Length);
            int sep = rest.IndexOf('_');
            if (sep <= 0)
                return;
            if (!int.TryParse(rest.Substring(0, sep), out int seed) || seed <= 0)
                return;
            if (!int.TryParse(rest.Substring(sep + 1), out int layers))
                return;
            layers = Mathf.Clamp(layers, 1, MaxLayers);

            if (!EnsureBasePixels(mod))
                return;

            Color32[] pixels = new Color32[_basePixels.Length];
            Array.Copy(_basePixels, pixels, _basePixels.Length);

            int width = _baseWidth;
            int height = _baseHeight;
            int x0 = width * 30 / 100;
            int x1 = width * 70 / 100;
            int y0 = height * 35 / 100;
            int y1 = height * 85 / 100;

            // 找出瓶身内部连续空像素所在的行（中间白色标签行不参与分层）。
            List<int> emptyRows = new List<int>();
            for (int y = y0; y < y1; y++)
            {
                int run = 0;
                int best = 0;
                for (int x = x0; x < x1; x++)
                {
                    if (GetTop(pixels, width, height, x, y).a == 0)
                    {
                        run++;
                        if (run > best)
                            best = run;
                    }
                    else
                    {
                        run = 0;
                    }
                }
                if (best >= 4)
                    emptyRows.Add(y);
            }
            if (emptyRows.Count == 0)
                return;

            int top = emptyRows[0];
            int bottom = emptyRows[emptyRows.Count - 1];
            int totalHeight = bottom - top + 1;
            int[] bounds = new int[5];
            for (int i = 0; i <= 4; i++)
                bounds[i] = top + Mathf.RoundToInt(i * totalHeight / 4f);

            System.Random rng = new System.Random(seed);
            // 随机取 4 种不同颜色，瓶底到瓶顶依次使用，形成鸡尾酒分层。
            int[] order = new int[CocktailPalette.Length];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;
            for (int i = order.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                int tmp = order[i];
                order[i] = order[j];
                order[j] = tmp;
            }

            for (int layer = 0; layer < layers; layer++)
            {
                // 从瓶底往上填：第 0 层用最下面一段。
                int band = 3 - layer;
                int from = bounds[band];
                int to = bounds[band + 1];
                Color32 color = CocktailPalette[order[layer % order.Length]];
                for (int y = from; y < to; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        if (GetTop(pixels, width, height, x, y).a != 0)
                            continue;
                        SetTop(pixels, width, height, x, y, color);
                    }
                }
            }

            // 地面物品图标按 2×2 占格左上角对齐绘制，而精灵显示尺寸小于 32×32 占格，
            // 且原图瓶身顶部没有透明留白，会整体显得偏左偏上。这里把瓶身内容在贴图画布内
            // 平移，使其映射到 2×2 占格正中。
            int minX = width, minY = height, maxX = -1, maxY = -1;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (GetTop(pixels, width, height, x, y).a == 0)
                        continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (maxX >= minX)
            {
                const float footprintPixels = 32f; // 2×2 格，每格 16 像素
                float displayScale = 100f / SpritePpu;
                float desiredCenter = footprintPixels * 0.5f / displayScale;
                float centerX = (minX + maxX + 1) * 0.5f;
                float centerY = (minY + maxY + 1) * 0.5f;
                int shiftX = Mathf.RoundToInt(desiredCenter - centerX);
                int shiftY = Mathf.RoundToInt(desiredCenter - centerY);
                if (shiftX != 0 || shiftY != 0)
                {
                    Color32[] shifted = new Color32[pixels.Length];
                    for (int y = 0; y < height; y++)
                    {
                        int ny = y + shiftY;
                        if (ny < 0 || ny >= height)
                            continue;
                        for (int x = 0; x < width; x++)
                        {
                            int nx = x + shiftX;
                            if (nx < 0 || nx >= width)
                                continue;
                            SetTop(shifted, width, height, nx, ny, GetTop(pixels, width, height, x, y));
                        }
                    }
                    pixels = shifted;
                }
            }

            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), SpritePpu);
            mod.Sprites[key] = sprite;
        }

        private static bool EnsureBasePixels(LoadedMod mod)
        {
            if (_basePixels != null)
                return true;
            if (!mod.Sprites.TryGetValue(BaseSpriteKey, out Sprite baseSprite) || baseSprite == null)
                return false;
            Texture2D texture = baseSprite.texture;
            if (texture == null)
                return false;
            try
            {
                _basePixels = texture.GetPixels32();
                _baseWidth = texture.width;
                _baseHeight = texture.height;
            }
            catch (Exception ex)
            {
                ModEntry.Log("蜜汁饮剂：读取瓶身贴图像素失败：" + ex.Message);
                _basePixels = null;
                return false;
            }
            return _basePixels != null && _basePixels.Length == _baseWidth * _baseHeight;
        }

        private static LoadedMod FindMod()
        {
            return ModLoader.Mods.Find(m => m != null && m.Manifest != null && m.Manifest.ID == ModEntry.ModId);
        }

        // 统一用“从上往下”的 y 坐标，便于按图片视觉高度分层。
        private static Color32 GetTop(Color32[] pixels, int width, int height, int x, int yTop)
        {
            return pixels[(height - 1 - yTop) * width + x];
        }

        private static void SetTop(Color32[] pixels, int width, int height, int x, int yTop, Color32 value)
        {
            pixels[(height - 1 - yTop) * width + x] = value;
        }

        // ---------- 词条效果：接入长夜原生食物词条系统 ----------

        internal static void ApplyTraits(GameItem item, RulesConfig cfg, ref FoodFx fx)
        {
            int baseJuice = item.GetItemSize() * cfg.DrinkMlPerCell;
            if (baseJuice <= 0)
                baseJuice = 374;
            // 不论抽到什么词条，作为饮品始终补充水分（长夜本体设定）。
            if (fx.Juice <= 0)
                fx.Juice = baseJuice;

            string raw = item.ReadTagString(TraitTag);
            if (string.IsNullOrEmpty(raw))
                return;
            foreach (string part in raw.Split(','))
            {
                if (!int.TryParse(part, out int trait))
                    continue;
                switch (trait)
                {
                    case 0:
                        fx.Sweet = true;
                        break;
                    case 1:
                        fx.Juice += baseJuice;
                        break;
                    case 2:
                        // Provisions 是 internal 类型，不直接调用；本物品固定 100 千卡。
                        fx.Heal = Math.Max(fx.Heal, FoodTraits.ProteinHeal(Kcal, cfg));
                        break;
                    case 3:
                        fx.Warm = true;
                        break;
                    case 4:
                        fx.Delicious = true;
                        break;
                    case 5:
                        fx.Chilled = true;
                        break;
                    case 6:
                        fx.Frozen = true;
                        break;
                    case 7:
                        fx.Luxury = true;
                        break;
                    case 8:
                        fx.Salty = true;
                        break;
                    case 9:
                        fx.Greasy = true;
                        break;
                    case 10:
                        fx.Unappetizing = true;
                        break;
                }
            }
        }

        // ---------- 头顶颜文字 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || battle == null || cell <= 0f || KaomojiUntil.Count == 0)
                return;
            DrawUnit(layer, battle.Player, originX, originY, cell);
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || ReferenceEquals(unit, battle.Player))
                    continue;
                DrawUnit(layer, unit, originX, originY, cell);
            }
        }

        private static void DrawUnit(RectTransform layer, Unit unit, float originX, float originY, float cell)
        {
            if (unit == null || !IsKaomojiActive(unit.Id) || BurnEffects.Incapacitated(unit))
                return;

            const float iconSize = 18f;
            const float iconGap = 2f;
            float px = originX + unit.Pos.X * cell;
            float py = originY + unit.Pos.Y * cell;
            float top = StatusEffects.HeadTop(unit, px, py, cell);
            int iconCount = unit.IsAlly ? 0 : StatusEffects.IconCountOf(unit.Id);
            float totalWidth = iconCount * iconSize + Math.Max(0, iconCount - 1) * iconGap;
            float startX = px + (cell - totalWidth) / 2f;
            float width = cell * 1.5f;
            // 与状态图标同一高度；若已有 debuff 图标则紧挨其右侧，避免重叠。
            float x = iconCount > 0 ? startX + totalWidth + 4f : px + (cell - width) / 2f;
            float y = top - iconSize - 2f;
            TextMeshProUGUI label = CharacterUi.Text(
                layer, x, y, width, iconSize, 13f, TextAlignmentOptions.Center,
                new Color(1f, 0.95f, 0.65f, 1f), "(TДT)");
            label.gameObject.name = "nrcs_honey_kaomoji";
            label.enableWordWrapping = false;
            label.outlineWidth = 0.25f;
            label.outlineColor = Color.black;
        }
    }

    // 记录“双击的是蜜汁饮剂”，供战斗动作结算时判断是自己喝还是送给敌人。
    internal static class HoneyBrewEatOrDrinkPatch
    {
        private static void Prefix(GameItem item)
        {
            HoneyBrew.PendingApplied = false;
            HoneyBrew.PendingItem = item != null && item.identifier == HoneyBrew.ItemId ? item : null;
        }

        private static void Postfix()
        {
            HoneyBrew.PendingItem = null;
            HoneyBrew.PendingApplied = false;
        }
    }

    // 自己喝（Eat）或给予敌人（Give）成功后，在对应角色头顶标记颜文字。
    internal static class HoneyBrewConsumePatch
    {
        private static void Postfix(Battle __instance, BattleAction a, bool __result)
        {
            if (!__result || HoneyBrew.PendingItem == null || HoneyBrew.PendingApplied)
                return;

            if (a.Type == ActionType.Eat)
            {
                HoneyBrew.PendingApplied = true;
                Unit actor = __instance.ActorOf(a);
                Unit target = actor ?? __instance.Player;
                if (target != null)
                    HoneyBrew.MarkKaomoji(target.Id);
            }
            else if (a.Type == ActionType.Give)
            {
                HoneyBrew.PendingApplied = true;
                Unit target = __instance.Find(a.TargetId);
                if (target != null)
                    HoneyBrew.MarkKaomoji(target.Id);
            }
        }
    }

    // 饮剂的词条在长夜原生 Provisions.Fx 上追加，消耗与提示框都会自然走原版食物逻辑。
    internal static class HoneyBrewFxPatch
    {
        private static void Postfix(GameItem item, RulesConfig cfg, ref FoodFx __result)
        {
            if (item == null || item.identifier != HoneyBrew.ItemId)
                return;
            HoneyBrew.ApplyTraits(item, cfg, ref __result);
        }
    }

    // 价值恒为 0。
    [HarmonyPatch("GameItem", "GetBaseValue")]
    internal static class HoneyBrewBaseValuePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("GameItem:GetBaseValue", () => typeof(GameItem).GetMethod("GetBaseValue", PatchGuard.AnyMethod));
        }
        private static void Postfix(GameItem __instance, ref long __result)
        {
            if (__instance != null && __instance.identifier == HoneyBrew.ItemId)
                __result = 0L;
        }
    }

    [HarmonyPatch("GameItem", "GetValue")]
    internal static class HoneyBrewValuePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("GameItem:GetValue", () => typeof(GameItem).GetMethod("GetValue", PatchGuard.AnyMethod));
        }
        private static void Postfix(GameItem __instance, ref long __result)
        {
            if (__instance != null && __instance.identifier == HoneyBrew.ItemId)
                __result = 0L;
        }
    }

    // 读档后动态贴图字典不会保留，按 spritePath 里的种子和层数重新生成。
    [HarmonyPatch("GameItemElement", "ResolveSpriteByName")]
    internal static class HoneyBrewSpritePatch
    {

        [HarmonyPrepare]
        private static bool Prepare()
        {
            return PatchGuard.Check("GameItemElement:ResolveSpriteByName", () => typeof(GameItemElement).GetMethod("ResolveSpriteByName", PatchGuard.AnyMethod));
        }
        private static void Prefix(string name)
        {
            if (!string.IsNullOrEmpty(name) && name.StartsWith(HoneyBrew.DynamicPrefix, StringComparison.Ordinal))
                HoneyBrew.EnsureSprite(name);
        }
    }
}
