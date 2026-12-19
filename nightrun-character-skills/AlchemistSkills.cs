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
    /// 炼金术士一技能「毒气炸弹」：八方向选向，扇形（-20°/0°/+20°）投出 3 个毒瓶。
    /// 毒瓶直线飞行、不可穿墙，撞到敌人或障碍物截停；落地形成 3×3 毒圈（持续 6 AP，落地无伤）。
    /// 毒圈内敌人每 1 AP：先按当前层数掉血（绿 3 / 蓝 4 / 紫 5）再升一层并刷新 6 AP 中毒与 3 AP 80% 减速；
    /// 重叠毒圈按覆盖数量折算 AP（3 圈重叠时 1 AP 当 3 AP 结算）；紫毒每 AP 尝试向周围 8 格其他敌人传绿毒。
    /// 中毒为独立新状态，不依赖骑士混沌打击的 StatusEffects。
    /// </summary>
    internal static class AlchemistSkills
    {
        private const int CircleDurationAp = 6;
        private const int PoisonDurationAp = 6;
        private const int SlowDurationAp = 3;
        private const int MaxTier = 3;
        private static readonly int[] TierDamage = { 0, 3, 4, 5 };
        private const float SpreadDegrees = 20f;
        private const float BottleSpeedCells = 12f;
        private const float BottleMinFlight = 0.18f;
        private const float BottleDrawScale = 0.78f;

        // 元素药剂（二技能）
        private const int ElixirBaseDamage = 8;
        private const int ElixirBouncesMax = 2;
        private const int ElixirBounceRange = 3; // 7×7：以当前命中敌人为中心 ±3 格
        private const int ElixirMoveBonusValue = 2;
        private const float ElixirSpeedCells = 9f;
        private const float ElixirMinFlight = 0.38f;
        private const float ElixirMaxFlight = 0.9f;
        private const float ElixirBounceSpeed = 11f;
        private const float ElixirBounceMinFlight = 0.24f;
        private const float ElixirBounceMaxFlight = 0.55f;
        private const float ElixirDrawScale = 0.8f;

        private enum ElixirKind
        {
            Poison,
            Fire,
            Ice
        }

        private sealed class ElixirBottle
        {
            public ElixirKind Kind;
            public Pos From;
            public Pos To;
            public int TargetId;
            public float StartTime;
            public float Duration;
            public float ArcHeight;
            public int BouncesDone;
            public bool Returning;
            public bool SoundPlayed;
            public bool AllBounceAbnormal = true;
        }

        private static readonly Pos[] Dir8 =
        {
            new Pos(1, 0), new Pos(0, 1), new Pos(-1, 0), new Pos(0, -1),
            new Pos(1, 1), new Pos(-1, 1), new Pos(-1, -1), new Pos(1, -1)
        };

        private sealed class PoisonCircle
        {
            public Pos Center;
            public int ApLeft;
            public bool Landed;
        }

        private sealed class Bottle
        {
            public Pos From;
            public Pos Landing;
            public float StartTime;
            public float Duration;
            public bool SoundPlayed;
        }

        private sealed class PoisonStatus
        {
            public int Tier;        // 0 无，1 绿，2 蓝，3 紫
            public int ApLeft;
            public int SlowApLeft;
        }

        private static readonly List<PoisonCircle> Circles = new List<PoisonCircle>();
        private static readonly List<Bottle> Bottles = new List<Bottle>();
        private static readonly Dictionary<int, PoisonStatus> Statuses = new Dictionary<int, PoisonStatus>();
        private static readonly List<ElixirBottle> Elixirs = new List<ElixirBottle>();
        private static bool _aimPending;
        private static ActiveSkillDefinition _aimSkill;
        private static ActiveSkillDefinition _elixirSkill;
        private static int _elixirMoveBonus;
        private static bool _elixirReturnGranted;
        private static int _elixirNextKind; // 0 毒 → 1 火 → 2 冰 循环
        private static MethodInfo _reopenMethod;

        internal static bool AimPending => _aimPending;
        internal static int ElixirMoveBonus => _elixirMoveBonus;

        internal static void Reset()
        {
            Circles.Clear();
            Bottles.Clear();
            Statuses.Clear();
            Elixirs.Clear();
            _aimPending = false;
            _aimSkill = null;
            _elixirSkill = null;
            _elixirMoveBonus = 0;
            _elixirReturnGranted = false;
            _elixirNextKind = 0;
        }

        // ---------- 选向与投掷 ----------

        internal static void ArmAim(ActiveSkillDefinition skill)
        {
            _aimPending = true;
            _aimSkill = skill;
            ModEntry.Log("毒气炸弹：选择投掷方向（点击自身周围 8 格之一，右键取消）。");
        }

        internal static void CancelAim()
        {
            if (!_aimPending)
                return;
            _aimPending = false;
            _aimSkill = null;
            ModEntry.Log("毒气炸弹的方向选择已取消。");
        }

        internal static bool TryThrow(Battle battle, Pos clicked)
        {
            if (!_aimPending || battle == null || battle.Player == null)
                return false;

            Unit player = battle.Player;
            int dx = Math.Sign(clicked.X - player.Pos.X);
            int dy = Math.Sign(clicked.Y - player.Pos.Y);
            if (dx == 0 && dy == 0)
            {
                ModEntry.Log("毒气炸弹：请点击其他格子选择方向。");
                return false;
            }

            ActiveSkillDefinition skill = _aimSkill;
            _aimPending = false;
            _aimSkill = null;

            Pos from = player.Pos;
            float baseAngle = Mathf.Atan2(dy, dx);
            float[] offsets = { -SpreadDegrees, 0f, SpreadDegrees };
            float now = Time.unscaledTime;
            for (int i = 0; i < offsets.Length; i++)
            {
                float rad = baseAngle + offsets[i] * Mathf.Deg2Rad;
                float ux = Mathf.Cos(rad);
                float uy = Mathf.Sin(rad);
                Pos landing = RaycastLanding(battle, from, ux, uy);
                float ddx = landing.X - from.X;
                float ddy = landing.Y - from.Y;
                float dist = Mathf.Sqrt(ddx * ddx + ddy * ddy);
                float duration = Mathf.Max(BottleMinFlight, dist / BottleSpeedCells);
                Bottles.Add(new Bottle
                {
                    From = from,
                    Landing = landing,
                    StartTime = now,
                    Duration = duration
                });
                ModEntry.Log("毒气炸弹：第 " + (i + 1) + " 瓶偏移 " + offsets[i].ToString("0") + "°，落点 " + landing
                    + "，飞行 " + duration.ToString("0.00") + " 秒。");
            }

            Pos aim = new Pos(player.Pos.X + dx * 2, player.Pos.Y + dy * 2);
            player.Facing = DirUtil.Toward(player.Pos, aim, player.Facing);

            // 确定方向即播放技能前摇音效；落地碎裂音效在毒瓶落点前 0.05 秒触发。
            PlayWindupSound();

            if (skill != null)
            {
                SkillRuntime.Spend(battle, skill.CostAp);
                SkillRuntime.BeginCooldown(skill);
            }
            ModHelper.Delay(ModEntry.ModId, 0.02f, RefreshBattleView);
            return true;
        }

        internal static void RefreshBattleView()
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
                ModEntry.Log("毒气炸弹施放后刷新战斗视图失败：" + ex.Message);
            }
        }

        // ---------- 元素药剂：按充能一次投出 1~3 瓶（顺序毒→火→冰）、弹跳与弹回 ----------

        internal static bool TryCastElementElixir(Battle battle, ActiveSkillDefinition skill)
        {
            if (battle == null || battle.Player == null || skill == null)
                return false;

            Unit player = battle.Player;
            int charges = RogueSkills.ChargesRemaining(skill);
            int throwCount = Math.Min(3, Math.Max(0, charges));
            if (throwCount <= 0)
            {
                ModEntry.Log("元素药剂：没有可用充能。");
                return false;
            }

            List<Unit> enemies = new List<Unit>();
            foreach (Unit unit in battle.Units)
            {
                if (unit != null && !unit.IsAlly && !BurnEffects.Incapacitated(unit))
                    enemies.Add(unit);
            }
            if (enemies.Count == 0)
            {
                ModEntry.Log("元素药剂：没有可投掷目标。");
                return false;
            }

            Pos origin = player.Pos;
            enemies.Sort((a, b) =>
            {
                int da = (a.Pos.X - origin.X) * (a.Pos.X - origin.X) + (a.Pos.Y - origin.Y) * (a.Pos.Y - origin.Y);
                int db = (b.Pos.X - origin.X) * (b.Pos.X - origin.X) + (b.Pos.Y - origin.Y) * (b.Pos.Y - origin.Y);
                if (da != db)
                    return da.CompareTo(db);
                return a.Id.CompareTo(b.Id);
            });

            float now = Time.unscaledTime;
            for (int i = 0; i < throwCount; i++)
            {
                Unit target = enemies[i % enemies.Count];
                ElixirKind kind = (ElixirKind)((_elixirNextKind + i) % 3);
                float dx = target.Pos.X - origin.X;
                float dy = target.Pos.Y - origin.Y;
                float distance = Mathf.Sqrt(dx * dx + dy * dy);
                float duration = Mathf.Clamp(distance / ElixirSpeedCells, ElixirMinFlight, ElixirMaxFlight);
                ElixirBottle bottle = new ElixirBottle
                {
                    Kind = kind,
                    From = origin,
                    To = target.Pos,
                    TargetId = target.Id,
                    StartTime = now,
                    Duration = duration,
                    ArcHeight = Mathf.Clamp(distance * 0.24f, 0.7f, 2.4f)
                };
                Elixirs.Add(bottle);
                ModEntry.Log("元素药剂：投出" + ElixirName(kind) + "瓶 → 单位 " + target.Id
                    + "（" + target.Pos + "），飞行 " + duration.ToString("0.00") + " 秒。");
            }

            Unit first = enemies[0];
            Pos aim = new Pos(first.Pos.X, first.Pos.Y);
            player.Facing = DirUtil.Toward(player.Pos, aim, player.Facing);

            _elixirSkill = skill;
            _elixirReturnGranted = false;
            _elixirNextKind = (_elixirNextKind + throwCount) % 3;
            PlayElixirThrowSound();
            RogueSkills.ConsumeCharges(skill, throwCount);
            ModHelper.Delay(ModEntry.ModId, 0.02f, RefreshBattleView);
            return true;
        }

        private static string ElixirName(ElixirKind kind)
        {
            return kind == ElixirKind.Poison ? "毒" : kind == ElixirKind.Fire ? "火" : "冰";
        }

        private static void PollElixirs(Battle battle)
        {
            if (Elixirs.Count == 0)
                return;
            if (battle == null)
                return;

            float now = Time.unscaledTime;
            for (int i = Elixirs.Count - 1; i >= 0; i--)
            {
                ElixirBottle bottle = Elixirs[i];
                float elapsed = now - bottle.StartTime;
                if (!bottle.SoundPlayed && elapsed >= bottle.Duration - 0.05f)
                {
                    bottle.SoundPlayed = true;
                    if (!bottle.Returning)
                        PlayElixirBurstSound();
                }
                if (elapsed < bottle.Duration)
                    continue;

                if (bottle.Returning)
                {
                    Elixirs.RemoveAt(i);
                    OnElixirReturned();
                    continue;
                }

                Unit target = battle.Find(bottle.TargetId);
                if (target == null || BurnEffects.Incapacitated(target))
                {
                    Elixirs.RemoveAt(i);
                    continue;
                }

                // 先命中并施加元素异常，再判断目标此刻是否处于异常状态：
                // 即使目标原本健康，命中后的灼烧/中毒/冰冻也会让它进入异常状态，从而触发弹跳。
                StatusEffects.ApplyElementElixir(battle, target, (int)bottle.Kind, ElixirBaseDamage);
                RogueSkills.RequestPlaybackFlush();
                bool abnormalNow = StatusEffects.IsAbnormal(target);
                if (bottle.BouncesDone > 0 && !abnormalNow)
                    bottle.AllBounceAbnormal = false;

                bool bounced = false;
                if (abnormalNow && bottle.BouncesDone < ElixirBouncesMax)
                {
                    Unit next = FindElixirBounceTarget(battle, target.Pos, target.Id);
                    if (next != null)
                    {
                        bottle.BouncesDone++;
                        bottle.From = target.Pos;
                        bottle.To = next.Pos;
                        bottle.TargetId = next.Id;
                        bottle.StartTime = now;
                        float dx = next.Pos.X - target.Pos.X;
                        float dy = next.Pos.Y - target.Pos.Y;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        bottle.Duration = Mathf.Clamp(dist / ElixirBounceSpeed, ElixirBounceMinFlight, ElixirBounceMaxFlight);
                        bottle.ArcHeight = Mathf.Clamp(dist * 0.3f, 0.5f, 1.4f);
                        bottle.SoundPlayed = false;
                        ModEntry.Log("元素药剂：" + ElixirName(bottle.Kind) + "瓶弹跳至单位 " + next.Id
                            + "（额外弹跳 " + bottle.BouncesDone + "/" + ElixirBouncesMax + "）。");
                        bounced = true;
                    }
                }
                if (bounced)
                    continue;

                // 必须打满 2 次额外弹跳，且两次弹跳命中的目标在命中前都处于异常状态，才弹回炼金术士。
                if (bottle.BouncesDone >= ElixirBouncesMax && bottle.AllBounceAbnormal)
                {
                    bottle.Returning = true;
                    bottle.From = target.Pos;
                    bottle.To = battle.Player.Pos;
                    bottle.TargetId = -1;
                    bottle.StartTime = now;
                    float dx = battle.Player.Pos.X - target.Pos.X;
                    float dy = battle.Player.Pos.Y - target.Pos.Y;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    bottle.Duration = Mathf.Clamp(dist / ElixirBounceSpeed, ElixirBounceMinFlight, ElixirBounceMaxFlight);
                    bottle.ArcHeight = Mathf.Clamp(dist * 0.3f, 0.5f, 1.4f);
                    bottle.SoundPlayed = false;
                    ModEntry.Log("元素药剂：" + ElixirName(bottle.Kind) + "瓶两跳均命中异常，弹回炼金术士。");
                    continue;
                }

                Elixirs.RemoveAt(i);
            }
        }

        // 以当前命中敌人为中心的 7×7 内，找最近的另一名敌人（只排除当前目标，允许 A→B→A 往返弹跳）。
        private static Unit FindElixirBounceTarget(Battle battle, Pos center, int excludeId)
        {
            Unit best = null;
            int bestDist = int.MaxValue;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (unit.Id == excludeId)
                    continue;
                int dx = Math.Abs(unit.Pos.X - center.X);
                int dy = Math.Abs(unit.Pos.Y - center.Y);
                if (dx > ElixirBounceRange || dy > ElixirBounceRange)
                    continue;
                int dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = unit;
                }
            }
            return best;
        }

        private static void OnElixirReturned()
        {
            if (_elixirReturnGranted)
            {
                ModEntry.Log("元素药剂：已触发过弹回奖励，多瓶弹回只结算一次。");
                return;
            }
            _elixirReturnGranted = true;
            _elixirMoveBonus = ElixirMoveBonusValue;
            if (_elixirSkill != null)
                RogueSkills.RefundChargeCooldown(_elixirSkill, 1);
            ModEntry.Log("元素药剂：元素瓶回到手中，下次移动最大距离 +" + ElixirMoveBonusValue + "，并返还 1 AP 冷却。");
        }

        internal static void ConsumeElixirMoveBonus()
        {
            if (_elixirMoveBonus <= 0)
                return;
            _elixirMoveBonus = 0;
            ModEntry.Log("元素药剂：移动加速已消耗。");
        }

        internal static void ClearElixirMoveBonus()
        {
            _elixirMoveBonus = 0;
        }

        private static void PlayElixirThrowSound()
        {
            try
            {
                ModHelper.PlaySound(ModEntry.ModId, "fx_elixir_throw");
            }
            catch (Exception ex)
            {
                ModEntry.Log("播放元素药剂投掷音效失败：" + ex.Message);
            }
        }

        private static float _lastElixirBurstAt = -10f;

        private static void PlayElixirBurstSound()
        {
            try
            {
                if (Time.unscaledTime - _lastElixirBurstAt < 0.05f)
                    return;
                _lastElixirBurstAt = Time.unscaledTime;
                ModHelper.PlaySound(ModEntry.ModId, "fx_elixir_burst");
            }
            catch (Exception ex)
            {
                ModEntry.Log("播放元素药剂命中音效失败：" + ex.Message);
            }
        }

        // 从玩家格中心沿方向逐格推进：墙壁/障碍物格、关门格、敌人格作为截停中心；队友不截停。
        private static Pos RaycastLanding(Battle battle, Pos from, float ux, float uy)
        {
            float sx = from.X + 0.5f;
            float sy = from.Y + 0.5f;
            float maxDist = Mathf.Max(battle.Grid.W, battle.Grid.H) * 1.5f + 4f;
            const float step = 0.02f;
            Pos current = from;
            Pos last = from;
            for (float t = step; t <= maxDist; t += step)
            {
                int cx = Mathf.FloorToInt(sx + ux * t);
                int cy = Mathf.FloorToInt(sy + uy * t);
                Pos cell = new Pos(cx, cy);
                if (cell == current)
                    continue;
                current = cell;

                if (!battle.Grid.InBounds(cell))
                    return last;

                if (!battle.Grid.Walkable(cell))
                    return cell;

                if (ClosedDoorAt(battle, cell))
                    return cell;

                Unit occupant = battle.UnitAt(cell);
                if (occupant != null && !occupant.IsAlly && !BurnEffects.Incapacitated(occupant))
                    return cell;

                last = cell;
            }
            return last;
        }

        private static bool ClosedDoorAt(Battle battle, Pos cell)
        {
            if (battle.Doors == null)
                return false;
            for (int i = 0; i < battle.Doors.Count; i++)
            {
                Door door = battle.Doors[i];
                if (door != null && !door.Open && door.Pos == cell)
                    return true;
            }
            return false;
        }

        // ---------- 飞行落地与毒圈 ----------

        internal static void Poll(Battle battle)
        {
            PollElixirs(battle);
            if (Bottles.Count == 0)
                return;

            float now = Time.unscaledTime;
            for (int i = Bottles.Count - 1; i >= 0; i--)
            {
                Bottle bottle = Bottles[i];
                float elapsed = now - bottle.StartTime;
                // 音效略早于落地 0.05 秒触发，抵消播放延迟。
                if (!bottle.SoundPlayed && elapsed >= bottle.Duration - 0.05f)
                {
                    bottle.SoundPlayed = true;
                    PlayShatterSound();
                }
                if (elapsed < bottle.Duration)
                    continue;

                Bottles.RemoveAt(i);
                Circles.Add(new PoisonCircle
                {
                    Center = bottle.Landing,
                    ApLeft = CircleDurationAp,
                    Landed = true
                });
                ModEntry.Log("毒气炸弹落地：毒圈中心 " + bottle.Landing + "，持续 " + CircleDurationAp + " AP。");
            }
        }

        private static void PlayWindupSound()
        {
            try
            {
                ModHelper.PlaySound(ModEntry.ModId, "fx_alch_windup");
            }
            catch (Exception ex)
            {
                ModEntry.Log("播放毒气炸弹前摇音效失败：" + ex.Message);
            }
        }

        private static float _lastShatterSoundAt = -10f;

        // 落地摔碎音效：素材待用户提供后放入 Sounds/fx_alch_shatter.wav，未提供时静默跳过。
        private static void PlayShatterSound()
        {
            try
            {
                if (Time.unscaledTime - _lastShatterSoundAt < 0.05f)
                    return;
                _lastShatterSoundAt = Time.unscaledTime;
                if (AlchemistSkills.ShatterSoundReady)
                    ModHelper.PlaySound(ModEntry.ModId, "fx_alch_shatter");
            }
            catch (Exception ex)
            {
                ModEntry.Log("播放毒瓶摔碎音效失败：" + ex.Message);
            }
        }

        // 音效素材接入后改 true（或直接删除该开关）。
        private static bool ShatterSoundReady = true;

        // ---------- AP 时钟结算 ----------

        internal static void OnApSpent(int amount)
        {
            if (amount <= 0)
                return;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null)
                return;
            if (Bottles.Count == 0 && Circles.Count == 0 && Statuses.Count == 0 && Elixirs.Count == 0)
                return;

            if (Bottles.Count > 0 || Elixirs.Count > 0)
                Poll(battle);
            if (Circles.Count == 0 && Statuses.Count == 0)
                return;
            bool dealt = false;
            for (int step = 0; step < amount; step++)
                dealt |= TickOneAp(battle);
            if (dealt)
                RogueSkills.RequestPlaybackFlush();
        }

        private static bool TickOneAp(Battle battle)
        {
            bool dealt = false;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;

                PoisonStatus st = GetExisting(unit.Id);
                int cover = CoverCount(unit.Pos);
                if (cover > 0)
                {
                    // 重叠区域：每覆盖 1 个毒圈折算 1 AP 流逝（3 圈重叠 = 3 AP）。
                    for (int i = 0; i < cover; i++)
                    {
                        if (BurnEffects.Incapacitated(unit))
                            break;
                        dealt |= TickInCircle(battle, unit, ref st);
                    }
                }
                else if (st != null)
                {
                    dealt |= TickOutside(battle, unit, st);
                }
            }

            Contagion(battle);

            for (int i = Circles.Count - 1; i >= 0; i--)
            {
                PoisonCircle circle = Circles[i];
                if (!circle.Landed)
                    continue;
                circle.ApLeft -= 1;
                if (circle.ApLeft <= 0)
                    Circles.RemoveAt(i);
            }

            CleanupStatuses(battle);
            return dealt;
        }

        private static bool TickInCircle(Battle battle, Unit unit, ref PoisonStatus st)
        {
            if (st == null)
            {
                st = Get(unit.Id);
            }
            if (st.Tier <= 0)
            {
                st.Tier = 1;
                ModEntry.Log("毒气感染：单位 " + unit.Id + " 获得绿毒。");
            }

            int tier = Mathf.Clamp(st.Tier, 1, MaxTier);
            int dmg = TierDamage[tier];
            // 沿用既有即时伤害经验：RogueSkills.DirectHit（原生 Battle.Hurt，失败回退回合末通道）。
            RogueSkills.DirectHit(battle, unit, dmg);
            ModEntry.Log("毒圈跳伤：单位 " + unit.Id + "，第 " + tier + " 层，"
                + dmg + " 点（先掉血再升级）。");

            if (BurnEffects.Incapacitated(unit))
                return true;

            if (st.Tier < MaxTier)
            {
                st.Tier++;
                ModEntry.Log("中毒升级：单位 " + unit.Id + " → 第 " + st.Tier + " 层（"
                    + (st.Tier == 2 ? "蓝毒" : "紫毒") + "）。");
            }
            st.ApLeft = PoisonDurationAp;
            st.SlowApLeft = SlowDurationAp;
            return true;
        }

        private static bool TickOutside(Battle battle, Unit unit, PoisonStatus st)
        {
            bool dealt = false;
            if (st.Tier > 0 && st.ApLeft > 0)
            {
                int tier = Mathf.Clamp(st.Tier, 1, MaxTier);
                int dmg = TierDamage[tier];
                RogueSkills.DirectHit(battle, unit, dmg);
                dealt = true;
                st.ApLeft -= 1;
                ModEntry.Log("中毒跳伤（圈外）：单位 " + unit.Id + "，第 " + tier + " 层，"
                    + dmg + " 点，剩余 " + st.ApLeft + " AP。");
                if (st.ApLeft <= 0)
                {
                    st.Tier = 0;
                    ModEntry.Log("中毒结束：单位 " + unit.Id + " 直接清毒（不降层）。");
                }
            }

            if (st.SlowApLeft > 0)
                st.SlowApLeft -= 1;
            return dealt;
        }

        // 紫毒敌人每 AP 尝试把绿毒传给周围 8 格内尚未中毒的其他敌人；不会传给玩家或队友。
        private static void Contagion(Battle battle)
        {
            List<int> sources = null;
            foreach (KeyValuePair<int, PoisonStatus> pair in Statuses)
            {
                if (pair.Value.Tier >= MaxTier && pair.Value.ApLeft > 0)
                {
                    if (sources == null)
                        sources = new List<int>();
                    sources.Add(pair.Key);
                }
            }
            if (sources == null)
                return;

            HashSet<int> targets = null;
            for (int s = 0; s < sources.Count; s++)
            {
                Unit source = battle.Find(sources[s]);
                if (source == null || BurnEffects.Incapacitated(source))
                    continue;

                foreach (Unit other in battle.Units)
                {
                    if (other == null || other.IsAlly || other.Id == source.Id || BurnEffects.Incapacitated(other))
                        continue;
                    if (Math.Abs(other.Pos.X - source.Pos.X) > 1 || Math.Abs(other.Pos.Y - source.Pos.Y) > 1)
                        continue;

                    PoisonStatus existing = GetExisting(other.Id);
                    if (existing != null && existing.Tier > 0)
                        continue;

                    if (targets == null)
                        targets = new HashSet<int>();
                    targets.Add(other.Id);
                }
            }
            if (targets == null)
                return;

            foreach (int id in targets)
            {
                PoisonStatus st = Get(id);
                st.Tier = 1;
                st.ApLeft = PoisonDurationAp;
                ModEntry.Log("紫毒传染：单位 " + id + " 获得绿毒 " + PoisonDurationAp + " AP。");
            }
        }

        private static void CleanupStatuses(Battle battle)
        {
            List<int> remove = null;
            foreach (KeyValuePair<int, PoisonStatus> pair in Statuses)
            {
                Unit unit = battle.Find(pair.Key);
                if (unit == null || BurnEffects.Incapacitated(unit)
                    || (pair.Value.Tier <= 0 && pair.Value.SlowApLeft <= 0))
                {
                    if (remove == null)
                        remove = new List<int>();
                    remove.Add(pair.Key);
                }
            }
            if (remove == null)
                return;
            foreach (int id in remove)
                Statuses.Remove(id);
        }

        private static int CoverCount(Pos pos)
        {
            int count = 0;
            for (int i = 0; i < Circles.Count; i++)
            {
                PoisonCircle circle = Circles[i];
                if (!circle.Landed || circle.ApLeft <= 0)
                    continue;
                if (Math.Abs(circle.Center.X - pos.X) <= 1 && Math.Abs(circle.Center.Y - pos.Y) <= 1)
                    count++;
            }
            return count;
        }

        private static PoisonStatus GetExisting(int id)
        {
            PoisonStatus st;
            return Statuses.TryGetValue(id, out st) ? st : null;
        }

        private static PoisonStatus Get(int id)
        {
            PoisonStatus st;
            if (!Statuses.TryGetValue(id, out st))
            {
                st = new PoisonStatus();
                Statuses[id] = st;
            }
            return st;
        }

        internal static int PoisonTierOf(int id)
        {
            PoisonStatus st = GetExisting(id);
            return st != null && st.ApLeft > 0 ? st.Tier : 0;
        }

        internal static bool IsSlowed(int id)
        {
            PoisonStatus st = GetExisting(id);
            return st != null && st.SlowApLeft > 0;
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                DrawAim(layer, battle, originX, originY, cell);
                DrawCircles(layer, originX, originY, cell);
                DrawBottles(layer, originX, originY, cell);
                DrawElixirs(layer, originX, originY, cell);
            }
            catch (Exception ex)
            {
                ModEntry.Log("毒气炸弹绘制失败：" + ex.Message);
            }
        }

        private static void DrawAim(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (!_aimPending || battle == null || battle.Player == null)
                return;

            Pos origin = battle.Player.Pos;
            float pulse = 0.28f + 0.14f * Mathf.Sin(Time.unscaledTime * 6f);
            for (int i = 0; i < Dir8.Length; i++)
            {
                Pos pos = new Pos(origin.X + Dir8[i].X, origin.Y + Dir8[i].Y);
                if (!battle.Grid.InBounds(pos))
                    continue;
                float x = originX + pos.X * cell;
                float y = originY + pos.Y * cell;
                Image fill = CharacterUi.Box(layer, x + 2f, y + 2f, cell - 4f, cell - 4f,
                    new Color(0.45f, 1f, 0.55f, pulse));
                fill.gameObject.name = "nrcs_alch_aim";
                fill.raycastTarget = false;
            }
        }

        private static void DrawCircles(RectTransform layer, float originX, float originY, float cell)
        {
            if (Circles.Count == 0)
                return;

            Sprite sprite = RogueSkills.LoadFx("nrcs_alch_circle");
            float pulse = 0.58f + 0.12f * Mathf.Sin(Time.unscaledTime * 4f);
            for (int i = 0; i < Circles.Count; i++)
            {
                PoisonCircle circle = Circles[i];
                if (!circle.Landed)
                    continue;

                float left = originX + (circle.Center.X - 1) * cell;
                float top = originY + (circle.Center.Y - 1) * cell;
                float size = cell * 3f;
                if (sprite != null)
                {
                    Image image = CharacterUi.Box(layer, left, top, size, size, new Color(1f, 1f, 1f, pulse));
                    image.gameObject.name = "nrcs_alch_circle";
                    image.sprite = sprite;
                    image.preserveAspect = false;
                    image.raycastTarget = false;
                }
                else
                {
                    Image image = CharacterUi.Box(layer, left, top, size, size, new Color(0.3f, 0.85f, 0.3f, pulse * 0.35f));
                    image.gameObject.name = "nrcs_alch_circle";
                    image.raycastTarget = false;
                }
            }
        }

        private static void DrawBottles(RectTransform layer, float originX, float originY, float cell)
        {
            if (Bottles.Count == 0)
                return;

            Sprite sprite = RogueSkills.LoadFx("nrcs_alch_bottle");
            float now = Time.unscaledTime;
            float size = cell * BottleDrawScale;
            for (int i = 0; i < Bottles.Count; i++)
            {
                Bottle bottle = Bottles[i];
                float t = bottle.Duration > 0f ? Mathf.Clamp01((now - bottle.StartTime) / bottle.Duration) : 1f;
                float fx = bottle.From.X + 0.5f;
                float fy = bottle.From.Y + 0.5f;
                float tx = bottle.Landing.X + 0.5f;
                float ty = bottle.Landing.Y + 0.5f;
                float cx = originX + Mathf.Lerp(fx, tx, t) * cell;
                float cy = originY + Mathf.Lerp(fy, ty, t) * cell;

                Image image;
                if (sprite != null)
                {
                    image = CharacterUi.Box(layer, cx - size / 2f, cy - size / 2f, size, size, Color.white);
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                else
                {
                    image = CharacterUi.Box(layer, cx - size / 2f, cy - size / 2f, size, size, new Color(0.45f, 0.95f, 0.45f, 0.95f));
                }
                image.gameObject.name = "nrcs_alch_bottle";
                image.raycastTarget = false;
            }
        }

        // 元素药剂：三色瓶子沿抛物线飞行（命中/弹跳/弹回），并带轻微旋转与拖尾。
        private static void DrawElixirs(RectTransform layer, float originX, float originY, float cell)
        {
            if (Elixirs.Count == 0)
                return;

            Sprite sprite = RogueSkills.LoadFx("nrcs_alch_bottle");
            float now = Time.unscaledTime;
            float size = cell * ElixirDrawScale;
            for (int i = 0; i < Elixirs.Count; i++)
            {
                ElixirBottle bottle = Elixirs[i];
                float t = bottle.Duration > 0f ? Mathf.Clamp01((now - bottle.StartTime) / bottle.Duration) : 1f;
                Color tint = ElixirTint(bottle.Kind);
                if (bottle.Returning)
                    tint = Color.Lerp(tint, Color.white, 0.35f);

                // 拖尾：沿抛物线取稍早的几个位置，透明度递减。
                for (int k = 3; k >= 1; k--)
                {
                    float tt = t - k * 0.055f;
                    if (tt <= 0f)
                        continue;
                    Vector2 pos = ElixirPoint(bottle, tt, originX, originY, cell);
                    float trailSize = size * (1f - k * 0.12f);
                    Color trailColor = tint;
                    trailColor.a = 0.32f - k * 0.07f;
                    Image trail = CharacterUi.Box(layer, pos.x - trailSize / 2f, pos.y - trailSize / 2f,
                        trailSize, trailSize, trailColor);
                    if (sprite != null)
                    {
                        trail.sprite = sprite;
                        trail.preserveAspect = true;
                    }
                    trail.gameObject.name = "nrcs_elixir_trail";
                    trail.raycastTarget = false;
                }

                Vector2 p = ElixirPoint(bottle, t, originX, originY, cell);
                Image image = CharacterUi.Box(layer, p.x - size / 2f, p.y - size / 2f, size, size, tint);
                if (sprite != null)
                {
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                image.gameObject.name = "nrcs_elixir_bottle";
                image.raycastTarget = false;

                // 按抛物线切线方向倾斜，再叠加一点自转，让抛掷更有动感。
                // CharacterUi.Box 默认 pivot 在左上角，旋转前改为中心 pivot 并重设位置，避免绕角甩动。
                RectTransform rt = image.rectTransform;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(p.x, -p.y);
                float fx = bottle.From.X + 0.5f;
                float fy = bottle.From.Y + 0.5f;
                float tx = bottle.To.X + 0.5f;
                float ty = bottle.To.Y + 0.5f;
                float dx = (tx - fx) * cell;
                float dy = (ty - fy) * cell - Mathf.Cos(t * Mathf.PI) * Mathf.PI * bottle.ArcHeight * cell;
                float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
                angle += (bottle.Returning ? -1f : 1f) * t * 360f;
                rt.localRotation = Quaternion.Euler(0f, 0f, angle);
            }
        }

        private static Vector2 ElixirPoint(ElixirBottle bottle, float t, float originX, float originY, float cell)
        {
            float fx = bottle.From.X + 0.5f;
            float fy = bottle.From.Y + 0.5f;
            float tx = bottle.To.X + 0.5f;
            float ty = bottle.To.Y + 0.5f;
            float cx = originX + Mathf.Lerp(fx, tx, t) * cell;
            float cy = originY + Mathf.Lerp(fy, ty, t) * cell - Mathf.Sin(t * Mathf.PI) * bottle.ArcHeight * cell;
            return new Vector2(cx, cy);
        }

        private static Color ElixirTint(ElixirKind kind)
        {
            switch (kind)
            {
                case ElixirKind.Poison:
                    return new Color(0.55f, 1f, 0.55f, 0.95f);
                case ElixirKind.Fire:
                    return new Color(1f, 0.52f, 0.32f, 0.95f);
                default:
                    return new Color(0.52f, 0.82f, 1f, 0.95f);
            }
        }
    }

    // 元素药剂弹回奖励：当回合内下一次移动最大距离 +2。
    [HarmonyPatch("NightRun.Rules.Battle", "MoveCellsOf")]
    internal static class AlchemistMoveCellsPatch
    {
        private static void Postfix(Battle __instance, Unit u, ref int __result)
        {
            if (__instance == null || __instance.Player == null || u == null)
                return;
            if (u.Id != __instance.Player.Id)
                return;
            int bonus = AlchemistSkills.ElixirMoveBonus;
            if (bonus > 0)
                __result += bonus;
        }
    }

    // 真实移动成功后消耗下一次移动加成；原版移动预览的克隆体不消耗。
    [HarmonyPatch("NightRun.Rules.Battle", "DoMove")]
    internal static class AlchemistMoveConsumePatch
    {
        private static void Postfix(Battle __instance, Unit actor, bool dry, bool __result)
        {
            if (!__result || dry)
                return;
            if (!ReferenceEquals(__instance, SkillRuntime.CurrentBattle))
                return;
            if (actor == null || __instance.Player == null || actor.Id != __instance.Player.Id)
                return;
            AlchemistSkills.ConsumeElixirMoveBonus();
        }
    }

    // 回合结束清掉未使用的移动加成（当回合内有效）。
    [HarmonyPatch("NightRun.Rules.Battle", "Apply")]
    internal static class AlchemistEndTurnPatch
    {
        private static void Postfix(Battle __instance, BattleAction a)
        {
            if (a.Type != ActionType.EndTurn)
                return;
            if (!ReferenceEquals(__instance, SkillRuntime.CurrentBattle))
                return;
            AlchemistSkills.ClearElixirMoveBonus();
        }
    }
}
