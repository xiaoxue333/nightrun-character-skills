using System;
using System.Reflection;
using HarmonyLib;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 圣骑士一技能「能量护盾」：
    /// 0 行动点施放、立即生效、持续 4 行动点（与影遁共用 SkillRuntime 的 AP 时钟），
    /// 结束后进入 10 行动点冷却（总周期 14 行动点）。
    /// 护盾以角色所在格为锚点、占 2×2 并跟随角色移动；期间自身免疫任何伤害与新施加的负面效果，
    /// 不清理已有负面，也不保护队友与敌人。无音效。
    /// </summary>
    internal static class PaladinSkills
    {
        internal const string SkillId = "paladin_skill1";

        // 出现时由小到大的展开动画、结束时收缩淡出（秒，不受时停影响）。
        private const float ExpandSeconds = 0.24f;
        private const float FadeSeconds = 0.2f;
        private const float BreathPeriod = 2.4f;

        private static bool _active;
        private static float _startAt;
        private static bool _fading;
        private static float _fadeAt;
        private static Sprite _sprite;

        // ── 吸收升级 ──
        // 护盾期间被吸收掉的伤害会累积：第 1 级需 10 点，之后每级需求 +10（累计 10/30/60/100…），
        // 每级削减本技能 5% 冷却，最多 10 级（-50%，10 → 5 行动点）。
        // 累积与等级按「夜行」记账：同一场夜行内可能打多场战斗，战斗之间保留、重新开盾也不清零，
        // 只有到了新的夜行（RunSession.Arrive 换了 _trip 对象）才归零。
        private const int MaxLevel = 10;
        private static int _absorbed;
        private static int _level;

        // 夜行标记：直接用 RunSession 的 _trip 对象引用比对，避免依赖任何事件或补丁。
        private static object _runToken;
        private static FieldInfo _runTokenField;
        private static bool _runTokenProbed;

        internal static int Level => _level;
        internal static int Absorbed => _absorbed;

        // 升到下一级所需的累计吸收量：10 × n(n+1)/2。
        private static int Threshold(int level)
        {
            return 10 * level * (level + 1) / 2;
        }

        // 进入一场战斗：收起护盾的临场状态；吸收累积只在换了一场夜行时才清零。
        internal static void Reset()
        {
            _active = false;
            _startAt = 0f;
            _fading = false;
            _fadeAt = 0f;
            SyncRunScope();
        }

        private static void SyncRunScope()
        {
            object token = RunToken();
            if (token == null)
            {
                // 取不到夜行标记时退回旧行为：每场战斗清零，至少不会跨夜行残留。
                _absorbed = 0;
                _level = 0;
                return;
            }

            if (ReferenceEquals(token, _runToken))
                return;

            _runToken = token;
            _absorbed = 0;
            _level = 0;
            ModEntry.Log("能量护盾：新的夜行，吸收与等级清零。");
        }

        private static object RunToken()
        {
            if (!_runTokenProbed)
            {
                _runTokenProbed = true;
                try
                {
                    _runTokenField = typeof(NightRun.RunSession).GetField("_trip",
                        BindingFlags.Static | BindingFlags.NonPublic);
                }
                catch (Exception ex)
                {
                    ModEntry.Log("能量护盾：读取夜行标记失败：" + ex.Message);
                }
            }

            if (_runTokenField == null)
                return null;

            try
            {
                return _runTokenField.GetValue(null);
            }
            catch (Exception ex)
            {
                ModEntry.Log("能量护盾：读取夜行标记失败：" + ex.Message);
                _runTokenField = null;
                return null;
            }
        }

        // ---------- 生命周期（由 SkillRuntime 驱动） ----------

        internal static void OnActiveStart(ActiveSkillDefinition skill)
        {
            if (skill == null || skill.Id != SkillId)
                return;

            _active = true;
            _startAt = Time.unscaledTime;
            _fading = false;
            _fadeAt = 0f;
            ModEntry.Log("能量护盾：护盾展开，持续 " + skill.DurationAp + " 行动点，期间免疫伤害与新增负面。");
        }

        internal static void OnActiveEnd(ActiveSkillDefinition skill)
        {
            if (skill == null || skill.Id != SkillId || !_active)
                return;

            _active = false;
            _fading = true;
            _fadeAt = Time.unscaledTime;
            ModEntry.Log("能量护盾：护盾收起，进入 " + skill.CooldownAp + " 行动点冷却。");
        }

        // 只保护自己：目标必须是当前战斗的玩家，且护盾正在生效。
        internal static bool Protects(Unit unit)
        {
            if (!_active || unit == null)
                return false;

            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null)
                return false;
            return unit.Id == battle.Player.Id;
        }

        // 护盾吸收到的伤害量记账（攻击命中的免疫分支与非攻击通道掉血都会调这里）。
        internal static void OnAbsorb(int amount)
        {
            if (!_active || amount <= 0)
                return;

            _absorbed += amount;
            while (_level < MaxLevel && _absorbed >= Threshold(_level + 1))
            {
                _level++;
                ModEntry.Log("能量护盾：吸收达 " + _absorbed + " 点，提升至 Lv." + _level
                    + "，本技能冷却 -" + (_level * 5) + "%。");
            }
        }

        // 按吸收等级削减本技能冷却（每级 -5%，最多 -50%；向下取整且至少 1 行动点）。
        internal static int AdjustCooldown(ActiveSkillDefinition skill, int baseAp)
        {
            if (skill == null || skill.Id != SkillId || baseAp <= 0 || _level <= 0)
                return baseAp;

            int cut = baseAp * _level * 5 / 100;
            return Math.Max(1, baseAp - cut);
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;
            if (!_active && !_fading)
                return;

            try
            {
                Unit player = battle != null ? battle.Player : null;
                if (player == null)
                    return;

                float now = Time.unscaledTime;
                float scale;
                float alpha;
                if (_active)
                {
                    // 展开：0.45 倍放大到 1 倍并同时淡入，三次缓出收尾。
                    float t = ExpandSeconds <= 0f ? 1f : Mathf.Clamp01((now - _startAt) / ExpandSeconds);
                    float eased = 1f - (1f - t) * (1f - t) * (1f - t);
                    scale = Mathf.Lerp(0.45f, 1f, eased);
                    alpha = Mathf.Lerp(0f, 1f, eased);

                    // 展开完成后轻微呼吸，避免完全静止看起来像一张死贴图。
                    float breath = Mathf.Sin(now * (Mathf.PI * 2f / BreathPeriod));
                    scale += 0.012f * breath;
                    alpha *= 1f - 0.08f * breath;
                }
                else
                {
                    // 收起：由 1 倍收缩到 0.62 倍并淡出。
                    float t = Mathf.Clamp01((now - _fadeAt) / FadeSeconds);
                    if (t >= 1f)
                    {
                        _fading = false;
                        return;
                    }
                    scale = Mathf.Lerp(1f, 0.62f, t);
                    alpha = 1f - t;
                }

                // 锚点是角色所在格：2×2 的方形以该格中心为中心，随角色走位逐帧跟随。
                float size = cell * 2f * scale;
                float cx = originX + (player.Pos.X + 0.5f) * cell;
                float cy = originY + (player.Pos.Y + 0.5f) * cell;

                Image image = CharacterUi.Box(layer, cx - size * 0.5f, cy - size * 0.5f, size, size,
                    new Color(1f, 1f, 1f, Mathf.Clamp01(alpha)));
                image.gameObject.name = "nrcs_paladin_shield";
                image.raycastTarget = false;

                Sprite sprite = ShieldSprite();
                if (sprite != null)
                {
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                else
                {
                    // 贴图缺失时退回淡蓝方块，至少保证范围可读。
                    image.color = new Color(0.62f, 0.85f, 1f, Mathf.Clamp01(alpha) * 0.45f);
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("能量护盾绘制失败：" + ex.Message);
            }
        }

        private static Sprite ShieldSprite()
        {
            if (_sprite != null)
                return _sprite;

            // 优先用局内护盾环（中心透明，罩在角色身上不挡人）；缺失时退回能量护盾.png 的整张图。
            // 贴图可能在首次绘制时还没被模组加载器登记，取不到就下一帧再试。
            Sprite ring = CharacterUi.LoadSprite(ModEntry.ModId + ":nrcs_shield_paladin_ring");
            if (ring == null)
                return CharacterUi.LoadSprite(ModEntry.ModId + ":nrcs_shield_paladin");

            try
            {
                // 像素贴图放大时保持锐利边缘。
                ring.texture.filterMode = FilterMode.Point;
                ring.texture.Apply(false, false);
            }
            catch (Exception ex)
            {
                ModEntry.Log("能量护盾贴图采样模式设置失败：" + ex.Message);
            }
            _sprite = ring;
            return _sprite;
        }
    }

    // 非攻击通道的掉血（流血跳伤、环境伤害等统一走 Battle.LoseHp）：护盾生效时把伤害归零。
    internal static class PaladinLoseHpPatch
    {
        private static void Prefix(Unit t, ref int n)
        {
            if (n <= 0)
                return;
            // 精灵专注射击：瞄准期间藤蔓把一次非攻击掉血（流血跳伤/环境）完全挡掉。
            if (ElfSkills.TryBlockDamage(t, n, "流血/环境"))
            {
                n = 0;
                return;
            }
            if (!PaladinSkills.Protects(t))
                return;
            PaladinSkills.OnAbsorb(n);
            ModEntry.Log("能量护盾：吸收 " + n + " 点伤害。");
            n = 0;
        }
    }

    // 流血：护盾生效时不再新附着。
    internal static class PaladinBleedPatch
    {
        private static bool Prefix(Unit u)
        {
            if (!PaladinSkills.Protects(u))
                return true;
            ModEntry.Log("能量护盾：免疫流血。");
            return false;
        }
    }

    // 压制层数（带弹压制，削减移动格 = 减速）：护盾生效时不再叠加。
    internal static class PaladinSuppressLayerPatch
    {
        private static bool Prefix(Unit u)
        {
            if (!PaladinSkills.Protects(u))
                return true;
            ModEntry.Log("能量护盾：免疫压制减速。");
            return false;
        }
    }

    // 压制回合（盟友/玩家被压制而行动点受损）：护盾生效时不生效。
    internal static class PaladinSuppressApPatch
    {
        private static bool Prefix(Unit u)
        {
            if (!PaladinSkills.Protects(u))
                return true;
            ModEntry.Log("能量护盾：免疫行动点压制。");
            return false;
        }
    }

    // 闪光眩晕：护盾生效时不再施加。
    internal static class PaladinFlashStunPatch
    {
        private static bool Prefix(Unit t)
        {
            if (!PaladinSkills.Protects(t))
                return true;
            ModEntry.Log("能量护盾：免疫闪光眩晕。");
            return false;
        }
    }

    // 撞击眩晕：护盾生效时不再施加。
    internal static class PaladinSlamStunPatch
    {
        private static bool Prefix(Unit t)
        {
            if (!PaladinSkills.Protects(t))
                return true;
            ModEntry.Log("能量护盾：免疫撞击眩晕。");
            return false;
        }
    }

    // 疼痛（必中但不造成伤害的攻击附加）：护盾生效时把数值归零。
    internal static class PaladinPainPatch
    {
        private static void Prefix(Unit t, ref int n)
        {
            if (n <= 0 || !PaladinSkills.Protects(t))
                return;
            n = 0;
        }
    }
}
