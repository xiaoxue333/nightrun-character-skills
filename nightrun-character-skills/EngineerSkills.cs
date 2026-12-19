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
    /// 工程师一技能「工程炮台」：不耗 AP，冷却 7 AP，立即在脚下放置炮台。
    /// 炮台 12 生命、持续 10 AP、最多 3 个（满 3 替换最早放置的），不阻挡移动，
    /// 但作为半掩体拦截弹道上的敌方子弹；近战贴身时只额外承受 50% 伤害。
    /// 炮台跟随全局 AP 时钟：11×11 索敌，每 AP 6 发直线子弹（2 伤），
    /// 攻击 2 AP 休息 1 AP；每 3 AP 循环随机在一个攻击 AP 发射 1 枚追踪导弹
    /// （转向 300°/s，1 秒内找不到敌人则直飞，命中/撞障碍 3×3 爆炸 4 伤，12.5% 灼烧）。
    /// </summary>
    internal static class EngineerSkills
    {
        private const int TurretMaxHp = 12;
        private const int TurretDurationAp = 10;
        private const int TurretMaxCount = 3;
        private const int RangeCells = 5; // 以炮台为中心 11×11（偏移 -5..+5）
        private const int BulletDamage = 2;
        private const int BulletPerAp = 6;
        private const float BulletInterval = 1f / BulletPerAp;
        private const float BulletSpeed = 12f;
        private const int MissileDamage = 4;
        private const float MissileSpeed = 18f;
        private const float MissileTurnRate = 300f;
        private const float MissileTrackSeconds = 1f;
        private const float MissileBurnChance = 0.125f;
        private const float MissileMaxLife = 4f;
        private const float BulletSubstep = 0.25f;

        private sealed class Turret
        {
            public Pos Pos;
            public int Hp;
            public int ApLeft;
            public int CycleAp;      // 0/1 攻击，2 休息
            public int MissileRound; // 每轮随机 0 或 1
            public bool MissileFired;
            public long Sequence;
            public float NextVolleyAt;
        }

        private sealed class PendingVolley
        {
            public Turret Owner;
            public float StartAt;
            public float Dx;
            public float Dy;
            public int ShotIndex;
        }

        private sealed class PendingMissile
        {
            public Turret Owner;
            public float FireAt;
        }

        private sealed class Bullet
        {
            public float X;
            public float Y;
            public float Dx;
            public float Dy;
        }

        private sealed class Missile
        {
            public float X;
            public float Y;
            public float Dx;
            public float Dy;
            public float TrackLeft;
            public float Life;
            public int TargetId;
            public Pos Home;
        }

        private static readonly List<Turret> Turrets = new List<Turret>();
        private static readonly List<PendingVolley> PendingVolleys = new List<PendingVolley>();
        private static readonly List<PendingMissile> PendingMissiles = new List<PendingMissile>();
        private static readonly List<Bullet> Bullets = new List<Bullet>();
        private static readonly List<Missile> Missiles = new List<Missile>();
        private static long _nextSequence;
        private static int _meleeDepth;
        private static float _lastHitSoundAt = -10f;
        private static float _lastExplosionSoundAt = -10f;

        // Battle.Incoming / EnemyPelletDamage 为 internal，直接调用会 MethodAccessException，必须反射。
        private static readonly MethodInfo IncomingMethod = typeof(Battle).GetMethod(
            "Incoming",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new[]
            {
                typeof(Unit), typeof(DamageCalc), typeof(ArmorStrike),
                typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(Unit)
            },
            null);

        private static readonly MethodInfo PelletDamageMethod = typeof(Battle).GetMethod(
            "EnemyPelletDamage",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new[]
            {
                typeof(Unit), typeof(DamageCalc), typeof(int), typeof(ArmorStrike),
                typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(Unit)
            },
            null);

        internal static int CalcIncomingDamage(Battle battle, Unit target, DamageCalc raw, ArmorStrike s, Unit from)
        {
            if (battle == null || IncomingMethod == null)
                return 0;
            object[] args = { target, raw, s, 0, 0, from };
            int dmg = (int)IncomingMethod.Invoke(battle, args);
            return Math.Max(0, dmg);
        }

        internal static int CalcPelletDamage(Battle battle, Unit target, DamageCalc raw, int k, ArmorStrike s, Unit from)
        {
            if (battle == null || PelletDamageMethod == null)
                return 0;
            object[] args = { target, raw, k, s, 0, 0, from };
            int dmg = (int)PelletDamageMethod.Invoke(battle, args);
            return Math.Max(0, dmg);
        }

        internal static void Reset()
        {
            Turrets.Clear();
            PendingVolleys.Clear();
            PendingMissiles.Clear();
            Bullets.Clear();
            Missiles.Clear();
            _meleeDepth = 0;
            _nextSequence = 0;
            _lastHitSoundAt = -10f;
            _lastExplosionSoundAt = -10f;
        }

        // 放技能音效：用户单独录制的部署音 fx_eng_deploy.wav（0.73–2.25s，峰值归一到 0.65）。
        private static void PlayDeploySound()
        {
            ModHelper.PlaySound(ModEntry.ModId, "fx_eng_deploy");
        }

        // 子弹命中：用户提供音频.mp4 第二段（3.56–5.75s）裁出的单发周期 fx_eng_hit.wav，0.04 秒防叠音。
        private static void PlayBulletHitSound()
        {
            if (Time.unscaledTime - _lastHitSoundAt < 0.04f)
                return;
            _lastHitSoundAt = Time.unscaledTime;
            ModHelper.PlaySound(ModEntry.ModId, "fx_eng_hit");
        }

        // 导弹爆炸复用本模组炼金术士元素药剂的命中爆炸音 fx_elixir_burst，0.05 秒防叠音。
        private static void PlayMissileExplosionSound()
        {
            if (Time.unscaledTime - _lastExplosionSoundAt < 0.05f)
                return;
            _lastExplosionSoundAt = Time.unscaledTime;
            ModHelper.PlaySound(ModEntry.ModId, "fx_elixir_burst");
        }

        // ---------- 释放与放置 ----------

        internal static bool TryActivate(Battle battle, ActiveSkillDefinition skill)
        {
            if (battle == null || battle.IsOver || battle.Player == null)
                return false;

            if (Turrets.Count >= TurretMaxCount)
            {
                Turret oldest = null;
                for (int i = 0; i < Turrets.Count; i++)
                {
                    if (oldest == null || Turrets[i].Sequence < oldest.Sequence)
                        oldest = Turrets[i];
                }
                if (oldest != null)
                    RemoveTurret(oldest, "已满 3 个，替换最早放置的炮台");
            }

            Pos pos = FindPlacementCell(battle, battle.Player.Pos);
            Turret turret = new Turret
            {
                Pos = pos,
                Hp = TurretMaxHp,
                ApLeft = TurretDurationAp,
                CycleAp = 0,
                MissileRound = UnityEngine.Random.Range(0, 2),
                MissileFired = false,
                Sequence = ++_nextSequence,
                NextVolleyAt = 0f
            };
            Turrets.Add(turret);
            PlayDeploySound();
            SkillRuntime.BeginCooldown(skill);
            ModEntry.Log("工程炮台：在 " + pos + " 放置，生命 " + turret.Hp
                + "，持续 " + turret.ApLeft + " AP，当前共 " + Turrets.Count + " 个。");

            // 放置即开始第一个攻击 AP（计入 10 AP 持续时间）。
            AdvanceAp(turret, battle);
            return true;
        }

        private static Pos FindPlacementCell(Battle battle, Pos origin)
        {
            if (CanPlaceTurret(battle, origin))
                return origin;

            int maxRadius = Mathf.Max(battle.Grid.W, battle.Grid.H) + 4;
            for (int radius = 1; radius <= maxRadius; radius++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != radius)
                            continue;
                        Pos cell = new Pos(origin.X + dx, origin.Y + dy);
                        if (CanPlaceTurret(battle, cell))
                            return cell;
                    }
                }
            }
            return origin;
        }

        private static bool CanPlaceTurret(Battle battle, Pos cell)
        {
            if (battle == null || !battle.Grid.InBounds(cell) || !battle.Grid.Walkable(cell))
                return false;
            if (ClosedDoorAt(battle, cell) || TurretAt(cell) != null)
                return false;
            if (cell == battle.Player.Pos)
                return true;
            return battle.UnitAt(cell) == null;
        }

        // ---------- AP 时钟：持续时间与攻击/休息循环 ----------

        internal static void OnApSpent(int amount)
        {
            if (amount <= 0 || Turrets.Count == 0)
                return;
            Battle battle = SkillRuntime.CurrentBattle;
            if (battle == null)
                return;

            for (int step = 0; step < amount; step++)
            {
                if (Turrets.Count == 0)
                    break;
                List<Turret> snapshot = new List<Turret>(Turrets);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    Turret turret = snapshot[i];
                    if (!Turrets.Contains(turret))
                        continue;
                    AdvanceAp(turret, battle);
                }
            }
        }

        private static void AdvanceAp(Turret turret, Battle battle)
        {
            if (turret == null || turret.ApLeft <= 0)
                return;

            if (turret.CycleAp < 2)
            {
                Unit target = FindTarget(battle, turret.Pos);
                if (target != null)
                {
                    float dx = target.Pos.X - turret.Pos.X;
                    float dy = target.Pos.Y - turret.Pos.Y;
                    float len = Mathf.Sqrt(dx * dx + dy * dy);
                    if (len < 0.001f)
                    {
                        dx = 1f;
                        dy = 0f;
                        len = 1f;
                    }
                    dx /= len;
                    dy /= len;

                    float startAt = Mathf.Max(Time.unscaledTime, turret.NextVolleyAt);
                    turret.NextVolleyAt = startAt + 1f;
                    PendingVolleys.Add(new PendingVolley
                    {
                        Owner = turret,
                        StartAt = startAt,
                        Dx = dx,
                        Dy = dy,
                        ShotIndex = 0
                    });

                    if (!turret.MissileFired && turret.CycleAp == turret.MissileRound)
                    {
                        turret.MissileFired = true;
                        PendingMissiles.Add(new PendingMissile
                        {
                            Owner = turret,
                            FireAt = startAt + UnityEngine.Random.Range(0.1f, 0.8f)
                        });
                    }
                }
                // 本轮 AP 没发现敌人则自动休息，不排子弹。
            }

            turret.CycleAp++;
            if (turret.CycleAp >= 3)
            {
                turret.CycleAp = 0;
                turret.MissileRound = UnityEngine.Random.Range(0, 2);
                turret.MissileFired = false;
            }

            turret.ApLeft--;
            if (turret.ApLeft <= 0)
                RemoveTurret(turret, "持续 " + TurretDurationAp + " AP 到期");
        }

        private static void RemoveTurret(Turret turret, string reason)
        {
            if (turret == null)
                return;
            if (Turrets.Remove(turret))
                ModEntry.Log("工程炮台：位于 " + turret.Pos + " 的炮台移除（" + reason + "）。");
        }

        // ---------- 逐帧推进：子弹 / 导弹 ----------

        internal static void Poll(Battle battle)
        {
            if (battle == null)
                return;
            if (Turrets.Count == 0 && PendingVolleys.Count == 0 && PendingMissiles.Count == 0
                && Bullets.Count == 0 && Missiles.Count == 0)
                return;

            float now = Time.unscaledTime;
            for (int i = PendingVolleys.Count - 1; i >= 0; i--)
            {
                PendingVolley volley = PendingVolleys[i];
                if (volley.Owner == null || !Turrets.Contains(volley.Owner))
                {
                    PendingVolleys.RemoveAt(i);
                    continue;
                }
                while (volley.ShotIndex < BulletPerAp
                    && now >= volley.StartAt + volley.ShotIndex * BulletInterval)
                {
                    SpawnBullet(volley);
                    volley.ShotIndex++;
                }
                if (volley.ShotIndex >= BulletPerAp)
                    PendingVolleys.RemoveAt(i);
            }

            for (int i = PendingMissiles.Count - 1; i >= 0; i--)
            {
                PendingMissile pending = PendingMissiles[i];
                if (pending.Owner == null || !Turrets.Contains(pending.Owner))
                {
                    PendingMissiles.RemoveAt(i);
                    continue;
                }
                if (now < pending.FireAt)
                    continue;
                PendingMissiles.RemoveAt(i);
                LaunchMissile(battle, pending.Owner);
            }

            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
            if (dt > 0f)
            {
                UpdateBullets(battle, dt);
                UpdateMissiles(battle, dt);
            }
        }

        private static void SpawnBullet(PendingVolley volley)
        {
            Turret owner = volley.Owner;
            Bullets.Add(new Bullet
            {
                X = owner.Pos.X + 0.5f + volley.Dx * 0.25f,
                Y = owner.Pos.Y + 0.5f + volley.Dy * 0.25f,
                Dx = volley.Dx,
                Dy = volley.Dy
            });
        }

        private static void LaunchMissile(Battle battle, Turret owner)
        {
            Unit target = FindTarget(battle, owner.Pos);
            if (target == null)
                return;

            float dx = target.Pos.X + 0.5f - (owner.Pos.X + 0.5f);
            float dy = target.Pos.Y + 0.5f - (owner.Pos.Y + 0.5f);
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.001f)
            {
                dx = 1f;
                dy = 0f;
                len = 1f;
            }
            dx /= len;
            dy /= len;
            Missiles.Add(new Missile
            {
                X = owner.Pos.X + 0.5f + dx * 0.3f,
                Y = owner.Pos.Y + 0.5f + dy * 0.3f,
                Dx = dx,
                Dy = dy,
                TrackLeft = MissileTrackSeconds,
                Life = 0f,
                TargetId = target.Id,
                Home = owner.Pos
            });
            ModEntry.Log("工程炮台：导弹发射，锁定单位 " + target.Id + "。");
        }

        private static void UpdateBullets(Battle battle, float dt)
        {
            for (int i = Bullets.Count - 1; i >= 0; i--)
            {
                Bullet bullet = Bullets[i];
                float distance = BulletSpeed * dt;
                int steps = Mathf.Max(1, Mathf.CeilToInt(distance / BulletSubstep));
                float step = distance / steps;
                bool removed = false;
                for (int s = 0; s < steps; s++)
                {
                    bullet.X += bullet.Dx * step;
                    bullet.Y += bullet.Dy * step;
                    Pos cell = new Pos(Mathf.FloorToInt(bullet.X), Mathf.FloorToInt(bullet.Y));
                    if (!battle.Grid.InBounds(cell))
                    {
                        removed = true;
                        break;
                    }
                    if (!battle.Grid.Walkable(cell) || ClosedDoorAt(battle, cell))
                    {
                        removed = true;
                        break;
                    }
                    Unit hit = battle.UnitAt(cell);
                    if (hit != null && !hit.IsAlly && !BurnEffects.Incapacitated(hit))
                    {
                        RogueSkills.DirectHit(battle, hit, BulletDamage);
                        PlayBulletHitSound();
                        RogueSkills.RequestPlaybackFlush();
                        removed = true;
                        break;
                    }
                }
                if (removed)
                    Bullets.RemoveAt(i);
            }
        }

        private static void UpdateMissiles(Battle battle, float dt)
        {
            for (int i = Missiles.Count - 1; i >= 0; i--)
            {
                Missile missile = Missiles[i];
                missile.Life += dt;
                if (missile.Life > MissileMaxLife)
                {
                    Missiles.RemoveAt(i);
                    continue;
                }

                if (missile.TrackLeft > 0f)
                {
                    missile.TrackLeft -= dt;
                    Unit target = missile.TargetId > 0 ? battle.Find(missile.TargetId) : null;
                    if (!IsValidTarget(battle, missile.Home, target))
                    {
                        target = FindTarget(battle, missile.Home);
                        missile.TargetId = target != null ? target.Id : 0;
                    }
                    if (target != null && missile.TrackLeft > 0f)
                    {
                        float wantX = target.Pos.X + 0.5f - missile.X;
                        float wantY = target.Pos.Y + 0.5f - missile.Y;
                        float wantAngle = Mathf.Atan2(wantY, wantX) * Mathf.Rad2Deg;
                        float curAngle = Mathf.Atan2(missile.Dy, missile.Dx) * Mathf.Rad2Deg;
                        float delta = Mathf.DeltaAngle(curAngle, wantAngle);
                        float maxTurn = MissileTurnRate * dt;
                        curAngle += Mathf.Clamp(delta, -maxTurn, maxTurn);
                        float rad = curAngle * Mathf.Deg2Rad;
                        missile.Dx = Mathf.Cos(rad);
                        missile.Dy = Mathf.Sin(rad);
                    }
                }

                float distance = MissileSpeed * dt;
                int steps = Mathf.Max(1, Mathf.CeilToInt(distance / BulletSubstep));
                float step = distance / steps;
                bool removed = false;
                for (int s = 0; s < steps; s++)
                {
                    missile.X += missile.Dx * step;
                    missile.Y += missile.Dy * step;
                    Pos cell = new Pos(Mathf.FloorToInt(missile.X), Mathf.FloorToInt(missile.Y));
                    if (!battle.Grid.InBounds(cell))
                    {
                        removed = true;
                        break;
                    }
                    bool obstacle = !battle.Grid.Walkable(cell) || ClosedDoorAt(battle, cell);
                    Unit hit = battle.UnitAt(cell);
                    if (hit != null && !hit.IsAlly && !BurnEffects.Incapacitated(hit))
                    {
                        ExplodeMissile(battle, cell);
                        removed = true;
                        break;
                    }
                    if (obstacle)
                    {
                        ExplodeMissile(battle, cell);
                        removed = true;
                        break;
                    }
                }
                if (removed)
                    Missiles.RemoveAt(i);
            }
        }

        private static void ExplodeMissile(Battle battle, Pos center)
        {
            BurnEffects.SpawnExplosion(center, 1.6f);
            PlayMissileExplosionSound();
            bool hitAny = false;
            List<Unit> snapshot = new List<Unit>(battle.Units);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Unit unit = snapshot[i];
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (Math.Abs(unit.Pos.X - center.X) > 1 || Math.Abs(unit.Pos.Y - center.Y) > 1)
                    continue;

                bool burn = UnityEngine.Random.value < MissileBurnChance;
                int dmg = MissileDamage + (burn ? 3 : 0);
                RogueSkills.DirectHit(battle, unit, dmg);
                if (burn)
                    BurnEffects.ApplyBurn(unit, null);
                hitAny = true;
            }
            if (hitAny)
                RogueSkills.RequestPlaybackFlush();
            ModEntry.Log("工程炮台：导弹在 " + center + " 爆炸（3×3）。");
        }

        // ---------- 索敌与视线 ----------

        private static Unit FindTarget(Battle battle, Pos origin)
        {
            if (battle == null)
                return null;
            Unit best = null;
            int bestDist = int.MaxValue;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                int dx = unit.Pos.X - origin.X;
                int dy = unit.Pos.Y - origin.Y;
                if (Math.Abs(dx) > RangeCells || Math.Abs(dy) > RangeCells)
                    continue;
                if (!battle.Grid.LineOfSight(origin, unit.Pos, cell => ClosedDoorAt(battle, cell)))
                    continue;
                int dist = dx * dx + dy * dy;
                if (dist < bestDist || (dist == bestDist && best != null && unit.Id < best.Id))
                {
                    bestDist = dist;
                    best = unit;
                }
            }
            return best;
        }

        private static bool IsValidTarget(Battle battle, Pos origin, Unit unit)
        {
            if (battle == null || unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                return false;
            int dx = unit.Pos.X - origin.X;
            int dy = unit.Pos.Y - origin.Y;
            if (Math.Abs(dx) > RangeCells || Math.Abs(dy) > RangeCells)
                return false;
            return battle.Grid.LineOfSight(origin, unit.Pos, cell => ClosedDoorAt(battle, cell));
        }

        private static bool ClosedDoorAt(Battle battle, Pos cell)
        {
            if (battle == null || battle.Doors == null)
                return false;
            for (int i = 0; i < battle.Doors.Count; i++)
            {
                Door door = battle.Doors[i];
                if (door != null && !door.Open && door.Pos == cell)
                    return true;
            }
            return false;
        }

        // ---------- 半掩体：拦截子弹 / 近战贴身波及 ----------

        private static Turret TurretAt(Pos pos)
        {
            for (int i = 0; i < Turrets.Count; i++)
            {
                if (Turrets[i].Pos == pos)
                    return Turrets[i];
            }
            return null;
        }

        private static Turret FindInterceptTurret(Battle battle, Pos from, Pos to)
        {
            int x0 = from.X;
            int y0 = from.Y;
            int x1 = to.X;
            int y1 = to.Y;
            int dx = Math.Abs(x1 - x0);
            int dy = -Math.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                Turret turret = TurretAt(new Pos(x0, y0));
                if (turret != null)
                    return turret;
                if (x0 == x1 && y0 == y1)
                    break;
                int e2 = 2 * err;
                if (e2 >= dy)
                {
                    err += dy;
                    x0 += sx;
                }
                if (e2 <= dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
            return null;
        }

        internal static bool TryInterceptRanged(Battle battle, Unit from, Unit target, int damage)
        {
            if (battle == null || from == null || target == null || target != battle.Player || from.IsAlly)
                return false;
            Turret turret = FindInterceptTurret(battle, from.Pos, target.Pos);
            if (turret == null)
                return false;
            DamageTurret(turret, damage, "半掩体拦截远程攻击");
            return true;
        }

        internal static void EnterMelee(Unit attacker)
        {
            if (attacker != null && !attacker.IsAlly)
                _meleeDepth++;
        }

        internal static void ExitMelee(Unit attacker)
        {
            if (attacker != null && !attacker.IsAlly && _meleeDepth > 0)
                _meleeDepth--;
        }

        internal static void TryMeleeSplash(Battle battle, Unit target, int damage)
        {
            if (battle == null || target == null || target != battle.Player || damage <= 0 || _meleeDepth <= 0)
                return;
            Turret turret = TurretAt(target.Pos);
            if (turret == null)
                return;
            int splash = Math.Max(1, (damage + 1) / 2);
            DamageTurret(turret, splash, "近战贴身波及 50%");
        }

        private static void DamageTurret(Turret turret, int damage, string reason)
        {
            if (turret == null || damage <= 0)
                return;
            turret.Hp -= damage;
            ModEntry.Log("工程炮台：位于 " + turret.Pos + " 的炮台承受 " + damage
                + " 点伤害（" + reason + "），剩余生命 " + Math.Max(0, turret.Hp) + "。");
            if (turret.Hp <= 0)
                RemoveTurret(turret, "生命归零");
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;
            try
            {
                DrawTurrets(layer, originX, originY, cell);
                DrawBullets(layer, originX, originY, cell);
                DrawMissiles(layer, originX, originY, cell);
            }
            catch (Exception ex)
            {
                ModEntry.Log("工程师炮台绘制失败：" + ex.Message);
            }
        }

        private static void DrawTurrets(RectTransform layer, float originX, float originY, float cell)
        {
            if (Turrets.Count == 0)
                return;
            Sprite sprite = RogueSkills.LoadFx("nrcs_eng_turret");
            float size = cell * 0.95f;
            for (int i = 0; i < Turrets.Count; i++)
            {
                Turret turret = Turrets[i];
                float cx = originX + (turret.Pos.X + 0.5f) * cell;
                float cy = originY + (turret.Pos.Y + 0.5f) * cell;
                Image image = CharacterUi.Box(layer, cx - size / 2f, cy - size / 2f, size, size, Color.white);
                if (sprite != null)
                {
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                else
                {
                    image.color = new Color(0.95f, 0.72f, 0.3f, 0.95f);
                }
                image.gameObject.name = "nrcs_eng_turret";
                image.raycastTarget = false;

                float bw = cell * 0.8f;
                float bh = 3f;
                float bx = cx - bw / 2f;
                float by = originY + (turret.Pos.Y + 1f) * cell - 5f;
                Image bg = CharacterUi.Box(layer, bx, by, bw, bh, new Color(0.12f, 0.04f, 0.04f, 0.85f));
                bg.gameObject.name = "nrcs_eng_turret_hp_bg";
                bg.raycastTarget = false;
                float ratio = Mathf.Clamp01((float)turret.Hp / TurretMaxHp);
                Image fill = CharacterUi.Box(layer, bx, by, bw * ratio, bh, new Color(0.35f, 1f, 0.45f, 0.95f));
                fill.gameObject.name = "nrcs_eng_turret_hp";
                fill.raycastTarget = false;
            }
        }

        private static void DrawBullets(RectTransform layer, float originX, float originY, float cell)
        {
            if (Bullets.Count == 0)
                return;
            Sprite sprite = RogueSkills.LoadFx("nrcs_eng_bullet");
            float w = cell * 0.7f;
            float h = cell * 0.3f;
            for (int i = 0; i < Bullets.Count; i++)
            {
                Bullet bullet = Bullets[i];
                float cx = originX + bullet.X * cell;
                float cy = originY + bullet.Y * cell;
                Image image = CharacterUi.Box(layer, cx - w / 2f, cy - h / 2f, w, h, Color.white);
                if (sprite != null)
                {
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                else
                {
                    image.color = new Color(1f, 0.9f, 0.35f, 1f);
                }
                image.gameObject.name = "nrcs_eng_bullet";
                image.raycastTarget = false;
                RectTransform rt = image.rectTransform;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(cx, -cy);
                rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(-bullet.Dy, bullet.Dx) * Mathf.Rad2Deg);
            }
        }

        private static void DrawMissiles(RectTransform layer, float originX, float originY, float cell)
        {
            if (Missiles.Count == 0)
                return;
            Sprite sprite = RogueSkills.LoadFx("nrcs_eng_missile");
            float w = cell * 0.75f;
            float h = cell * 0.55f;
            for (int i = 0; i < Missiles.Count; i++)
            {
                Missile missile = Missiles[i];
                float cx = originX + missile.X * cell;
                float cy = originY + missile.Y * cell;
                Image image = CharacterUi.Box(layer, cx - w / 2f, cy - h / 2f, w, h, Color.white);
                if (sprite != null)
                {
                    image.sprite = sprite;
                    image.preserveAspect = true;
                }
                else
                {
                    image.color = new Color(1f, 0.55f, 0.25f, 1f);
                }
                image.gameObject.name = "nrcs_eng_missile";
                image.raycastTarget = false;
                RectTransform rt = image.rectTransform;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(cx, -cy);
                rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(-missile.Dy, missile.Dx) * Mathf.Rad2Deg);
            }
        }
    }

    // 工程炮台放置：由 RogueSkills.TryActivate 转发到 EngineerSkills.TryActivate。

    // 敌方远程子弹命中玩家时，弹道上的第一座炮台完全代替玩家承受伤害。
    [HarmonyPatch("NightRun.Rules.Battle", "HurtBy")]
    internal static class EngineerRangedCoverPatch
    {
        private static bool Prefix(Battle __instance, Unit t, DamageCalc raw, WeaponClass cls, ArmorStrike s, Unit from, ref bool __result)
        {
            if (cls != WeaponClass.Gun || from == null || from.IsAlly || t == null || t != __instance.Player)
                return true;
            int dmg = EngineerSkills.CalcIncomingDamage(__instance, t, raw, s, from);
            if (!EngineerSkills.TryInterceptRanged(__instance, from, t, dmg))
                return true;
            __result = true;
            return false;
        }
    }

    // 敌方霰弹弹丸：每颗命中玩家的弹丸同样由弹道上的第一座炮台承受。
    [HarmonyPatch("NightRun.Rules.Battle", "EnemyPelletsHurt")]
    internal static class EngineerPelletCoverPatch
    {
        private static bool Prefix(Battle __instance, Unit t, DamageCalc raw, int k, ArmorStrike s, Unit from)
        {
            if (from == null || from.IsAlly || t == null || t != __instance.Player)
                return true;
            int dmg = EngineerSkills.CalcPelletDamage(__instance, t, raw, k, s, from);
            return !EngineerSkills.TryInterceptRanged(__instance, from, t, dmg);
        }
    }

    // 近战攻击上下文：贴身命中玩家时，玩家仍受全额伤害，玩家格上的炮台额外承受 50%。
    [HarmonyPatch("NightRun.Rules.Battle", "EnemyAttack")]
    internal static class EngineerMeleeAttackPatch
    {
        private static void Prefix(Unit u)
        {
            EngineerSkills.EnterMelee(u);
        }

        private static void Postfix(Unit u)
        {
            EngineerSkills.ExitMelee(u);
        }
    }

    [HarmonyPatch("NightRun.Rules.Battle", "WaylaySwing")]
    internal static class EngineerWaylayMeleePatch
    {
        private static void Prefix(Unit u)
        {
            EngineerSkills.EnterMelee(u);
        }

        private static void Postfix(Unit u)
        {
            EngineerSkills.ExitMelee(u);
        }
    }

    [HarmonyPatch("NightRun.Rules.Battle", "CaptainButt")]
    internal static class EngineerCaptainMeleePatch
    {
        private static void Prefix(Unit u)
        {
            EngineerSkills.EnterMelee(u);
        }

        private static void Postfix(Unit u)
        {
            EngineerSkills.ExitMelee(u);
        }
    }

    [HarmonyPatch("NightRun.Rules.Battle", "HurtCore")]
    internal static class EngineerMeleeSplashPatch
    {
        private static void Prefix(Battle __instance, Unit t, int dmg)
        {
            EngineerSkills.TryMeleeSplash(__instance, t, dmg);
        }
    }
}
