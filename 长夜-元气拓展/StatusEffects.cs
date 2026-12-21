using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NightRun;
using NightRun.Rules;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 混沌打击的圈与状态扩展。时间单位：玩家每消耗 1 点行动点 = 1 秒，一整回合 = 3 秒 / 3 AP。
    /// 持续伤害在 AP 时钟上累计，统一在回合末的 Settle 通过原生流血通道结算，
    /// 这样死亡、清场、播报都走原生逻辑；眩晕直接复用 Unit.StunTurns，减速拦 SuppressedCells。
    /// </summary>
    internal static class StatusEffects
    {
        private enum EffectKind
        {
            ExplosionGroup,
            PoisonGroup,
            IceGroup,
            Stun,
            Shock,
            BlueWave,
            GreenWave,
            TractionWave
        }

        // 合并后的 8 类，权重仍按 Wiki 份数累加，分母 111。
        private static readonly int[] Weights = { 37, 17, 10, 10, 7, 10, 10, 10 };

        // 时长全部按秒（= AP）计。
        private const float FireZoneSeconds = 5f;
        private const float FireZoneTickSeconds = 0.5f;
        private const float PoisonZoneSeconds = 3f;
        private const float PoisonZoneTickSeconds = 1f;
        private const float IceZoneSeconds = 5f;
        private const float PoisonSeconds = 3f;
        private const int ShockAp = 6; // 2 回合 = 6 秒 = 6 AP
        private const int SlowAp = 3;  // 3 秒
        private const int FreezeImmuneRounds = 1;

        private const int MaxChainsPerRound = 4;
        private const int ChainDamage = 2;
        private const int ChainRadius = 3;
        private const int MaxZones = 6;

        private const float IconSize = 18f;
        private const float IconGap = 2f;
        private const float ArcThickness = 3f;
        private const float ArcLife = 0.18f;
        private const float BoltLife = 0.32f;

        private enum ZoneKind
        {
            Fire,
            Poison,
            Ice
        }

        private sealed class Zone
        {
            public ZoneKind Kind;
            public Pos Center;
            public float SecondsLeft;
            public float TickAccum;
            public int Damage;
            public bool Immediate; // 元素药剂生成的圈：伤害即时结算，不走回合末通道
        }

        private sealed class UnitStatus
        {
            public float PoisonSecondsLeft;
            public float PoisonAccum;
            public int PoisonDamage;
            public bool PoisonImmediate;
            public int ShockApLeft;
            public int ShockStacks;
            public int ShockChainsThisRound;
            public int FreezeRoundsLeft;
            public int FreezeImmuneRound;
            public int StunRoundsLeft;
            public int SlowApLeft;

            public bool Any =>
                PoisonSecondsLeft > 0f
                || ShockApLeft > 0
                || FreezeRoundsLeft > 0
                || StunRoundsLeft > 0
                || SlowApLeft > 0;
        }

        private sealed class ArcFx
        {
            public Pos From;
            public Pos To;
            public float Start;
            public bool Thunder;
        }

        // 落雷的闪电柱：单帧贴图，短暂停留后淡出。
        private sealed class BoltFx
        {
            public Pos Cell;
            public float Start;
        }

        private sealed class IconSpec
        {
            public string Key;
            public Color Color;
            public string Glyph;
        }

        private static readonly Dictionary<int, UnitStatus> Statuses = new Dictionary<int, UnitStatus>();
        private static readonly List<Zone> Zones = new List<Zone>();
        private static readonly List<ArcFx> Arcs = new List<ArcFx>();
        private static readonly List<BoltFx> Bolts = new List<BoltFx>();
        // 感电连锁期间抑制"受击即连锁"，避免连锁伤害再次触发连锁而递归。
        private static int _chainSuppress;
        private static readonly HashSet<int> Forced = new HashSet<int>();
        private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();
        private static readonly HashSet<string> SpriteTried = new HashSet<string>();

        private static readonly IconSpec IconBurn = new IconSpec { Key = "nrcs_status_burn", Color = new Color(1f, 0.45f, 0.15f), Glyph = "燃" };
        private static readonly IconSpec IconPoison = new IconSpec { Key = "nrcs_status_poison", Color = new Color(0.35f, 0.85f, 0.3f), Glyph = "毒" };
        private static readonly IconSpec IconFreeze = new IconSpec { Key = "nrcs_status_freeze", Color = new Color(0.5f, 0.9f, 1f), Glyph = "冰" };
        private static readonly IconSpec IconStun = new IconSpec { Key = "nrcs_status_stun", Color = new Color(1f, 0.85f, 0.2f), Glyph = "晕" };
        private static readonly IconSpec IconShock = new IconSpec { Key = "nrcs_status_shock", Color = new Color(0.2f, 0.9f, 0.95f), Glyph = "电" };
        // 炼金术士毒气炸弹的绿/蓝/紫毒图标（独立状态，不复用上面的混沌中毒）。
        private static readonly IconSpec IconAlchPoison1 = new IconSpec { Key = "nrcs_alch_poison_1", Color = new Color(0.35f, 0.85f, 0.3f), Glyph = "绿" };
        private static readonly IconSpec IconAlchPoison2 = new IconSpec { Key = "nrcs_alch_poison_2", Color = new Color(0.35f, 0.6f, 0.95f), Glyph = "蓝" };
        private static readonly IconSpec IconAlchPoison3 = new IconSpec { Key = "nrcs_alch_poison_3", Color = new Color(0.7f, 0.35f, 0.9f), Glyph = "紫" };

        private sealed class WaveFx
        {
            public Pos From;
            public float Dx;
            public float Dy;
            public float MaxDistance;
            public float Start;
            public bool Green;
        }

        private const float WaveLife = 0.45f;
        private const int WaveRings = 4;
        private const float TractionLife = 0.4f;

        private static readonly List<WaveFx> Waves = new List<WaveFx>();

        private sealed class TractionFx
        {
            public Pos Center;
            public float Start;
        }

        private static readonly List<TractionFx> Tractions = new List<TractionFx>();

        private sealed class TrailFx
        {
            public List<Pos> Cells;
            public Pos Landing;
            public float Start;
            public bool Slash;
        }

        private static readonly List<TrailFx> Trails = new List<TrailFx>();
        private const float TrailLife = 0.35f;

        internal static void Reset()
        {
            Statuses.Clear();
            Zones.Clear();
            Arcs.Clear();
            Bolts.Clear();
            Waves.Clear();
            Tractions.Clear();
            Trails.Clear();
            Forced.Clear();
            _chainSuppress = 0;
        }

        // ---------- 施加 ----------

        internal static int ApplyOnHit(Battle battle, Unit target, int baseDmg)
        {
            if (battle == null || target == null || target.IsAlly)
                return 0;

            EffectKind kind = RollEffect();
            ModEntry.Log("随机效果：" + EffectName(kind));

            switch (kind)
            {
                case EffectKind.ExplosionGroup:
                    Explode(battle, target.Pos, baseDmg, 3.5f, 50);
                    Explode(battle, target.Pos, baseDmg, 1.4f, 15);
                    SpawnZone(battle, ZoneKind.Fire, target.Pos, baseDmg);
                    BurnEffects.ApplyBurn(target, SkillExtraAttackPatch.CurrentWeapon);
                    return 3;
                case EffectKind.PoisonGroup:
                    SpawnZone(battle, ZoneKind.Poison, target.Pos, baseDmg);
                    ApplyPoison(target, baseDmg);
                    break;
                case EffectKind.IceGroup:
                    SpawnZone(battle, ZoneKind.Ice, target.Pos, baseDmg);
                    ApplyFreeze(battle, target);
                    break;
                case EffectKind.Stun:
                    ApplyStun(target);
                    break;
                case EffectKind.Shock:
                    ApplyShock(target);
                    break;
                case EffectKind.BlueWave:
                    EnergyWave(battle, target, baseDmg, false);
                    break;
                case EffectKind.GreenWave:
                    EnergyWave(battle, target, baseDmg, true);
                    break;
                case EffectKind.TractionWave:
                    TractionWave(battle, target, baseDmg);
                    break;
            }
            return 0;
        }

        // 炼金术士「元素药剂」：命中后爆炸并生成对应元素圈，异常状态与混沌打击同款。
        // kind：0 毒、1 火、2 冰；baseDmg 为落地基础攻击力，命中伤害与圈伤害都即时结算。
        internal static void ApplyElementElixir(Battle battle, Unit target, int kind, int baseDmg)
        {
            if (battle == null || target == null || target.IsAlly)
                return;

            // 落地爆炸的基础伤害：三种元素瓶都立即对命中目标结算。
            RogueSkills.DirectHit(battle, target, baseDmg);
            RogueSkills.RequestPlaybackFlush();

            switch (kind)
            {
                case 0:
                    BurnEffects.SpawnExplosion(target.Pos, 1.4f);
                    SpawnZone(battle, ZoneKind.Poison, target.Pos, baseDmg, true);
                    ApplyPoison(target, baseDmg, true);
                    break;
                case 1:
                    BurnEffects.SpawnExplosion(target.Pos, 2.4f);
                    SpawnZone(battle, ZoneKind.Fire, target.Pos, baseDmg, true);
                    BurnEffects.ApplyBurn(target, SkillExtraAttackPatch.CurrentWeapon);
                    break;
                case 2:
                    BurnEffects.SpawnExplosion(target.Pos, 1.4f);
                    SpawnZone(battle, ZoneKind.Ice, target.Pos, baseDmg, true);
                    ApplyFreeze(battle, target);
                    break;
            }
            ModEntry.Log("元素药剂命中：单位 " + target.Id + "，元素 " + kind + "，基础伤害 " + baseDmg + "。");
        }

        // 是否已处于异常状态：混沌打击的灼烧/中毒/冰冻/眩晕/感电/减速，以及炼金术士一技能的毒与减速。
        internal static bool IsAbnormal(Unit unit)
        {
            if (unit == null)
                return false;
            if (BurnEffects.IsBurning(unit.Id))
                return true;
            if (unit.StunTurns > 0)
                return true;
            UnitStatus status;
            if (Statuses.TryGetValue(unit.Id, out status) && status.Any)
                return true;
            if (AlchemistSkills.PoisonTierOf(unit.Id) > 0 || AlchemistSkills.IsSlowed(unit.Id))
                return true;
            return false;
        }

        private static EffectKind RollEffect()
        {
            int total = 0;
            for (int i = 0; i < Weights.Length; i++)
                total += Weights[i];

            int roll = UnityEngine.Random.Range(0, total);
            for (int i = 0; i < Weights.Length; i++)
            {
                if (roll < Weights[i])
                    return (EffectKind)i;
                roll -= Weights[i];
            }
            return EffectKind.ExplosionGroup;
        }

        private static string EffectName(EffectKind kind)
        {
            switch (kind)
            {
                case EffectKind.ExplosionGroup: return "爆炸+火圈+灼烧";
                case EffectKind.PoisonGroup: return "毒圈+中毒";
                case EffectKind.IceGroup: return "冰圈+冰冻";
                case EffectKind.Stun: return "眩晕";
                case EffectKind.Shock: return "感电";
                case EffectKind.BlueWave: return "蓝色能量波";
                case EffectKind.GreenWave: return "绿色能量波";
                default: return "牵引波";
            }
        }

        private static void Explode(Battle battle, Pos center, int baseDmg, float radius, int burnChance)
        {
            int dmg = Math.Max(1, baseDmg * 50 / 100);
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (Distance(center, unit.Pos) > radius)
                    continue;
                BurnEffects.AddPending(unit.Id, dmg);
                if (UnityEngine.Random.Range(0, 100) < burnChance)
                    BurnEffects.ApplyBurn(unit, SkillExtraAttackPatch.CurrentWeapon);
            }
            BurnEffects.SpawnExplosion(center, radius);
        }

        private static void EnergyWave(Battle battle, Unit target, int baseDmg, bool green)
        {
            Unit player = battle.Player;
            if (player == null)
                return;

            float dx = target.Pos.X - player.Pos.X;
            float dy = target.Pos.Y - player.Pos.Y;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            if (length < 0.01f)
            {
                dx = 1f;
                dy = 0f;
                length = 1f;
            }
            dx /= length;
            dy /= length;

            const float halfWidth = 2.4f;
            const float maxRange = 9f;
            int dmg = Math.Max(1, baseDmg * 50 / 100);

            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;

                float ux = unit.Pos.X - player.Pos.X;
                float uy = unit.Pos.Y - player.Pos.Y;
                float along = ux * dx + uy * dy;
                if (along <= 0f || along > maxRange)
                    continue;
                float offset = Mathf.Abs(ux * dy - uy * dx);
                if (offset > halfWidth)
                    continue;

                BurnEffects.AddPending(unit.Id, dmg);
            }

            Waves.Add(new WaveFx
            {
                From = player.Pos,
                Dx = dx,
                Dy = dy,
                MaxDistance = Mathf.Min(maxRange, length + 4f),
                Start = Time.unscaledTime,
                Green = green
            });
            if (Waves.Count > 8)
                Waves.RemoveAt(0);
        }

        private static void TractionWave(Battle battle, Unit target, int baseDmg)
        {
            Pos center = target.Pos;
            int dmg = Math.Max(1, baseDmg * 50 / 100);

            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (Math.Max(Math.Abs(unit.Pos.X - center.X), Math.Abs(unit.Pos.Y - center.Y)) > 12)
                    continue;

                Pos from = unit.Pos;
                Pos cur = from;
                for (int step = 0; step < 3; step++)
                {
                    int nx = cur.X + Math.Sign(center.X - cur.X);
                    int ny = cur.Y + Math.Sign(center.Y - cur.Y);
                    if (nx == cur.X && ny == cur.Y)
                        break;
                    Pos next = new Pos(nx, ny);
                    if (next == center)
                        break;
                    if (!battle.Grid.Walkable(next))
                        break;
                    Unit occupant = battle.UnitAt(next);
                    if (occupant != null && occupant != unit)
                        break;
                    cur = next;
                }

                if (cur != from)
                    unit.Pos = cur;
                BurnEffects.AddPending(unit.Id, dmg);
            }

            Tractions.Add(new TractionFx { Center = center, Start = Time.unscaledTime });
            if (Tractions.Count > 6)
                Tractions.RemoveAt(0);
        }

        private static float Distance(Pos a, Pos b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static void SpawnZone(Battle battle, ZoneKind kind, Pos center, int baseDmg, bool immediate = false)
        {
            if (Zones.Count >= MaxZones)
                Zones.RemoveAt(0);

            int pct = kind == ZoneKind.Fire ? 50 : 20;
            int dmg = Math.Max(1, baseDmg * pct / 100);
            Zone zone = new Zone
            {
                Kind = kind,
                Center = center,
                Damage = dmg,
                Immediate = immediate,
                TickAccum = 0f,
                SecondsLeft = kind == ZoneKind.Fire ? FireZoneSeconds : kind == ZoneKind.Poison ? PoisonZoneSeconds : IceZoneSeconds
            };
            Zones.Add(zone);

            if (kind == ZoneKind.Ice)
            {
                if (immediate)
                    DamageAreaImmediate(battle, center, dmg);
                else
                    DamageArea(battle, center, dmg);
                FreezeArea(battle, center);
            }
            else if (kind == ZoneKind.Poison)
            {
                SlowArea(battle, center);
            }

            ModEntry.Log("生成" + ZoneName(kind) + "：中心 " + center + "，每跳 " + dmg + "，持续 " + zone.SecondsLeft + " 秒。");
        }

        private static string ZoneName(ZoneKind kind)
        {
            return kind == ZoneKind.Fire ? "火圈" : kind == ZoneKind.Poison ? "毒圈" : "冰圈";
        }

        private static void ApplyPoison(Unit target, int baseDmg, bool immediate = false)
        {
            ApplyPoisonDamage(target, Math.Max(1, baseDmg * 20 / 100), immediate);
        }

        private static void ApplyPoisonDamage(Unit target, int damage, bool immediate = false)
        {
            UnitStatus status = Get(target.Id);
            status.PoisonSecondsLeft = PoisonSeconds;
            status.PoisonAccum = 0f;
            status.PoisonDamage = Math.Max(1, damage);
            status.PoisonImmediate = immediate;
            ModEntry.Log("中毒附着：单位 " + target.Id + "，持续 " + PoisonSeconds + " 秒，每跳 " + status.PoisonDamage + "。");
        }

        private static void ApplyFreeze(Battle battle, Unit target)
        {
            UnitStatus status = Get(target.Id);
            if (battle != null && battle.Round <= status.FreezeImmuneRound)
            {
                ModEntry.Log("冰冻免疫：单位 " + target.Id + "。");
                return;
            }

            target.StunTurns = Math.Max(target.StunTurns, 1);
            status.FreezeRoundsLeft = 1;
            ModEntry.Log("冰冻附着：单位 " + target.Id + "，1 秒。");
        }

        internal static void Freeze(Battle battle, Unit target)
        {
            if (target == null || target.IsAlly)
                return;
            ApplyFreeze(battle, target);
        }

        internal static void SpawnTrail(List<Pos> cells, Pos landing, bool slash)
        {
            Trails.Add(new TrailFx
            {
                Cells = cells,
                Landing = landing,
                Start = Time.unscaledTime,
                Slash = slash
            });
            if (Trails.Count > 8)
                Trails.RemoveAt(0);
        }

        private static void ApplyStun(Unit target)
        {
            target.StunTurns = Math.Max(target.StunTurns, 1);
            Get(target.Id).StunRoundsLeft = 1;
            ModEntry.Log("眩晕附着：单位 " + target.Id + "，跳过 1 个敌人行动回合。");
        }

        // 按概率附加眩晕：眩晕不叠加，最多让敌人跳过 1 个行动回合。
        internal static bool TryStun(Unit target, int percent)
        {
            if (target == null || target.IsAlly)
                return false;
            if (UnityEngine.Random.Range(0, 100) >= percent)
                return false;
            ApplyStun(target);
            return true;
        }

        private static void ApplyShock(Unit target)
        {
            // 只刷新持续时间，层数保留（层数在感电到期时统一清空）。
            Get(target.Id).ShockApLeft = ShockAp;
            ModEntry.Log("感电附着：单位 " + target.Id + "，2 回合 / " + ShockAp + " AP。");
        }

        // 落雷 / 闪电链命中：叠一层感电，并立即结算该层的 2 点感电伤害（即时扣血，不走回合末）。
        internal static void ApplyShockLayer(Battle battle, Unit target)
        {
            if (battle == null || target == null || target.IsAlly)
                return;

            UnitStatus status = Get(target.Id);
            status.ShockStacks++;
            status.ShockApLeft = ShockAp;

            _chainSuppress++;
            try
            {
                RogueSkills.DirectHit(battle, target, ChainDamage);
            }
            finally
            {
                _chainSuppress--;
            }
            ModEntry.Log("感电叠层：单位 " + target.Id + "，共 " + status.ShockStacks + " 层，立即 " + ChainDamage + " 点。");
            PlayShockSound();
        }

        private static float _lastShockSoundAt = -10f;

        // 感电触发音：法师落雷叠层与骑士混沌打击的感电连锁共用。
        // 0.08 秒内的连续触发只播一次，避免一次落雷连锁 5 个目标时叠音。
        internal static void PlayShockSound()
        {
            try
            {
                if (Time.unscaledTime - _lastShockSoundAt < 0.08f)
                    return;
                _lastShockSoundAt = Time.unscaledTime;
                ModHelper.PlaySound(ModEntry.ModId, "fx_shock");
            }
            catch (Exception ex)
            {
                ModEntry.Log("播放感电音效失败：" + ex.Message);
            }
        }

        // 闪电链 / 落雷共用的电弧特效。
        internal static void AddArc(Pos from, Pos to)
        {
            Arcs.Add(new ArcFx { From = from, To = to, Start = Time.unscaledTime });
            if (Arcs.Count > 16)
                Arcs.RemoveAt(0);
        }

        // 落雷闪电链专用电弧：独立贴图，不影响混沌打击感电用的 nrcs_fx_arc。
        internal static void AddThunderArc(Pos from, Pos to)
        {
            Arcs.Add(new ArcFx { From = from, To = to, Start = Time.unscaledTime, Thunder = true });
            if (Arcs.Count > 16)
                Arcs.RemoveAt(0);
        }

        // 落雷闪电柱：在目标格短暂停留后淡出。
        internal static void SpawnBolt(Pos cell)
        {
            Bolts.Add(new BoltFx { Cell = cell, Start = Time.unscaledTime });
            if (Bolts.Count > 8)
                Bolts.RemoveAt(0);
        }

        // 落雷自己的伤害与叠层不再触发"受击即连锁"，连锁由落雷显式逐跳结算。
        internal static void PushChainSuppress()
        {
            _chainSuppress++;
        }

        internal static void PopChainSuppress()
        {
            if (_chainSuppress > 0)
                _chainSuppress--;
        }

        private static void ApplySlow(Unit target)
        {
            UnitStatus status = Get(target.Id);
            status.SlowApLeft = Math.Max(status.SlowApLeft, SlowAp);
        }

        private static UnitStatus Get(int id)
        {
            UnitStatus status;
            if (!Statuses.TryGetValue(id, out status))
            {
                status = new UnitStatus();
                Statuses[id] = status;
            }
            return status;
        }

        internal static bool IsSlowed(int id)
        {
            UnitStatus status;
            return Statuses.TryGetValue(id, out status) && status.SlowApLeft > 0;
        }

        // ---------- AP 时钟（1 点玩家行动点 = 1 秒） ----------

        internal static void OnPlayerApSpent(Battle battle, int ap)
        {
            if (ap <= 0)
                return;

            for (int i = Zones.Count - 1; i >= 0; i--)
            {
                Zone zone = Zones[i];
                zone.SecondsLeft -= ap;

                switch (zone.Kind)
                {
                    case ZoneKind.Fire:
                        zone.TickAccum += ap;
                        while (zone.TickAccum >= FireZoneTickSeconds)
                        {
                            zone.TickAccum -= FireZoneTickSeconds;
                            if (zone.Immediate)
                                DamageAreaImmediate(battle, zone.Center, zone.Damage);
                            else
                                DamageArea(battle, zone.Center, zone.Damage);
                        }
                        break;
                    case ZoneKind.Poison:
                        zone.TickAccum += ap;
                        while (zone.TickAccum >= PoisonZoneTickSeconds)
                        {
                            zone.TickAccum -= PoisonZoneTickSeconds;
                            if (zone.Immediate)
                            {
                                DamageAreaImmediate(battle, zone.Center, zone.Damage);
                                SlowArea(battle, zone.Center);
                                PoisonArea(battle, zone.Center, zone.Damage, true);
                            }
                            else
                            {
                                DamageArea(battle, zone.Center, zone.Damage);
                                SlowArea(battle, zone.Center);
                                PoisonArea(battle, zone.Center, zone.Damage);
                            }
                        }
                        break;
                    case ZoneKind.Ice:
                        FreezeArea(battle, zone.Center);
                        break;
                }

                if (zone.SecondsLeft <= 0f)
                    Zones.RemoveAt(i);
            }

            foreach (KeyValuePair<int, UnitStatus> pair in Statuses)
            {
                UnitStatus status = pair.Value;

                if (status.PoisonSecondsLeft > 0f)
                {
                    status.PoisonSecondsLeft -= ap;
                    status.PoisonAccum += ap;
                    while (status.PoisonAccum >= 1f)
                    {
                        status.PoisonAccum -= 1f;
                        if (status.PoisonImmediate)
                        {
                            Unit victim = battle != null ? battle.Find(pair.Key) : null;
                            if (victim != null && !BurnEffects.Incapacitated(victim))
                            {
                                RogueSkills.DirectHit(battle, victim, status.PoisonDamage);
                                RogueSkills.RequestPlaybackFlush();
                            }
                        }
                        else
                        {
                            BurnEffects.AddPending(pair.Key, status.PoisonDamage);
                        }
                        ModEntry.Log("中毒跳伤：单位 " + pair.Key + "，" + status.PoisonDamage + " 点，剩余 " + Math.Max(0f, status.PoisonSecondsLeft) + " 秒。");
                    }
                }

                if (status.ShockApLeft > 0)
                {
                    status.ShockApLeft -= ap;
                    if (status.ShockApLeft <= 0)
                        status.ShockStacks = 0;
                }

                if (status.SlowApLeft > 0)
                    status.SlowApLeft -= ap;
            }
        }

        // ---------- 感电连锁 ----------

        internal static void OnAnyHurt(Battle battle, Unit target)
        {
            if (battle == null || target == null || target.IsAlly || _chainSuppress > 0)
                return;

            UnitStatus status;
            if (!Statuses.TryGetValue(target.Id, out status) || status.ShockApLeft <= 0)
                return;

            TriggerChain(battle, target, status);
        }

        private static void TriggerChain(Battle battle, Unit victim, UnitStatus status)
        {
            if (status.ShockChainsThisRound >= MaxChainsPerRound)
                return;

            Unit best = null;
            int bestDistance = int.MaxValue;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || unit.Id == victim.Id)
                    continue;
                if (BurnEffects.Incapacitated(unit))
                    continue;

                int dx = Math.Abs(unit.Pos.X - victim.Pos.X);
                int dy = Math.Abs(unit.Pos.Y - victim.Pos.Y);
                int distance = Math.Max(dx, dy);
                if (distance > ChainRadius || distance >= bestDistance)
                    continue;
                bestDistance = distance;
                best = unit;
            }

            if (best == null)
                return;

            status.ShockChainsThisRound++;
            AddArc(victim.Pos, best.Pos);
            // 感电连锁伤害改为即时结算（原为回合末统一结算），且连锁伤害不再触发新的连锁。
            _chainSuppress++;
            try
            {
                RogueSkills.DirectHit(battle, best, ChainDamage);
            }
            finally
            {
                _chainSuppress--;
            }
            ModEntry.Log("感电连锁：" + victim.Id + " → " + best.Id + "，" + ChainDamage + " 点，本回合第 " + status.ShockChainsThisRound + " 次。");
            PlayShockSound();
        }

        // ---------- 回合末结算 ----------

        internal static void BeforeSettle(Battle battle)
        {
            if (battle == null)
                return;

            foreach (KeyValuePair<int, UnitStatus> pair in Statuses)
            {
                UnitStatus status = pair.Value;

                // 冰冻/眩晕的"消耗"由原版在敌人行动阶段扣 Unit.StunTurns 完成（`StunTurns--` 后跳过该敌人行动）。
                // 这里只做同步：原生已经扣掉（StunTurns 归零或敌人消失）才收尾，否则保持状态，
                // 避免"玩家回合结束就解开、敌人其实还没被跳过"的错位。
                Unit unit = battle.Find(pair.Key);
                bool consumed = unit == null || unit.StunTurns <= 0;

                if (status.FreezeRoundsLeft > 0 && consumed)
                {
                    status.FreezeRoundsLeft = 0;
                    status.FreezeImmuneRound = battle.Round + FreezeImmuneRounds;
                }

                if (status.StunRoundsLeft > 0 && consumed)
                    status.StunRoundsLeft = 0;

                status.ShockChainsThisRound = 0;
            }

            foreach (int id in BurnEffects.PendingIds())
            {
                Unit unit = battle.Find(id);
                if (unit == null || unit.Bleeding)
                    continue;
                unit.Bleeding = true;
                Forced.Add(id);
            }
        }

        internal static void AfterSettle(Battle battle)
        {
            if (battle == null)
                return;

            List<int> empty = null;
            foreach (KeyValuePair<int, UnitStatus> pair in Statuses)
            {
                Unit unit = battle.Find(pair.Key);
                if (unit == null || BurnEffects.Incapacitated(unit) || !pair.Value.Any)
                {
                    if (empty == null)
                        empty = new List<int>();
                    empty.Add(pair.Key);
                }
            }
            if (empty != null)
            {
                foreach (int id in empty)
                    Statuses.Remove(id);
            }

            foreach (int id in Forced)
            {
                Unit unit = battle.Find(id);
                if (unit != null && !BurnEffects.IsBurning(id))
                    unit.Bleeding = false;
            }
            Forced.Clear();
        }

        private static void DamageArea(Battle battle, Pos center, int damage)
        {
            if (battle == null || damage <= 0)
                return;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (!InArea(center, unit.Pos))
                    continue;
                BurnEffects.AddPending(unit.Id, damage);
            }
        }

        // 元素药剂的圈伤害：逐个目标即时结算并请求排空伤害事件，避免拖到回合末。
        private static void DamageAreaImmediate(Battle battle, Pos center, int damage)
        {
            if (battle == null || damage <= 0)
                return;
            bool dealt = false;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (!InArea(center, unit.Pos))
                    continue;
                RogueSkills.DirectHit(battle, unit, damage);
                dealt = true;
            }
            if (dealt)
                RogueSkills.RequestPlaybackFlush();
        }

        private static void FreezeArea(Battle battle, Pos center)
        {
            if (battle == null)
                return;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (!InArea(center, unit.Pos))
                    continue;
                ApplyFreeze(battle, unit);
            }
        }

        private static void SlowArea(Battle battle, Pos center)
        {
            if (battle == null)
                return;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (!InArea(center, unit.Pos))
                    continue;
                ApplySlow(unit);
            }
        }

        private static void PoisonArea(Battle battle, Pos center, int damage, bool immediate = false)
        {
            if (battle == null)
                return;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                if (!InArea(center, unit.Pos))
                    continue;
                ApplyPoisonDamage(unit, damage, immediate);
            }
        }

        private static bool InArea(Pos center, Pos cell)
        {
            return Math.Abs(center.X - cell.X) <= 1 && Math.Abs(center.Y - cell.Y) <= 1;
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f)
                return;

            DrawZones(layer, originX, originY, cell);
            DrawWaves(layer, originX, originY, cell);
            DrawTractions(layer, originX, originY, cell);
            DrawTrails(layer, originX, originY, cell);
            DrawBolts(layer, originX, originY, cell);
            RogueSkills.DrawLanding(layer, battle, originX, originY, cell);
            RogueSkills.DrawDashPreview(layer, battle, originX, originY, cell);
            RogueSkills.DrawThunderPreview(layer, battle, originX, originY, cell);
            RogueSkills.DrawGroundBlade(layer, battle, originX, originY, cell);
            RogueSkills.DrawIaiSlash(layer, battle, originX, originY, cell);
            AssassinSkills.Draw(layer, battle, originX, originY, cell);
            AlchemistSkills.Draw(layer, battle, originX, originY, cell);
            EngineerSkills.Draw(layer, battle, originX, originY, cell);
            if (battle != null)
            {
                DrawStatusIcons(layer, battle, originX, originY, cell);
                HoneyBrew.Draw(layer, battle, originX, originY, cell);
            }
            DrawArcs(layer, originX, originY, cell);
        }

        private static void DrawTrails(RectTransform layer, float originX, float originY, float cell)
        {
            if (Trails.Count == 0)
                return;

            Sprite ring = LoadIcon("nrcs_fx_ring");
            float now = Time.unscaledTime;
            for (int i = Trails.Count - 1; i >= 0; i--)
            {
                TrailFx trail = Trails[i];
                float t = (now - trail.Start) / TrailLife;
                if (t >= 1f)
                {
                    Trails.RemoveAt(i);
                    continue;
                }

                float alpha = (1f - t) * 0.42f;
                if (trail.Cells != null)
                {
                    foreach (Pos p in trail.Cells)
                    {
                        Image cellImage = CharacterUi.Box(
                            layer,
                            originX + p.X * cell + 3f,
                            originY + p.Y * cell + 3f,
                            cell - 6f,
                            cell - 6f,
                            new Color(0.5f, 1f, 0.7f, alpha));
                        cellImage.gameObject.name = "nrcs_fx_dash";
                        cellImage.raycastTarget = false;
                    }
                }

                if (!trail.Slash || ring == null)
                    continue;

                float radius = cell * (0.7f + 1.5f * t);
                float cx = originX + (trail.Landing.X + 0.5f) * cell;
                float cy = originY + (trail.Landing.Y + 0.5f) * cell;
                Image slash = CharacterUi.Box(layer, cx - radius, cy - radius, radius * 2f, radius * 2f,
                    new Color(0.75f, 1f, 0.85f, 1f - t));
                slash.gameObject.name = "nrcs_fx_slash";
                slash.sprite = ring;
                slash.preserveAspect = true;
                slash.raycastTarget = false;
            }
        }

        private static void DrawZones(RectTransform layer, float originX, float originY, float cell)
        {
            if (Zones.Count == 0)
                return;

            float pulse = 0.16f + 0.06f * Mathf.Sin(Time.unscaledTime * 4f);
            for (int i = 0; i < Zones.Count; i++)
            {
                Zone zone = Zones[i];
                Color color = zone.Kind == ZoneKind.Fire
                    ? new Color(1f, 0.4f, 0.1f, pulse)
                    : zone.Kind == ZoneKind.Poison
                        ? new Color(0.3f, 0.85f, 0.25f, pulse)
                        : new Color(0.45f, 0.85f, 1f, pulse);

                float left = originX + (zone.Center.X - 1) * cell;
                float top = originY + (zone.Center.Y - 1) * cell;
                float size = cell * 3f;

                Sprite sprite = LoadIcon("nrcs_zone_" + zone.Kind.ToString().ToLowerInvariant());
                if (sprite != null)
                {
                    float alpha = 0.62f + 0.12f * Mathf.Sin(Time.unscaledTime * 4f);
                    Image zoneImage = CharacterUi.Box(layer, left, top, size, size, new Color(1f, 1f, 1f, alpha));
                    zoneImage.gameObject.name = "nrcs_zone_" + zone.Kind;
                    zoneImage.sprite = sprite;
                    zoneImage.preserveAspect = false;
                    zoneImage.raycastTarget = false;
                    continue;
                }

                Image image = CharacterUi.Box(layer, left, top, size, size, color);
                image.gameObject.name = "nrcs_zone_" + zone.Kind;
                image.raycastTarget = false;

                Color border = new Color(color.r, color.g, color.b, 0.5f);
                CharacterUi.Box(layer, left, top, size, 2f, border).raycastTarget = false;
                CharacterUi.Box(layer, left, top + size - 2f, size, 2f, border).raycastTarget = false;
                CharacterUi.Box(layer, left, top, 2f, size, border).raycastTarget = false;
                CharacterUi.Box(layer, left + size - 2f, top, 2f, size, border).raycastTarget = false;
            }
        }

        private static void DrawWaves(RectTransform layer, float originX, float originY, float cell)
        {
            if (Waves.Count == 0)
                return;

            Sprite ring = LoadIcon("nrcs_fx_ring");
            if (ring == null)
                return;

            float now = Time.unscaledTime;
            for (int i = Waves.Count - 1; i >= 0; i--)
            {
                WaveFx wave = Waves[i];
                float elapsed = now - wave.Start;
                if (elapsed >= WaveLife)
                {
                    Waves.RemoveAt(i);
                    continue;
                }

                Color tint = wave.Green ? new Color(0.45f, 1f, 0.45f) : new Color(0.45f, 0.8f, 1f);
                for (int k = 0; k < WaveRings; k++)
                {
                    float t = elapsed / WaveLife - k * 0.16f;
                    if (t <= 0f || t >= 1f)
                        continue;

                    float dist = t * wave.MaxDistance;
                    float cx = originX + (wave.From.X + 0.5f) * cell + wave.Dx * dist * cell;
                    float cy = originY + (wave.From.Y + 0.5f) * cell + wave.Dy * dist * cell;
                    float radius = cell * (0.55f + 0.85f * t);
                    Color color = new Color(tint.r, tint.g, tint.b, 1f - t);

                    Image image = CharacterUi.Box(layer, cx - radius, cy - radius, radius * 2f, radius * 2f, color);
                    image.gameObject.name = "nrcs_fx_wave";
                    image.sprite = ring;
                    image.preserveAspect = true;
                    image.raycastTarget = false;
                }
            }
        }

        private static void DrawTractions(RectTransform layer, float originX, float originY, float cell)
        {
            if (Tractions.Count == 0)
                return;

            Sprite ring = LoadIcon("nrcs_fx_ring");
            if (ring == null)
                return;

            float now = Time.unscaledTime;
            for (int i = Tractions.Count - 1; i >= 0; i--)
            {
                TractionFx fx = Tractions[i];
                float elapsed = now - fx.Start;
                if (elapsed >= TractionLife + 0.14f)
                {
                    Tractions.RemoveAt(i);
                    continue;
                }

                float cx = originX + (fx.Center.X + 0.5f) * cell;
                float cy = originY + (fx.Center.Y + 0.5f) * cell;
                for (int k = 0; k < 3; k++)
                {
                    float t = (elapsed - k * 0.07f) / TractionLife;
                    if (t <= 0f || t >= 1f)
                        continue;

                    float radius = cell * (3.2f - 2.5f * t);
                    Color color = new Color(0.85f, 0.92f, 1f, (1f - t) * 0.9f);
                    Image image = CharacterUi.Box(layer, cx - radius, cy - radius, radius * 2f, radius * 2f, color);
                    image.gameObject.name = "nrcs_fx_traction";
                    image.sprite = ring;
                    image.preserveAspect = true;
                    image.raycastTarget = false;
                }
            }
        }

        private static void DrawStatusIcons(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;

                List<IconSpec> icons = IconsOf(unit.Id);
                if (icons.Count == 0)
                    continue;

                float totalWidth = icons.Count * IconSize + (icons.Count - 1) * IconGap;
                float startX = originX + unit.Pos.X * cell + (cell - totalWidth) / 2f;
                // 状态图标放在原版头顶行（护甲/血条/意图/原生状态）之上，避免压住血条和敌人。
                float px = originX + unit.Pos.X * cell;
                float py = originY + unit.Pos.Y * cell;
                float top = HeadTop(unit, px, py, cell);
                float y = top - IconSize - 2f;

                for (int i = 0; i < icons.Count; i++)
                {
                    DrawIcon(layer, icons[i], startX + i * (IconSize + IconGap), y);
                }
            }
        }

        private static FieldInfo _headStackField;
        private static MethodInfo _stackOfMethod;

        internal static int IconCountOf(int id)
        {
            return IconsOf(id).Count;
        }

        // 通过反射读取原版头顶行（护甲/血条/意图/原生状态）最上沿，避免直接引用内部成员。
        internal static float HeadTop(Unit unit, float px, float py, float cell)
        {
            try
            {
                if (_headStackField == null)
                    _headStackField = typeof(BattleView).GetField("_headStack", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                Dictionary<int, HeadRow.Stack> stacks = _headStackField != null ? _headStackField.GetValue(null) as Dictionary<int, HeadRow.Stack> : null;
                HeadRow.Stack stack;
                if (stacks != null && stacks.TryGetValue(unit.Id, out stack) && stack.Top > 0f)
                    return stack.Top;

                if (_stackOfMethod == null)
                    _stackOfMethod = typeof(BattleView).GetMethod("StackOf", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_stackOfMethod != null)
                {
                    object res = _stackOfMethod.Invoke(null, new object[] { unit, px, py, true, false, false });
                    if (res is HeadRow.Stack)
                    {
                        stack = (HeadRow.Stack)res;
                        if (stack.Top > 0f)
                            return stack.Top;
                    }
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("读取敌人头顶行位置失败：" + ex.Message);
            }
            return py - cell * 0.62f;
        }

        private static List<IconSpec> IconsOf(int id)
        {
            List<IconSpec> list = new List<IconSpec>();
            if (BurnEffects.IsBurning(id))
                list.Add(IconBurn);

            UnitStatus status;
            if (Statuses.TryGetValue(id, out status))
            {
                if (status.PoisonSecondsLeft > 0f)
                    list.Add(IconPoison);
                if (status.FreezeRoundsLeft > 0)
                    list.Add(IconFreeze);
                if (status.StunRoundsLeft > 0)
                    list.Add(IconStun);
                if (status.ShockApLeft > 0)
                    list.Add(IconShock);
            }

            int alchTier = AlchemistSkills.PoisonTierOf(id);
            if (alchTier >= 1)
                list.Add(alchTier >= 3 ? IconAlchPoison3 : alchTier == 2 ? IconAlchPoison2 : IconAlchPoison1);
            return list;
        }

        private static void DrawIcon(RectTransform layer, IconSpec spec, float x, float y)
        {
            Sprite sprite = LoadIcon(spec.Key);
            if (sprite != null)
            {
                Image image = CharacterUi.Box(layer, x, y, IconSize, IconSize, Color.white);
                image.gameObject.name = "nrcs_status_" + spec.Glyph;
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                return;
            }

            Image badge = CharacterUi.Box(layer, x, y, IconSize, IconSize, spec.Color);
            badge.gameObject.name = "nrcs_status_" + spec.Glyph;
            badge.raycastTarget = false;
            CharacterUi.Text(badge.transform, 0f, 0f, IconSize, IconSize, 12f, (TextAlignmentOptions)514, Color.white, spec.Glyph);
        }

        private static Sprite LoadIcon(string key)
        {
            Sprite sprite;
            if (Sprites.TryGetValue(key, out sprite))
                return sprite;
            if (SpriteTried.Contains(key))
                return null;
            SpriteTried.Add(key);
            sprite = CharacterUi.LoadSprite(ModEntry.ModId + ":" + key);
            Sprites[key] = sprite;
            return sprite;
        }

        // 落雷闪电柱：与电弧走同一覆盖层，按目标格居中、底边对齐格底。
        private static void DrawBolts(RectTransform layer, float originX, float originY, float cell)
        {
            if (Bolts.Count == 0)
                return;

            Sprite sprite = RogueSkills.LoadFx("nrcs_fx_thunder");
            if (sprite == null)
            {
                Bolts.Clear();
                return;
            }

            float now = Time.unscaledTime;
            for (int i = Bolts.Count - 1; i >= 0; i--)
            {
                BoltFx bolt = Bolts[i];
                float t = (now - bolt.Start) / BoltLife;
                if (t >= 1f)
                {
                    Bolts.RemoveAt(i);
                    continue;
                }

                float alpha = t < 0.6f ? 1f : 1f - (t - 0.6f) / 0.4f;
                float height = cell * 1.6f;
                float width = height * sprite.rect.width / sprite.rect.height;
                float x = originX + bolt.Cell.X * cell + (cell - width) * 0.5f;
                float y = originY + bolt.Cell.Y * cell + cell - height;

                Image image = CharacterUi.Box(layer, x, y, width, height, new Color(1f, 1f, 1f, alpha));
                image.gameObject.name = "nrcs_fx_thunder";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
            }
        }

        private static void DrawArcs(RectTransform layer, float originX, float originY, float cell)
        {
            Sprite arcSprite = RogueSkills.LoadFx("nrcs_fx_arc");
            Sprite thunderSprite = RogueSkills.LoadFx("nrcs_fx_thunder_chain");
            float now = Time.unscaledTime;
            for (int i = Arcs.Count - 1; i >= 0; i--)
            {
                ArcFx arc = Arcs[i];
                float elapsed = now - arc.Start;
                if (elapsed >= ArcLife)
                {
                    Arcs.RemoveAt(i);
                    continue;
                }

                float fade = 1f - elapsed / ArcLife;
                Color color = new Color(0.4f, 0.85f, 1f, fade);
                float x1 = originX + arc.From.X * cell + cell / 2f;
                float y1 = originY + arc.From.Y * cell + cell / 2f;
                float x2 = originX + arc.To.X * cell + cell / 2f;
                float y2 = originY + arc.To.Y * cell + cell / 2f;

                Sprite sprite = arc.Thunder && thunderSprite != null ? thunderSprite : arcSprite;
                if (arc.Thunder)
                {
                    // 闪电链：固定厚度、不再画实心端点方块，避免看起来像没扣透明底的色块。
                    if (sprite != null)
                        DrawArcSprite(layer, sprite, x1, y1, x2, y2, fade, cell * 0.45f);
                    else
                        DrawLine(layer, x1, y1, x2, y2, ArcThickness, color);
                    continue;
                }

                if (sprite != null)
                    DrawArcSprite(layer, sprite, x1, y1, x2, y2, fade);
                else
                    DrawLine(layer, x1, y1, x2, y2, ArcThickness, color);
                DrawFlash(layer, x1, y1, cell * 0.5f, color);
                DrawFlash(layer, x2, y2, cell * 0.5f, color);
            }
        }

        private static void DrawArcSprite(RectTransform layer, Sprite sprite, float x1, float y1, float x2, float y2, float fade, float fixedHeight = 0f)
        {
            float dx = x2 - x1;
            float dy = y2 - y1;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            if (length < 0.5f)
                return;

            float height = fixedHeight > 0f ? fixedHeight : length * sprite.rect.height / sprite.rect.width;
            Image image = CharacterUi.Box(layer, x1, y1, length, height, new Color(1f, 1f, 1f, fade));
            image.gameObject.name = "nrcs_fx_arc";
            image.sprite = sprite;
            image.preserveAspect = false;
            image.raycastTarget = false;

            RectTransform rect = image.rectTransform;
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x1, -y1);
            rect.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(dy, dx) * Mathf.Rad2Deg);
        }

        private static void DrawLine(RectTransform layer, float x1, float y1, float x2, float y2, float thickness, Color color)
        {
            float dx = x2 - x1;
            float dy = y2 - y1;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            if (length < 0.5f)
                return;

            Image image = CharacterUi.Box(layer, x1, y1, length, thickness, color);
            image.gameObject.name = "nrcs_fx_arc";
            image.raycastTarget = false;
            RectTransform rect = image.rectTransform;
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x1, -y1);
            rect.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(dy, dx) * Mathf.Rad2Deg);
        }

        private static void DrawFlash(RectTransform layer, float x, float y, float size, Color color)
        {
            Image image = CharacterUi.Box(layer, x - size / 2f, y - size / 2f, size, size, color);
            image.gameObject.name = "nrcs_fx_arc_node";
            image.raycastTarget = false;
        }
    }

    [HarmonyPatch("NightRun.Rules.Battle", "SuppressedCells")]
    internal static class SlowMovePatch
    {
        private static void Postfix(Unit u, ref int __result)
        {
            if (u == null || u.IsAlly || __result <= 0)
                return;
            if (!StatusEffects.IsSlowed(u.Id) && !AlchemistSkills.IsSlowed(u.Id))
                return;
            __result = Math.Max(1, (int)Math.Floor(__result * 0.2f));
        }
    }
}
