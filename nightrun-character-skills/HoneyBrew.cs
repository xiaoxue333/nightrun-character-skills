using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NightRun.Rules;
using UnityEngine;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 炼金术士三技能「蜜汁饮剂」：
    /// 最多储存 4 次、不耗行动点、每 4 行动点恢复 1 次；点按消耗全部储存，
    /// 在地面放置一瓶 1×2 饮剂。每消耗 1 次储存，瓶内从下往上填充一层随机色格，
    /// 并从全部食物词条中随机抽取一条；无论抽到什么，作为饮品始终能补充水分，价值恒为 0。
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

        internal static readonly string[] TraitNames =
        {
            "甜", "多汁", "高蛋白", "热乎", "美味", "冰镇",
            "冷冻", "奢侈", "咸", "油腻", "难以下咽"
        };

        private static Color32[] _basePixels;
        private static int _baseWidth;
        private static int _baseHeight;
        private static MethodInfo _placeOnGround;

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
            ModEntry.Log("蜜汁饮剂：消耗全部 " + layers + " 次储存，在地面放置 1×2 饮剂，词条："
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
            // 贴图 36×42，占格固定为 1×2。
            item.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1 }, 1));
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
            item.SetShape(new GridShapeBuilder().SetData(new byte[] { 1, 1 }, 1));
            ZeroValue(item);
            item.ModifyTag(LayerTag, state => state.Enable().SetInt(layers));
            item.ModifyTag(SeedTag, state => state.Enable().SetInt(seed));
            item.ModifyTag(TraitTag, state => state.Enable().SetString(string.Join(",", traits)));
            item.Validate();
            return item;
        }

        // NightRun.GameBridge 在运行时是 internal 类型，必须反射调用，不能直接引用。
        private static bool PlaceOnGround(GameItem item)
        {
            try
            {
                if (_placeOnGround == null)
                {
                    Type bridge = Type.GetType("NightRun.GameBridge, NightRun") ?? AccessTools.TypeByName("NightRun.GameBridge");
                    if (bridge != null)
                        _placeOnGround = bridge.GetMethod("PlaceOnGround", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                }
                if (_placeOnGround == null)
                {
                    ModEntry.Log("蜜汁饮剂：找不到 GameBridge.PlaceOnGround。");
                    return false;
                }
                object result = _placeOnGround.Invoke(null, new object[] { item });
                return result is bool placed && placed;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                ModEntry.Log("蜜汁饮剂：放置地面失败：" + inner.Message);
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
            for (int layer = 0; layer < layers; layer++)
            {
                // 从瓶底往上填：第 0 层用最下面一段。
                int band = 3 - layer;
                int from = bounds[band];
                int to = bounds[band + 1];
                for (int y = from; y < to; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        if (GetTop(pixels, width, height, x, y).a != 0)
                            continue;
                        float hue = (float)rng.NextDouble();
                        float sat = 0.55f + (float)rng.NextDouble() * 0.45f;
                        float val = 0.70f + (float)rng.NextDouble() * 0.30f;
                        Color color = Color.HSVToRGB(hue, sat, val);
                        Color32 cell = new Color32(
                            (byte)Mathf.Clamp(Mathf.RoundToInt(color.r * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(color.g * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(color.b * 255f), 0, 255),
                            255);
                        SetTop(pixels, width, height, x, y, cell);
                    }
                }
            }

            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 100f);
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
    }

    // 饮剂的词条在长夜原生 Provisions.Fx 上追加，消耗与提示框都会自然走原版食物逻辑。
    [HarmonyPatch("NightRun.Provisions", "Fx")]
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
        private static void Postfix(GameItem __instance, ref long __result)
        {
            if (__instance != null && __instance.identifier == HoneyBrew.ItemId)
                __result = 0L;
        }
    }

    [HarmonyPatch("GameItem", "GetValue")]
    internal static class HoneyBrewValuePatch
    {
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
        private static void Prefix(string name)
        {
            if (!string.IsNullOrEmpty(name) && name.StartsWith(HoneyBrew.DynamicPrefix, StringComparison.Ordinal))
                HoneyBrew.EnsureSprite(name);
        }
    }
}
