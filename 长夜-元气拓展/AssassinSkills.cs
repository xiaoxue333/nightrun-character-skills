using System;
using System.Collections.Generic;
using HarmonyLib;
using NightRun;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 刺客一技能「暗影之刃」。
    /// 点击即进入冷却（不消耗行动点），并进入「蓄势」：下一次移动免费且距离翻倍（纯赶路/位移）。
    /// 落地后周围有敌人时自动索敌横扫（半径 1 半圆，连击 3 层起大幅扩大）；
    /// 本回合内任何来源（横扫、普攻、枪械、状态伤害）造成击杀都会立即刷新冷却并叠加连击，
    /// 刷新额度 4 次，每消耗 2 行动点回充 1 次。
    /// </summary>
    internal static class AssassinSkills
    {
        internal const string ShadowBladeId = "assassin_shadow_blade";
        internal const string ShadowStepId = "assassin_shadow_step";

        private const int SweepDamage = 12;
        private const int SweepCritPermille = 300;
        // 每次刷新（连击层数）带来的加成：基础伤害 +1、暴击率 +15%；连击到 3 层起范围扩大、免费位移变 2 次。
        private const int DamagePerChain = 1;
        private const int CritPerChainPermille = 150;
        private const int WideChain = 3;
        private const int MaxFreeMoves = 2;
        private const int MaxResets = 4;
        private const int ResetApStep = 2;
        private const int SlashFrames = 4;
        private const float SlashFrameSeconds = 0.10f;
        private const float SlashHoldSeconds = 0.50f;

        // 蓄势状态
        private static bool _armed;
        private static bool _sweepReady;
        private static int _freeMovesLeft;
        private static bool _sawEndTurn;

        // 连击：本次技能链里已连续刷新的次数
        private static int _chain;
        private static bool _refreshed;

        // 击杀统计：本回合内任何来源的击杀都刷新冷却并续连击
        private static int _killsThisTurn;
        private static readonly HashSet<int> KillWatched = new HashSet<int>();
        private static readonly HashSet<int> KillCounted = new HashSet<int>();
        private static readonly HashSet<int> KillFled = new HashSet<int>();

        // 刷新额度
        private static int _resets = MaxResets;
        private static int _resetAcc;

        // 免费位移：临时接管原版 SprintMoves/FreeSteps，移动结算后还原
        private static bool _stepsSwapped;
        private static Unit _stepsOwner;
        private static int _savedFreeSteps;
        private static int _savedSprintMoves;
        private static bool _cellsLogged;
        private static bool _dryLogged;
        private static bool _previewLogged;
        private static bool _applyLogged;

        // 本次移动的拦截结果（DoMove 记录，Apply 收尾）
        private static bool _moveArmed;
        private static Pos _moveFrom;
        private static bool _pendingSweep;

        // ---------- 影遁（刺客三技能） ----------
        private const int ShadowStepDamagePct = 150;
        private const int ShadowStepCritPermille = 1000;
        internal const float StealthPortraitAlpha = 0.5f;

        private static bool _stealthActive;
        private static bool _ambushReady;
        private static bool _ambushActive;
        private static bool _stealthCellsLogged;
        private static bool _ambushDamageLogged;

        // 横扫特效
        private static Pos _slashCell;
        private static Pos _slashDir;
        private static float _slashStart;
        private static bool _slashLogged;

        // 横扫延迟：等人物真正走到落点后再发动（按原版 Motion 的行走时长）
        private static bool _sweepPending;
        private static float _sweepAt;
        private static Battle _sweepBattle;
        private static Unit _sweepActor;
        private static Pos _sweepDir;

        internal static bool Armed => _armed;
        internal static bool EmpowerMove => _armed && _freeMovesLeft > 0;
        internal static int ResetsRemaining => _resets;
        internal static int Chain => _chain;
        internal static bool StealthActive => _stealthActive;
        internal static bool AmbushBonusActive => _ambushActive;

        internal static void Reset()
        {
            _stealthActive = false;
            _ambushReady = false;
            _ambushActive = false;
            _stealthCellsLogged = false;
            _ambushDamageLogged = false;
            _armed = false;
            _sweepReady = false;
            _freeMovesLeft = 0;
            _sawEndTurn = false;
            _chain = 0;
            _refreshed = false;
            _killsThisTurn = 0;
            KillWatched.Clear();
            KillCounted.Clear();
            KillFled.Clear();
            _resets = MaxResets;
            _resetAcc = 0;
            _stepsSwapped = false;
            _savedFreeSteps = 0;
            _savedSprintMoves = 0;
            _moveArmed = false;
            _moveFrom = default(Pos);
            _pendingSweep = false;
            _sweepPending = false;
            _sweepAt = 0f;
            _sweepBattle = null;
            _sweepActor = null;
            _slashStart = 0f;
            _cellsLogged = false;
            _dryLogged = false;
            _previewLogged = false;
            _applyLogged = false;
        }

        // ---------- 激活 ----------

        internal static void Arm(ActiveSkillDefinition skill)
        {
            if (skill == null || skill.Id != ShadowBladeId)
                return;

            // 上一次的刷新若没被用掉（重新激活前没有刷新过），连击链就断了。
            if (!_refreshed)
                _chain = 0;
            _refreshed = false;

            _armed = true;
            _sweepReady = true;
            _freeMovesLeft = _chain >= WideChain ? MaxFreeMoves : 1;
            _sawEndTurn = false;
            _moveArmed = false;
            _pendingSweep = false;
            _sweepPending = false;
            _sweepBattle = null;
            _sweepActor = null;
            _cellsLogged = false;
            _dryLogged = false;
            _previewLogged = false;
            _applyLogged = false;

            ModEntry.Log("暗影之刃：进入蓄势（连击 " + _chain + "）。免费位移 " + _freeMovesLeft
                + " 次，横扫 " + (SweepDamage + _chain * DamagePerChain) + " 点 / "
                + CritPercent() + "% 暴击" + (_chain >= WideChain ? "，范围扩大" : string.Empty)
                + "；刷新额度 " + _resets + "/" + MaxResets + "。");
        }

        private static int CritPercent()
        {
            int permille = SweepCritPermille + _chain * CritPerChainPermille;
            return Math.Min(1000, permille) / 10;
        }

        // 普通攻击视为提前发动：距离翻倍解除。
        private static void CancelByAttack()
        {
            if (!_armed)
                return;
            ModEntry.Log("暗影之刃：提前攻击，解除距离翻倍。");
            _armed = false;
            _sweepReady = false;
            _freeMovesLeft = 0;
            _sweepPending = false;
            _sweepBattle = null;
            _sweepActor = null;
        }

        internal static void OnEndTurn()
        {
            _sawEndTurn = true;
            if (_ambushReady)
            {
                _ambushReady = false;
                ModEntry.Log("影遁：回合结束，未使用的攻击增益失效。");
            }
            _ambushActive = false;

            // 本回合一个都没杀 → 连击链断；有击杀的话冷却已经在击杀瞬间刷新过了。
            if (_killsThisTurn <= 0)
            {
                if (_chain > 0)
                    ModEntry.Log("暗影之刃：本回合没有击杀，连击链结束（原连击 " + _chain + "）。");
                _chain = 0;
                _refreshed = false;
            }
            else
            {
                ModEntry.Log("暗影之刃：本回合击杀 " + _killsThisTurn + " 个，连击 " + _chain + " 保留。");
            }

            _killsThisTurn = 0;
        }

        // 本回合内由其他伤害造成击杀：与横扫斩杀同等处理——立即刷新冷却、连击 +1。
        private static void RefreshByTurnKill()
        {
            ModEntry.Log("暗影之刃：本回合内有击杀，立即刷新冷却。");
            TryResetCooldown();
        }

        // 每发现一个新增击杀就调用：本回合内任何来源的击杀都立即刷新冷却。
        private static void OnKillObserved()
        {
            _killsThisTurn++;
            if (_sawEndTurn)
                return;

            RefreshByTurnKill();
        }

        // 统计本场战斗的击杀：击倒/真死都算，敌人逃走不算。
        private static void PollKills(Battle battle)
        {
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || KillCounted.Contains(unit.Id))
                    continue;

                if (unit.Escaped || unit.Body == BodyState.Fled)
                {
                    KillCounted.Add(unit.Id);
                    KillFled.Add(unit.Id);
                    continue;
                }

                if (!KillWatched.Contains(unit.Id))
                {
                    if (IsRealKill(unit))
                    {
                        KillCounted.Add(unit.Id);
                        OnKillObserved();
                    }
                    else
                        KillWatched.Add(unit.Id);
                    continue;
                }

                if (!IsRealKill(unit))
                    continue;

                KillCounted.Add(unit.Id);
                OnKillObserved();
            }

            List<int> gone = null;
            foreach (int id in KillWatched)
            {
                if (KillCounted.Contains(id) || battle.Find(id) != null)
                    continue;
                if (gone == null)
                    gone = new List<int>();
                gone.Add(id);
            }
            if (gone == null)
                return;

            foreach (int id in gone)
            {
                KillCounted.Add(id);
                if (KillFled.Contains(id))
                    continue;
                OnKillObserved();
            }
        }

        // 击倒即视为击杀；逃跑/离场不算。
        private static bool IsRealKill(Unit unit)
        {
            return unit.Down || unit.Hp <= 0 || unit.Body == BodyState.Dead;
        }

        // 敌人行动阶段结束（下一回合开始）解除蓄势；连击链允许跨回合延续。
        internal static void OnRoundStart()
        {
            if (!_sawEndTurn)
                return;
            _sawEndTurn = false;
            _killsThisTurn = 0;

            if (_armed)
            {
                ModEntry.Log("暗影之刃：敌人回合结束，蓄势解除（连击 " + _chain + " 保留）。");
                _armed = false;
                _sweepReady = false;
                _freeMovesLeft = 0;
            }

            _sweepPending = false;
            _sweepBattle = null;
            _sweepActor = null;
        }

        internal static void OnApSpent(int ap)
        {
            if (ap <= 0)
                return;
            if (_resets >= MaxResets)
            {
                _resetAcc = 0;
                return;
            }

            _resetAcc += ap;
            while (_resetAcc >= ResetApStep && _resets < MaxResets)
            {
                _resetAcc -= ResetApStep;
                _resets++;
                ModEntry.Log("暗影之刃：刷新额度回充，当前 " + _resets + "/" + MaxResets + "。");
            }
        }

        // ---------- 影遁：隐身与破隐增益 ----------

        internal static void OnShadowStepStart(ActiveSkillDefinition skill)
        {
            if (skill == null || skill.Id != ShadowStepId)
                return;
            _stealthActive = true;
            _ambushReady = false;
            _ambushActive = false;
            _stealthCellsLogged = false;
            _ambushDamageLogged = false;
            ModEntry.Log("影遁：进入隐身，持续 " + skill.DurationAp + " 行动点；不被发现、不涨警觉，移动距离 +50%。");
            RogueSkills.ForceViewRebuild();
        }

        internal static void OnShadowStepEnd(ActiveSkillDefinition skill)
        {
            if (skill == null || skill.Id != ShadowStepId)
                return;
            if (!_stealthActive)
                return;
            _stealthActive = false;
            _ambushReady = true;
            ModEntry.Log("影遁：隐身结束，本回合下一次攻击伤害 ×150%、暴击率 +100%。");
        }

        // 移动 / 结束回合 / 纯姿态与武器操作 / 使用物品（进食、饮水、药片、绷带、非伤害投掷物等）不破隐；
        // 其余动作（攻击、世界交互等）都会破隐。
        private static bool KeepsStealth(ActionType type)
        {
            switch (type)
            {
                case ActionType.Move:
                case ActionType.Sprint:
                case ActionType.EndTurn:
                case ActionType.Aim:
                case ActionType.Reload:
                case ActionType.CellIn:
                case ActionType.ClearJam:
                case ActionType.Bolt:
                case ActionType.FireMode:
                case ActionType.SetPart:
                case ActionType.Equip:
                case ActionType.Guard:
                case ActionType.Breathe:
                case ActionType.Watch:
                case ActionType.Snipe:
                case ActionType.Retaliate:
                case ActionType.UseItem:
                case ActionType.Eat:
                case ActionType.Drink:
                case ActionType.Ingest:
                case ActionType.Pour:
                case ActionType.FixArmor:
                case ActionType.SetTrap:
                case ActionType.TakeTrap:
                case ActionType.Laser:
                    return true;
                default:
                    return false;
            }
        }

        // 投掷物里只有会造成伤害的爆炸物算攻击；垃圾/弹壳/烟雾/闪光等使用物品不破隐。
        private static bool IsDamagingThrow(ItemKind item)
        {
            ThrowableDef def = Throwables.Of(item);
            return def != null && def.Blasts;
        }

        private static bool IsShadowAttack(ActionType type)
        {
            return RogueSkills.IsAttack(type)
                || type == ActionType.Charge
                || type == ActionType.Band
                || type.ToString() == "PowerShock";
        }

        // Battle.Apply Prefix：隐身中主动攻击/交互会破隐；破隐攻击与隐身结束后的下一次攻击获得增益。
        internal static bool BeforeShadowStepApply(Battle battle, BattleAction a)
        {
            if (battle == null || battle.Player == null)
                return false;
            if (!IsRealBattle(battle))
                return false;
            bool keeps = KeepsStealth(a.Type);
            if (a.Type == ActionType.Throw)
                keeps = !IsDamagingThrow(a.Item);
            if (keeps)
                return false;

            Unit actor = battle.ActorOf(a);
            if (actor == null || actor.Id != battle.Player.Id)
                return false;

            bool attack = IsShadowAttack(a.Type) || (a.Type == ActionType.Throw && !keeps);
            if (!_stealthActive && !(attack && _ambushReady))
                return false;

            string why;
            if (!battle.CanApply(a, out why))
                return false;

            if (_stealthActive)
            {
                bool ended = SkillRuntime.ForceEndActive(ShadowStepId);
                if (!ended)
                {
                    _stealthActive = false;
                    _ambushReady = true;
                }
                ModEntry.Log("影遁：" + (attack ? "主动攻击" : "交互动作") + " " + a.Type + " 破除隐身。");
                if (attack)
                {
                    _ambushReady = false;
                    _ambushActive = true;
                    _ambushDamageLogged = false;
                    ModEntry.Log("影遁：破隐攻击触发增益（伤害 ×150%、暴击率 +100%）。");
                    return true;
                }
                return false;
            }

            _ambushReady = false;
            _ambushActive = true;
            _ambushDamageLogged = false;
            ModEntry.Log("影遁：本回合下一次攻击触发增益（" + a.Type + "，伤害 ×150%、暴击率 +100%）。");
            return true;
        }

        internal static void AfterShadowStepApply(Battle battle, BattleAction a, bool result, bool armed)
        {
            if (!armed || !_ambushActive)
                return;
            _ambushActive = false;
            if (result)
            {
                ModEntry.Log("影遁：本次攻击增益已消耗。");
                return;
            }
            _ambushReady = true;
            ModEntry.Log("影遁：攻击未生效，增益保留。");
        }

        internal static void ApplyAmbushDamage(Battle battle, Unit target, ref int dmg)
        {
            if (battle == null || battle.Player == null || target == null || dmg <= 0)
                return;
            if (target.IsAlly)
                return;
            int before = dmg;
            dmg = Math.Max(1, dmg * ShadowStepDamagePct / 100);
            if (!_ambushDamageLogged)
            {
                _ambushDamageLogged = true;
                ModEntry.Log("影遁：下一次攻击伤害 " + before + " → " + dmg + "（×150%）。");
            }
        }

        internal static int ApplyStealthMoveBonus(int original)
        {
            int value = Math.Max(1, (original * 3 + 1) / 2);
            if (!_stealthCellsLogged)
            {
                _stealthCellsLogged = true;
                ModEntry.Log("影遁：移动距离 " + original + " → " + value + "（+50%）。");
            }
            return value;
        }

        internal const int ShadowStepCritBonus = ShadowStepCritPermille;

        // ---------- 影遁：敌人丢失目标（隐身期间无法选中玩家） ----------

        private static bool HasOtherAliveAlly(Battle battle)
        {
            if (battle.Units == null || battle.Player == null)
                return false;
            for (int i = 0; i < battle.Units.Count; i++)
            {
                Unit unit = battle.Units[i];
                if (unit != null && unit.IsAlly && !unit.Down && unit.Id != battle.Player.Id)
                    return true;
            }
            return false;
        }

        // 隐身且场上没有其他可选友方目标时，敌对敌人的 AI 规划与行动全部跳过（丢失目标）。
        internal static bool EnemyLosesTarget(Battle battle, Unit enemy)
        {
            if (!_stealthActive || battle == null || enemy == null || enemy.IsAlly || enemy.Down)
                return false;
            if (!IsRealBattle(battle))
                return false;
            if (enemy.Mood != Mood.Hostile)
                return false;
            return !HasOtherAliveAlly(battle);
        }

        // 若存在其他友方单位，敌方 TargetFor 不再返回隐身中的玩家，改为最近的可用友方。
        internal static void RedirectEnemyTarget(Battle battle, Unit enemy, ref Unit result)
        {
            if (!_stealthActive || battle == null || battle.Player == null || result == null)
                return;
            if (result.Id != battle.Player.Id)
                return;

            Unit alt = null;
            int best = int.MaxValue;
            for (int i = 0; i < battle.Units.Count; i++)
            {
                Unit unit = battle.Units[i];
                if (unit == null || !unit.IsAlly || unit.Down || unit.Id == battle.Player.Id)
                    continue;
                int d = enemy != null && battle.Grid != null ? battle.Grid.Distance(enemy.Pos, unit.Pos) : 0;
                if (d < best)
                {
                    best = d;
                    alt = unit;
                }
            }
            if (alt != null)
                result = alt;
        }

        // ---------- 移动拦截 ----------

        // 免费位移走原版移动（含寻路、绕墙），这里只做两件事：
        // 1) 临时打开原版 SprintMoves（MoveCostFrom 直接返回 0）并顶高 FreeSteps，双保险做到 0 行动点；
        // 2) 距离翻倍由 MoveCellsOf 的 Postfix 提供，寻路、落点、中途判定全部交给原版。
        //
        // 注意：原版「移动预览」（BattleView.DrawMovePreview）会 Clone 一份 Battle 再 Apply(Move)。
        // 克隆体不是真实战斗，绝不能消耗免费位移次数，否则一悬停就把额度扣光、紫色指示器消失。
        internal static void BeforeMove(Battle battle, Unit actor, ref Pos dest, bool dry)
        {
            if (battle == null || battle.Player == null || actor == null)
                return;

            bool real = IsRealBattle(battle);

            if (real && _moveArmed)
            {
                _moveArmed = false;
                _pendingSweep = false;
            }

            if (!_armed || _freeMovesLeft <= 0)
                return;
            if (actor.Id != battle.Player.Id || !battle.Grid.InBounds(dest))
                return;

            int maxCells = battle.MoveCellsOf(actor);
            if (maxCells <= 0)
                return;

            if (!real)
            {
                // 预览克隆体：只让它也按免费移动结算（免得预览显示要花 AP），不记录、不还原、不动真实状态。
                actor.FreeSteps = Math.Max(actor.FreeSteps, maxCells);
                if (actor.SprintMoves <= 0)
                    actor.SprintMoves = 1;
                if (!_previewLogged)
                {
                    _previewLogged = true;
                    ModEntry.Log("暗影之刃：已识别原版移动预览克隆体，不消耗免费位移。");
                }
                return;
            }

            // 横扫是否发动、朝哪边，等落地后再按「击杀优先」索敌决定。
            bool sweep = _sweepReady;

            _savedFreeSteps = actor.FreeSteps;
            _savedSprintMoves = actor.SprintMoves;
            _stepsOwner = actor;
            actor.FreeSteps = Math.Max(actor.FreeSteps, maxCells);
            actor.SprintMoves = Math.Max(1, actor.SprintMoves);
            _stepsSwapped = true;
            _pendingSweep = sweep;

            if (dry)
            {
                if (!_dryLogged)
                {
                    _dryLogged = true;
                    ModEntry.Log("暗影之刃位移（预演 dry）：AP " + actor.AP + "，移动力 " + maxCells
                        + "，落点 " + dest + "。");
                }
                return;
            }

            _moveArmed = true;
            _moveFrom = actor.Pos;
            ModEntry.Log("暗影之刃位移（真实）：AP " + actor.AP + "，移动力 " + maxCells + "，落点 " + dest
                + "，免费位移剩余 " + _freeMovesLeft + (sweep ? "，落地后索敌" : string.Empty) + "。");
        }

        // 真实战斗 vs 预览克隆体：克隆体不会经过 BattleView.Open，因此只有 Open 传进来的实例才算真身。
        private static bool IsRealBattle(Battle battle)
        {
            return battle != null && ReferenceEquals(battle, SkillRuntime.CurrentBattle);
        }

        internal static void AfterMove(bool ok)
        {
            if (_stepsSwapped)
            {
                _stepsSwapped = false;
                Unit owner = _stepsOwner;
                _stepsOwner = null;
                if (owner != null)
                {
                    owner.FreeSteps = _savedFreeSteps;
                    owner.SprintMoves = _savedSprintMoves;
                }
            }

            if (!ok)
            {
                _moveArmed = false;
                _pendingSweep = false;
            }
        }

        // 由 MoveCellsOf 的 Postfix 调用：确认距离翻倍真的生效（每次激活只记一次）。
        internal static void LogCells(int original, int doubled)
        {
            if (_cellsLogged)
                return;
            _cellsLogged = true;
            ModEntry.Log("暗影之刃：移动力 " + original + " → " + doubled + "（蓄势翻倍生效）。");
        }

        // Battle.Apply 收尾：移动结算完再判定拖尾与横扫，避免在 DoMove 内部插入伤害。
        internal static void AfterApply(Battle battle, BattleAction a)
        {
            if (battle == null || battle.Player == null)
                return;
            if (!_armed && !_moveArmed)
                return;

            // 预览克隆体的 apply 一律不参与状态机（它会把免费位移次数、横扫触发都误算掉）。
            if (!IsRealBattle(battle))
            {
                if (!_previewLogged)
                {
                    _previewLogged = true;
                    ModEntry.Log("暗影之刃：已忽略预览克隆体的结算（" + a.Type + "）。");
                }
                return;
            }

            Unit actor = battle.ActorOf(a);
            if (actor == null)
                return;

            if (!_applyLogged && actor.Id == battle.Player.Id)
            {
                _applyLogged = true;
                ModEntry.Log("暗影之刃：本次蓄势下玩家首个结算动作类型 " + a.Type + "。");
            }

            if (a.Type == ActionType.Move)
            {
                if (!_moveArmed)
                    return;

                _moveArmed = false;
                bool sweep = _pendingSweep;
                _pendingSweep = false;

                if (actor.Id != battle.Player.Id || actor.Pos == _moveFrom)
                    return;

                // 这次免费位移已用掉；横扫只触发一次，用掉后剩下的免费位移只是纯移动。
                _freeMovesLeft = Math.Max(0, _freeMovesLeft - 1);
                ModEntry.Log("暗影之刃：免费位移已消耗，剩余 " + _freeMovesLeft + " 次。");

                if (sweep)
                {
                    Pos dir;
                    bool hasTarget = PickSweep(battle, actor, _chain >= WideChain,
                        SweepDamage + _chain * DamagePerChain, out dir);
                    if (!hasTarget)
                    {
                        ModEntry.Log("暗影之刃横扫：落点附近没有可命中目标，跳过。");
                        return;
                    }

                    _sweepReady = false;

                    // 不在点落点的瞬间就打：等人物沿原版 Motion 走到落点后再发动横扫。
                    int cells = Math.Abs(actor.Pos.X - _moveFrom.X) + Math.Abs(actor.Pos.Y - _moveFrom.Y);
                    float walk = Math.Min(0.6f, 0.13f * Math.Max(1, cells));
                    _sweepPending = true;
                    _sweepAt = Time.unscaledTime + walk + 0.02f;
                    _sweepBattle = battle;
                    _sweepActor = actor;
                    _sweepDir = dir;
                    ModEntry.Log("暗影之刃横扫：等走到落点后发动（约 " + walk.ToString("0.00") + " 秒），朝向 " + dir + "。");
                }
                return;
            }

            if (actor.Id == battle.Player.Id && RogueSkills.IsAttack(a.Type))
            {
                ModEntry.Log("暗影之刃：检测到玩家攻击动作 " + a.Type + "。");
                CancelByAttack();
            }
        }

        // 由 BattleStepFxPatch 每帧驱动（含待机）：到点后才真正发动横扫，
        // 让伤害与镰刀特效都出现在人物已经站定的落点上。
        internal static void Poll()
        {
            // 击杀刷新与是否激活技能无关（枪械击杀同样刷新），所以全程轮询；开销只是一次单位遍历。
            Battle current = SkillRuntime.CurrentBattle;
            if (current != null)
                PollKills(current);

            if (!_sweepPending)
                return;
            if (Time.unscaledTime < _sweepAt)
                return;

            _sweepPending = false;
            Battle battle = _sweepBattle;
            Unit actor = _sweepActor;
            _sweepBattle = null;
            _sweepActor = null;

            if (battle == null || actor == null || actor.Down)
                return;

            Sweep(battle, actor, _sweepDir);
        }

        // 8 个朝向：正交 4 + 对角 4。
        private static readonly Pos[] SweepDirs =
        {
            new Pos(0, -1), new Pos(1, -1), new Pos(1, 0), new Pos(1, 1),
            new Pos(0, 1), new Pos(-1, 1), new Pos(-1, 0), new Pos(-1, -1)
        };

        // 索敌：在 8 个朝向里挑「能击杀最多 → 命中最多 → 目标血量最低」的方向，
        // 同分保持当前朝向。没有任何朝向能命中时返回 false，不发动横扫。
        private static bool PickSweep(Battle battle, Unit player, bool wide, int baseDamage, out Pos bestDir)
        {
            Pos facing = DirUtil.ToVec(player.Facing);
            if (facing.X == 0 && facing.Y == 0)
                facing = new Pos(0, -1);

            bestDir = facing;
            int bestHits;
            int bestKills;
            int bestLowest;
            MeasureSweep(battle, player.Pos, facing, wide, baseDamage, out bestHits, out bestKills, out bestLowest);

            foreach (Pos dir in SweepDirs)
            {
                if (dir.X == facing.X && dir.Y == facing.Y)
                    continue;

                int hits;
                int kills;
                int lowest;
                MeasureSweep(battle, player.Pos, dir, wide, baseDamage, out hits, out kills, out lowest);
                if (hits <= 0)
                    continue;

                bool better = kills > bestKills
                    || (kills == bestKills && hits > bestHits)
                    || (kills == bestKills && hits == bestHits && lowest < bestLowest);
                if (!better)
                    continue;

                bestDir = dir;
                bestHits = hits;
                bestKills = kills;
                bestLowest = lowest;
            }

            if (bestHits <= 0)
                return false;

            if (bestDir.X != facing.X || bestDir.Y != facing.Y)
            {
                ModEntry.Log("暗影之刃横扫：转向 " + bestDir + " 索敌（命中 " + bestHits
                    + "，可击杀 " + bestKills + "，最低血量 " + bestLowest + "）。");
            }
            return true;
        }

        private static void MeasureSweep(Battle battle, Pos center, Pos dir, bool wide, int baseDamage,
            out int hits, out int kills, out int lowest)
        {
            hits = 0;
            kills = 0;
            lowest = int.MaxValue;
            foreach (Pos cell in SweepCells(center, dir, wide))
            {
                Unit target = battle.UnitAt(cell);
                if (target == null || target.IsAlly || BurnEffects.Incapacitated(target))
                    continue;

                hits++;
                if (target.Hp < lowest)
                    lowest = target.Hp;
                if (target.Hp <= baseDamage)
                    kills++;
            }
        }

        // ---------- 横扫 ----------

        // 半径 1 的半圆：正交朝向取正前 3 格 + 左右各 1（共 5 格），对角朝向取正前对角与相邻两正交（共 3 格）。
        // 连击 3 层起按「范围演示其三」进一步扩大：正交 21 格、对角 20 格。
        internal static List<Pos> SweepCells(Pos center, Pos dir, bool wide)
        {
            int dx = Math.Sign(dir.X);
            int dy = Math.Sign(dir.Y);
            if (dx == 0 && dy == 0)
                dy = -1;

            bool straight = dx == 0 || dy == 0;
            List<Pos> cells = new List<Pos>(wide ? 21 : 5);
            Pos[] pattern = wide
                ? (straight ? WideStraight : WideDiagonal)
                : (straight ? NearStraight : NearDiagonal);

            int turns = straight ? StraightTurns(dx, dy) : DiagonalTurns(dx, dy);
            foreach (Pos offset in pattern)
            {
                Pos rotated = offset;
                for (int i = 0; i < turns; i++)
                    rotated = new Pos(-rotated.Y, rotated.X);
                cells.Add(new Pos(center.X + rotated.X, center.Y + rotated.Y));
            }
            return cells;
        }

        // 朝上（0,-1）时的半径 1 半圆。
        private static readonly Pos[] NearStraight =
        {
            new Pos(0, -1), new Pos(-1, -1), new Pos(1, -1), new Pos(-1, 0), new Pos(1, 0)
        };

        // 朝右上（1,-1）时的半径 1 半圆。
        private static readonly Pos[] NearDiagonal =
        {
            new Pos(1, -1), new Pos(1, 0), new Pos(0, -1)
        };

        // 朝上时的强化范围（演示其三·右下，半径 3 半圆，21 格）。
        private static readonly Pos[] WideStraight =
        {
            new Pos(-1, -3), new Pos(0, -3), new Pos(1, -3),
            new Pos(-2, -2), new Pos(-1, -2), new Pos(0, -2), new Pos(1, -2), new Pos(2, -2),
            new Pos(-3, -1), new Pos(-2, -1), new Pos(-1, -1), new Pos(0, -1), new Pos(1, -1), new Pos(2, -1), new Pos(3, -1),
            new Pos(-3, 0), new Pos(-2, 0), new Pos(-1, 0), new Pos(1, 0), new Pos(2, 0), new Pos(3, 0)
        };

        // 朝右上时的强化范围（演示其三·左下，20 格）。
        private static readonly Pos[] WideDiagonal =
        {
            new Pos(-3, -2), new Pos(-2, -2), new Pos(-1, -2), new Pos(0, -2), new Pos(1, -2), new Pos(2, -2),
            new Pos(-2, -1), new Pos(-1, -1), new Pos(0, -1), new Pos(1, -1), new Pos(2, -1),
            new Pos(-1, 0), new Pos(1, 0), new Pos(2, 0),
            new Pos(0, 1), new Pos(1, 1), new Pos(2, 1),
            new Pos(1, 2), new Pos(2, 2),
            new Pos(2, 3)
        };

        // 以"朝上"为基准顺时针旋转 90° 的次数。
        private static int StraightTurns(int dx, int dy)
        {
            if (dx == 0 && dy < 0) return 0;
            if (dx > 0 && dy == 0) return 1;
            if (dx == 0 && dy > 0) return 2;
            return 3;
        }

        // 以"朝右上"为基准顺时针旋转 90° 的次数。
        private static int DiagonalTurns(int dx, int dy)
        {
            if (dx > 0 && dy < 0) return 0;
            if (dx > 0 && dy > 0) return 1;
            if (dx < 0 && dy > 0) return 2;
            return 3;
        }

        private static void Sweep(Battle battle, Unit player, Pos dir)
        {
            _slashCell = player.Pos;
            _slashDir = dir;
            _slashStart = Time.unscaledTime;

            int chain = _chain;
            bool wide = chain >= WideChain;
            int critPermille = Math.Min(1000, SweepCritPermille + chain * CritPerChainPermille);
            int baseDamage = SweepDamage + chain * DamagePerChain;
            _slashLogged = false;

            bool killed = false;
            int hits = 0;
            List<Pos> cells = SweepCells(player.Pos, dir, wide);
            foreach (Pos cell in cells)
            {
                Unit target = battle.UnitAt(cell);
                if (target == null || target.IsAlly || BurnEffects.Incapacitated(target))
                    continue;

                bool crit = UnityEngine.Random.Range(0, 1000) < critPermille;
                int damage = crit ? baseDamage * 2 : baseDamage;
                RogueSkills.DirectHit(battle, target, damage);
                hits++;
                if (target.Hp <= 0)
                    killed = true;
                ModEntry.Log("暗影之刃横扫：命中单位 " + target.Id + "，" + damage + " 点"
                    + (crit ? "（暴击）" : string.Empty) + "。");
            }

            if (hits > 0)
                RogueSkills.RequestPlaybackFlush();

            ModEntry.Log("暗影之刃横扫：朝向 " + dir + "，连击 " + chain
                + (wide ? "（范围扩大）" : string.Empty) + "，命中 " + hits + " 个目标。");

            if (killed)
                TryResetCooldown();
            else
                ModEntry.Log("暗影之刃：横扫未斩杀，本回合若仍无击杀则回合结束断链。");
        }

        private static void TryResetCooldown()
        {
            if (_resets <= 0)
            {
                ModEntry.Log("暗影之刃：刷新额度已用尽，需完整冷却。");
                _chain = 0;
                _refreshed = false;
                return;
            }

            _resets--;
            _chain = Math.Min(MaxResets, _chain + 1);
            _refreshed = true;
            SkillRuntime.ResetCooldown(ShadowBladeId);
            ModEntry.Log("暗影之刃：斩杀刷新冷却，连击 " + _chain + "/" + MaxResets
                + "（下次横扫 " + (SweepDamage + _chain * DamagePerChain) + " 点 / "
                + CritPercent() + "% 暴击" + (_chain >= WideChain ? "，范围扩大、免费位移 2 次" : string.Empty)
                + "），剩余刷新额度 " + _resets + "/" + MaxResets + "。");
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;

            try
            {
                DrawReach(layer, battle, originX, originY, cell);
                DrawSlash(layer, originX, originY, cell);
            }
            catch (Exception ex)
            {
                ModEntry.Log("暗影之刃特效绘制失败：" + ex.Message);
            }
        }

        // 蓄势期间高亮本次免费位移能走到的格子（距离已翻倍），让玩家看得见范围。
        private static void DrawReach(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (!EmpowerMove || battle == null || battle.Player == null)
                return;

            int maxCells = battle.MoveCellsOf(battle.Player);
            if (maxCells <= 0)
                return;

            Pos start = battle.Player.Pos;
            HashSet<Pos> seen = new HashSet<Pos> { start };
            Queue<Pos> queue = new Queue<Pos>();
            Dictionary<Pos, int> depth = new Dictionary<Pos, int> { { start, 0 } };
            queue.Enqueue(start);

            float pulse = 0.14f + 0.05f * Mathf.Sin(Time.unscaledTime * 4f);
            Color fillColor = new Color(0.72f, 0.45f, 1f, pulse);
            while (queue.Count > 0)
            {
                Pos cur = queue.Dequeue();
                int d = depth[cur];
                if (d >= maxCells)
                    continue;

                foreach (Pos offset in Steps4)
                {
                    Pos next = new Pos(cur.X + offset.X, cur.Y + offset.Y);
                    if (seen.Contains(next))
                        continue;
                    if (!battle.Grid.Walkable(next) || battle.IsOccupied(next))
                        continue;

                    seen.Add(next);
                    depth[next] = d + 1;
                    queue.Enqueue(next);

                    float x = originX + next.X * cell + 3f;
                    float y = originY + next.Y * cell + 3f;
                    Image image = CharacterUi.Box(layer, x, y, cell - 6f, cell - 6f, fillColor);
                    image.gameObject.name = "nrcs_assassin_reach";
                    image.raycastTarget = false;
                }
            }
        }

        private static readonly Pos[] Steps4 =
        {
            new Pos(1, 0), new Pos(-1, 0), new Pos(0, 1), new Pos(0, -1)
        };

        private static void DrawSlash(RectTransform layer, float originX, float originY, float cell)
        {
            if (_slashStart <= 0f)
                return;

            float t = Time.unscaledTime - _slashStart;
            float total = SlashFrames * SlashFrameSeconds + SlashHoldSeconds;
            if (t >= total)
            {
                _slashStart = 0f;
                return;
            }

            int frame = Math.Min(SlashFrames - 1, (int)(t / SlashFrameSeconds));
            Sprite sprite = RogueSkills.LoadFx("nrcs_fx_shadow_slash_" + frame.ToString("00"));

            float size = cell * 2.8f;
            float centerX = originX + (_slashCell.X + 0.5f) * cell;
            float centerY = originY + (_slashCell.Y + 0.5f) * cell;

            if (!_slashLogged)
            {
                _slashLogged = true;
                ModEntry.Log("暗影之刃挥砍特效：" + (sprite != null ? "开始播放" : "贴图 nrcs_fx_shadow_slash_00 读取失败")
                    + "，格宽 " + cell + "，朝向 " + _slashDir + "，落点格 " + _slashCell
                    + "，棋盘原点 (" + originX.ToString("0.#") + "," + originY.ToString("0.#") + ")"
                    + "，中心 (" + centerX.ToString("0.#") + "," + centerY.ToString("0.#") + ")。");
            }
            if (sprite == null)
                return;

            Image image = CharacterUi.Box(layer, centerX - size * 0.5f, centerY - size * 0.5f, size, size, Color.white);
            image.gameObject.name = "nrcs_fx_shadow_slash";
            image.sprite = sprite;
            image.preserveAspect = true;
            image.raycastTarget = false;

            // 坐标系 y 向下，Unity UI 的 z 旋转是屏幕逆时针，所以取反 Y 求角度。
            float angle = Mathf.Atan2(-_slashDir.Y, _slashDir.X) * Mathf.Rad2Deg;
            RectTransform rect = image.rectTransform;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(centerX, -centerY);
            rect.localEulerAngles = new Vector3(0f, 0f, angle);
        }
    }

    // 免费位移：真实战斗的移动临时接管 FreeSteps/SprintMoves，预览克隆体只改自身不记账。
    [HarmonyPatch("NightRun.Rules.Battle", "DoMove")]
    internal static class AssassinDoMovePatch
    {
        private static void Prefix(Battle __instance, Unit actor, ref Pos dest, bool dry)
        {
            AssassinSkills.BeforeMove(__instance, actor, ref dest, dry);
        }

        private static void Postfix(bool __result)
        {
            AssassinSkills.AfterMove(__result);
        }
    }

    // 移动结算完成后再判定免费位移消耗与落地横扫；普通攻击视为提前发动，解除蓄势增益。
    [HarmonyPatch("NightRun.Rules.Battle", "Apply")]
    internal static class AssassinApplyPatch
    {
        private static void Postfix(Battle __instance, BattleAction a)
        {
            AssassinSkills.AfterApply(__instance, a);
        }
    }

    // 蓄势期间下一次移动距离翻倍；影遁隐身期间移动距离 +50%。
    [HarmonyPatch("NightRun.Rules.Battle", "MoveCellsOf")]
    internal static class AssassinMoveCellsPatch
    {
        private static void Postfix(Battle __instance, Unit u, ref int __result)
        {
            if (__instance == null || __instance.Player == null || u == null)
                return;
            if (u.Id != __instance.Player.Id)
                return;

            if (AssassinSkills.StealthActive)
            {
                __result = AssassinSkills.ApplyStealthMoveBonus(__result);
                return;
            }

            if (!AssassinSkills.EmpowerMove)
                return;

            int original = __result;
            __result = Math.Max(2, __result * 2);
            AssassinSkills.LogCells(original, __result);
        }
    }

    // 影遁：玩家动作结算前判定破隐与增益；攻击结束后消耗增益。
    [HarmonyPatch("NightRun.Rules.Battle", "Apply")]
    internal static class AssassinShadowStepApplyPatch
    {
        private static int _depth;
        private static bool _armedOuter;

        private static void Prefix(Battle __instance, BattleAction a)
        {
            _depth++;
            if (_depth == 1)
                _armedOuter = AssassinSkills.BeforeShadowStepApply(__instance, a);
        }

        private static void Postfix(Battle __instance, BattleAction a, bool __result)
        {
            bool armed = _armedOuter && _depth == 1;
            if (_depth > 0)
                _depth--;
            if (_depth == 0)
            {
                _armedOuter = false;
                AssassinSkills.AfterShadowStepApply(__instance, a, __result, armed);
            }
        }
    }

    // 影遁隐藏期间：未察觉敌人的视野判定看不见玩家。
    [HarmonyPatch(typeof(Battle), "Sees", new Type[] { typeof(Unit), typeof(Pos), typeof(bool), typeof(int) })]
    internal static class AssassinShadowStepSeesPatch
    {
        private static bool Prefix(Battle __instance, Unit u, Pos target, ref bool __result)
        {
            if (!AssassinSkills.StealthActive || __instance == null || __instance.Player == null)
                return true;
            if (u == null || u.IsAlly || u.Mood != Mood.Unaware)
                return true;
            if (target != __instance.Player.Pos)
                return true;
            __result = false;
            return false;
        }
    }

    // 影遁隐藏期间不触发发现/敌对（Alert 入口直接跳过）。
    [HarmonyPatch("NightRun.Rules.Battle", "Alert")]
    internal static class AssassinShadowStepAlertPatch
    {
        private static bool Prefix()
        {
            return !AssassinSkills.StealthActive;
        }
    }

    // 影遁隐藏期间不增加警觉度（含回合时钟、走动、声响）。
    [HarmonyPatch("NightRun.Rules.Battle", "RaiseAlert")]
    internal static class AssassinShadowStepRaiseAlertPatch
    {
        private static bool Prefix()
        {
            return !AssassinSkills.StealthActive;
        }
    }

    // 影遁隐藏期间，移动警觉预览与结算均为空。
    [HarmonyPatch(typeof(Battle), "MoveAlertParts", new Type[] { typeof(Unit), typeof(List<Pos>), typeof(int) })]
    internal static class AssassinShadowStepMoveAlertPatch
    {
        private static bool Prefix(Battle __instance, Unit walker, ref List<Battle.AlertPart> __result)
        {
            if (!AssassinSkills.StealthActive || __instance == null || __instance.Player == null || walker == null)
                return true;
            if (walker.Id != __instance.Player.Id)
                return true;
            __result = new List<Battle.AlertPart>();
            return false;
        }
    }

    // 影遁增益：下一次攻击暴击率 +100 个百分点（+1000 千分位）。
    [HarmonyPatch("NightRun.Rules.Battle", "RollCrit")]
    internal static class AssassinShadowStepCritPatch
    {
        private static void Prefix(ref int permille, Unit shooter)
        {
            if (!AssassinSkills.AmbushBonusActive)
                return;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null || battle.Player == null || shooter == null || shooter.Id != battle.Player.Id)
                return;
            permille += AssassinSkills.ShadowStepCritBonus;
        }
    }

    // 影遁增益：下一次攻击伤害 ×150%。
    [HarmonyPatch("NightRun.Rules.Battle", "HurtCore")]
    internal static class AssassinShadowStepDamagePatch
    {
        private static void Prefix(Battle __instance, Unit t, ref int dmg)
        {
            if (!AssassinSkills.AmbushBonusActive)
                return;
            AssassinSkills.ApplyAmbushDamage(__instance, t, ref dmg);
        }
    }

    // 影遁隐藏期间：敌方选目标时跳过隐身中的玩家（若存在其他友方目标）。
    [HarmonyPatch("NightRun.Rules.Battle", "TargetFor")]
    internal static class AssassinShadowStepTargetPatch
    {
        private static void Postfix(Battle __instance, Unit enemy, ref Unit __result)
        {
            AssassinSkills.RedirectEnemyTarget(__instance, enemy, ref __result);
        }
    }

    // 影遁隐藏期间：从非玩家位置看向玩家所在格的视线判定一律失败（敌方不能瞄准/反应/选中玩家）。
    [HarmonyPatch("NightRun.Rules.Battle", "CanSee")]
    internal static class AssassinShadowStepCanSeePatch
    {
        private static bool Prefix(Battle __instance, Pos a, Pos b, ref bool __result)
        {
            if (!AssassinSkills.StealthActive || __instance == null || __instance.Player == null)
                return true;
            Pos playerPos = __instance.Player.Pos;
            if (b == playerPos && a != playerPos)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    // 影遁隐藏期间：敌对敌人丢失目标，跳过各 AI 的规划与行动。
    [HarmonyPatch("NightRun.Rules.GunBrain", "Plan")]
    internal static class AssassinShadowStepGunPlanPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.GunBrain", "Act")]
    internal static class AssassinShadowStepGunActPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.MeleeBrain", "Plan")]
    internal static class AssassinShadowStepMeleePlanPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.MeleeBrain", "Act")]
    internal static class AssassinShadowStepMeleeActPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.ResidentBrain", "Plan")]
    internal static class AssassinShadowStepResidentPlanPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.ResidentBrain", "Act")]
    internal static class AssassinShadowStepResidentActPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.CaptainBrain", "Plan")]
    internal static class AssassinShadowStepCaptainPlanPatch
    {
        private static bool Prefix(Battle b, Unit self) { return !AssassinSkills.EnemyLosesTarget(b, self); }
    }

    [HarmonyPatch("NightRun.Rules.CaptainBrain", "Act")]
    internal static class AssassinShadowStepCaptainActPatch
    {
        private static bool Prefix(Battle b, Unit self) { return !AssassinSkills.EnemyLosesTarget(b, self); }
    }

    [HarmonyPatch("NightRun.Rules.CarrierBrain", "Plan")]
    internal static class AssassinShadowStepCarrierPlanPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.CarrierBrain", "Act")]
    internal static class AssassinShadowStepCarrierActPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.DummyBrain", "Plan")]
    internal static class AssassinShadowStepDummyPlanPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }

    [HarmonyPatch("NightRun.Rules.DummyBrain", "Act")]
    internal static class AssassinShadowStepDummyActPatch
    {
        private static bool Prefix(Battle b, Unit u) { return !AssassinSkills.EnemyLosesTarget(b, u); }
    }
}
