using System;
using HarmonyLib;
using NightRun.Rules;

namespace NightRunCharacterSkills
{
    [HarmonyPatch("NightRun.Rules.Battle", "Apply")]
    internal static class SkillExtraAttackPatch
    {
        private static bool _busy;
        private static bool _armed;
        private static bool _contextSet;
        private static int _apBefore;

        internal static bool PlayerAttackContext;
        internal static WeaponSpec CurrentWeapon;

        private static void Prefix(Battle __instance, BattleAction a)
        {
            _armed = false;
            if (_busy)
                return;
            if (__instance.Player == null)
                return;

            Unit actor = __instance.ActorOf(a);
            if (actor == null || actor.Id != __instance.Player.Id)
                return;
            if (!IsAttack(a.Type))
                return;

            PlayerAttackContext = true;
            CurrentWeapon = WeaponOf(__instance.Player, a.Hand);
            _contextSet = true;

            if (SkillRuntime.ActiveSkillId == "chaos_strike")
                ModEntry.Log("混沌攻击上下文：" + a.Type + " hand=" + a.Hand);

            string skill = SkillRuntime.ActiveSkillId;
            if (skill != "full_firepower" && skill != "full_attack")
                return;

            _armed = true;
            _apBefore = __instance.Player.AP;
        }

        private static void Postfix(Battle __instance, BattleAction a)
        {
            if (_busy)
                return;

            bool armed = _armed;
            _armed = false;
            try
            {
                if (armed && __instance.Player != null)
                {
                    int cost = _apBefore - __instance.Player.AP;
                    if (cost > 0)
                    {
                        string skill = SkillRuntime.ActiveSkillId;
                        __instance.Player.AP = _apBefore;

                        _busy = true;
                        try
                        {
                            if (skill == "full_firepower")
                                __instance.Apply(a);
                            else if (skill == "full_attack")
                                OffHand(__instance, a);
                        }
                        catch (Exception ex)
                        {
                            ModEntry.Log("技能额外攻击失败：" + ex.Message);
                        }
                        finally
                        {
                            _busy = false;
                            if (__instance.Player != null)
                                __instance.Player.AP = _apBefore - cost;
                        }
                    }
                }
            }
            finally
            {
                if (_contextSet)
                {
                    _contextSet = false;
                    PlayerAttackContext = false;
                    CurrentWeapon = null;
                }
            }
        }

        private static WeaponSpec WeaponOf(Unit player, int hand)
        {
            if (hand < 0 || hand >= player.Hands.Length)
                return null;
            HeldItem held = player.Hands[hand];
            return held != null ? held.Weapon : null;
        }

        private static bool ApplyWithWeapon(Battle battle, BattleAction action, WeaponSpec weapon)
        {
            WeaponSpec previous = CurrentWeapon;
            CurrentWeapon = weapon;
            try
            {
                return battle.Apply(action);
            }
            finally
            {
                CurrentWeapon = previous;
            }
        }

        private static void OffHand(Battle battle, BattleAction a)
        {
            Unit player = battle.Player;
            int offHand = a.Hand == 0 ? 1 : 0;
            if (offHand < 0 || offHand >= player.Hands.Length)
                return;

            Unit target = battle.Find(a.TargetId);
            bool targetUp = target != null && !Incapacitated(target);
            Pos aim = target != null ? target.Pos : a.Cell;

            HeldItem held = player.Hands[offHand];
            WeaponSpec weapon = held != null ? held.Weapon : null;

            if (weapon == null)
            {
                if (targetUp)
                    ApplyWithWeapon(battle, BattleAction.Melee(-1, target.Id), null);
                return;
            }

            if (weapon.IsGun)
            {
                if (targetUp && ApplyWithWeapon(battle, BattleAction.Shoot(offHand, target.Id), weapon))
                    return;

                Unit next = FindInDirection(battle, player, aim);
                if (next != null && ApplyWithWeapon(battle, BattleAction.Shoot(offHand, next.Id), weapon))
                    return;

                if (weapon.Shotgun)
                    ApplyWithWeapon(battle, BattleAction.ShootAt(offHand, aim), weapon);
                return;
            }

            if (targetUp)
                ApplyWithWeapon(battle, BattleAction.Melee(offHand, target.Id), weapon);
        }

        private static Unit FindInDirection(Battle battle, Unit player, Pos aim)
        {
            int dx = aim.X - player.Pos.X;
            int dy = aim.Y - player.Pos.Y;
            int len2 = dx * dx + dy * dy;
            if (len2 <= 0)
                return null;

            Unit best = null;
            double bestOffset = double.MaxValue;
            foreach (Unit unit in battle.Units)
            {
                if (unit == null || unit.IsAlly || Incapacitated(unit))
                    continue;
                if (!battle.CanSee(player.Pos, unit.Pos))
                    continue;

                int ux = unit.Pos.X - player.Pos.X;
                int uy = unit.Pos.Y - player.Pos.Y;
                long dot = (long)dx * ux + (long)dy * uy;
                if (dot <= 0)
                    continue;

                long cross = (long)dx * uy - (long)dy * ux;
                double offset = (double)(cross * cross) / len2;
                if (offset < bestOffset)
                {
                    bestOffset = offset;
                    best = unit;
                }
            }

            return bestOffset <= 4.0 ? best : null;
        }

        private static bool Incapacitated(Unit unit)
        {
            return unit.Down
                || unit.Escaped
                || unit.Body == BodyState.Dead
                || unit.Body == BodyState.Fled;
        }

        private static bool IsAttack(ActionType type)
        {
            switch (type)
            {
                case ActionType.Shoot:
                case ActionType.ShootAt:
                case ActionType.Melee:
                case ActionType.LightMelee:
                case ActionType.KnockMelee:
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
}
