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
    /// 吸血鬼一技能「蝙蝠突袭」：
    /// 不耗行动点，冷却 6 行动点。召唤 10 只蝙蝠，每只 5 点普通伤害（受护甲/格挡影响）。
    /// 以施放时玩家为中心的 11×11 内平均分配存活敌人，忽略墙/掩体/门；
    /// 真实飞行期间锁定玩家操作，到达后按各自到达瞬间判定目标存活（已死则飞尸体点返回、算未攻击）。
    /// 完成攻击的蝙蝠每飞回吸收 3 只：回复 10 生命；生命已满则改为回复 5 饥饿 + 5 水分。
    /// 全部飞回后按完成攻击数占 10 只的比例进冷却（向上取整）；全部未攻击则不进冷却，可立即再放。
    /// </summary>
    internal static class VampireSkills
    {
        internal const string SkillId = "vampire_skill1";
        private const int BatCount = 10;
        private const int BatDamage = 5;
        private const int SearchRadius = 5; // 11×11
        private const int BaseCooldownAp = 6;
        private const int HealAmount = 10;
        private const int HealBatch = 3;
        private const int FullHpFedGain = 5;
        private const int FullHpWaterGain = 5;
        // 中速齐飞：单程每格 0.08 秒，最短 0.25 秒；按序号轻微错开到达以分别判定。
        private const float SecondsPerCell = 0.08f;
        private const float MinOneWaySeconds = 0.25f;
        private const float SpawnStagger = 0.035f;
        // 蝙蝠 gif 4 帧，120ms/帧。
        private const int BatFrameCount = 4;
        private const float BatFrameTime = 0.12f;
        private const float BatDrawWidth = 1.15f; // 占格宽度倍数
        private const float BatDrawHeightRatio = 41f / 80f;

        private enum BatPhase
        {
            Waiting,
            Out,
            Back,
            Done
        }

        private sealed class Bat
        {
            public int Index;
            public bool HasTarget;
            public bool CompletedAttack;
            public BatPhase Phase;
            public float DepartAt;
            public float SpawnAt;
            public float ArriveAt;
            public float ReturnStart;
            public float ReturnEnd;
            public float StartX, StartY;
            public float DestX, DestY;
            public float X, Y;
            public float Vx, Vy;
            public float AnimOffset;
            public Unit Target;
            public int TargetId;
            public float LastTargetX, LastTargetY;
        }

        private static readonly List<Bat> Bats = new List<Bat>();
        private static readonly Dictionary<string, Sprite> BatSprites = new Dictionary<string, Sprite>();
        private static bool _flying;
        private static bool _draining;
        private static bool _forcedFast;
        private static int _attackCount;
        private static int _returnedAttackCount;
        private static float _drainAt;
        private static Battle _battle;

        internal static bool IsFlying => _flying;

        internal static void Reset()
        {
            Bats.Clear();
            _flying = false;
            _draining = false;
            _forcedFast = false;
            _attackCount = 0;
            _returnedAttackCount = 0;
            _drainAt = 0f;
            _battle = null;
        }

        // ---------- 施放 ----------

        internal static bool TryActivate(Battle battle, ActiveSkillDefinition skill)
        {
            if (battle == null || battle.IsOver || battle.Player == null)
                return false;
            if (_flying)
            {
                ModEntry.Log("蝙蝠突袭：蝙蝠尚未全部飞回，无法再次施放。");
                return false;
            }

            Unit player = battle.Player;
            Pos center = player.Pos;
            List<Unit> enemies = new List<Unit>();
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || BurnEffects.Incapacitated(unit))
                    continue;
                int dx = unit.Pos.X - center.X;
                int dy = unit.Pos.Y - center.Y;
                if (Math.Abs(dx) > SearchRadius || Math.Abs(dy) > SearchRadius)
                    continue;
                enemies.Add(unit);
            }
            enemies.Sort((a, b) =>
            {
                int da = (a.Pos.X - center.X) * (a.Pos.X - center.X) + (a.Pos.Y - center.Y) * (a.Pos.Y - center.Y);
                int db = (b.Pos.X - center.X) * (b.Pos.X - center.X) + (b.Pos.Y - center.Y) * (b.Pos.Y - center.Y);
                if (da != db)
                    return da.CompareTo(db);
                return a.Id.CompareTo(b.Id);
            });

            _battle = battle;
            _draining = false;
            _forcedFast = false;
            _attackCount = 0;
            _returnedAttackCount = 0;
            _drainAt = 0f;
            Bats.Clear();

            float now = Time.unscaledTime;
            float centerX = center.X + 0.5f;
            float centerY = center.Y + 0.5f;
            int targeted = 0;
            for (int i = 0; i < BatCount; i++)
            {
                Bat bat = new Bat
                {
                    Index = i,
                    AnimOffset = UnityEngine.Random.Range(0f, BatFrameTime * BatFrameCount),
                    Phase = BatPhase.Waiting,
                    DepartAt = now + i * SpawnStagger + UnityEngine.Random.Range(0f, 0.012f),
                    StartX = centerX + UnityEngine.Random.Range(-0.18f, 0.18f),
                    StartY = centerY + UnityEngine.Random.Range(-0.18f, 0.18f),
                    X = centerX,
                    Y = centerY
                };

                if (enemies.Count > 0)
                {
                    Unit target = enemies[i % enemies.Count];
                    bat.HasTarget = true;
                    bat.Target = target;
                    bat.TargetId = target.Id;
                    bat.LastTargetX = target.Pos.X + 0.5f;
                    bat.LastTargetY = target.Pos.Y + 0.5f;
                    bat.DestX = bat.LastTargetX;
                    bat.DestY = bat.LastTargetY;
                    targeted++;
                }
                else
                {
                    // 没锁到目标：随机飞一圈再回，只做表现，不算攻击。
                    float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                    float radius = UnityEngine.Random.Range(1.0f, 1.8f);
                    bat.DestX = centerX + Mathf.Cos(angle) * radius;
                    bat.DestY = centerY + Mathf.Sin(angle) * radius;
                    bat.LastTargetX = bat.DestX;
                    bat.LastTargetY = bat.DestY;
                }
                Bats.Add(bat);
            }

            _flying = true;
            ModEntry.Log("蝙蝠突袭：召唤 " + BatCount + " 只蝙蝠，11×11 内目标 " + enemies.Count
                + " 个，已锁定 " + targeted + " 只（平均分配、无视阻挡），飞行期间锁定玩家操作。");
            return true;
        }

        // ---------- 逐帧推进 ----------

        internal static void Poll(Battle battle)
        {
            if (!_flying)
                return;
            if (battle == null || battle.Player == null || !ReferenceEquals(battle, _battle))
            {
                Reset();
                return;
            }

            if (_draining)
            {
                // 所有蝙蝠已吸收：把剩余伤害/回血事件排空并等播放完毕，再解除操作锁定，
                // 避免玩家下次行动时才把队列里的伤害日志补播出来。
                if (battle.Events.Count > RogueSkills.GetEventsShown() && !RogueSkills.IsViewPlayingNow())
                    RogueSkills.RequestPlaybackFlush();
                if (RogueSkills.PlaybackSettled(battle) || (_drainAt > 0f && Time.unscaledTime - _drainAt > 6f))
                {
                    if (_drainAt > 0f && Time.unscaledTime - _drainAt > 6f)
                        ModEntry.Log("蝙蝠突袭：等待结算播放超时，强制解除操作锁定。");
                    EndSkill(battle);
                }
                return;
            }

            float now = Time.unscaledTime;
            Unit player = battle.Player;
            bool anyHit = false;
            bool anyEvent = false;

            for (int i = Bats.Count - 1; i >= 0; i--)
            {
                Bat bat = Bats[i];
                switch (bat.Phase)
                {
                    case BatPhase.Waiting:
                        if (now < bat.DepartAt)
                            continue;
                        float outDist = CellDistance(bat.StartX, bat.StartY, bat.DestX, bat.DestY);
                        bat.SpawnAt = now;
                        bat.ArriveAt = now + Mathf.Max(MinOneWaySeconds, outDist * SecondsPerCell);
                        bat.Phase = BatPhase.Out;
                        bat.X = bat.StartX;
                        bat.Y = bat.StartY;
                        break;

                    case BatPhase.Out:
                        if (bat.HasTarget && bat.Target != null && !BurnEffects.Incapacitated(bat.Target))
                        {
                            // 追踪存活目标的位置；目标死亡后保留最后位置作为尸体位置。
                            bat.LastTargetX = bat.Target.Pos.X + 0.5f;
                            bat.LastTargetY = bat.Target.Pos.Y + 0.5f;
                            bat.DestX = bat.LastTargetX;
                            bat.DestY = bat.LastTargetY;
                        }
                        if (now < bat.ArriveAt)
                        {
                            UpdateLerp(bat, bat.StartX, bat.StartY, bat.DestX, bat.DestY,
                                (now - bat.SpawnAt) / Mathf.Max(0.001f, bat.ArriveAt - bat.SpawnAt));
                            continue;
                        }

                        bat.X = bat.DestX;
                        bat.Y = bat.DestY;
                        if (bat.HasTarget)
                        {
                            if (bat.Target != null && !BurnEffects.Incapacitated(bat.Target))
                            {
                                RogueSkills.DirectHit(battle, bat.Target, BatDamage);
                                bat.CompletedAttack = true;
                                _attackCount++;
                                anyHit = true;
                                ModEntry.Log("蝙蝠突袭：蝙蝠 #" + bat.Index + " 攻击单位 " + bat.TargetId
                                    + "，造成 " + BatDamage + " 点普通伤害。");
                            }
                            else
                            {
                                ModEntry.Log("蝙蝠突袭：蝙蝠 #" + bat.Index + " 到达时目标 " + bat.TargetId
                                    + " 已死亡，飞到尸体位置后返回（算未攻击）。");
                            }
                        }
                        StartReturn(bat, now, player.Pos);
                        break;

                    case BatPhase.Back:
                        if (now < bat.ReturnEnd)
                        {
                            UpdateLerp(bat, bat.DestX, bat.DestY, bat.StartX, bat.StartY,
                                (now - bat.ReturnStart) / Mathf.Max(0.001f, bat.ReturnEnd - bat.ReturnStart));
                            continue;
                        }

                        // 飞回玩家被吸收。
                        Bats.RemoveAt(i);
                        if (bat.CompletedAttack && OnAttackBatAbsorbed(battle, player))
                            anyEvent = true;
                        break;
                }
            }

            // 10 连击会堆 10 段伤害动画（每段 0.28s），借用游戏自带的快进把回放压到 4 倍，
            // 让伤害飘字/日志在蝙蝠飞回期间就基本播完。
            if (anyHit && !RogueSkills.IsViewFast())
            {
                RogueSkills.SetViewFast(true);
                _forcedFast = true;
            }

            if (anyHit || anyEvent || battle.Events.Count > RogueSkills.GetEventsShown())
                RogueSkills.RequestPlaybackFlush();

            if (Bats.Count == 0)
                BeginDrain(battle);
        }

        private static void StartReturn(Bat bat, float now, Pos playerPos)
        {
            // 回程目标取玩家当前中心（飞行期间玩家被锁定，位置不变），但保留轻微出发抖动。
            float homeX = playerPos.X + 0.5f + (bat.StartX - (playerPos.X + 0.5f)) * 0.4f;
            float homeY = playerPos.Y + 0.5f + (bat.StartY - (playerPos.Y + 0.5f)) * 0.4f;
            bat.StartX = homeX;
            bat.StartY = homeY;
            float dist = CellDistance(bat.DestX, bat.DestY, homeX, homeY);
            bat.ReturnStart = now;
            bat.ReturnEnd = now + Mathf.Max(MinOneWaySeconds, dist * SecondsPerCell);
            bat.Phase = BatPhase.Back;
        }

        private static void UpdateLerp(Bat bat, float x0, float y0, float x1, float y1, float t)
        {
            t = Mathf.Clamp01(t);
            float prevX = bat.X;
            float prevY = bat.Y;
            bat.X = Mathf.Lerp(x0, x1, t);
            bat.Y = Mathf.Lerp(y0, y1, t);
            bat.Vx = bat.X - prevX;
            bat.Vy = bat.Y - prevY;
        }

        private static float CellDistance(float x0, float y0, float x1, float y1)
        {
            return Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0));
        }

        // ---------- 吸收回复 ----------

        private static bool OnAttackBatAbsorbed(Battle battle, Unit player)
        {
            _returnedAttackCount++;
            if (_returnedAttackCount % HealBatch != 0)
                return false;

            if (player.Hp < player.MaxHp)
            {
                int healed = Math.Min(HealAmount, player.MaxHp - player.Hp);
                if (healed > 0)
                {
                    player.Hp += healed;
                    RogueSkills.EmitHealed(battle, player, healed);
                    ModEntry.Log("蝙蝠突袭：吸收 3 只完成攻击的蝙蝠，回复 " + healed
                        + " 点生命（" + player.Hp + "/" + player.MaxHp + "）。");
                    RogueSkills.ForceViewRebuild();
                    return true;
                }
                return false;
            }

            Needs needs = player.Needs;
            if (needs == null)
            {
                ModEntry.Log("蝙蝠突袭：生命已满，但当前地点未启用饱食/水分，本次无法转化。");
                return false;
            }
            int fedBefore = needs.Fed;
            int waterBefore = needs.Water;
            needs.Fed = Math.Min(battle.Cfg.FedMax, needs.Fed + FullHpFedGain);
            needs.Water = Math.Min(battle.Cfg.WaterMax, needs.Water + FullHpWaterGain);
            ModEntry.Log("蝙蝠突袭：生命已满，改为回复饥饿 +" + (needs.Fed - fedBefore)
                + "、水分 +" + (needs.Water - waterBefore) + "。");
            RogueSkills.ForceViewRebuild();
            return true;
        }

        // 蝙蝠全部飞回：立刻按完成攻击数结算冷却，但操作锁定要等伤害/回血回放全部播完再解除。
        private static void BeginDrain(Battle battle)
        {
            _draining = true;
            _drainAt = Time.unscaledTime;
            int attacked = Math.Max(0, Math.Min(BatCount, _attackCount));
            int cooldown = attacked <= 0 ? 0 : (BaseCooldownAp * attacked + BatCount - 1) / BatCount;
            if (!battle.IsOver)
                SkillRuntime.SetCooldown(SkillId, cooldown);

            if (cooldown > 0)
            {
                ModEntry.Log("蝙蝠突袭：全部蝙蝠已吸收，完成攻击 " + attacked + "/" + BatCount
                    + "，进入 " + cooldown + " 行动点冷却。");
            }
            else
            {
                ModEntry.Log("蝙蝠突袭：全部蝙蝠已吸收，完成攻击 " + attacked + "/" + BatCount
                    + "，不进入冷却，可立即再次施放。");
            }
        }

        private static void EndSkill(Battle battle)
        {
            _flying = false;
            _draining = false;
            _drainAt = 0f;
            _battle = null;
            if (_forcedFast)
            {
                _forcedFast = false;
                if (RogueSkills.IsViewFast())
                    RogueSkills.SetViewFast(false);
            }
            ModEntry.Log("蝙蝠突袭：结算播放完毕，解除操作锁定。");
            RogueSkills.ForceViewRebuild();
        }

        // ---------- 绘制 ----------

        internal static void Draw(RectTransform layer, Battle battle, float originX, float originY, float cell)
        {
            if (layer == null || cell <= 0f || Bats.Count == 0)
                return;
            try
            {
                float w = cell * BatDrawWidth;
                float h = w * BatDrawHeightRatio;
                for (int i = 0; i < Bats.Count; i++)
                {
                    Bat bat = Bats[i];
                    if (bat.Phase != BatPhase.Out && bat.Phase != BatPhase.Back)
                        continue;
                    Sprite sprite = BatFrame(bat.AnimOffset);
                    float cx = originX + bat.X * cell;
                    float cy = originY + bat.Y * cell;
                    Image image = CharacterUi.Box(layer, cx - w / 2f, cy - h / 2f, w, h, Color.white);
                    if (sprite != null)
                    {
                        image.sprite = sprite;
                        image.preserveAspect = true;
                    }
                    else
                    {
                        image.color = new Color(0.35f, 0.08f, 0.12f, 0.95f);
                    }
                    image.gameObject.name = "nrcs_vampire_bat";
                    image.raycastTarget = false;
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("蝙蝠突袭绘制失败：" + ex.Message);
            }
        }

        private static Sprite BatFrame(float animOffset)
        {
            int index = (int)((Time.unscaledTime + animOffset) / BatFrameTime) % BatFrameCount;
            string key = "nrcs_vampire_bat_" + index.ToString("00");
            Sprite sprite;
            if (BatSprites.TryGetValue(key, out sprite))
                return sprite;
            sprite = RogueSkills.LoadFx(key);
            BatSprites[key] = sprite;
            return sprite;
        }

        // ---------- 拦截操作提示 ----------

        private static PropertyInfo _hintProperty;
        private static MethodInfo _noApMethod;
        private static bool _hintBroken;
        private static bool _noApBroken;

        internal static void DenyAction(ActionType type)
        {
            ModEntry.Log("蝙蝠突袭飞行中，已阻止操作：" + type + "。");
            try
            {
                if (!_hintBroken)
                {
                    if (_hintProperty == null)
                        _hintProperty = typeof(BattleView).GetProperty("_hint", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (_hintProperty != null)
                        _hintProperty.SetValue(null, "蝙蝠尚未全部飞回，请稍候。", null);
                    else
                        _hintBroken = true;
                }
            }
            catch (Exception ex)
            {
                _hintBroken = true;
                ModEntry.Log("蝙蝠突袭提示设置失败：" + ex.Message);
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
                ModEntry.Log("蝙蝠突袭拒绝音效失败：" + ex.Message);
            }
        }
    }

    // 蝙蝠飞行期间锁定全部玩家操作（位移、攻击、道具、技能、结束回合等）。
    internal static class VampireFlightLockDoPatch
    {
        private static bool Prefix(BattleAction a, ref bool __result)
        {
            if (!VampireSkills.IsFlying)
                return true;
            __result = false;
            VampireSkills.DenyAction(a.Type);
            return false;
        }
    }

    // 兜底：直接走 RecApply/Apply 的动作同样拦截。
    internal static class VampireFlightLockApplyPatch
    {
        private static bool Prefix(Battle __instance, BattleAction a, ref bool __result)
        {
            if (!VampireSkills.IsFlying)
                return true;
            if (__instance == null || __instance.Player == null)
                return true;
            Unit actor = __instance.ActorOf(a);
            if (actor != null && actor.Id != __instance.Player.Id)
                return true;
            __result = false;
            VampireSkills.DenyAction(a.Type);
            return false;
        }
    }
}
