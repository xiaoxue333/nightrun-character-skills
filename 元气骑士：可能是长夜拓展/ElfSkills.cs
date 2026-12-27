using System;
using System.Collections.Generic;
using System.Reflection;
using NightRun.Rules;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 精灵一技能「专注射击」：
    /// 0 行动点、可储存 3 支魔法箭（每 5 行动点恢复 1 支）。点按进入瞄准状态，
    /// 脚底生成精灵藤蔓（缠脚不可移动）、立绘换成弓箭；瞄准期间对未被掩体遮挡的敌人命中率 100%。
    /// 瞄准时点击任意未被掩体遮挡的格子（或敌人）射出魔法箭：8 点基础伤害、25% 暴击，
    /// 命中敌人/障碍物立即爆炸，产生 3×3 绿色能量波（范围内敌人各 4 点，与混沌打击同口径）。
    /// 没有存箭时点击交回原版开枪（同样享受 100% 命中）；再次点按技能退出瞄准，不进冷却。
    /// </summary>
    internal static class ElfSkills
    {
        internal const string SkillId = "elf_skill1";

        private const int ArrowDamage = 8;
        private const int ArrowCritPermille = 250;
        private const int WaveDamage = 4;        // 箭伤 50%，与混沌打击绿色能量波一致
        private const float ArrowSpeed = 16f;    // 格 / 秒
        private const float WaveLife = 0.45f;

        private sealed class Arrow
        {
            public float X;
            public float Y;
            public float Dx;
            public float Dy;
            public float Left;   // 剩余距离（格）
            public Pos Target;
        }

        private sealed class Wave
        {
            public Pos Center;
            public float Start;
        }

        private static bool _aiming;
        private static bool _vineUsed;   // 藤蔓是否已被这一次伤害打掉
        private static ActiveSkillDefinition _skill;
        private static float _lastPoll;
        private static readonly List<Arrow> Arrows = new List<Arrow>();
        private static readonly List<Wave> Waves = new List<Wave>();

        // 瞄准点：跟随鼠标悬停格（自瞄），点击射箭后保留最后落点，退出技能时朝它自动补射。
        private static bool _hasAim;
        private static Pos _aimCell;
        private static FieldInfo _hoverXField;
        private static FieldInfo _hoverYField;
        private static Image _bowImage;   // 当前帧的弓，Poll 每帧改它的旋转实现"跟手转向"
        private static bool _bowFlip;
        private static float _vineBreakUntil;   // 藤蔓被打掉后的提示截止时间

        internal static bool Aiming => _aiming;
        internal static bool HasAim => _hasAim;

        internal static void Reset()
        {
            _aiming = false;
            _vineUsed = false;
            _skill = null;
            _lastPoll = 0f;
            _hasAim = false;
            _bowImage = null;
            _vineBreakUntil = 0f;
            Arrows.Clear();
            Waves.Clear();
        }

        // ---------- 技能开关 ----------

        internal static bool TryActivate(Battle battle, ActiveSkillDefinition skill)
        {
            if (battle == null || battle.Player == null || skill == null)
                return false;

            _skill = skill;
            if (_aiming)
            {
                _aiming = false;
                ModEntry.Log("专注射击：退出瞄准状态。");
                RogueSkills.ForceViewRebuild();
                return true;
            }

            _aiming = true;
            _vineUsed = false;
            int left = RogueSkills.ChargesRemaining(skill);
            ModEntry.Log(left > 0
                ? "专注射击：进入瞄准状态，魔法箭 " + left + "/" + skill.Charges + "。"
                : "专注射击：进入瞄准状态（没有魔法箭，仅普通攻击命中率 100%）。");
            RogueSkills.ForceViewRebuild();
            return true;
        }

        // 藤蔓：瞄准期间可完全抵挡一次伤害（攻击、流血、环境等任意来源都算一次）。
        internal static bool TryBlockDamage(Unit target, int amount, string source)
        {
            if (!_aiming || _vineUsed || target == null)
                return false;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null || target.Id != battle.Player.Id)
                return false;

            _vineUsed = true;
            _vineBreakUntil = Time.unscaledTime + 1.2f;
            ModEntry.Log("专注射击：藤蔓抵挡 " + amount + " 点" + source + "伤害后枯萎。");
            return true;
        }

        // 瞄准状态下要拦下的动作：一切"先移动再打"的动作（移动/冲锋/冲刺）。
        // 冲锋的落点是目标旁边的格子，不一定离玩家很远，所以必须整类拦下；
        // 近战因此只能走原版的 Melee（自身周围 8 格），不能靠冲锋贴到远处敌人身上。
        internal static bool BlocksAction(ActionType type)
        {
            if (!_aiming)
                return false;
            return type == ActionType.Move || type == ActionType.Charge || type == ActionType.Sprint;
        }

        // 瞄准状态下击杀敌人：藤蔓立即重新生长，恢复一次抵挡。
        internal static void OnEnemyKilled()
        {
            if (!_aiming || !_vineUsed)
                return;
            _vineUsed = false;
            ModEntry.Log("专注射击：击杀敌人，藤蔓重新生长。");
        }

        private static ActiveSkillDefinition CurrentSkill()
        {
            if (_skill != null)
                return _skill;
            foreach (CharacterDefinition character in CharacterCatalog.Characters)
            {
                foreach (ActiveSkillDefinition skill in character.Skills)
                {
                    if (skill.Id == SkillId)
                    {
                        _skill = skill;
                        return skill;
                    }
                }
            }
            return null;
        }

        // ---------- 点击选格射箭 ----------

        // 由 RogueLandingClickPatch 在 OnCellClick 之前调用；返回 true 表示已处理，阻止原版。
        internal static bool TryHandleCellClick(Battle battle, int x, int y, bool right)
        {
            if (!_aiming || battle == null || battle.Player == null)
                return false;

            if (right)
            {
                ModEntry.Log("专注射击：右键不射箭，再点技能可退出瞄准。");
                return true;
            }

            ActiveSkillDefinition skill = CurrentSkill();
            if (skill == null || RogueSkills.ChargesRemaining(skill) <= 0)
                return false; // 没有魔法箭：交回原版开枪（命中率已 100%）

            TryShootAt(battle, new Pos(x, y));
            return true;
        }

        internal static bool TryShootAt(Battle battle, Pos cell)
        {
            Unit player = battle != null ? battle.Player : null;
            if (player == null)
                return false;

            if (!battle.Grid.InBounds(cell))
            {
                ModEntry.Log("专注射击：落点超出战场。");
                return false;
            }
            // 落点允许是不可走的格子（箭飞到那里会撞障碍爆炸），只要求没有掩体遮挡。
            if (battle.CoverAgainst(player.Pos, cell))
            {
                ModEntry.Log("专注射击：该格被掩体遮挡，无法作为落点。");
                return false;
            }

            ActiveSkillDefinition skill = CurrentSkill();
            if (skill == null || RogueSkills.ChargesRemaining(skill) <= 0)
            {
                ModEntry.Log("专注射击：没有可用的魔法箭。");
                return false;
            }
            RogueSkills.ConsumeCharges(skill, 1);

            float sx = player.Pos.X + 0.5f;
            float sy = player.Pos.Y + 0.5f;
            float dx = cell.X + 0.5f - sx;
            float dy = cell.Y + 0.5f - sy;
            float dist = Mathf.Sqrt(dx * dx + dy * dy);
            if (dist < 0.01f)
            {
                dx = 1f;
                dy = 0f;
                dist = 1f;
            }

            Arrows.Add(new Arrow
            {
                X = sx,
                Y = sy,
                Dx = dx / dist,
                Dy = dy / dist,
                Left = dist,
                Target = cell
            });

            _hasAim = true;
            _aimCell = cell;
            ModEntry.Log("专注射击：射出魔法箭 → (" + cell.X + "," + cell.Y + ")，剩余 "
                + RogueSkills.ChargesRemaining(skill) + "/" + skill.Charges + "。");
            return true;
        }

        // 读原版的鼠标悬停格（BattleView 私有静态 _hoverX/_hoverY），用作自瞄方向。
        internal static bool TryReadHover(out Pos cell)
        {
            cell = default;
            try
            {
                if (_hoverXField == null || _hoverYField == null)
                {
                    const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
                    _hoverXField = typeof(NightRun.BattleView).GetField("_hoverX", flags);
                    _hoverYField = typeof(NightRun.BattleView).GetField("_hoverY", flags);
                }
                if (_hoverXField == null || _hoverYField == null)
                    return false;

                int x = (int)_hoverXField.GetValue(null);
                int y = (int)_hoverYField.GetValue(null);
                if (x < 0 || y < 0)
                    return false;

                cell = new Pos(x, y);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ---------- 箭矢飞行（每帧驱动） ----------

        internal static void Poll()
        {
            float now = Time.unscaledTime;
            float dt = _lastPoll > 0f ? Mathf.Clamp(now - _lastPoll, 0f, 0.1f) : 0f;
            _lastPoll = now;

            for (int i = Waves.Count - 1; i >= 0; i--)
            {
                if (now - Waves[i].Start >= WaveLife)
                    Waves.RemoveAt(i);
            }

            // 自瞄：瞄准状态下鼠标悬停到哪个格，弓和红线就指向哪里。
            if (_aiming)
            {
                Pos hover;
                if (TryReadHover(out hover))
                {
                    _hasAim = true;
                    _aimCell = hover;
                }

                // 每帧刷新弓的朝向，跟随指针实时转动（不依赖立绘重建）。
                if (_bowImage != null)
                    ApplyBowRotation(_bowImage);
            }

            if (Arrows.Count == 0 || dt <= 0f)
                return;

            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.IsOver)
            {
                Arrows.Clear();
                return;
            }

            try
            {
                for (int i = Arrows.Count - 1; i >= 0; i--)
                {
                    Arrow arrow = Arrows[i];
                    float step = Mathf.Min(ArrowSpeed * dt, arrow.Left);
                    arrow.X += arrow.Dx * step;
                    arrow.Y += arrow.Dy * step;
                    arrow.Left -= step;

                    Pos at = new Pos(Mathf.FloorToInt(arrow.X), Mathf.FloorToInt(arrow.Y));
                    Unit hit = null;
                    if (!battle.Grid.InBounds(at) || !battle.Grid.Walkable(at))
                    {
                        // 撞到障碍物（含关着的房门）立即爆炸。
                        Pos center = new Pos(at.X, at.Y);
                        Arrows.RemoveAt(i);
                        Explode(battle, center, null);
                        continue;
                    }

                    hit = battle.UnitAt(at);
                    if (hit != null && (hit.IsAlly || BurnEffects.Incapacitated(hit)))
                        hit = null;

                    if (hit != null)
                    {
                        Arrows.RemoveAt(i);
                        Explode(battle, hit.Pos, hit);
                        continue;
                    }

                    if (arrow.Left <= 0.001f)
                    {
                        Arrows.RemoveAt(i);
                        Explode(battle, arrow.Target, null);
                    }
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("专注射击：箭矢飞行结算失败：" + ex.Message);
                Arrows.Clear();
            }
        }

        private static void Explode(Battle battle, Pos center, Unit hit)
        {
            if (hit != null && hit.Hp > 0)
            {
                int dmg = ArrowDamage;
                bool crit = UnityEngine.Random.Range(0, 1000) < ArrowCritPermille;
                if (crit)
                    dmg *= 2;
                RogueSkills.DirectHit(battle, hit, dmg);
                ModEntry.Log("专注射击：魔法箭命中 " + hit.Id + "，" + dmg + " 点"
                    + (crit ? "（暴击）" : string.Empty) + "伤害。");
            }

            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || unit.Hp <= 0 || BurnEffects.Incapacitated(unit))
                    continue;
                if (Math.Abs(unit.Pos.X - center.X) > 1 || Math.Abs(unit.Pos.Y - center.Y) > 1)
                    continue;
                RogueSkills.DirectHit(battle, unit, WaveDamage);
                ModEntry.Log("专注射击：绿色能量波命中 " + unit.Id + "，" + WaveDamage + " 点伤害。");
            }

            RogueSkills.RequestPlaybackFlush();
            Waves.Add(new Wave { Center = center, Start = Time.unscaledTime });
            BurnEffects.SpawnExplosion(center, 1.4f);
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                if (_aiming && !_vineUsed && battle != null && battle.Player != null)
                    DrawVine(layer, battle.Player, originX, originY, cell);
                if (_aiming)
                    DrawVineBreakText(layer, battle, originX, originY, cell);
                if (_aiming && HasArrows())
                    DrawAimLine(layer, battle, originX, originY, cell);
                DrawArrows(layer, originX, originY, cell);
                DrawWaves(layer, originX, originY, cell);
            }
            catch (Exception ex)
            {
                ModEntry.Log("专注射击绘制失败：" + ex.Message);
            }
        }

        private static bool HasArrows()
        {
            ActiveSkillDefinition skill = CurrentSkill();
            return skill != null && RogueSkills.ChargesRemaining(skill) > 0;
        }

        // 红色瞄准线：从角色中心指向当前瞄准格，直观显示箭会飞向哪里。
        private static void DrawAimLine(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (battle == null || battle.Player == null || !_hasAim)
                return;
            Unit player = battle.Player;
            if (_aimCell.X == player.Pos.X && _aimCell.Y == player.Pos.Y)
                return;

            float x1 = originX + (player.Pos.X + 0.5f) * cell;
            float y1 = originY + (player.Pos.Y + 0.5f) * cell;
            float x2 = originX + (_aimCell.X + 0.5f) * cell;
            float y2 = originY + (_aimCell.Y + 0.5f) * cell;
            float dx = x2 - x1;
            float dy = y2 - y1;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 1f)
                return;

            // 矩形以「角色中心 → 瞄准格中心」的中点为锚，旋转后正好覆盖这段距离；
            // 若锚在起点会让线整体向目标方向偏移半个长度。
            float cx = (x1 + x2) * 0.5f;
            float cy = (y1 + y2) * 0.5f;
            const float width = 2.5f;
            Image image = CharacterUi.Box(layer, cx - len * 0.5f, cy - width * 0.5f, len, width,
                new Color(1f, 0.25f, 0.25f, 0.75f));
            image.gameObject.name = "nrcs_elf_aimline";
            image.raycastTarget = false;

            RectTransform rt = image.rectTransform;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(cx, -cy);
            rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(-dy, dx) * Mathf.Rad2Deg);
        }

        private static void DrawVine(RectTransform layer, Unit player, float originX, float originY, float cell)
        {
            Sprite vine = RogueSkills.LoadFx("nrcs_elf_vine");
            float w = cell * 1.15f;
            float h = vine != null ? w * (vine.rect.height / vine.rect.width) : cell * 0.4f;
            float x = originX + (player.Pos.X + 0.5f) * cell - w * 0.5f;
            float y = originY + (player.Pos.Y + 1f) * cell - h * 0.92f;
            Image image = CharacterUi.Box(layer, x, y, w, h, Color.white);
            image.gameObject.name = "nrcs_elf_vine";
            image.raycastTarget = false;
            if (vine != null)
            {
                image.sprite = vine;
                image.preserveAspect = true;
            }
            else
            {
                image.color = new Color(0.35f, 0.75f, 0.35f, 0.85f);
            }
        }

        private static void DrawArrows(RectTransform layer, float originX, float originY, float cell)
        {
            if (Arrows.Count == 0)
                return;

            Sprite sprite = RogueSkills.LoadFx("nrcs_elf_arrow");
            float w = cell * 0.95f;
            float h = sprite != null ? w * (sprite.rect.height / sprite.rect.width) : cell * 0.3f;

            for (int i = 0; i < Arrows.Count; i++)
            {
                Arrow arrow = Arrows[i];
                float cx = originX + arrow.X * cell;
                float cy = originY + arrow.Y * cell;
                Image image = CharacterUi.Box(layer, cx - w * 0.5f, cy - h * 0.5f, w, h, Color.white);
                image.gameObject.name = "nrcs_elf_arrow";
                image.raycastTarget = false;
                if (sprite != null)
                {
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                else
                {
                    image.color = new Color(0.45f, 1f, 0.5f);
                }

                RectTransform rt = image.rectTransform;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(cx, -cy);
                bool mirror = arrow.Dx < 0f;
                float angle = Mathf.Atan2(-arrow.Dy, arrow.Dx) * Mathf.Rad2Deg;
                if (mirror)
                    angle -= 180f;
                rt.localRotation = Quaternion.Euler(0f, 0f, angle);
                rt.localScale = new Vector3(mirror ? -1f : 1f, 1f, 1f);
            }
        }

        private static void DrawWaves(RectTransform layer, float originX, float originY, float cell)
        {
            if (Waves.Count == 0)
                return;

            Sprite ring = RogueSkills.LoadFx("nrcs_fx_ring");
            float now = Time.unscaledTime;
            for (int i = 0; i < Waves.Count; i++)
            {
                Wave wave = Waves[i];
                float t = (now - wave.Start) / WaveLife;
                if (t <= 0f || t >= 1f)
                    continue;

                float radius = cell * (0.55f + 1.1f * t);
                float cx = originX + (wave.Center.X + 0.5f) * cell;
                float cy = originY + (wave.Center.Y + 0.5f) * cell;
                Color color = new Color(0.45f, 1f, 0.45f, 1f - t);
                Image image = CharacterUi.Box(layer, cx - radius, cy - radius, radius * 2f, radius * 2f, color);
                image.gameObject.name = "nrcs_elf_wave";
                image.raycastTarget = false;
                if (ring != null)
                {
                    image.sprite = ring;
                    image.preserveAspect = true;
                }
            }
        }

        // 瞄准状态的角色立绘：冻结在第 0 帧并整体下沉（半蹲），手上叠魔法弓（PlayerAppearancePatch 调用）。
        internal static void DrawAimLook(RectTransform layer, float px, float py, float cell, bool flip, string previewKey)
        {
            if (layer == null || cell <= 0f)
                return;

            _bowImage = null;
            _bowFlip = flip;
            float crouch = cell * 0.10f;   // 半蹲：整体下移 0.10 格

            Sprite[] frames = IdleFrames.Get("elf");
            if (frames != null && frames.Length > 0 && frames[0] != null)
            {
                // 固定第 0 帧：瞄准时屏息静止，不播放待机 gif。
                Sprite sprite = frames[0];
                float width = RogueSkills.PortraitWidth(cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (cell - width) * 0.5f;
                float y = py + cell - height + crouch;
                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_battle_elf";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                if (flip)
                {
                    RectTransform rt = image.rectTransform;
                    rt.pivot = new Vector2(0.5f, 1f);
                    rt.anchoredPosition = new Vector2(x + width * 0.5f, -y);
                    rt.localScale = new Vector3(-1f, 1f, 1f);
                }
            }
            else if (!string.IsNullOrEmpty(previewKey))
            {
                Sprite sprite = CharacterUi.LoadSprite(ModEntry.ModId + ":" + previewKey);
                if (sprite != null)
                {
                    float width = RogueSkills.PortraitWidth(cell);
                    float height = width * (sprite.rect.height / sprite.rect.width);
                    float x = px + (cell - width) * 0.5f;
                    float y = py + cell - height + crouch;
                    Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                    image.gameObject.name = "nrcs_battle_elf";
                    image.sprite = sprite;
                    image.raycastTarget = false;
                }
            }

            // 没有存箭时不装载弓箭特效。
            if (!HasArrows())
                return;

            Sprite bow = RogueSkills.LoadFx("nrcs_elf_bow");
            if (bow == null)
                return;

            float w = cell * 0.72f;
            float h = w * (bow.rect.height / bow.rect.width);
            float cx = px + cell * 0.5f;
            float cy = py + cell * 0.45f + crouch;
            Image bowImage = CharacterUi.Box(layer, cx - w * 0.5f, cy - h * 0.5f, w, h, Color.white);
            bowImage.gameObject.name = "nrcs_elf_bow";
            bowImage.sprite = bow;
            bowImage.preserveAspect = true;
            bowImage.raycastTarget = false;

            RectTransform bowRt = bowImage.rectTransform;
            bowRt.pivot = new Vector2(0.5f, 0.5f);
            bowRt.anchoredPosition = new Vector2(cx, -cy);
            _bowImage = bowImage;
            ApplyBowRotation(bowImage);
        }

        // 弓的朝向：优先指向当前瞄准格；没有瞄准点时按角色朝向。
        private static void AimDirection(out float dirX, out float dirY)
        {
            dirX = _bowFlip ? -1f : 1f;
            dirY = 0f;
            Battle battle = SkillRuntime.CurrentBattle;
            if (!_hasAim || battle == null || battle.Player == null)
                return;

            float ax = _aimCell.X - battle.Player.Pos.X;
            float ay = _aimCell.Y - battle.Player.Pos.Y;
            float len = Mathf.Sqrt(ax * ax + ay * ay);
            if (len > 0.01f)
            {
                dirX = ax / len;
                dirY = ay / len;
            }
        }

        // 让弓指向瞄准点；Poll 每帧调用即可实现跟随指针动态转向。
        private static void ApplyBowRotation(Image image)
        {
            if (image == null)
                return;

            float dirX, dirY;
            AimDirection(out dirX, out dirY);

            RectTransform rt = image.rectTransform;
            bool mirror = dirX < 0f;
            float angle = Mathf.Atan2(-dirY, dirX) * Mathf.Rad2Deg;
            if (mirror)
                angle -= 180f;
            rt.localRotation = Quaternion.Euler(0f, 0f, angle);
            rt.localScale = new Vector3(mirror ? -1f : 1f, 1f, 1f);
        }

        // 藤蔓被打掉时在头顶提示，避免"藤蔓突然消失"不够明显。
        private static void DrawVineBreakText(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (Time.unscaledTime >= _vineBreakUntil || battle == null || battle.Player == null)
                return;

            Unit player = battle.Player;
            float px = originX + player.Pos.X * cell;
            float py = originY + player.Pos.Y * cell;
            float top = StatusEffects.HeadTop(player, px, py, cell);
            float width = cell * 1.8f;
            TextMeshProUGUI label = CharacterUi.Text(layer, px + (cell - width) * 0.5f, top - 20f, width, 18f, 13f,
                TextAlignmentOptions.Center, new Color(0.55f, 1f, 0.45f, 1f), "藤蔓枯萎");
            label.gameObject.name = "nrcs_elf_vinebreak";
            label.enableWordWrapping = false;
            label.outlineWidth = 0.25f;
            label.outlineColor = Color.black;
        }
    }

    // 瞄准状态下攻击未被掩体遮挡的敌人必定命中（命中率 100%）。
    // 目标为 internal 的 Battle.YourOdds(Unit by, int open, double dodge, Unit target)；
    // 用 __args 取实参，避免依赖参数名注入。
    internal static class ElfAimOddsPatch
    {
        private static void Postfix(ref HitOdds __result, object[] __args)
        {
            if (!ElfSkills.Aiming || __args == null || __args.Length < 4)
                return;

            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null)
                return;

            Unit by = __args[0] as Unit;
            Unit target = __args[3] as Unit;
            if (by == null || target == null || by.Id != battle.Player.Id)
                return;

            // 有掩体遮挡的目标维持原命中率；没有遮挡才拉到 100%。
            if (battle.CoverAgainst(battle.Player.Pos, target.Pos))
                return;

            __result.A = 100;
            __result.G = 0;
            __result.P = 100;
        }
    }

    // 瞄准状态下藤蔓缠脚：移动/冲锋/冲刺一律拦下，近战只能打自身周围 8 格（开枪、用物品照常）。
    internal static class ElfAimLockDoPatch
    {
        private static bool Prefix(BattleAction a, ref bool __result)
        {
            if (!ElfSkills.BlocksAction(a.Type))
                return true;

            __result = false;
            ModEntry.Log(a.Type == ActionType.Move
                ? "专注射击：藤蔓缠住双脚，瞄准状态下无法移动。"
                : "专注射击：藤蔓缠脚，无法冲锋或冲刺；近战只能攻击自身周围 8 格内的敌人。");
            return false;
        }
    }

    // 兜底：直接走 Battle.Apply 的动作同样拦下，避免绕过 BattleView.Do。
    internal static class ElfAimLockApplyPatch
    {
        private static bool Prefix(Battle __instance, BattleAction a, ref bool __result)
        {
            if (__instance == null || __instance.Player == null)
                return true;
            if (!ElfSkills.BlocksAction(a.Type))
                return true;

            Unit actor = __instance.ActorOf(a);
            if (actor == null || actor.Id != __instance.Player.Id)
                return true;

            __result = false;
            return false;
        }
    }
}
