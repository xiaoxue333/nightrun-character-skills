using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using NightRun;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    public static class BurnEffects
    {
        private const int BurnTicks = 2;
        private const int BurnDamage = 3;
        private const int ExplosionFrames = 11;
        private const float ExplosionFrameTime = 0.07f;
        private const float ExplosionDelay = 0.18f;

        private sealed class BurnState
        {
            public int TicksLeft;
            public int BleedPct;
            public int PainPct;
        }

        private sealed class ExplosionFx
        {
            public Pos Cell;
            public float Radius;
            public float Start;
            public float ReadyAt;
        }

        private static readonly Dictionary<int, BurnState> Burns = new Dictionary<int, BurnState>();
        private static readonly Dictionary<int, int> Pending = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> Shown = new Dictionary<int, int>();
        private static readonly List<ExplosionFx> Explosions = new List<ExplosionFx>();
        private static readonly List<ExplosionFx> PendingExplosions = new List<ExplosionFx>();
        private static readonly Sprite[] Frames = new Sprite[ExplosionFrames];
        private static bool _framesTried;
        private static int _drawFrame = -1;
        private static bool _drawLogged;
        private static RectTransform _overlay;
        private static readonly HashSet<int> DrawnLayers = new HashSet<int>();

        internal static Battle LastBattle;

        internal static void Reset()
        {
            Burns.Clear();
            Pending.Clear();
            Shown.Clear();
            Explosions.Clear();
            PendingExplosions.Clear();
            LastBattle = null;
            StatusEffects.Reset();
            if (_overlay != null)
            {
                UnityEngine.Object.Destroy(_overlay.gameObject);
                _overlay = null;
            }
            _drawFrame = -1;
            _drawLogged = false;
        }

        internal static void ApplyBurn(Unit target, WeaponSpec weapon)
        {
            if (target == null || target.IsAlly)
                return;

            BurnState state;
            if (!Burns.TryGetValue(target.Id, out state))
            {
                state = new BurnState();
                Burns[target.Id] = state;
            }
            state.TicksLeft = BurnTicks;
            state.BleedPct = weapon != null ? weapon.BleedPct : 0;
            state.PainPct = weapon != null ? weapon.PainPct : 100;
            ModEntry.Log("灼烧附着：单位 " + target.Id + "，立即 3 点伤害已并入本次攻击，剩余 2 次。");
        }

        internal static void AddPending(int unitId, int damage)
        {
            if (damage <= 0)
                return;
            int current;
            Pending.TryGetValue(unitId, out current);
            Pending[unitId] = current + damage;
        }

        internal static bool HasPending(int unitId)
        {
            return Pending.ContainsKey(unitId);
        }

        internal static List<int> PendingIds()
        {
            return new List<int>(Pending.Keys);
        }

        internal static void SpawnExplosion(Pos cell, float radius)
        {
            PendingExplosions.Add(new ExplosionFx
            {
                Cell = cell,
                Radius = radius,
                ReadyAt = Time.unscaledTime + ExplosionDelay
            });
            if (PendingExplosions.Count > 12)
                PendingExplosions.RemoveAt(0);
        }

        internal static List<int> Ids()
        {
            return new List<int>(Burns.Keys);
        }

        public static bool IsBurning(int id)
        {
            return Burns.ContainsKey(id);
        }

        public static int AdjustBleedTick(int original, Unit unit)
        {
            if (unit == null)
                return original;

            int total = 0;
            bool ours = false;

            BurnState state;
            if (Burns.TryGetValue(unit.Id, out state))
            {
                ours = true;
                if (state.TicksLeft > 0)
                {
                    state.TicksLeft--;
                    total += BurnDamage;
                }
                if (state.TicksLeft <= 0)
                    Burns.Remove(unit.Id);
                ModEntry.Log("灼烧跳伤：单位 " + unit.Id + "，剩余 " + Math.Max(0, state.TicksLeft) + " 次。");
            }

            int pending;
            if (Pending.TryGetValue(unit.Id, out pending) && pending > 0)
            {
                ours = true;
                total += pending;
                Pending.Remove(unit.Id);
            }

            if (!ours)
                return original;

            Shown[unit.Id] = total;
            return total;
        }

        internal static void PruneExpired()
        {
            List<int> expired = null;
            foreach (KeyValuePair<int, BurnState> pair in Burns)
            {
                if (pair.Value.TicksLeft > 0)
                    continue;
                if (expired == null)
                    expired = new List<int>();
                expired.Add(pair.Key);
            }
            if (expired == null)
                return;
            foreach (int id in expired)
                Burns.Remove(id);
        }

        internal static void Remove(int id)
        {
            Burns.Remove(id);
            Pending.Remove(id);
            Shown.Remove(id);
        }

        internal static int ShownTick(int unitId)
        {
            int value;
            return Shown.TryGetValue(unitId, out value) ? value : 0;
        }

        internal static void ClearTransient()
        {
            Pending.Clear();
            Shown.Clear();
        }

        private static RectTransform _cachedLayer;
        private static float _cachedOriginX;
        private static float _cachedOriginY;
        private static float _cachedCell;

        // 原版棋盘原点：反编译 BattleView 的 _ox/_oy 就是格子 (0,0) 左上角，且与单位盒子父层同一坐标系。
        // 不能只用 px - Pos*cell 推导：播放首帧 px 来自 _visPos（可能还是出发格）而 Unit.Pos 已更新为落点，
        // 这一帧算出的原点多出 (出发-落点) 的偏移；随后待机不重建，缓存不会被纠正，
        // 横扫等特效就会整段画在出发格。用 _ox/_oy 取原点不受这一帧影响。
        private static FieldInfo _originXField;
        private static FieldInfo _originYField;
        private static bool _originProbed;

        internal static bool TryBoardOrigin(out float originX, out float originY)
        {
            originX = 0f;
            originY = 0f;
            if (!_originProbed)
            {
                _originProbed = true;
                try
                {
                    Type view = typeof(BattleView);
                    _originXField = view.GetField("_ox", BindingFlags.Static | BindingFlags.NonPublic);
                    _originYField = view.GetField("_oy", BindingFlags.Static | BindingFlags.NonPublic);
                }
                catch (Exception ex)
                {
                    ModEntry.Log("读取棋盘原点失败：" + ex.Message);
                }
            }

            if (_originXField == null || _originYField == null)
                return false;

            originX = (float)_originXField.GetValue(null);
            originY = (float)_originYField.GetValue(null);
            return true;
        }

        internal static void Draw(RectTransform layer, Unit anchor, float px, float py, float cell)
        {
            if (layer == null || anchor == null || cell <= 0f)
                return;
            if (_drawFrame != Time.frameCount)
            {
                _drawFrame = Time.frameCount;
                DrawnLayers.Clear();
            }
            if (!DrawnLayers.Add(layer.GetInstanceID()))
                return;
            // 每帧以 live 坐标为准重画：先清掉本帧可能已由 DrawStep 用缓存坐标画过的内容，
            // 否则两套错位叠加 → 范围绿框重影闪烁。
            ClearOverlay();

            if (!_drawLogged)
            {
                _drawLogged = true;
                ModEntry.Log("BattleFx.Draw 已接入，格子大小 " + cell);
            }

            EnsureOverlay(layer);
            RectTransform target = _overlay != null ? _overlay : layer;

            float originX;
            float originY;
            if (!TryBoardOrigin(out originX, out originY))
            {
                originX = px - anchor.Pos.X * cell;
                originY = py - anchor.Pos.Y * cell;
            }

            _cachedLayer = layer;
            _cachedOriginX = originX;
            _cachedOriginY = originY;
            _cachedCell = cell;

            Battle battle = LastBattle ?? SkillRuntime.CurrentBattle;
            try
            {
                StatusEffects.Draw(target, battle, originX, originY, cell);
                DrawExplosions(target, originX, originY, cell);
            }
            catch (Exception ex)
            {
                // 绘制异常绝不能冒泡到原版的 Step / 点击流程，否则会卡死动作播放。
                ModEntry.Log("特效绘制失败：" + ex.Message);
            }
        }

        // 每帧驱动一次，避免只靠 PlayerLook 重绘导致特效停滞或滞后。
        internal static void DrawStep()
        {
            RectTransform layer = _cachedLayer;
            if (layer == null || _cachedCell <= 0f)
                return;
            if (!layer.gameObject.activeInHierarchy)
            {
                ClearOverlay();
                return;
            }
            if (_drawFrame == Time.frameCount)
                return;

            _drawFrame = Time.frameCount;
            ClearOverlay();
            EnsureOverlay(layer);
            RectTransform target = _overlay != null ? _overlay : layer;

            Battle battle = LastBattle ?? SkillRuntime.CurrentBattle;
            try
            {
                // 横扫的延迟发动放在本帧绘制之前，命中与镰刀特效才能同帧出现在落点。
                AssassinSkills.Poll();
                AlchemistSkills.Poll(battle);
                EngineerSkills.Poll(battle);
                VampireSkills.Poll(battle);
                ElfSkills.Poll();
                StatusEffects.Draw(target, battle, _cachedOriginX, _cachedOriginY, _cachedCell);
                DrawExplosions(target, _cachedOriginX, _cachedOriginY, _cachedCell);
                RogueSkills.PollIdleRogue();
                RogueSkills.PollIdleKnight();
                RogueSkills.PollIdleMage();
                RogueSkills.PollIdleAssassin();
                if (CharacterState.SelectedCharacter != null)
                    RogueSkills.PollIdleGeneric(CharacterState.SelectedCharacter.Id);
                RogueSkills.PollMageSkills();
            }
            catch (Exception ex)
            {
                ModEntry.Log("特效逐帧绘制失败：" + ex.Message);
            }
        }

        private static void EnsureOverlay(RectTransform layer)
        {
            RectTransform parent = layer.parent as RectTransform;
            if (parent == null)
                return;

            if (_overlay == null || _overlay.parent != parent)
            {
                if (_overlay != null)
                    UnityEngine.Object.Destroy(_overlay.gameObject);

                GameObject go = new GameObject("nrcs_effect_overlay", typeof(RectTransform));
                _overlay = go.GetComponent<RectTransform>();
                _overlay.SetParent(parent, false);
                _overlay.anchorMin = layer.anchorMin;
                _overlay.anchorMax = layer.anchorMax;
                _overlay.pivot = layer.pivot;
                // 不要继承 layer 的 anchoredPosition：单位盒子在移动插值时会被 Motion 临时偏移，
                // 若此时重建特效层就会把这份偏移固化下来，之后所有特效（横扫等）都会整段偏回出发格。
                _overlay.anchoredPosition = Vector2.zero;
                _overlay.sizeDelta = layer.sizeDelta;
                _overlay.localRotation = layer.localRotation;
                _overlay.localScale = Vector3.one;
            }

            _overlay.SetAsLastSibling();
        }

        private static void ClearOverlay()
        {
            if (_overlay == null)
                return;
            for (int i = _overlay.childCount - 1; i >= 0; i--)
            {
                GameObject child = _overlay.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        private static void DrawExplosions(RectTransform layer, float originX, float originY, float cell)
        {
            float now = Time.unscaledTime;
            for (int i = PendingExplosions.Count - 1; i >= 0; i--)
            {
                ExplosionFx pending = PendingExplosions[i];
                if (now < pending.ReadyAt)
                    continue;
                pending.Start = now;
                Explosions.Add(pending);
                PendingExplosions.RemoveAt(i);
            }

            for (int i = Explosions.Count - 1; i >= 0; i--)
            {
                ExplosionFx fx = Explosions[i];
                float elapsed = now - fx.Start;
                if (elapsed >= ExplosionFrames * ExplosionFrameTime)
                {
                    Explosions.RemoveAt(i);
                    continue;
                }

                Sprite sprite = Frame((int)(elapsed / ExplosionFrameTime));
                if (sprite == null)
                    continue;

                float size = cell * Math.Max(0.8f, fx.Radius * 2f);
                float x = originX + fx.Cell.X * cell + (cell - size) / 2f;
                float y = originY + fx.Cell.Y * cell + (cell - size) / 2f;
                Image image = CharacterUi.Box(layer, x, y, size, size, Color.white);
                image.gameObject.name = "nrcs_fx_explosion";
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
            }
        }

        private static Sprite Frame(int index)
        {
            if (index < 0 || index >= ExplosionFrames)
                return null;
            if (!_framesTried)
            {
                _framesTried = true;
                for (int i = 0; i < ExplosionFrames; i++)
                    Frames[i] = CharacterUi.LoadSprite(ModEntry.ModId + ":nrcs_fx_explosion_" + i.ToString("00"));
            }
            return Frames[index];
        }

        internal static bool Incapacitated(Unit unit)
        {
            return unit.Down
                || unit.Escaped
                || unit.Body == BodyState.Dead
                || unit.Body == BodyState.Fled;
        }
    }

    // 0.3.7 伤害统一走 AttackResolver.Impact(Blow)。这里用 __args 拿 Boxed Blow（不直接引用 internal 类型），
    // 在结算前完成：工程炮台半掩体拦截、影遁增伤、混沌打击命中附加、工程近战溅射、地堂刀无敌。
    internal static class AttackImpactPatch
    {
        [ThreadStatic] private static List<Unit> _attackerStack;

        internal static Unit CurrentAttacker
        {
            get
            {
                List<Unit> stack = _attackerStack;
                return stack != null && stack.Count > 0 ? stack[stack.Count - 1] : null;
            }
        }

        internal static void PushAttacker(Unit unit)
        {
            if (unit == null)
                return;
            if (_attackerStack == null)
                _attackerStack = new List<Unit>();
            _attackerStack.Add(unit);
        }

        internal static void PopAttacker()
        {
            if (_attackerStack != null && _attackerStack.Count > 0)
                _attackerStack.RemoveAt(_attackerStack.Count - 1);
        }
        private static Type _targetResultType;
        private static FieldInfo _dmgField;
        private static FieldInfo _clsField;
        private static FieldInfo _struckField;
        private static FieldInfo _toHpField;
        private static bool _ready;

        private static bool Ensure()
        {
            if (_ready)
                return _dmgField != null;
            _ready = true;
            try
            {
                // 用字面量 typeof（公开化编译可见），避免对 Assembly.GetType 的“计算类型”反射被扫描器拦截。
                Type blowType = typeof(Blow);
                Type targetType = typeof(TargetResult);
                _targetResultType = targetType;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _dmgField = blowType.GetField("Dmg", flags);
                _clsField = blowType.GetField("Cls", flags);
                _struckField = targetType.GetField("Struck", flags);
                _toHpField = targetType.GetField("ToHp", flags);
                return _dmgField != null && _clsField != null && _struckField != null && _toHpField != null;
            }
            catch (Exception ex)
            {
                ModEntry.Log("命中修正初始化失败：" + ex.Message);
                return false;
            }
        }

        private static bool Prefix(Battle b, Unit credit, Unit t, object[] __args, ref object __result)
        {
            try
            {
                if (b == null || t == null || __args == null || __args.Length < 4 || !Ensure())
                    return true;
                object h = __args[3];
                if (h == null)
                    return true;

                int dmg = (int)_dmgField.GetValue(h);
                WeaponClass cls = (WeaponClass)_clsField.GetValue(h);
                BurnEffects.LastBattle = b;

                bool real = ReferenceEquals(b, SkillRuntime.CurrentBattle);
                Unit attacker = credit;
                if (attacker == null)
                    attacker = CurrentAttacker;

                // 圣骑士能量护盾：自身免疫任何伤害。按「命中但 0 伤害」直接返回，
                // 跳过 Plan/Commit，连带跳过掉甲、疼痛、眩晕、流血等命中附加效果。
                if (real && dmg > 0 && t == b.Player && PaladinSkills.Protects(t))
                {
                    object blocked = Activator.CreateInstance(_targetResultType);
                    _struckField.SetValue(blocked, true);
                    _toHpField.SetValue(blocked, 0);
                    __result = blocked;
                    PaladinSkills.OnAbsorb(dmg);
                    ModEntry.Log("能量护盾：完全吸收对自身的 " + dmg + " 点伤害。");
                    return false;
                }

                // 精灵专注射击：瞄准期间藤蔓完全抵挡一次伤害，命中附加（掉甲/疼痛/眩晕/流血）一并跳过。
                if (real && dmg > 0 && t == b.Player && ElfSkills.TryBlockDamage(t, dmg, "攻击"))
                {
                    object blocked = Activator.CreateInstance(_targetResultType);
                    _struckField.SetValue(blocked, true);
                    _toHpField.SetValue(blocked, 0);
                    __result = blocked;
                    return false;
                }

                // 工程炮台半掩体：敌方枪械/霰弹命中玩家时，弹道上的第一座炮台完全承受伤害。
                if (real && dmg > 0 && t == b.Player && attacker != null && !attacker.IsAlly && cls == WeaponClass.Gun
                    && EngineerSkills.TryInterceptRanged(b, attacker, t, dmg))
                {
                    object res = Activator.CreateInstance(_targetResultType);
                    _struckField.SetValue(res, true);
                    _toHpField.SetValue(res, 0);
                    __result = res;
                    return false;
                }

                if (dmg > 0)
                {
                    int before = dmg;

                    if (AssassinSkills.AmbushBonusActive)
                        AssassinSkills.ApplyAmbushDamage(b, t, ref dmg);

                    if (dmg > 0 && !t.IsAlly && !t.Down && SkillRuntime.IsActive("chaos_strike"))
                    {
                        int baseDmg = dmg;
                        if (SkillExtraAttackPatch.PlayerAttackContext)
                            dmg += StatusEffects.ApplyOnHit(b, t, baseDmg);
                        if (real)
                            StatusEffects.OnAnyHurt(b, t);
                    }

                    if (real && cls != WeaponClass.Gun && dmg > 0)
                        EngineerSkills.TryMeleeSplash(b, t, dmg);

                    if (RogueSkills.GroundBladeActive && b.Player != null && t.Id == b.Player.Id)
                        dmg = 0;

                    if (dmg != before)
                        _dmgField.SetValue(h, dmg);
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("命中伤害修正失败：" + ex.Message);
            }
            return true;
        }
    }

    // 0.3.7 敌方枪弹的 AttackSpec.Credit 为空，攻击者只保存在 AttackSpec.By；
    // 在 AttackResolver.Resolve 入口记下 By，供 Impact 里炮台半掩体判定使用。
    // 0.3.8 起 AttackResolver 有两个 Resolve 重载（+Pos door），必须写明参数类型，否则 Harmony 报 AmbiguousMatchException。
    internal static class AttackSpecTrackerPatch
    {
        private static FieldInfo _byField;
        private static bool _ready;

        private static bool Ensure()
        {
            if (_ready)
                return _byField != null;
            _ready = true;
            try
            {
                Type specType = typeof(AttackSpec);
                _byField = specType.GetField("By", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return _byField != null;
            }
            catch
            {
                return false;
            }
        }

        private static void Prefix(object[] __args)
        {
            try
            {
                if (__args == null || __args.Length < 2 || !Ensure())
                    return;
                object spec = __args[1];
                if (spec != null)
                    AttackImpactPatch.PushAttacker(_byField.GetValue(spec) as Unit);
            }
            catch
            {
            }
        }

        private static void Postfix()
        {
            AttackImpactPatch.PopAttacker();
        }
    }

    // 0.3.7 原版 Settle 移除，回合末流程改为 EndTurn → Moments.RoundEnd → StartRound。
    // 这里在真实战斗的 StartRound 之前（Round 尚未 +1、敌人已行动完）结算灼烧与延迟伤害，
    // 时机等同于旧版 Settle 的逐单位流血跳伤。
    internal static class BurnTickPatch
    {
        private static MethodInfo _loseHpMethod;
        private static object _hpLossBleed;
        private static bool _loseHpReady;

        private static bool EnsureLoseHp()
        {
            if (_loseHpReady)
                return _loseHpMethod != null;
            _loseHpReady = true;
            try
            {
                Type hpLossType = typeof(HpLoss);
                _hpLossBleed = hpLossType.GetField("Bleed", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                _loseHpMethod = typeof(Battle).GetMethod("LoseHp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(Unit), typeof(int), hpLossType, typeof(int), typeof(int) }, null);
                return _loseHpMethod != null && _hpLossBleed != null;
            }
            catch (Exception ex)
            {
                ModEntry.Log("回合末伤害接口初始化失败：" + ex.Message);
                return false;
            }
        }

        private static void Prefix(Battle __instance)
        {
            if (__instance == null || __instance.Player == null || __instance.Round <= 0)
                return;
            if (!ReferenceEquals(__instance, SkillRuntime.CurrentBattle))
                return;

            try
            {
                StatusEffects.BeforeSettle(__instance);
            }
            catch (Exception ex)
            {
                ModEntry.Log("状态结算前置失败：" + ex.Message);
            }

            try
            {
                for (int i = 0; i < __instance.Units.Count; i++)
                {
                    Unit unit = __instance.Units[i];
                    if (unit == null || unit.Down)
                        continue;
                    int total = BurnEffects.AdjustBleedTick(0, unit);
                    if (total > 0)
                        ApplyTickDamage(__instance, unit, total);
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("每回合伤害结算失败：" + ex.Message);
            }

            try
            {
                StatusEffects.AfterSettle(__instance);
            }
            catch (Exception ex)
            {
                ModEntry.Log("状态结算清理失败：" + ex.Message);
            }

            foreach (int id in BurnEffects.Ids())
            {
                Unit unit = __instance.Find(id);
                if (unit == null || BurnEffects.Incapacitated(unit))
                    BurnEffects.Remove(id);
            }

            BurnEffects.PruneExpired();
            BurnEffects.ClearTransient();

            // 敌人回合结束视为推进 1 AP（所有 AP 时钟一起推进）。
            SkillRuntime.OnRoundEnd();
        }

        private static void ApplyTickDamage(Battle battle, Unit unit, int total)
        {
            try
            {
                if (EnsureLoseHp())
                {
                    _loseHpMethod.Invoke(battle, new object[] { unit, total, _hpLossBleed, 0, total });
                    return;
                }
            }
            catch (Exception ex)
            {
                ModEntry.Log("灼烧/延迟伤害结算失败：" + ex.Message);
            }
            unit.Hp -= total;
        }
    }

    internal static class BurnEventPatch
    {
        private static void Prefix(EventType type, int unitId, ref int amount)
        {
            if (type != EventType.BleedTick)
                return;
            int shown = BurnEffects.ShownTick(unitId);
            if (shown > 0)
                amount = shown;
        }
    }

    // 战斗视图每帧调用 Step，用它驱动特效重绘，避免只在单位重绘时更新造成滞后。
    internal static class BattleStepFxPatch
    {
        private static void Postfix()
        {
            BurnEffects.DrawStep();
            RogueSkills.PollPlaybackFlush();
            RogueSkills.PollRollRebuild();
            ChristmasBgm.Poll();
        }
    }
}
