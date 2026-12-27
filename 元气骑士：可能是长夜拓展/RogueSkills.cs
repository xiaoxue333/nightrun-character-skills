using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NightRun;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 游侠的即时技能。整套技能不消耗行动点，冷却与次数按 AP 时钟推进（1 行动点 = 1 秒）。
    /// 翻滚进入选格状态：玩家在自身 3×3 范围内点选落点，该次移动免费且走原版移动结算。
    /// </summary>
    internal static class RogueSkills
    {
        // 局内角色待机立绘显示宽度上限：按 128px 渲染（略小于格子边长，避免视觉上超出格子）。
        private const float PortraitMaxWidth = 128f;
        internal static float PortraitWidth(float cell)
        {
            return Mathf.Min(cell, PortraitMaxWidth);
        }
        private const int IaiCells = 4;
        private const int IaiDamage = 8;
        private const int CollisionDamage = 3;
        private const int ShortDurationAp = 3;
        private const int WhirlDamageOffset = 3;
        private const int WhirlDamageMax = 9;
        private const int MoveFrames = 18;
        private const int SpinFrames = 6;
        private const float MoveFps = 6f;
        private const float SpinLife = 0.45f;
        private const int CritBonusPermille = 500;
        private const int DodgeChance = 50;
        // 翻滚动作 gif（6 帧，素材 100ms/帧 = 10fps）
        private const int RollFrames = 6;
        private const float RollFps = 10f;
        // 一轮完整动画的时长；动画窗口至少覆盖这么久，否则 1 格移动的插值只有 ~0.13s，
        // 10fps 下只够 1 帧多，会看到几乎静止的单帧。
        private const float RollAnimMinSeconds = RollFrames / RollFps;
        // 居合斩剑光 gif（24 帧，素材 40ms/帧 = 25fps）
        private const int IaiSlashFrames = 24;
        private const float IaiSlashFps = 25f;

        private static readonly Dictionary<string, int> Charges = new Dictionary<string, int>();
        private static readonly Dictionary<string, int> ChargeAp = new Dictionary<string, int>();
        private static readonly Dictionary<string, Sprite> FxSprites = new Dictionary<string, Sprite>();

        // 原版 Grid.N8 是私有字段，本机 Mono 不允许直接读，自己复制一份八方向。
        private static readonly Pos[] Dir8 =
        {
            new Pos(1, 0), new Pos(0, 1), new Pos(-1, 0), new Pos(0, -1),
            new Pos(1, 1), new Pos(-1, 1), new Pos(-1, -1), new Pos(1, -1)
        };

        // 地堂刀：持续状态、撞人记录与收尾动画
        private static bool _gbActive;
        private static int _gbElapsed;
        private static readonly HashSet<int> _gbHitThisMove = new HashSet<int>();
        private static Pos _gbSpinPos;
        private static float _gbSpinStart;
        // 翻滚动作：移动确认生效时开启，跟随整个起点→终点的移动插值，落地（播放结束）即恢复站立立绘。
        // 不用固定时长窗口：窗口由 CompleteLanding（Do 之后）开，会错过移动第一帧且结束与真实落地脱钩。
        private static bool _rollAnimating;
        private static bool _rollSawPlaying;
        private static float _rollArmedAt;
        // roll 重建驱动：BattleStepFxPatch.Postfix 每帧（含待机）推进状态并在需要时触发重建。
        private static bool _prevRollActive;
        private static FieldInfo _rollRebuildDueField;
        private static MethodInfo _rollFlushRebuildMethod;
        // 法师施法动作同样靠强制重建触发 PlayerLook 绘制，并在结束帧重画待机立绘。
        private static bool _prevMageCastActive;
        // 游侠待机常动立绘 gif（试点：验证待机常动不引发 bug，通过后推广到法师）。
        // 不每帧重建视图：PlayerLook 画首帧并缓存 Image，DrawStep 每帧只换 image.sprite。
        private const int IdleRogueFrameCount = 8;
        private const float IdleRogueFps = 8f;
        private static readonly Sprite[] IdleRogueSprites = new Sprite[IdleRogueFrameCount];
        private static bool _idleRogueFramesTried;
        private static Image _rogueIdleImage;
        private static int _lastIdleFrame = -1;
        // 骑士待机常动立绘 gif：与游侠同一套机制（PlayerLook 画首帧缓存 Image，DrawStep 每帧换 sprite）。
        private const int IdleKnightFrameCount = 8;
        private const float IdleKnightFps = 8f;
        private static readonly Sprite[] IdleKnightSprites = new Sprite[IdleKnightFrameCount];
        private static bool _idleKnightFramesTried;
        private static Image _knightIdleImage;
        private static int _lastKnightIdleFrame = -1;
        // 法师待机常动立绘：同一套机制。
        private const int IdleMageFrameCount = 8;
        private const float IdleMageFps = 8f;
        private static readonly Sprite[] IdleMageSprites = new Sprite[IdleMageFrameCount];
        private static bool _idleMageFramesTried;
        private static Image _mageIdleImage;
        private static int _lastMageIdleFrame = -1;
        // 刺客待机常动立绘：同一套机制。
        private const int IdleAssassinFrameCount = 8;
        private const float IdleAssassinFps = 8f;
        private static readonly Sprite[] IdleAssassinSprites = new Sprite[IdleAssassinFrameCount];
        private static bool _idleAssassinFramesTried;
        private static Image _assassinIdleImage;
        private static int _lastAssassinIdleFrame = -1;
        // 通用待机立绘（新增占位角色用）：按角色 id 缓存 Image 与上一帧，帧资源走 IdleFrames.Get。
        private static readonly System.Collections.Generic.Dictionary<string, Image> _genericIdleImages = new System.Collections.Generic.Dictionary<string, Image>();
        private static readonly System.Collections.Generic.Dictionary<string, int> _genericIdleLastFrame = new System.Collections.Generic.Dictionary<string, int>();
        // 居合斩剑光特效的播放状态
        private static float _slashStart;
        private static Pos _slashFrom;
        private static Pos _slashLanding;
        private static Pos _slashDir;

        // 法师落雷：施法动作 gif（16 帧，素材 60ms/帧，全长 0.96 秒）+ 索敌/连锁/补刀落雷。
        private const int MageCastFrameCount = 16;
        private const float MageCastFrameSeconds = 0.06f;
        private const float MageCastSeconds = MageCastFrameCount * MageCastFrameSeconds;
        private const int MageCastFps = 17; // 仅用于换帧索引（1/0.06 ≈ 16.67）
        // 施法 gif 里法师本体位于画布左侧（x 9..56 / 80），中心约在 40.6% 处；
        // 画在格子中心时按这个比例反推画布左边，保证施法时不左右跳动。
        private const float MageCastCasterCenter = 0.406f;
        private const int ThunderDamage = 4;
        private const int ThunderChainMax = 4;
        private const int ThunderChainStep = 1;
        private const int ThunderRange = 3; // 切比雪夫半径 3 = 7×7
        private const float ThunderFollowDelay = 0.2f;
        private const int ThunderStunChance = 25; // 落雷命中 25% 概率眩晕（不叠加）
        private static readonly Sprite[] MageCastSprites = new Sprite[MageCastFrameCount];
        private static bool _mageCastFramesTried;
        private static Image _mageCastImage;
        private static int _lastMageCastFrame = -1;
        private static bool _casting;
        private static bool _castResolved;
        private static float _castStart;
        private static bool _followPending;
        private static int _followTargetId = -1;
        private static float _followAt;
        private static int _followDamage;
        // 落雷二次确认：第一次点击只显示打击范围，第二次点击才施法。
        private static bool _thunderPending;
        internal static bool ThunderPending => _thunderPending;

        // 翻滚：选格状态与免费移动
        private static bool _landingPending;
        private static bool _freeMoveActive;
        private static int _savedFreeSteps;
        private static int _savedSprintMoves;

        // 居合斩：选方向状态
        private static bool _dashPending;
        private static ActiveSkillDefinition _dashSkill;

        // 本回合下一次攻击的暴击强化
        private static bool _critNext;
        private static bool _critActive;
        private static int _attackDepth;

        // 下个敌人回合的首次受击免疫
        private static bool _dodgePrepared;
        private static bool _dodgeArmed;

        internal static bool LandingPending => _landingPending;
        internal static bool DashPending => _dashPending;
        internal static bool FreeMoveActive => _freeMoveActive;
        // 翻滚动作是否应替换立绘：移动生效时武装，播放中全程跟随；
        // 播放结束（落地）后不立即恢复，而是至少让 gif 播完一轮再恢复站立立绘——
        // 否则 1 格移动插值只有 ~0.13s，10fps 下只够 1 帧多，会看到几乎静止的单帧。
        internal static bool RollAnimActive
        {
            get
            {
                if (!_rollAnimating)
                    return false;

                if (IsViewPlaying())
                {
                    _rollSawPlaying = true;
                    return true;
                }

                float elapsed = Time.unscaledTime - _rollArmedAt;

                // 播放已结束：等 gif 播完一轮再恢复立绘。
                if (_rollSawPlaying && elapsed >= RollAnimMinSeconds)
                {
                    _rollAnimating = false;
                    _rollSawPlaying = false;
                    return false;
                }

                // 兜底：武装后超过 2.5s 还没结束（异常），强制恢复，防止立绘卡住不回来。
                if (elapsed > 2.5f)
                {
                    _rollAnimating = false;
                    _rollSawPlaying = false;
                    return false;
                }
                // 武装后尚未开始播放（Do 内部首帧之前）或落地后一轮未满：保持激活。
                return true;
            }
        }
        internal static bool CritBonusActive => _critActive;
        internal static bool DodgeArmed => _dodgeArmed;

        internal static void Reset()
        {
            Charges.Clear();
            ChargeAp.Clear();
            _landingPending = false;
            _dashPending = false;
            _dashSkill = null;
            _gbActive = false;
            _gbElapsed = 0;
            _gbHitThisMove.Clear();
            _gbSpinStart = 0f;
            _rollAnimating = false;
            _rollSawPlaying = false;
            _rollArmedAt = 0f;
            _slashStart = 0f;
            _freeMoveActive = false;
            _critNext = false;
            _critActive = false;
            _attackDepth = 0;
            _dodgePrepared = false;
            _dodgeArmed = false;
            _impactBroken = false;
            _emitBroken = false;
            _casting = false;
            _castResolved = false;
            _castStart = 0f;
            _prevMageCastActive = false;
            _followPending = false;
            _followTargetId = -1;
            _followAt = 0f;
            _followDamage = 0;
            _thunderPending = false;
            _mageCastImage = null;
            _lastMageCastFrame = -1;
        }

        internal static int ChargesRemaining(ActiveSkillDefinition skill)
        {
            if (skill == null || skill.Charges <= 0)
                return -1;

            int left;
            return Charges.TryGetValue(skill.Id, out left) ? left : skill.Charges;
        }

        // 每消耗 N 点行动点恢复 1 次使用次数，上限为技能配置的最大次数。
        internal static void OnApSpent(int ap)
        {
            if (ap <= 0)
                return;

            foreach (CharacterDefinition character in CharacterCatalog.Characters)
            {
                foreach (ActiveSkillDefinition skill in character.Skills)
                {
                    if (skill.Charges <= 0 || skill.ChargeRecoverAp <= 0)
                        continue;
                    RecoverCharge(skill, ap);
                }
            }
        }

        private static void RecoverCharge(ActiveSkillDefinition skill, int ap)
        {
            int have = ChargesRemaining(skill);
            if (have >= skill.Charges)
            {
                ChargeAp[skill.Id] = 0;
                return;
            }

            int acc;
            ChargeAp.TryGetValue(skill.Id, out acc);
            acc += ap;
            while (acc >= skill.ChargeRecoverAp && have < skill.Charges)
            {
                acc -= skill.ChargeRecoverAp;
                have++;
            }
            if (have >= skill.Charges)
                acc = 0;

            ChargeAp[skill.Id] = acc;
            Charges[skill.Id] = have;
            ModEntry.Log(skill.Name + " 恢复使用次数，当前 " + have + "/" + skill.Charges + "。");
        }

        // 消耗充能（元素药剂等由技能内部结算的技能使用）。
        internal static void ConsumeCharge(ActiveSkillDefinition skill)
        {
            ConsumeCharges(skill, 1);
        }

        internal static void ConsumeCharges(ActiveSkillDefinition skill, int count)
        {
            if (skill == null || skill.Charges <= 0 || count <= 0)
                return;
            int left = Math.Max(0, ChargesRemaining(skill) - count);
            Charges[skill.Id] = left;
            ModEntry.Log("消耗次数：" + skill.Name + " ×" + count + "，剩余 " + left + "/" + skill.Charges + "。");
        }

        // 返还 1 AP 充能冷却：直接推进充能进度（未满充能时生效）。
        internal static void RefundChargeCooldown(ActiveSkillDefinition skill, int ap)
        {
            if (skill == null || skill.Charges <= 0 || skill.ChargeRecoverAp <= 0 || ap <= 0)
                return;
            if (ChargesRemaining(skill) >= skill.Charges)
                return;
            RecoverCharge(skill, ap);
            ModEntry.Log(skill.Name + "：返还 " + ap + " AP 冷却。");
        }

        internal static bool TryActivate(Battle battle, ActiveSkillDefinition skill)
        {
            if (battle == null || battle.IsOver || battle.Player == null)
                return false;

            Unit player = battle.Player;
            if (player.AP < skill.CostAp)
            {
                ModEntry.Log("行动点不足：" + skill.Name + " 需要 " + skill.CostAp + " 点。");
                return false;
            }

            int left = ChargesRemaining(skill);
            // 精灵「专注射击」没有存箭时也能进入瞄准（只保留 100% 命中），射箭时才消耗次数。
            if (left == 0 && skill.Id != ElfSkills.SkillId)
            {
                ModEntry.Log("次数已用尽：" + skill.Name + "。");
                return false;
            }

            bool ok;
            bool deferred = false;
            switch (skill.Id)
            {
                case "rogue_roll":
                    _landingPending = true;
                    _critNext = true;
                    _dodgePrepared = true;
                    ok = true;
                    break;
                case "rogue_iai":
                    _dashPending = true;
                    _dashSkill = skill;
                    deferred = true;
                    ok = true;
                    break;
                case "mage_thunder":
                    // 第一次点击只进入预览（不扣 AP、不进冷却），再次点击才真正施法。
                    if (!_thunderPending)
                    {
                        _thunderPending = true;
                        deferred = true;
                        ok = true;
                    }
                    else
                    {
                        _thunderPending = false;
                        BeginMageCast();
                        ok = true;
                    }
                    break;
                case "assassin_shadow_blade":
                    AssassinSkills.Arm(skill);
                    ok = true;
                    break;
                case "alchemist_skill1":
                    if (AlchemistSkills.AimPending)
                    {
                        AlchemistSkills.CancelAim();
                        ok = false;
                    }
                    else
                    {
                        AlchemistSkills.ArmAim(skill);
                        deferred = true;
                        ok = true;
                    }
                    break;
                case "alchemist_skill2":
                    ok = AlchemistSkills.TryCastElementElixir(battle, skill);
                    deferred = true;
                    break;
                case "alchemist_skill3":
                    ok = HoneyBrew.TryCast(battle, skill);
                    deferred = true;
                    break;
                case "engineer_skill1":
                    ok = EngineerSkills.TryActivate(battle, skill);
                    deferred = true;
                    break;
                case "vampire_skill1":
                    ok = VampireSkills.TryActivate(battle, skill);
                    deferred = true;
                    break;
                case "elf_skill1":
                    // 瞄准状态是开/关切换，不扣次数也不进冷却；射箭时才消耗魔法箭与行动点。
                    ok = ElfSkills.TryActivate(battle, skill);
                    deferred = true;
                    break;
                default:
                    ok = false;
                    break;
            }

            if (!ok)
                return false;

            // 需要二次选择（方向）的技能，等真正落地时再扣次数与进冷却，避免中途放弃白扣。
            if (deferred)
                return true;

            SkillRuntime.Spend(battle, skill.CostAp);
            if (skill.Charges > 0)
                Charges[skill.Id] = left - 1;
            SkillRuntime.BeginCooldown(skill);

            ModEntry.Log("技能已释放：" + skill.Name
                + (skill.CostAp > 0 ? "，消耗 " + skill.CostAp + " 行动点" : "，不消耗行动点")
                + (skill.Charges > 0 ? "，剩余 " + (left - 1) + " 次" : string.Empty) + "。");
            return true;
        }

        // ---------- 翻滚：选格与免费移动 ----------

        internal static bool CanLand(Battle battle, Pos cell)
        {
            if (battle == null || battle.Player == null)
                return false;

            Pos from = battle.Player.Pos;
            int dx = Math.Abs(cell.X - from.X);
            int dy = Math.Abs(cell.Y - from.Y);
            if (dx > 1 || dy > 1 || (dx == 0 && dy == 0))
                return false;
            if (!battle.Grid.InBounds(cell) || !battle.Grid.Walkable(cell))
                return false;
            return !battle.IsOccupied(cell);
        }

        internal static void BeginFreeMove(Battle battle)
        {
            Unit player = battle != null ? battle.Player : null;
            if (player == null)
                return;

            _savedFreeSteps = player.FreeSteps;
            _savedSprintMoves = player.SprintMoves;
            player.FreeSteps = Math.Max(player.FreeSteps, 4);
            player.SprintMoves = 0;
            _freeMoveActive = true;
        }

        internal static void EndFreeMove()
        {
            if (!_freeMoveActive)
                return;
            _freeMoveActive = false;

            Battle battle = SkillRuntime.CurrentBattle;
            Unit player = battle != null ? battle.Player : null;
            if (player == null)
                return;
            player.FreeSteps = _savedFreeSteps;
            player.SprintMoves = _savedSprintMoves;
        }

        // 移动确认生效（Do 之前）就武装翻滚动画：保证特效出现在移动第一帧，并跟随整个插值过程。
        internal static void BeginRollAnim()
        {
            _rollAnimating = true;
            _rollSawPlaying = false;
            _rollArmedAt = Time.unscaledTime;
        }

        // 移动被拒绝/未生效时取消武装，避免站立立绘被错误替换。
        internal static void CancelRollAnim()
        {
            _rollAnimating = false;
            _rollSawPlaying = false;
        }

        internal static void CompleteLanding()
        {
            _landingPending = false;
            // 翻滚动画已在 Do 之前武装（_rollArmedAt 记录移动开始时刻）；这里只确认移动成功。
            // 不重置 _rollArmedAt：让帧索引从移动开始连续播放，覆盖整个起点→终点插值过程，
            // 避免在 Do 返回时跳回第 0 帧。
            ModEntry.Log("翻滚落点已确认。");
        }

        internal static void CancelLanding()
        {
            if (!_landingPending)
                return;
            _landingPending = false;
            CancelRollAnim();
            ModEntry.Log("翻滚的移动机会已放弃。");
        }

        // ---------- 暴击与闪避 ----------

        internal static void EnterAttackScope()
        {
            _attackDepth++;
            if (_critNext)
                _critActive = true;
        }

        internal static void ExitAttackScope()
        {
            if (_attackDepth > 0)
                _attackDepth--;
            if (_attackDepth > 0)
                return;
            _critNext = false;
            _critActive = false;
        }

        internal static void ArmDodge()
        {
            _dodgeArmed = _dodgePrepared;
            _dodgePrepared = false;
        }

        internal static void ConsumeDodge()
        {
            _dodgeArmed = false;
        }

        internal static void ExpireDodge()
        {
            _dodgeArmed = false;
            _dodgePrepared = false;
        }

        internal static bool RollDodge()
        {
            return UnityEngine.Random.Range(0, 100) < DodgeChance;
        }

        internal static int CritBonus()
        {
            return CritBonusPermille;
        }

        // ---------- 居合斩 ----------

        internal static void CancelDash()
        {
            if (!_dashPending)
                return;
            _dashPending = false;
            _dashSkill = null;
            ModEntry.Log("居合斩的方向选择已取消。");
        }

        internal static bool TryIaiDash(Battle battle, Pos clicked)
        {
            if (!_dashPending || battle == null || battle.Player == null)
                return false;

            Unit player = battle.Player;
            int dx = Math.Sign(clicked.X - player.Pos.X);
            int dy = Math.Sign(clicked.Y - player.Pos.Y);
            if (dx == 0 && dy == 0)
                return false;

            Pos dir = new Pos(dx, dy);
            Unit blocked;
            List<Pos> path = BuildDashPath(battle, player, dir, out blocked);
            if (path.Count == 0)
            {
                ModEntry.Log("居合斩：该方向被墙或队友挡住。");
                return false;
            }

            Pos fromPos = player.Pos;
            Pos landing = path[path.Count - 1];
            List<Unit> targets = new List<Unit>();
            foreach (Pos cell in path)
            {
                Unit target = battle.UnitAt(cell);
                if (target != null && !target.IsAlly && !BurnEffects.Incapacitated(target) && !targets.Contains(target))
                    targets.Add(target);
            }

            player.Pos = landing;
            Pos aim = new Pos(player.Pos.X + dir.X * 2, player.Pos.Y + dir.Y * 2);
            player.Facing = DirUtil.Toward(player.Pos, aim, player.Facing);

            // 原生移动事件负责立绘插值；中途敌人不改变位置，玩家直接穿过。
            EmitMoved(battle, player, path.Count, fromPos, landing);

            // 终点敌人强制让到玩家身后。若紧邻身后已有单位，沿来路找最近空格，
            // 最坏也会回到玩家刚离开的起始格，因此不会与任何单位重叠。
            if (blocked != null && !blocked.IsAlly && !BurnEffects.Incapacitated(blocked))
            {
                Pos enemyFrom = blocked.Pos;
                Pos enemyTo = DashDisplaceCell(battle, landing, fromPos, dir);
                blocked.Pos = enemyTo;
                blocked.Facing = DirUtil.Toward(enemyTo, landing, blocked.Facing);
                int enemySteps = Math.Max(1, Math.Max(Math.Abs(enemyTo.X - enemyFrom.X), Math.Abs(enemyTo.Y - enemyFrom.Y)));
                EmitMoved(battle, blocked, enemySteps, enemyFrom, enemyTo);
            }

            int hits = 0;
            foreach (Unit target in targets)
            {
                DirectHit(battle, target, IaiDamage);
                hits++;
                ModEntry.Log("居合斩穿过单位 " + target.Id + "，" + IaiDamage + " 点。");
            }

            // 记录剑光特效播放参数，由 StatusEffects.Draw 每帧播放。
            _slashStart = Time.unscaledTime;
            _slashFrom = fromPos;
            _slashLanding = landing;
            _slashDir = dir;
            RequestPlaybackFlush();
            StatusEffects.SpawnTrail(path, landing, true);
            _dashPending = false;

            ActiveSkillDefinition skill = _dashSkill;
            _dashSkill = null;
            if (skill != null)
            {
                if (skill.Charges > 0)
                    Charges[skill.Id] = Math.Max(0, ChargesRemaining(skill) - 1);
                SkillRuntime.BeginCooldown(skill);
            }

            ModEntry.Log("居合斩：方向 " + dir + "，突进至 " + landing + "，命中 " + hits + " 个目标。"
                + (skill != null && skill.Charges > 0
                    ? "剩余次数 " + ChargesRemaining(skill) + "/" + skill.Charges + "。"
                    : string.Empty));
            ModHelper.Delay(ModEntry.ModId, 0.02f, ReopenBattleView);
            return true;
        }

        // 墙、关门和队友会挡路；敌人不挡路，全部进入攻击路径。
        // blocked 返回最终落点上的单位，供终点换位与预览使用。
        private static List<Pos> BuildDashPath(Battle battle, Unit player, Pos dir, out Unit blocked)
        {
            List<Pos> path = new List<Pos>();
            Pos cur = player.Pos;
            for (int i = 0; i < IaiCells; i++)
            {
                Pos next = new Pos(cur.X + dir.X, cur.Y + dir.Y);
                if (!battle.Grid.InBounds(next) || !battle.Grid.Walkable(next))
                    break;

                Unit occupant = battle.UnitAt(next);
                if (occupant != null && occupant.IsAlly)
                    break;

                path.Add(next);
                cur = next;
            }
            blocked = path.Count > 0 ? battle.UnitAt(path[path.Count - 1]) : null;
            return path;
        }

        private static Pos DashDisplaceCell(Battle battle, Pos landing, Pos fromPos, Pos dir)
        {
            Pos cur = landing;
            for (int i = 0; i < IaiCells; i++)
            {
                cur = new Pos(cur.X - dir.X, cur.Y - dir.Y);
                if (!battle.Grid.InBounds(cur) || !battle.Grid.Walkable(cur))
                    break;
                if (battle.UnitAt(cur) == null)
                    return cur;
            }
            return fromPos;
        }

        internal static void DrawDashPreview(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (!_dashPending || battle == null || battle.Player == null || cell <= 0f)
                return;

            float pulse = 0.16f + 0.07f * Mathf.Sin(Time.unscaledTime * 6f);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;

                    Unit blocked;
                    List<Pos> path = BuildDashPath(battle, battle.Player, new Pos(dx, dy), out blocked);
                    for (int i = 0; i < path.Count; i++)
                    {
                        bool endpoint = i == path.Count - 1 && (path.Count >= IaiCells || blocked != null);
                        Pos pos = path[i];
                        float x = originX + pos.X * cell;
                        float y = originY + pos.Y * cell;
                        Unit target = battle.UnitAt(pos);
                        bool hostile = target != null && !target.IsAlly && !BurnEffects.Incapacitated(target);
                        Color color = hostile
                            ? new Color(1f, 0.45f, 0.3f, pulse + 0.18f)
                            : endpoint
                                ? new Color(1f, 0.86f, 0.3f, pulse + 0.12f)
                                : new Color(0.45f, 1f, 0.6f, pulse);
                        Image fill = CharacterUi.Box(layer, x + 1f, y + 1f, cell - 2f, cell - 2f, color);
                        fill.gameObject.name = hostile ? "nrcs_iai_block" : "nrcs_iai_cell";
                        fill.raycastTarget = false;
                    }
                }
            }
        }

        // ---------- 地堂刀：持续无敌 + 撞人 + 收尾回旋斩 ----------

        internal static bool GroundBladeActive => _gbActive;

        // 地堂刀持续期间只允许位移与停止技能；结束回合/离开战斗放行，避免无法结束回合。
        internal static bool GroundBladeBlocks(ActionType type)
        {
            switch (type)
            {
                case ActionType.Move:
                case ActionType.EndTurn:
                case ActionType.Leave:
                    return false;
                default:
                    return true;
            }
        }

        private static PropertyInfo _hintProperty;
        private static MethodInfo _noApMethod;
        private static bool _hintBroken;
        private static bool _noApBroken;

        // 拦截被禁止的动作：写提示文字并播放原版拒绝音效（两者均为私有成员，走反射）。
        internal static void DenyGroundBladeAction(ActionType type)
        {
            ModEntry.Log("地堂刀持续期间只能移动或停止技能，已阻止动作：" + type + "。");
            try
            {
                if (!_hintBroken)
                {
                    if (_hintProperty == null)
                        _hintProperty = typeof(BattleView).GetProperty("_hint", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (_hintProperty != null)
                        _hintProperty.SetValue(null, "地堂刀持续期间只能移动或停止技能。", null);
                    else
                        _hintBroken = true;
                }
            }
            catch (Exception ex)
            {
                _hintBroken = true;
                ModEntry.Log("地堂刀提示设置失败：" + ex.Message);
            }
            try
            {
                if (!_noApBroken)
                {
                    if (_noApMethod == null)
                        _noApMethod = typeof(BattleView).GetMethod("NoAp", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (_noApMethod != null)
                        _noApMethod.Invoke(null, null);
                    else
                        _noApBroken = true;
                }
            }
            catch (Exception ex)
            {
                _noApBroken = true;
                ModEntry.Log("地堂刀拒绝音效失败：" + ex.Message);
            }
        }

        internal static void OnActiveStart(ActiveSkillDefinition skill)
        {
            AssassinSkills.OnShadowStepStart(skill);
            if (skill == null || skill.Id != "rogue_ground_blade")
                return;

            _gbActive = true;
            _gbElapsed = 0;
            _gbHitThisMove.Clear();
            ModEntry.Log("地堂刀：进入无敌，持续 " + skill.DurationAp + " 行动点。");
        }

        internal static void OnActiveApSpent(int ap)
        {
            if (!_gbActive || ap <= 0)
                return;
            _gbElapsed += ap;
        }

        // 冷却等于实际持续的行动点；原地不开步按 1 行动点计。
        internal static int ActiveCooldownAp(ActiveSkillDefinition skill)
        {
            if (!_gbActive || skill == null || skill.Id != "rogue_ground_blade")
                return skill != null ? skill.CooldownAp : 0;

            return Math.Max(1, _gbElapsed);
        }

        internal static void OnActiveEnd(ActiveSkillDefinition skill)
        {
            AssassinSkills.OnShadowStepEnd(skill);
            if (skill == null || skill.Id != "rogue_ground_blade" || !_gbActive)
                return;

            _gbActive = false;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null)
                return;

            Pos center = battle.Player.Pos;
            // 原地不开步也算 1 行动点持续，不存在 0。
            int used = Math.Max(1, _gbElapsed);
            bool shortSpin = used <= ShortDurationAp;
            int radius = shortSpin ? 1 : 2;
            int damage = WhirlDamage(used);

            int hits = 0;
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    // 5×5 去掉四个斜角（即 |dx|==2 且 |dy|==2 的格子）。
                    if (!shortSpin && Math.Abs(dx) == 2 && Math.Abs(dy) == 2)
                        continue;

                    Pos cell = new Pos(center.X + dx, center.Y + dy);
                    Unit unit = battle.UnitAt(cell);
                    if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                        continue;

                    DirectHit(battle, unit, damage);
                    hits++;
                    ModEntry.Log("回旋斩命中：单位 " + unit.Id + "，" + damage + " 点。");
                }
            }

            // 本帧结束前把刚发出的伤害事件排空，否则要等下次动作/回合结束才结算。
            RequestPlaybackFlush();
            StatusEffects.SpawnTrail(null, center, true);
            StartSpin(center);
            ModEntry.Log("地堂刀结束：持续 " + used + " 行动点，"
                + (shortSpin ? "3×3" : "5×5 去角") + " / " + damage + " 点，命中 " + hits + " 个目标。");
            _gbElapsed = 0;
        }

        // 回旋斩伤害：等差数列，1 AP→4、4 AP→7、6 AP→9，上限 9。
        private static int WhirlDamage(int ap)
        {
            int used = Math.Max(1, ap);
            return Math.Min(WhirlDamageMax, used + WhirlDamageOffset);
        }

        // 每次碰撞 / 斩击单独走一遍原生伤害结算（护甲、疼痛、飘字、死亡都各算一次），
        // 不再并入回合末的累加通道，否则多次命中会被合并成一次结算。
        // 0.3.7 起原版 Hurt/HurtCore 移除，伤害统一走 AttackResolver.Impact(Blow)；
        // 这些类型都是 internal，本机 Mono 直接引用会抛访问异常，统一走反射调用。
        private static MethodInfo _emitMethod;
        private static bool _emitBroken;
        private static bool _impactBroken;
        private static bool _impactReady;
        private static ConstructorInfo _armorCutCtor;
        private static ConstructorInfo _hitSourceCtor;
        private static ConstructorInfo _blowCtor;
        private static MethodInfo _impactMethod;
        private static FieldInfo _attackField;
        private static object _hitFromMod;

        private static bool EnsureImpactApi()
        {
            if (_impactReady)
                return _impactMethod != null;
            _impactReady = true;
            try
            {
                // 模组扫描器禁止对“计算得到的 Type”调用 GetMethod/GetField/GetConstructor；
                // 这里全部用字面量 typeof（公开化编译可见），避免 reflection-external 判定。
                Type armorCutType = typeof(ArmorCutResult);
                Type blowType = typeof(Blow);
                Type resolverType = typeof(AttackResolver);
                Type weaponSpecType = typeof(WeaponSpec);
                Type hitSourceType = typeof(HitSource);
                Type hitFromType = typeof(HitFrom);

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _armorCutCtor = armorCutType.GetConstructor(flags, null,
                    new[] { typeof(int), typeof(int), typeof(int) }, null);
                _hitSourceCtor = hitSourceType.GetConstructor(flags, null,
                    new[] { typeof(Unit), hitFromType, typeof(bool), typeof(int) }, null);
                // 0.3.8 起 Blow 多了一个 HitSource 参数（最后一位），必须一起给，否则构造器找不到。
                _blowCtor = blowType.GetConstructor(flags, null,
                    new[]
                    {
                        armorCutType, typeof(WeaponClass), typeof(bool), typeof(bool),
                        typeof(int), typeof(bool), typeof(ArmorStrike), typeof(bool), weaponSpecType,
                        hitSourceType
                    }, null);
                _impactMethod = resolverType.GetMethod("Impact", flags, null,
                    new[] { typeof(Battle), typeof(Unit), typeof(Unit), blowType }, null);
                _attackField = typeof(Battle).GetField("_attack", flags);
                if (_armorCutCtor == null || _hitSourceCtor == null || _blowCtor == null || _impactMethod == null || _attackField == null)
                {
                    ModEntry.Log("即时伤害接口缺失：Impact 反射初始化失败。");
                    return false;
                }
                _hitFromMod = Enum.Parse(hitFromType, "Mod");
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("即时伤害接口初始化失败：" + ex.Message);
                return false;
            }
        }

        internal static void DirectHit(Battle battle, Unit unit, int amount)
        {
            if (battle == null || unit == null || amount <= 0)
                return;

            try
            {
                if (!_impactBroken && EnsureImpactApi())
                {
                    ArmorStrike strike = ArmorDefs.MeleeClassStrike(WeaponClass.Blade, battle.Cfg);
                    DamageCalc raw = DamageCalc.Of(amount);
                    int dmg = battle.ArmorCut(raw, unit, strike, null);
                    int absorbed = Math.Max(0, raw.Ceil() - dmg);
                    object cut = _armorCutCtor.Invoke(new object[] { dmg, absorbed, -1 });
                    object src = _hitSourceCtor.Invoke(new object[] { battle.Player, _hitFromMod, false, 0 });
                    object blow = _blowCtor.Invoke(new object[]
                    {
                        cut, WeaponClass.Blade, false, false, 1, true, strike, false, null, src
                    });
                    object resolver = _attackField.GetValue(battle);
                    if (resolver != null)
                    {
                        _impactMethod.Invoke(resolver, new object[] { battle, battle.Player, unit, blow });
                        return;
                    }
                }

                _impactBroken = true;
                // 兜底：退回原来的累加通道，至少伤害不会丢。
                BurnEffects.AddPending(unit.Id, amount);
            }
            catch (Exception ex)
            {
                ModEntry.Log("即时伤害结算失败：" + ex.Message);
                BurnEffects.AddPending(unit.Id, amount);
            }
        }

        private static void EmitMoved(Battle battle, Unit actor, int steps, Pos from, Pos to)
        {
            if (_emitBroken)
                return;

            object[] args = { EventType.Moved, actor.Id, 0, steps, from, to };
            if (!InvokeBattle("Emit", ref _emitMethod, battle, args))
                _emitBroken = true;
        }

        // 技能回血通过原版 Healed 事件刷新血条/飘字（与消耗品治疗走同一通道）。
        internal static void EmitHealed(Battle battle, Unit unit, int amount)
        {
            if (_emitBroken || battle == null || unit == null || amount <= 0)
                return;

            object[] args = { EventType.Healed, unit.Id, 0, amount, unit.Pos, unit.Pos };
            if (!InvokeBattle("Emit", ref _emitMethod, battle, args))
                _emitBroken = true;
        }

        // 直接用反射调用 Battle 的 internal 方法（method.Invoke 可绕过可见性）。
        private static bool InvokeBattle(
            string name,
            ref MethodInfo method,
            object target,
            object[] args)
        {
            try
            {
                if (method == null)
                    method = typeof(Battle).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (method == null)
                    return false;
                method.Invoke(target, args);
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("反射调用 Battle." + name + " 失败：" + ex.Message);
                return false;
            }
        }

        // 回旋斩 / 居合斩在原版 StartPlayback 之外调 Hurt：血量即时扣了，但飘字/死亡动画等
        // 事件堆在 Battle.Events 里，要等下一次动作或回合结束才被 StartPlayback 排空，
        // 表现为"伤害延迟结算"和"Hp 已到 0 但死亡动画没播 → 敌人贴图凭空消失"。
        // 镜像原版 PayCellIn 的做法：每帧轮询，只要没在播动画就反射调 StartPlayback 排空；
        // 正在播就下帧重试，避免重入打断当前动画。
        private static bool _playbackPending;
        private static int _playbackRetry;
        private static MethodInfo _startPlaybackMethod;
        private static FieldInfo _eventsShownField;
        private static FieldInfo _fastField;
        private static MethodInfo _reopenMethod;
        private static FieldInfo _playingField;

        private static void ReopenBattleView()
        {
            try
            {
                if (_reopenMethod == null)
                    _reopenMethod = typeof(BattleView).GetMethod("Reopen", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_reopenMethod != null)
                    _reopenMethod.Invoke(null, null);
            }
            catch (Exception ex)
            {
                ModEntry.Log("居合斩结束后刷新战斗视图失败：" + ex.Message);
            }
        }

        internal static void RequestPlaybackFlush()
        {
            _playbackPending = true;
            _playbackRetry = 0;
        }

        // 战斗视图是否正在播放动作（移动插值、飘字、死亡动画等）。
        // 静止选格时为 false，一旦点击开始移动就变 true，动作播完回到 false。
        private static bool IsViewPlaying()
        {
            try
            {
                if (_playingField == null)
                    _playingField = typeof(BattleView).GetField("_playing", BindingFlags.Static | BindingFlags.NonPublic);
                return _playingField != null && (bool)_playingField.GetValue(null);
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsViewPlayingNow()
        {
            return IsViewPlaying();
        }

        // 真实飞行技能（蝙蝠突袭）用来判断所有已入队事件是否都播完：
        // 必须既没在播动画、也没有待排空的事件，否则解锁后玩家下次行动会把剩余伤害日志一起弹出来。
        internal static bool PlaybackSettled(Battle battle)
        {
            if (battle == null)
                return true;
            if (_playbackPending)
                return false;
            if (IsViewPlaying())
                return false;
            return GetEventsShown() >= battle.Events.Count;
        }

        // 原版 BattleView._eventsShown / _fast 非公开，直接访问会触发 FieldAccessException，统一走反射。
        internal static int GetEventsShown()
        {
            try
            {
                if (_eventsShownField == null)
                    _eventsShownField = typeof(BattleView).GetField("_eventsShown", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                return _eventsShownField != null ? (int)_eventsShownField.GetValue(null) : 0;
            }
            catch
            {
                return 0;
            }
        }

        internal static bool IsViewFast()
        {
            try
            {
                if (_fastField == null)
                    _fastField = typeof(BattleView).GetField("_fast", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                return _fastField != null && (bool)_fastField.GetValue(null);
            }
            catch
            {
                return false;
            }
        }

        internal static void SetViewFast(bool value)
        {
            try
            {
                if (_fastField == null)
                    _fastField = typeof(BattleView).GetField("_fast", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_fastField != null)
                    _fastField.SetValue(null, value);
            }
            catch (Exception ex)
            {
                ModEntry.Log("设置战斗快进失败：" + ex.Message);
            }
        }

        // 由 BattleStepFxPatch.Postfix 每帧驱动。
        internal static void PollPlaybackFlush()
        {
            if (!_playbackPending)
                return;
            try
            {
                Battle battle = SkillRuntime.CurrentBattle;
                if (battle == null)
                {
                    _playbackPending = false;
                    return;
                }
                if (_startPlaybackMethod == null)
                    _startPlaybackMethod = typeof(BattleView).GetMethod("StartPlayback", BindingFlags.Static | BindingFlags.NonPublic);
                if (_startPlaybackMethod == null)
                {
                    _playbackPending = false;
                    return;
                }
                if (IsViewPlaying())
                {
                    // 动画还在播，等它结束；超时放弃（下次动作会自然排空，不会丢事件）。
                    if (++_playbackRetry > 300)
                        _playbackPending = false;
                    return;
                }
                _startPlaybackMethod.Invoke(null, null);
                _playbackPending = false;
            }
            catch (Exception ex)
            {
                ModEntry.Log("即时回放排空失败：" + ex.Message);
                _playbackPending = false;
            }
        }

        // 翻滚 gif 的重建驱动，由 BattleStepFxPatch.Postfix 每帧调用（含待机）。
        // 为什么不 patch FlushRebuild：BattleView.Step 在 _playing=false 时开头直接 return，
        // 待机（选格）时不调 FlushRebuild → PlayerLook 不执行 → roll 状态机无法推进、结束帧
        // 无法重建 → 立绘卡住，直到下次行动触发播放才恢复（与早先 iai/地堂刀的同类问题）。
        // Step 的 Postfix 在 early return 后仍每帧执行，所以在这里推进状态并主动触发重建：
        // 激活中每帧重建（换帧 + 跟随 Motion 插值），true→false 转换帧也重建一次把立绘画回来。
        internal static void PollRollRebuild()
        {
            bool active = RollAnimActive; // getter 有副作用：窗口到点会清 _rollAnimating
            bool needRebuild = active || (_prevRollActive && !active);
            _prevRollActive = active;
            if (!needRebuild)
                return;
            ForceViewRebuild();
        }

        // 待机状态下 BattleView.Step 开头直接 return，不会自动重建视图；
        // 需要临时动画接管立绘时（翻滚 / 法师施法）主动置脏并立即重建，让 PlayerLook 重画。
        internal static void ForceViewRebuild()
        {
            try
            {
                if (_rollRebuildDueField == null)
                    _rollRebuildDueField = typeof(BattleView).GetField("_rebuildDue", BindingFlags.Static | BindingFlags.NonPublic);
                if (_rollFlushRebuildMethod == null)
                    _rollFlushRebuildMethod = typeof(BattleView).GetMethod("FlushRebuild", BindingFlags.Static | BindingFlags.NonPublic);
                if (_rollRebuildDueField != null)
                    _rollRebuildDueField.SetValue(null, true);
                if (_rollFlushRebuildMethod != null)
                    _rollFlushRebuildMethod.Invoke(null, null);
            }
            catch
            {
            }
        }

        // 游侠待机常动立绘：由 PlayerLook 调用，画当前帧并缓存 Image 引用。
        // 帧切换由 PollIdleRogue（DrawStep 每帧）完成，不重建整个战斗视图，适合长时间待机。
        internal static void DrawIdleRogue(RectTransform layer, float px, float py, float cell, bool flip)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                EnsureIdleRogueFrames();
                int frame = (int)(Time.unscaledTime * IdleRogueFps) % IdleRogueFrameCount;
                Sprite sprite = IdleRogueSprites[frame];
                if (sprite == null)
                    return;

                // 与静态立绘同尺寸同对齐：宽度一格，高度按素材原始宽高比，居中、脚底对齐。
                float width = PortraitWidth(cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (cell - width) * 0.5f;
                float y = py + cell - height;
                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_idle_rogue";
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
                _rogueIdleImage = image;
                _lastIdleFrame = frame;
            }
            catch (Exception ex)
            {
                ModEntry.Log("游侠待机立绘绘制失败：" + ex.Message);
            }
        }

        // 每帧（DrawStep）换待机 gif 的帧。翻滚/居合/地堂激活时 PlayerLook 不画此图，
        // 盒子层重建会 Clear 旧 Image；此处 _rogueIdleImage 引用已销毁对象（Unity == null 为 true），安全跳过。
        internal static void PollIdleRogue()
        {
            if (_rogueIdleImage == null)
                return;
            try
            {
                EnsureIdleRogueFrames();
                int frame = (int)(Time.unscaledTime * IdleRogueFps) % IdleRogueFrameCount;
                // 显式帧守卫：只在帧真的变化时才赋 sprite，避免每帧触发 SetAllDirty/Canvas 重建
                // （不依赖 UnityEngine.UI.Image 内部的 == 守卫，兼容老版本或被改过的 Image）。
                if (frame == _lastIdleFrame)
                    return;
                _lastIdleFrame = frame;
                Sprite sprite = IdleRogueSprites[frame];
                if (sprite != null)
                    _rogueIdleImage.sprite = sprite;
            }
            catch (Exception ex)
            {
                ModEntry.Log("游侠待机立绘换帧失败：" + ex.Message);
            }
        }

        private static void EnsureIdleRogueFrames()
        {
            if (_idleRogueFramesTried)
                return;
            _idleRogueFramesTried = true;
            try
            {
                for (int i = 0; i < IdleRogueFrameCount; i++)
                    IdleRogueSprites[i] = LoadFx("nrcs_idle_rogue_" + i.ToString("00"));
            }
            catch (Exception ex)
            {
                ModEntry.Log("加载游侠待机立绘帧失败：" + ex.Message);
            }
        }

        // 骑士待机常动立绘：由 PlayerLook 调用，画当前帧并缓存 Image 引用。
        // 帧切换由 PollIdleKnight（DrawStep 每帧）完成，不重建整个战斗视图。
        internal static void DrawIdleKnight(RectTransform layer, float px, float py, float cell, bool flip)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                EnsureIdleKnightFrames();
                int frame = (int)(Time.unscaledTime * IdleKnightFps) % IdleKnightFrameCount;
                Sprite sprite = IdleKnightSprites[frame];
                if (sprite == null)
                    return;

                // 与静态立绘同尺寸同对齐：宽度一格，高度按素材原始宽高比，居中、脚底对齐。
                float width = PortraitWidth(cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (cell - width) * 0.5f;
                float y = py + cell - height;
                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_idle_knight";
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
                _knightIdleImage = image;
                _lastKnightIdleFrame = frame;
            }
            catch (Exception ex)
            {
                ModEntry.Log("骑士待机立绘绘制失败：" + ex.Message);
            }
        }

        // 每帧（DrawStep）换骑士待机 gif 的帧。盒子层重建会 Clear 旧 Image，
        // 此处 _knightIdleImage 引用已销毁对象（Unity == null 为 true），安全跳过。
        internal static void PollIdleKnight()
        {
            if (_knightIdleImage == null)
                return;
            try
            {
                EnsureIdleKnightFrames();
                int frame = (int)(Time.unscaledTime * IdleKnightFps) % IdleKnightFrameCount;
                if (frame == _lastKnightIdleFrame)
                    return;
                _lastKnightIdleFrame = frame;
                Sprite sprite = IdleKnightSprites[frame];
                if (sprite != null)
                    _knightIdleImage.sprite = sprite;
            }
            catch (Exception ex)
            {
                ModEntry.Log("骑士待机立绘换帧失败：" + ex.Message);
            }
        }

        private static void EnsureIdleKnightFrames()
        {
            if (_idleKnightFramesTried)
                return;
            _idleKnightFramesTried = true;
            try
            {
                for (int i = 0; i < IdleKnightFrameCount; i++)
                    IdleKnightSprites[i] = LoadFx("nrcs_idle_knight_" + i.ToString("00"));
            }
            catch (Exception ex)
            {
                ModEntry.Log("加载骑士待机立绘帧失败：" + ex.Message);
            }
        }

        // 法师待机常动立绘：由 PlayerLook 调用，画当前帧并缓存 Image 引用。
        internal static void DrawIdleMage(RectTransform layer, float px, float py, float cell, bool flip)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                EnsureIdleMageFrames();
                int frame = (int)(Time.unscaledTime * IdleMageFps) % IdleMageFrameCount;
                Sprite sprite = IdleMageSprites[frame];
                if (sprite == null)
                    return;

                // 与静态立绘同尺寸同对齐：宽度一格，高度按素材原始宽高比，居中、脚底对齐。
                float width = PortraitWidth(cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (cell - width) * 0.5f;
                float y = py + cell - height;
                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_idle_mage";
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
                _mageIdleImage = image;
                _lastMageIdleFrame = frame;
            }
            catch (Exception ex)
            {
                ModEntry.Log("法师待机立绘绘制失败：" + ex.Message);
            }
        }

        // 每帧（DrawStep）换法师待机 gif 的帧。盒子层重建会 Clear 旧 Image，
        // 此处 _mageIdleImage 引用已销毁对象（Unity == null 为 true），安全跳过。
        internal static void PollIdleMage()
        {
            if (_mageIdleImage == null)
                return;
            try
            {
                EnsureIdleMageFrames();
                int frame = (int)(Time.unscaledTime * IdleMageFps) % IdleMageFrameCount;
                if (frame == _lastMageIdleFrame)
                    return;
                _lastMageIdleFrame = frame;
                Sprite sprite = IdleMageSprites[frame];
                if (sprite != null)
                    _mageIdleImage.sprite = sprite;
            }
            catch (Exception ex)
            {
                ModEntry.Log("法师待机立绘换帧失败：" + ex.Message);
            }
        }

        private static void EnsureIdleMageFrames()
        {
            if (_idleMageFramesTried)
                return;
            _idleMageFramesTried = true;
            try
            {
                for (int i = 0; i < IdleMageFrameCount; i++)
                    IdleMageSprites[i] = LoadFx("nrcs_idle_mage_" + i.ToString("00"));
            }
            catch (Exception ex)
            {
                ModEntry.Log("加载法师待机立绘帧失败：" + ex.Message);
            }
        }

        // 刺客待机常动立绘：由 PlayerLook 调用，画当前帧并缓存 Image 引用。
        // 帧切换由 PollIdleAssassin（DrawStep 每帧）完成，不重建整个战斗视图。
        internal static void DrawIdleAssassin(RectTransform layer, float px, float py, float cell, bool flip)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                EnsureIdleAssassinFrames();
                int frame = (int)(Time.unscaledTime * IdleAssassinFps) % IdleAssassinFrameCount;
                Sprite sprite = IdleAssassinSprites[frame];
                if (sprite == null)
                    return;

                // 与静态立绘同尺寸同对齐：宽度一格，高度按素材原始宽高比，居中、脚底对齐。
                float width = PortraitWidth(cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (cell - width) * 0.5f;
                float y = py + cell - height;
                Color tint = AssassinSkills.StealthActive
                    ? new Color(1f, 1f, 1f, AssassinSkills.StealthPortraitAlpha)
                    : Color.white;
                Image image = CharacterUi.Box(layer, x, y, width, height, tint);
                image.gameObject.name = "nrcs_idle_assassin";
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
                _assassinIdleImage = image;
                _lastAssassinIdleFrame = frame;
            }
            catch (Exception ex)
            {
                ModEntry.Log("刺客待机立绘绘制失败：" + ex.Message);
            }
        }

        // 每帧（DrawStep）换刺客待机 gif 的帧。盒子层重建会 Clear 旧 Image，
        // 此处 _assassinIdleImage 引用已销毁对象（Unity == null 为 true），安全跳过。
        internal static void PollIdleAssassin()
        {
            if (_assassinIdleImage == null)
                return;
            try
            {
                float alpha = AssassinSkills.StealthActive ? AssassinSkills.StealthPortraitAlpha : 1f;
                Color col = _assassinIdleImage.color;
                if (Mathf.Abs(col.a - alpha) > 0.001f)
                {
                    col.a = alpha;
                    _assassinIdleImage.color = col;
                }
                EnsureIdleAssassinFrames();
                int frame = (int)(Time.unscaledTime * IdleAssassinFps) % IdleAssassinFrameCount;
                if (frame == _lastAssassinIdleFrame)
                    return;
                _lastAssassinIdleFrame = frame;
                Sprite sprite = IdleAssassinSprites[frame];
                if (sprite != null)
                    _assassinIdleImage.sprite = sprite;
            }
            catch (Exception ex)
            {
                ModEntry.Log("刺客待机立绘换帧失败：" + ex.Message);
            }
        }

        private static void EnsureIdleAssassinFrames()
        {
            if (_idleAssassinFramesTried)
                return;
            _idleAssassinFramesTried = true;
            try
            {
                for (int i = 0; i < IdleAssassinFrameCount; i++)
                    IdleAssassinSprites[i] = LoadFx("nrcs_idle_assassin_" + i.ToString("00"));
            }
            catch (Exception ex)
            {
                ModEntry.Log("加载刺客待机立绘帧失败：" + ex.Message);
            }
        }

        // 通用待机立绘绘制：供 knight/rogue/mage/assassin 之外、提供了 nrcs_idle_<id>_00..07 的角色使用。
        // frames 由 PlayerAppearancePatch 预先从 IdleFrames.Get 取好传入，避免重复查缓存。
        internal static void DrawIdleGeneric(RectTransform layer, float px, float py, float cell, bool flip, string characterId, Sprite[] frames)
        {
            if (layer == null || cell <= 0f || frames == null || frames.Length == 0)
                return;
            try
            {
                int frame = (int)(Time.unscaledTime * IdleFrames.Fps) % frames.Length;
                Sprite sprite = frames[frame];
                if (sprite == null)
                    return;

                // 与静态立绘同尺寸同对齐：宽度一格，高度按素材原始宽高比，居中、脚底对齐。
                float width = PortraitWidth(cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (cell - width) * 0.5f;
                float y = py + cell - height;
                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_idle_" + characterId;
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
                _genericIdleImages[characterId] = image;
                _genericIdleLastFrame[characterId] = frame;
            }
            catch (Exception ex)
            {
                ModEntry.Log("通用待机立绘绘制失败 " + characterId + "：" + ex.Message);
            }
        }

        // DrawStep 每帧换通用待机帧；盒子层每帧重建会销毁旧 Image，Unity == null 安全跳过。
        internal static void PollIdleGeneric(string characterId)
        {
            if (string.IsNullOrEmpty(characterId))
                return;
            if (!_genericIdleImages.TryGetValue(characterId, out var image) || image == null)
                return;
            try
            {
                Sprite[] frames = IdleFrames.Get(characterId);
                if (frames == null || frames.Length == 0)
                    return;
                int frame = (int)(Time.unscaledTime * IdleFrames.Fps) % frames.Length;
                _genericIdleLastFrame.TryGetValue(characterId, out int last);
                if (frame == last)
                    return;
                _genericIdleLastFrame[characterId] = frame;
                Sprite sprite = frames[frame];
                if (sprite != null)
                    image.sprite = sprite;
            }
            catch (Exception ex)
            {
                ModEntry.Log("通用待机立绘换帧失败 " + characterId + "：" + ex.Message);
            }
        }

        // ---------- 法师：落雷 ----------
        // 施法动作是否应替换立绘：从点击技能到动作播完（0.96 秒）。
        internal static bool MageCastActive
        {
            get
            {
                if (!_casting)
                    return false;
                return Time.unscaledTime - _castStart < MageCastSeconds;
            }
        }

        private static void BeginMageCast()
        {
            _casting = true;
            _castResolved = false;
            _castStart = Time.unscaledTime;
            _mageCastImage = null;
            _lastMageCastFrame = -1;
            ModEntry.Log("法师开始施法：落雷。");
        }

        // 施法动作画在法师单位盒子上，与待机 gif 同高（一格）、脚底对齐；
        // 水平方向按法师本体在画布中的位置反推，保证施法与待机切换时不左右跳。
        internal static void DrawMageCast(RectTransform layer, float px, float py, float cell, bool flip)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                EnsureMageCastFrames();
                int frame = Math.Min(MageCastFrameCount - 1, (int)((Time.unscaledTime - _castStart) * MageCastFps));
                Sprite sprite = MageCastSprites[frame];
                if (sprite == null)
                    return;

                float height = cell;
                float width = height * sprite.rect.width / sprite.rect.height;
                float x = px + cell * 0.5f - width * MageCastCasterCenter;
                float y = py + cell - height;

                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_mage_cast";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                if (flip)
                {
                    // 绕法师本体中心镜像，避免翻转后本体偏离格子中心。
                    RectTransform rt = image.rectTransform;
                    rt.pivot = new Vector2(MageCastCasterCenter, 1f);
                    rt.anchoredPosition = new Vector2(x + width * MageCastCasterCenter, -y);
                    rt.localScale = new Vector3(-1f, 1f, 1f);
                }
                _mageCastImage = image;
                _lastMageCastFrame = frame;
            }
            catch (Exception ex)
            {
                ModEntry.Log("法师施法动作绘制失败：" + ex.Message);
            }
        }

        // 由 DrawStep 每帧驱动（含待机）：推进施法帧、动作结束结算落雷、补刀落雷计时。
        internal static void PollMageSkills()
        {
            try
            {
                float now = Time.unscaledTime;

                // 待机时点击技能不会触发原版视图重建，PlayerLook 不执行 → 施法帧画不出来。
                // 施法期间（以及结束那一帧）主动强制重建，与翻滚动画同一套驱动方式。
                bool castNow = MageCastActive;
                if (castNow || _prevMageCastActive)
                    ForceViewRebuild();
                _prevMageCastActive = castNow;

                if (_casting)
                {
                    float elapsed = now - _castStart;

                    // 换帧由这里完成，不依赖 PlayerLook 重建，避免施法期间视图不刷新导致 animation 停顿。
                    if (_mageCastImage != null && _castResolved == false && elapsed < MageCastSeconds)
                    {
                        int frame = Math.Min(MageCastFrameCount - 1, (int)(elapsed * MageCastFps));
                        if (frame != _lastMageCastFrame)
                        {
                            Sprite sprite = MageCastSprites[frame];
                            if (sprite != null)
                            {
                                _lastMageCastFrame = frame;
                                _mageCastImage.sprite = sprite;
                            }
                        }
                    }

                    if (!_castResolved && elapsed >= MageCastSeconds)
                        ResolveThunder();

                    if (elapsed >= MageCastSeconds + 0.1f)
                    {
                        _casting = false;
                        _mageCastImage = null;
                    }
                }

                if (_followPending && now >= _followAt)
                {
                    _followPending = false;
                    Battle battle = SkillRuntime.CurrentBattle;
                    Unit target = battle != null ? battle.Find(_followTargetId) : null;
                    if (battle != null && target != null && !BurnEffects.Incapacitated(target))
                    {
                        // 补刀落雷不传导：整段伤害期间抑制"受击即连锁"。
                        StatusEffects.PushChainSuppress();
                        try
                        {
                            StatusEffects.SpawnBolt(target.Pos);
                            StatusEffects.ApplyShockLayer(battle, target);
                            DirectHit(battle, target, _followDamage);
                        }
                        finally
                        {
                            StatusEffects.PopChainSuppress();
                        }
                        if (!BurnEffects.Incapacitated(target) && StatusEffects.TryStun(target, ThunderStunChance))
                            ModEntry.Log("补刀落雷眩晕：" + target.Id + "。");
                        RequestPlaybackFlush();
                        ModEntry.Log("落雷补刀：" + target.Id + "，" + _followDamage + " 点。");
                    }
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("法师技能推进失败：" + ex.Message);
            }
        }

        // 施法结束：锁定 7×7 内最近目标落下 8 点落雷，随后自动闪电链。
        private static void ResolveThunder()
        {
            _castResolved = true;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null)
                return;

            Unit target = FindThunderTarget(battle, battle.Player.Pos, -1, null);
            if (target == null)
            {
                ModEntry.Log("落雷未锁定目标，技能照常进入冷却。");
                return;
            }

            StrikeLightning(battle, target, ThunderDamage);

            HashSet<int> hit = new HashSet<int>();
            hit.Add(target.Id);

            Unit victim = target;
            bool chained = false;
            for (int i = 1; i <= ThunderChainMax; i++)
            {
                // 优先挑没被打过的敌人，避免只盯着两个人 A→B→A 而漏掉范围内的第三人。
                Unit next = FindThunderTarget(battle, victim.Pos, victim.Id, hit);
                if (next == null)
                    break;

                chained = true;
                hit.Add(next.Id);
                StatusEffects.AddThunderArc(victim.Pos, next.Pos);
                StrikeLightning(battle, next, ThunderDamage + ThunderChainStep * i);
                victim = next;
            }

            // 落雷降下时附近没有可传导的敌人：短暂延迟后对初始目标补一道伤害翻倍、不传导的落雷。
            if (!chained)
            {
                _followPending = true;
                _followTargetId = target.Id;
                _followAt = Time.unscaledTime + ThunderFollowDelay;
                _followDamage = ThunderDamage * 2;
            }

            RequestPlaybackFlush();
        }

        private static void StrikeLightning(Battle battle, Unit unit, int damage)
        {
            StatusEffects.SpawnBolt(unit.Pos);
            // 落雷自身的伤害与叠层不再触发"受击即连锁"，连锁由 ResolveThunder 显式逐跳结算。
            StatusEffects.PushChainSuppress();
            try
            {
                StatusEffects.ApplyShockLayer(battle, unit);
                DirectHit(battle, unit, damage);
            }
            finally
            {
                StatusEffects.PopChainSuppress();
            }
            if (!BurnEffects.Incapacitated(unit) && StatusEffects.TryStun(unit, ThunderStunChance))
                ModEntry.Log("落雷眩晕：" + unit.Id + "。");
            ModEntry.Log("落雷命中：" + unit.Id + "，" + damage + " 点。");
        }

        // 最近敌人：切比雪夫 7×7 内，墙体不阻挡、关着的房间门阻挡（与索敌规则一致）。
        // 先只找没被打过的目标，没有再退回允许重复（A→B→A）。
        private static Unit FindThunderTarget(Battle battle, Pos from, int excludeId, HashSet<int> hit)
        {
            Unit best = PickThunderTarget(battle, from, excludeId, hit, true);
            if (best == null)
                best = PickThunderTarget(battle, from, excludeId, hit, false);
            return best;
        }

        private static Unit PickThunderTarget(Battle battle, Pos from, int excludeId, HashSet<int> hit, bool skipHit)
        {
            Unit best = null;
            int bestDistance = int.MaxValue;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || unit.Id == excludeId)
                    continue;
                if (BurnEffects.Incapacitated(unit))
                    continue;
                if (skipHit && hit != null && hit.Contains(unit.Id))
                    continue;

                int dx = Math.Abs(unit.Pos.X - from.X);
                int dy = Math.Abs(unit.Pos.Y - from.Y);
                int distance = Math.Max(dx, dy);
                if (distance <= 0 || distance > ThunderRange || distance >= bestDistance)
                    continue;
                if (DoorOnLine(battle, from, unit.Pos))
                    continue;

                bestDistance = distance;
                best = unit;
            }
            return best;
        }

        // 只判定房门：墙壁不阻挡索敌/传导，未打开的房间门阻挡。
        private static bool DoorOnLine(Battle battle, Pos from, Pos to)
        {
            if (battle == null || battle.Doors == null || battle.Doors.Count == 0)
                return false;

            int x0 = from.X;
            int y0 = from.Y;
            int x1 = to.X;
            int y1 = to.Y;
            int dx = Math.Abs(x1 - x0);
            int dy = Math.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;
            int x = x0;
            int y = y0;

            for (int guard = 0; guard < 64; guard++)
            {
                if (x == x1 && y == y1)
                    break;

                int e2 = err * 2;
                if (e2 > -dy)
                {
                    err -= dy;
                    x += sx;
                }
                if (e2 < dx)
                {
                    err += dx;
                    y += sy;
                }
                if (x == x1 && y == y1)
                    break;

                Pos cell = new Pos(x, y);
                int doorCount = battle.Doors.Count;
                for (int i = 0; i < doorCount; i++)
                {
                    Door door = battle.Doors[i];
                    if (door != null && !door.Open && door.Pos == cell)
                        return true;
                }
            }
            return false;
        }

        // 第一次点击技能只进入预览；玩家做别的动作时取消，不扣 AP 也不进冷却。
        internal static void CancelThunderPreview()
        {
            if (!_thunderPending)
                return;
            _thunderPending = false;
            ModEntry.Log("落雷的施法预览已取消。");
        }

        // 预览：7×7 打击范围外框 + 范围内敌人的高亮（最近目标更亮，被房门挡住的标红）。
        internal static void DrawThunderPreview(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (!_thunderPending || layer == null || cell <= 0f || battle == null || battle.Player == null)
                return;
            try
            {
                Pos origin = battle.Player.Pos;
                float pulse = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 3f);
                float span = cell * (ThunderRange * 2 + 1);
                CharacterUi.Frame(
                    layer,
                    originX + (origin.X - ThunderRange) * cell,
                    originY + (origin.Y - ThunderRange) * cell,
                    span,
                    span,
                    2f,
                    new Color(0.55f, 0.85f, 1f, 0.4f + 0.35f * pulse));

                Unit primary = FindThunderTarget(battle, origin, -1, null);
                foreach (Unit unit in battle.Units)
                {
                    if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                        continue;

                    int dx = Math.Abs(unit.Pos.X - origin.X);
                    int dy = Math.Abs(unit.Pos.Y - origin.Y);
                    if (Math.Max(dx, dy) > ThunderRange)
                        continue;

                    bool blocked = DoorOnLine(battle, origin, unit.Pos);
                    Color fill = blocked
                        ? new Color(1f, 0.35f, 0.35f, 0.18f)
                        : new Color(0.5f, 0.9f, 1f, 0.2f + 0.16f * pulse);

                    float x = originX + unit.Pos.X * cell;
                    float y = originY + unit.Pos.Y * cell;
                    Image marker = CharacterUi.Box(layer, x + 6f, y + 6f, cell - 12f, cell - 12f, fill);
                    marker.gameObject.name = "nrcs_thunder_preview";
                    marker.raycastTarget = false;

                    if (primary != null && unit.Id == primary.Id)
                        CharacterUi.Frame(layer, x + 3f, y + 3f, cell - 6f, cell - 6f, 3f,
                            new Color(0.75f, 0.95f, 1f, 0.9f));
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("落雷范围预览绘制失败：" + ex.Message);
            }
        }

        private static void EnsureMageCastFrames()
        {
            if (_mageCastFramesTried)
                return;
            _mageCastFramesTried = true;
            try
            {
                for (int i = 0; i < MageCastFrameCount; i++)
                    MageCastSprites[i] = LoadFx("nrcs_mage_cast_" + i.ToString("00"));
            }
            catch (Exception ex)
            {
                ModEntry.Log("加载法师施法动作帧失败：" + ex.Message);
            }
        }

        // 移动时撞到敌人：路径上（含起终点）相邻的敌人各受 5 点，单次移动不重复。
        internal static void OnPlayerMoved(Battle battle, Pos from)
        {
            if (!_gbActive || battle == null || battle.Player == null)
                return;

            Pos to = battle.Player.Pos;
            if (to == from)
                return;

            _gbHitThisMove.Clear();
            int dx = to.X - from.X;
            int dy = to.Y - from.Y;
            int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (steps <= 0)
                return;

            for (int i = 0; i <= steps; i++)
            {
                int x = from.X + (int)Math.Round((double)dx * i / steps);
                int y = from.Y + (int)Math.Round((double)dy * i / steps);

                foreach (Unit unit in battle.Units)
                {
                    if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                        continue;
                    if (_gbHitThisMove.Contains(unit.Id))
                        continue;
                    if (Math.Abs(unit.Pos.X - x) > 1 || Math.Abs(unit.Pos.Y - y) > 1)
                        continue;

                    _gbHitThisMove.Add(unit.Id);
                    DirectHit(battle, unit, CollisionDamage);
                    ModEntry.Log("地堂刀撞到单位 " + unit.Id + "，" + CollisionDamage + " 点。");
                }
            }
        }

        // 地堂刀持续期间改用八方向直线位移：绕过原版四向 Flood 寻路，
        // 斜向点击不会再走成 L 形。沿途不吃原版寻路，只做纯位移。
        internal static bool GroundBladeMove(Battle battle, Unit actor, Pos dest, bool dry, out string why)
        {
            why = "reach";
            if (battle == null || actor == null || !battle.Grid.InBounds(dest))
                return false;

            try
            {
                Pos from = actor.Pos;
                int dx = dest.X - from.X;
                int dy = dest.Y - from.Y;
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                int maxCells = battle.MoveCellsOf(actor);
                if (dist <= 0 || dist > maxCells)
                    return false;
                if (!battle.Grid.Walkable(dest) || battle.IsOccupied(dest))
                    return false;

                List<Pos> path = StraightPath(battle, from, dest);
                if (path.Count == 0)
                    return false;

                bool free = actor.FreeSteps > 0 && actor.SprintMoves <= 0 && path.Count <= actor.FreeSteps;
                int cost = free ? 0 : battle.MoveCost();
                if (actor.AP < cost)
                {
                    why = "ap";
                    return false;
                }
                if (dry)
                {
                    why = null;
                    return true;
                }

                Pos landing = path[path.Count - 1];
                actor.AP -= cost;
                if (free)
                    actor.FreeSteps -= path.Count;
                else if (actor.SprintMoves > 0)
                    actor.SprintMoves--;

                actor.Facing = DirUtil.Toward(from, landing, actor.Facing);
                actor.Pos = landing;
                actor.WalkedRound = battle.Round;

                try
                {
                    EmitMoved(battle, actor, path.Count, from, landing);
                }
                catch (Exception ex)
                {
                    ModEntry.Log("地堂刀位移事件发送失败：" + ex.Message);
                }

                why = null;
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("地堂刀位移失败：" + ex.Message);
                why = "reach";
                return false;
            }
        }

        // 0.3.7 起移动会先经 ActionDesk.CheckMove 报价；地堂刀允许八方向直线远距离位移，
        // 原版四向 Flood 报价会把这类落点判成 reach，这里在 CheckMove 前给出允许的报价。
        private static FieldInfo _planDoField;
        private static FieldInfo _priceApField;
        private static FieldInfo _priceFreeField;
        private static MethodInfo _quoteYesMethod;
        private static bool _quoteReady;

        internal static bool TryGroundBladeAllowedQuote(Battle battle, Unit actor, Pos dest, out ActionQuote quote)
        {
            quote = default;
            if (battle == null || actor == null || !battle.Grid.InBounds(dest))
                return false;

            Pos from = actor.Pos;
            int dx = dest.X - from.X;
            int dy = dest.Y - from.Y;
            int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
            int maxCells = battle.MoveCellsOf(actor);
            if (dist <= 0 || dist > maxCells)
                return false;
            if (!battle.Grid.Walkable(dest) || battle.IsOccupied(dest))
                return false;

            List<Pos> path = StraightPath(battle, from, dest);
            if (path.Count == 0)
                return false;

            bool free = actor.FreeSteps > 0 && actor.SprintMoves <= 0 && path.Count <= actor.FreeSteps;
            int cost = free ? 0 : battle.MoveCost();
            if (actor.AP < cost)
                return false;

            try
            {
                if (!_quoteReady)
                {
                    _quoteReady = true;
                    Type planType = typeof(ActionPlan);
                    Type priceType = typeof(ActionPrice);
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    _planDoField = planType.GetField("Do", flags);
                    _priceApField = priceType.GetField("Ap", flags);
                    _priceFreeField = priceType.GetField("FreeSteps", flags);
                    _quoteYesMethod = typeof(ActionQuote).GetMethod("Yes", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                }
                if (_planDoField == null || _priceApField == null || _priceFreeField == null || _quoteYesMethod == null)
                    return false;

                object plan = Activator.CreateInstance(typeof(ActionPlan));
                _planDoField.SetValue(plan, BattleAction.Move(dest));
                object price = Activator.CreateInstance(typeof(ActionPrice));
                _priceApField.SetValue(price, cost);
                _priceFreeField.SetValue(price, free ? path.Count : 0);

                object result = _quoteYesMethod.Invoke(null, new[] { plan, price });
                if (!(result is ActionQuote))
                    return false;
                quote = (ActionQuote)result;
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("地堂刀移动报价失败：" + ex.Message);
                return false;
            }
        }

        // Bresenham 直线取格；墙、关门或单位挡路时停在它前面，只走已确认的格子。
        private static List<Pos> StraightPath(Battle battle, Pos from, Pos to)
        {
            List<Pos> path = new List<Pos>();
            int x = from.X;
            int y = from.Y;
            int x1 = to.X;
            int y1 = to.Y;
            int adx = Math.Abs(x1 - x);
            int ady = Math.Abs(y1 - y);
            int sx = Math.Sign(x1 - x);
            int sy = Math.Sign(y1 - y);
            int err = adx - ady;

            while (x != x1 || y != y1)
            {
                int e2 = 2 * err;
                bool stepX = e2 > -ady;
                bool stepY = e2 < adx;
                if (stepX)
                {
                    err -= ady;
                    x += sx;
                }
                if (stepY)
                {
                    err += adx;
                    y += sy;
                }

                Pos next = new Pos(x, y);
                if (!battle.Grid.Walkable(next) || battle.IsOccupied(next))
                    break;

                if (stepX && stepY)
                {
                    Pos sideA = new Pos(x - sx, y);
                    Pos sideB = new Pos(x, y - sy);
                    if (!battle.Grid.Walkable(sideA) && !battle.Grid.Walkable(sideB))
                        break;
                }

                path.Add(next);
            }

            return path;
        }

        private static HashSet<Pos> ReachableCells(Battle battle, Pos start, int maxCells)
        {
            HashSet<Pos> result = new HashSet<Pos>();
            Dictionary<Pos, int> depth = new Dictionary<Pos, int>();
            Queue<Pos> queue = new Queue<Pos>();
            depth[start] = 0;
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                Pos cur = queue.Dequeue();
                int d = depth[cur];
                if (d >= maxCells)
                    continue;

                foreach (Pos step in Dir8)
                {
                    Pos next = new Pos(cur.X + step.X, cur.Y + step.Y);
                    if (depth.ContainsKey(next))
                        continue;
                    if (!battle.Grid.Walkable(next) || battle.IsOccupied(next))
                        continue;

                    if (step.X != 0 && step.Y != 0)
                    {
                        Pos sideA = new Pos(cur.X + step.X, cur.Y);
                        Pos sideB = new Pos(cur.X, cur.Y + step.Y);
                        if (!battle.Grid.Walkable(sideA) && !battle.Grid.Walkable(sideB))
                            continue;
                    }

                    depth[next] = d + 1;
                    result.Add(next);
                    queue.Enqueue(next);
                }
            }

            return result;
        }

        private static void DrawGroundBladeRange(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            Unit player = battle.Player;
            int maxCells = battle.MoveCellsOf(player);
            if (maxCells <= 0)
                return;

            // 对齐整像素：避免 live/缓存两套坐标亚像素错位导致的 shimmer 闪烁。
            int ox = Mathf.RoundToInt(originX);
            int oy = Mathf.RoundToInt(originY);
            int cs = Mathf.RoundToInt(cell);
            float pulse = 0.10f + 0.03f * Mathf.Sin(Time.unscaledTime * 2f);
            HashSet<Pos> cells = ReachableCells(battle, player.Pos, maxCells);
            foreach (Pos pos in cells)
            {
                float x = ox + pos.X * cs;
                float y = oy + pos.Y * cs;
                Image fill = CharacterUi.Box(layer, x + 3f, y + 3f, cs - 6f, cs - 6f,
                    new Color(0.52f, 0.95f, 0.7f, pulse));
                fill.gameObject.name = "nrcs_gb_range";
                fill.raycastTarget = false;
                CharacterUi.Frame(layer, x + 3f, y + 3f, cs - 6f, cs - 6f, 1.5f,
                    new Color(0.52f, 0.95f, 0.7f, 0.36f));
            }
        }

        private static void StartSpin(Pos center)
        {
            _gbSpinPos = center;
            _gbSpinStart = Time.unscaledTime;
        }

        // 持续期间绘制可达范围高亮；结束时播放一次回旋斩。
        // 滚动动画已移到 DrawGroundBladeAnim，由 PlayerLook 补丁直接画在单位盒子上，
        // 这样才能跟随主体的移动插值（画在这里的 overlay 层不继承单位盒子的 Motion 偏移）。
        internal static void DrawGroundBlade(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;

            // 只在静止选格时画可达范围：动作播放中（移动插值等）角色立绘还没到目标格，
            // 绿框锚定逻辑格会与立绘错位，干脆移动期间不显示，停稳后在新位置重画。
            if (_gbActive && battle != null && battle.Player != null && !IsViewPlaying())
                DrawGroundBladeRange(layer, battle, originX, originY, cell);

            if (_gbSpinStart <= 0f)
                return;

            float t = Time.unscaledTime - _gbSpinStart;
            if (t >= SpinLife)
            {
                _gbSpinStart = 0f;
                return;
            }

            int spinFrame = Math.Min(SpinFrames - 1, (int)(t / SpinLife * SpinFrames));
            Sprite spin = LoadFx("nrcs_gb_spin_" + spinFrame.ToString("00"));
            if (spin == null)
                return;

            float spinSize = cell * 3.4f;
            float sx = originX + (_gbSpinPos.X + 0.5f) * cell - spinSize * 0.5f;
            float sy = originY + (_gbSpinPos.Y + 0.5f) * cell - spinSize * 0.5f;
            Image image2 = CharacterUi.Box(layer, sx, sy, spinSize, spinSize, Color.white);
            image2.gameObject.name = "nrcs_gb_spin";
            image2.sprite = spin;
            image2.preserveAspect = true;
            image2.raycastTarget = false;
        }

        // 滚动动画：由 PlayerLook 补丁每帧调用，直接画在玩家单位盒子 layer 上。
        // 单位盒子每帧被 UnitBox 清空重画，且原版移动时会在盒子上挂 Motion 做像素插值，
        // 所以画在这里的 gif 会与立绘同层、同生命周期，并严格跟随主体的平滑位移。
        internal static void DrawGroundBladeAnim(RectTransform layer, float px, float py, float cell)
        {
            if (layer == null || cell <= 0f || !_gbActive)
                return;

            try
            {
                int frame = (int)(Time.unscaledTime * MoveFps) % MoveFrames;
                Sprite sprite = LoadFx("nrcs_gb_move_" + frame.ToString("00"));
                if (sprite == null)
                    return;

                // 帧内容约占贴图的 88%，放大到 ~1.15 格让可见球体与人物立绘尺寸一致。
                float size = cell * 1.15f;
                float x = px + (cell - size) * 0.5f;
                float y = py + (cell - size) * 0.5f;
                Image image = CharacterUi.Box(layer, x, y, size, size, Color.white);
                image.gameObject.name = "nrcs_gb_anim";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
            }
            catch (Exception ex)
            {
                ModEntry.Log("地堂刀动画绘制失败：" + ex.Message);
            }
        }

        internal static Sprite LoadFx(string key)
        {
            Sprite sprite;
            if (FxSprites.TryGetValue(key, out sprite))
                return sprite;
            sprite = CharacterUi.LoadSprite(ModEntry.ModId + ":" + key);

            // 像素动画放大时保持锐利边缘，避免滤镜糊成一团。
            if (sprite != null && (key.StartsWith("nrcs_gb_", StringComparison.Ordinal)
                || key.StartsWith("nrcs_roll_", StringComparison.Ordinal)
                || key.StartsWith("nrcs_iai_", StringComparison.Ordinal)
                || key.StartsWith("nrcs_idle_", StringComparison.Ordinal)
                || key.StartsWith("nrcs_mage_cast_", StringComparison.Ordinal)
                || key.StartsWith("nrcs_fx_thunder", StringComparison.Ordinal)
                || key.StartsWith("nrcs_fx_arc", StringComparison.Ordinal)
                || key.StartsWith("nrcs_fx_shadow_slash", StringComparison.Ordinal)
                || key.StartsWith("nrcs_eng_", StringComparison.Ordinal)
                || key.StartsWith("nrcs_vampire_", StringComparison.Ordinal)))
            {
                try
                {
                    sprite.texture.filterMode = FilterMode.Point;
                    sprite.texture.Apply(false, false);
                }
                catch (Exception ex)
                {
                    ModEntry.Log("设置 " + key + " 采样模式失败：" + ex.Message);
                }
            }

            FxSprites[key] = sprite;
            return sprite;
        }

        // 翻滚动作：由 PlayerLook 补丁每帧调用，画在玩家单位盒子上，移动插值期间替换立绘。
        internal static void DrawRollAnim(RectTransform layer, float px, float py, float cell, bool flip)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                // 从武装时刻起算相对时间，每次翻滚都从第 0 帧顺序播放；
                // 一轮播完钳制在最后一帧，避免循环回跳造成闪烁，等窗口结束切回立绘。
                float t = Time.unscaledTime - _rollArmedAt;
                int frame = Math.Min(RollFrames - 1, (int)(t * RollFps));
                Sprite sprite = LoadFx("nrcs_roll_" + frame.ToString("00"));
                if (sprite == null)
                    return;

                // 角色动作铺满一格，与立绘同尺寸；跟随移动插值坐标 px/py。
                float size = cell;
                float x = px + (cell - size) * 0.5f;
                float y = py + (cell - size) * 0.5f;
                Image image = CharacterUi.Box(layer, x, y, size, size, Color.white);
                image.gameObject.name = "nrcs_roll_anim";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                // 镜像必须绕中心轴翻转：CharacterUi.Rect 默认 pivot 在左上角 (0,1)，
                // 直接 localScale=(-1,1,1) 会绕左边缘翻，把整张图向左推一个自身宽度（≈1 格），
                // 斜向/向左翻滚时就表现为特效整体偏移一格。改到顶中 pivot 并重设 anchoredPosition，
                // 与站立立绘（PlayerAppearance）的镜像处理一致，位置不变只翻面。
                if (flip)
                {
                    RectTransform rt = image.rectTransform;
                    rt.pivot = new Vector2(0.5f, 1f);
                    rt.anchoredPosition = new Vector2(x + size * 0.5f, -y);
                    rt.localScale = new Vector3(-1f, 1f, 1f);
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("翻滚动画绘制失败：" + ex.Message);
            }
        }

        // 剑光播放时先隐藏站立立绘；原生移动到达终点后立即恢复，无需等整段 gif 播完。
        internal static bool IaiAnimActive
        {
            get
            {
                if (_slashStart <= 0f)
                    return false;
                float t = Time.unscaledTime - _slashStart;
                if (t < 0f)
                    return false;
                int dx = _slashLanding.X - _slashFrom.X;
                int dy = _slashLanding.Y - _slashFrom.Y;
                int steps = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
                float moveDuration = Mathf.Min(0.6f, 0.13f * steps) + 0.08f;
                return t < moveDuration;
            }
        }

        // 居合斩剑光：由 StatusEffects.Draw 每帧调用，沿突进方向旋转铺开在 overlay 层。
        internal static void DrawIaiSlash(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (_slashStart <= 0f || layer == null || cell <= 0f)
                return;
            float t = Time.unscaledTime - _slashStart;
            float dur = IaiSlashFrames / IaiSlashFps;
            if (t >= dur)
            {
                _slashStart = 0f;
                return;
            }
            try
            {
                int frame = (int)(t * IaiSlashFps) % IaiSlashFrames;
                Sprite sprite = LoadFx("nrcs_iai_slash_" + frame.ToString("00"));
                if (sprite == null)
                    return;

                // 恢复 0.9.18 的等比尺寸：高度 1.1 格，宽度按 300:45 自动计算。
                float height = cell * 1.1f;
                float width = height * sprite.rect.width / sprite.rect.height;
                float cx = originX + (_slashFrom.X + _slashLanding.X) * 0.5f * cell + cell * 0.5f;
                float cy = originY + (_slashFrom.Y + _slashLanding.Y) * 0.5f * cell + cell * 0.5f;

                Image image = CharacterUi.Box(layer, 0f, 0f, width, height, Color.white);
                image.gameObject.name = "nrcs_iai_slash_fx";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                RectTransform rt = image.rectTransform;
                // Box 默认 pivot 在左上角；旋转需绕中心，改 pivot 并把中心定位到 (cx, cy)。
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(cx, -cy);
                // gif 基准方向向右。左向改用水平镜像，不再旋转 180° 把人物上下颠倒；
                // 斜向左方在镜像后的基准上补足角度，右向与上下仍按原方向旋转。
                bool mirror = _slashDir.X < 0;
                float angle = Mathf.Atan2(-_slashDir.Y, _slashDir.X) * Mathf.Rad2Deg;
                if (mirror)
                    angle -= 180f;
                rt.localRotation = Quaternion.Euler(0f, 0f, angle);
                rt.localScale = new Vector3(mirror ? -1f : 1f, 1f, 1f);
            }
            catch (Exception ex)
            {
                ModEntry.Log("居合斩剑光绘制失败：" + ex.Message);
            }
        }

        // ---------- 选格高亮 ----------

        internal static void DrawLanding(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (!_landingPending || battle == null || battle.Player == null || cell <= 0f)
                return;

            float pulse = 0.14f + 0.06f * Mathf.Sin(Time.unscaledTime * 5f);
            Pos from = battle.Player.Pos;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;

                    Pos pos = new Pos(from.X + dx, from.Y + dy);
                    if (!CanLand(battle, pos))
                        continue;

                    float x = originX + pos.X * cell;
                    float y = originY + pos.Y * cell;
                    Image fill = CharacterUi.Box(layer, x + 2f, y + 2f, cell - 4f, cell - 4f,
                        new Color(0.45f, 1f, 0.65f, pulse));
                    fill.gameObject.name = "nrcs_roll_cell";
                    fill.raycastTarget = false;
                    CharacterUi.Frame(layer, x + 2f, y + 2f, cell - 4f, cell - 4f, 1.5f,
                        new Color(0.6f, 1f, 0.75f, 0.62f));
                }
            }
        }

        // ---------- 工具 ----------

        internal static bool IsAttack(ActionType type)
        {
            switch (type)
            {
                case ActionType.Shoot:
                case ActionType.ShootAt:
                case ActionType.Melee:
                case ActionType.LightMelee:
                case ActionType.KnockMelee:
                case ActionType.Charge:
                case ActionType.Snipe:
                case ActionType.Retaliate:
                case ActionType.Band:
                case ActionType.Volley:
                case ActionType.TwinStrike:
                case ActionType.Cqb:
                case ActionType.HandShot:
                case ActionType.Bolt:
                case ActionType.Throw:
                case ActionType.Zap:
                    return true;
                default:
                    return false;
            }
        }
    }

    // 左键点击空格时，若正在选翻滚落点，则把点击引导到原版的 PickMove 流程；居合斩则用点击方向突进。
    internal static class RogueLandingClickPatch
    {
        private static bool Prefix(int x, int y, bool right, ref bool ____moveMode)
        {
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null)
                return true;

            // 精灵「专注射击」：瞄准状态下点击格子直接射箭，点击敌人也优先射箭。
            if (ElfSkills.TryHandleCellClick(battle, x, y, right))
                return false;

            if (AlchemistSkills.AimPending)
            {
                if (right)
                {
                    AlchemistSkills.CancelAim();
                    return false;
                }

                AlchemistSkills.TryThrow(battle, new Pos(x, y));
                return false;
            }

            if (RogueSkills.DashPending)
            {
                if (right)
                {
                    RogueSkills.CancelDash();
                    return false;
                }

                RogueSkills.TryIaiDash(battle, new Pos(x, y));
                return false;
            }

            if (!RogueSkills.LandingPending || right)
                return true;

            if (!RogueSkills.CanLand(battle, new Pos(x, y)))
                return true;

            ____moveMode = true;
            return true;
        }
    }

    // 选格状态下，点击合法落点直接执行移动（跳过原版需要点击两次的确认）。
    internal static class RogueLandingPickPatch
    {
        private static bool Prefix(Pos p, ref bool ____pendMove, ref Pos ____pendMovePos)
        {
            if (!RogueSkills.LandingPending)
                return true;

            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null)
                return true;

            if (!RogueSkills.CanLand(battle, p))
            {
                ModEntry.Log("翻滚落点无效，请选择自身周围 3×3 内的空格。");
                return false;
            }

            ____pendMove = true;
            ____pendMovePos = p;
            return true;
        }
    }

    // 选格状态下的移动：临时给予免费步数，让原版移动完整结算（警戒、察觉等都照常）。
    internal static class RogueLandingDoPatch
    {
        private static bool Prefix(BattleAction a, ref bool ____moveMode)
        {
            if (RogueSkills.DashPending)
                RogueSkills.CancelDash();
            if (AlchemistSkills.AimPending)
                AlchemistSkills.CancelAim();

            if (!RogueSkills.LandingPending)
                return true;

            Battle battle = SkillRuntime.CurrentBattle;

            if (a.Type != ActionType.Move)
            {
                RogueSkills.CancelLanding();
                ____moveMode = false;
                return true;
            }

            if (battle == null || battle.Player == null)
            {
                RogueSkills.CancelLanding();
                ____moveMode = false;
                return true;
            }

            if (!RogueSkills.CanLand(battle, a.Cell))
            {
                ModEntry.Log("翻滚落点无效。");
                ____moveMode = true;
                return false;
            }

            RogueSkills.BeginFreeMove(battle);
            // 移动已确认合法：在原版 Do 执行（RecApply + StartPlayback）之前武装翻滚动画，
            // 确保特效出现在移动第一帧并跟随整个起点→终点插值，而不是落地后才出现。
            RogueSkills.BeginRollAnim();
            return true;
        }

        private static void Postfix(ref bool __result, ref bool ____moveMode)
        {
            bool active = RogueSkills.FreeMoveActive;
            RogueSkills.EndFreeMove();
            if (!active)
                return;

            if (__result)
            {
                RogueSkills.CompleteLanding();
                ____moveMode = false;
            }
            else
            {
                // 移动未生效：取消武装，避免翻滚动画残留。
                RogueSkills.CancelRollAnim();
                ____moveMode = true;
            }
        }
    }

    // 翻滚 gif 的重建驱动已移至 RogueSkills.PollRollRebuild，由 BattleStepFxPatch.Postfix
    // 每帧（含待机）调用；此处不再 patch FlushRebuild——待机时 BattleView.Step 因 _playing=false
    // 在开头 early return，根本不调 FlushRebuild，无法在结束帧收尾恢复立绘。

    // 记录一次玩家攻击的作用域，用于"本回合下一次攻击暴击率 +50%"。
    internal static class RogueAttackScopePatch
    {
        private static void Prefix(Battle __instance, BattleAction a)
        {
            if (__instance == null || __instance.Player == null)
                return;

            if (a.Type == ActionType.EndTurn)
            {
                RogueSkills.ArmDodge();
                AssassinSkills.OnEndTurn();
                return;
            }

            Unit actor = __instance.ActorOf(a);
            if (actor == null || actor.Id != __instance.Player.Id || !RogueSkills.IsAttack(a.Type))
                return;

            RogueSkills.EnterAttackScope();
        }

        private static void Postfix(Battle __instance, BattleAction a)
        {
            if (__instance == null || __instance.Player == null)
                return;
            if (a.Type == ActionType.EndTurn)
                return;

            Unit actor = __instance.ActorOf(a);
            if (actor == null || actor.Id != __instance.Player.Id || !RogueSkills.IsAttack(a.Type))
                return;

            RogueSkills.ExitAttackScope();
        }
    }

    // 下一次攻击的暴击判定 +50%。
    internal static class RogueCritRollPatch
    {
        private static void Prefix(ref int permille, Unit shooter)
        {
            if (!RogueSkills.CritBonusActive)
                return;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null || shooter == null || shooter.Id != battle.Player.Id)
                return;
            permille += RogueSkills.CritBonus();
        }
    }

    // 敌人回合的首次受击：借用原版幸运闪避通道，免疫整次伤害（流血不经过此处）。
    // 地堂刀持续期间玩家无敌也走同一入口：直接判为闪避，跳过整次伤害结算。
    internal static class RogueDodgePatch
    {
        private static void Postfix(Battle b, Unit t, int dmg, ref bool __result)
        {
            if (b == null || b.Player == null || t == null || t.Id != b.Player.Id)
                return;

            if (RogueSkills.GroundBladeActive)
            {
                __result = true;
                return;
            }

            if (__result || dmg <= 0 || !RogueSkills.DodgeArmed)
                return;

            RogueSkills.ConsumeDodge();
            if (RogueSkills.RollDodge())
            {
                __result = true;
                ModEntry.Log("翻滚闪避：免疫了本次伤害。");
            }
            else
            {
                ModEntry.Log("翻滚闪避未触发。");
            }
        }
    }

    // 新回合开始时清掉未用掉的闪避，保证不跨回合存储。
    internal static class RogueRoundStartPatch
    {
        private static void Postfix()
        {
            RogueSkills.ExpireDodge();
            AssassinSkills.OnRoundStart();
        }
    }

    // 地堂刀持续期间，单次移动距离翻倍（至少 2 格）。
    internal static class RogueMoveCellsPatch
    {
        private static void Postfix(Battle __instance, Unit u, ref int __result)
        {
            if (!RogueSkills.GroundBladeActive)
                return;
            if (__instance == null || __instance.Player == null || u == null)
                return;
            if (u.Id != __instance.Player.Id)
                return;

            __result = Math.Max(2, __result * 2);
        }
    }

    // 地堂刀持续期间：除位移、停止技能与结束回合外，其余玩家动作（攻击、道具、交互等）一律拦截。
    internal static class RogueGroundBladeLockPatch
    {
        private static bool Prefix(BattleAction a, ref bool __result)
        {
            if (!RogueSkills.GroundBladeActive)
                return true;
            if (!RogueSkills.GroundBladeBlocks(a.Type))
                return true;

            __result = false;
            RogueSkills.DenyGroundBladeAction(a.Type);
            return false;
        }
    }

    // 地堂刀持续期间：异方向直线位移的落点在原版 CheckMove 四向寻路里会判成 reach，这里补一份允许报价。
    internal static class RogueGroundBladeCheckPatch
    {
        private static bool Prefix(Battle b, Unit actor, BattleAction a, ref ActionQuote __result)
        {
            if (!RogueSkills.GroundBladeActive || b == null || b.Player == null || a.Type != ActionType.Move)
                return true;
            if (actor == null || actor.Id != b.Player.Id)
                return true;
            if (!RogueSkills.TryGroundBladeAllowedQuote(b, actor, a.Cell, out ActionQuote quote))
                return true;
            __result = quote;
            return false;
        }
    }

    // 地堂刀持续期间接管移动：八方向直线位移，避开原版四向寻路。
    // 0.3.7 起移动统一由 ActionDesk.Run 处理，这里直接在入口拦截并跳过原版。
    internal static class RogueGroundBladeWalkPatch
    {
        private static bool Prefix(Battle b, BattleAction a, ref bool __result, ref string why)
        {
            if (!RogueSkills.GroundBladeActive || b == null || b.Player == null || a.Type != ActionType.Move)
                return true;
            Unit actor = b.ActorOf(a);
            if (actor == null || actor.Id != b.Player.Id)
                return true;

            // 0.3.7 的预览走克隆体 Rehearse，也需要在克隆体上真正落位；界面报价由 CheckMove 补丁处理。
            __result = RogueSkills.GroundBladeMove(b, actor, a.Cell, false, out why);
            return false;
        }
    }

    // 记录移动前后的位置，用于地堂刀的撞人判定。
    internal static class RogueGroundBladeMovePatch
    {
        private static Pos _from;
        private static bool _armed;

        private static bool Prefix(Battle __instance, BattleAction a, ref bool __result)
        {
            _armed = false;
            if (!RogueSkills.GroundBladeActive)
                return true;
            if (__instance == null || __instance.Player == null)
                return true;

            Unit actor = __instance.ActorOf(a);
            if (actor == null || actor.Id != __instance.Player.Id)
                return true;

            // 兜底：直接走 RecApply/Apply 的玩家动作（切换射击模式、装弹、装备等）同样拦截。
            if (RogueSkills.GroundBladeBlocks(a.Type))
            {
                __result = false;
                RogueSkills.DenyGroundBladeAction(a.Type);
                return false;
            }

            if (a.Type != ActionType.Move)
                return true;

            _from = __instance.Player.Pos;
            _armed = true;
            return true;
        }

        private static void Postfix(Battle __instance)
        {
            if (!_armed)
                return;
            _armed = false;
            RogueSkills.OnPlayerMoved(__instance, _from);
        }
    }
}
