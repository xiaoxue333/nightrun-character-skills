using System;
using System.Collections.Generic;
using HarmonyLib;
using NightRun.Rules;

namespace NightRunCharacterSkills
{
    internal static class SkillRuntime
    {
        private static readonly Dictionary<string, int> Cooldowns = new Dictionary<string, int>();
        private static readonly HashSet<int> Watched = new HashSet<int>();
        private static readonly HashSet<int> Counted = new HashSet<int>();
        private static Battle _battle;
        private static string _activeId;
        private static int _activeLeft;
        private const int RoundEndAp = 1;

        internal static Battle CurrentBattle => _battle;
        internal static string ActiveSkillId => _activeId;

        internal static bool IsActive(string skillId)
        {
            return skillId != null && skillId == _activeId && _activeLeft > 0;
        }

        internal static int ActiveRemaining => _activeLeft;

        internal static int CooldownRemaining(string skillId)
        {
            int left;
            return skillId != null && Cooldowns.TryGetValue(skillId, out left) ? left : 0;
        }

        // -1 表示该技能不限制次数。
        internal static int ChargesRemaining(ActiveSkillDefinition skill)
        {
            return RogueSkills.ChargesRemaining(skill);
        }

        // 斩杀刷新：把冷却直接清空（由具体技能决定是否还有刷新额度）。
        internal static void ResetCooldown(string skillId)
        {
            if (skillId == null || !Cooldowns.ContainsKey(skillId))
                return;
            Cooldowns.Remove(skillId);
            ModEntry.Log("技能冷却已刷新：" + skillId);
        }

        internal static void BeginCooldown(ActiveSkillDefinition skill)
        {
            if (skill != null && skill.CooldownAp > 0)
                Cooldowns[skill.Id] = skill.CooldownAp;
        }

        // 持续型技能被动作提前打断（例如影遁遇敌破隐）：立即结束并进入冷却。
        internal static bool ForceEndActive(string skillId)
        {
            if (string.IsNullOrEmpty(skillId) || _activeId != skillId)
                return false;
            EndActive(FindSkill(skillId));
            return true;
        }

        // 即时技能自行扣除行动点，并同步推进状态时钟与冷却。
        internal static void Spend(Battle battle, int ap)
        {
            if (battle == null || battle.Player == null || ap <= 0)
                return;
            battle.Player.AP = Math.Max(0, battle.Player.AP - ap);
            OnPlayerApSpent(ap);
        }

        internal static void Enter(Battle battle)
        {
            if (ReferenceEquals(_battle, battle))
                return;

            _battle = battle;
            _activeId = null;
            _activeLeft = 0;
            Cooldowns.Clear();
            Watched.Clear();
            Counted.Clear();
            BurnEffects.Reset();
            RogueSkills.Reset();
            AssassinSkills.Reset();
            AlchemistSkills.Reset();
            HoneyBrew.Reset();
            EngineerSkills.Reset();
        }

        internal static bool TryActivate()
        {
            CharacterState.EnsureLoaded();
            ActiveSkillDefinition skill = CharacterState.SelectedSkill;
            if (skill == null || _battle == null || _battle.IsOver || _battle.Player == null)
                return false;

            if (_activeId != null)
            {
                ActiveSkillDefinition running = FindSkill(_activeId);
                if (running != null && running.Stoppable)
                {
                    ModEntry.Log("技能提前结束：" + running.Name);
                    EndActive(running);
                    return true;
                }

                ModEntry.Log("技能生效中：" + skill.Name + "，剩余 " + _activeLeft + " 行动点。");
                return false;
            }

            int cooldown = CooldownRemaining(skill.Id);
            if (cooldown > 0)
            {
                ModEntry.Log("技能冷却中：" + skill.Name + "，还需消耗 " + cooldown + " 行动点。");
                return false;
            }

            if (skill.Instant || skill.CostAp > 0)
                return RogueSkills.TryActivate(_battle, skill);

            if (skill.DurationAp <= 0)
            {
                ModEntry.Log("技能数值尚未设定：" + skill.Name + "。");
                return false;
            }

            _activeId = skill.Id;
            _activeLeft = skill.DurationAp;
            BeginKillWatch();
            RogueSkills.OnActiveStart(skill);
            ModEntry.Log("技能已激活：" + skill.Name + "，持续 " + _activeLeft + " 行动点。");
            return true;
        }

        internal static void OnPlayerApSpent(int amount)
        {
            if (amount <= 0)
                return;

            StatusEffects.OnPlayerApSpent(_battle, amount);
            RogueSkills.OnApSpent(amount);
            AssassinSkills.OnApSpent(amount);
            AlchemistSkills.OnApSpent(amount);
            EngineerSkills.OnApSpent(amount);

            if (_activeId != null)
            {
                RogueSkills.OnActiveApSpent(amount);
                _activeLeft -= amount;
                if (_activeLeft > 0)
                    return;

                EndActive(FindSkill(_activeId));
                return;
            }

            if (Cooldowns.Count == 0)
                return;

            List<string> ids = new List<string>(Cooldowns.Keys);
            foreach (string id in ids)
            {
                int left = Cooldowns[id] - amount;
                if (left > 0)
                    Cooldowns[id] = left;
                else
                    Cooldowns.Remove(id);
            }
        }

        // 敌人回合结束视为推进 1 AP：玩家每回合不一定花完行动点，
        // 由回合末补 1 AP 让状态/冷却时钟不至于被"不花完"拖长。
        // 走同一个 OnPlayerApSpent，语义与玩家消耗完全一致（所有 AP 时钟都推进）。
        internal static void OnRoundEnd()
        {
            if (_battle == null || _battle.IsOver)
                return;
            OnPlayerApSpent(RoundEndAp);
        }

        internal static void PollKills()
        {
            if (_activeId == null || _battle == null)
                return;

            foreach (Unit unit in _battle.Units)
            {
                if (unit == null || unit.IsAlly || Counted.Contains(unit.Id))
                    continue;

                if (!Watched.Contains(unit.Id))
                {
                    if (Incapacitated(unit))
                        Counted.Add(unit.Id);
                    else
                        Watched.Add(unit.Id);
                    continue;
                }

                if (Incapacitated(unit))
                {
                    Counted.Add(unit.Id);
                    ExtendActive(1);
                }
            }

            List<int> gone = null;
            foreach (int id in Watched)
            {
                if (Counted.Contains(id) || _battle.Find(id) != null)
                    continue;
                if (gone == null)
                    gone = new List<int>();
                gone.Add(id);
            }
            if (gone == null)
                return;

            foreach (int id in gone)
            {
                Counted.Add(id);
                ExtendActive(1);
            }
        }

        private static void BeginKillWatch()
        {
            Watched.Clear();
            Counted.Clear();
            if (_battle == null)
                return;

            foreach (Unit unit in _battle.Units)
            {
                if (unit != null && !unit.IsAlly && !Incapacitated(unit))
                    Watched.Add(unit.Id);
            }
        }

        private static void ExtendActive(int ap)
        {
            if (_activeId == null || ap <= 0)
                return;

            ActiveSkillDefinition skill = FindSkill(_activeId);
            if (skill == null || skill.Stoppable)
                return;

            _activeLeft += ap;
            ModEntry.Log("技能持续时间 +" + ap + " 行动点，剩余 " + _activeLeft + "。");
        }

        // 技能结束：进入冷却，并通知具体技能收尾。
        private static void EndActive(ActiveSkillDefinition skill)
        {
            int cooldown = skill != null
                ? (skill.CooldownIsDuration ? RogueSkills.ActiveCooldownAp(skill) : skill.CooldownAp)
                : 0;
            if (skill != null && cooldown > 0)
                Cooldowns[skill.Id] = cooldown;

            RogueSkills.OnActiveEnd(skill);
            ModEntry.Log("技能结束：" + (skill != null ? skill.Name : _activeId)
                + (cooldown > 0 ? "，进入 " + cooldown + " 行动点冷却。" : string.Empty));

            _activeId = null;
            _activeLeft = 0;
            Watched.Clear();
            Counted.Clear();
        }

        private static bool Incapacitated(Unit unit)
        {
            return unit.Down
                || unit.Escaped
                || unit.Body == BodyState.Dead
                || unit.Body == BodyState.Fled;
        }

        private static ActiveSkillDefinition FindSkill(string id)
        {
            foreach (CharacterDefinition character in CharacterCatalog.Characters)
            {
                foreach (ActiveSkillDefinition skill in character.Skills)
                {
                    if (skill.Id == id)
                        return skill;
                }
            }
            return null;
        }
    }

    [HarmonyPatch("NightRun.BattleView", "Open")]
    internal static class BattleOpenPatch
    {
        private static void Postfix(Battle battle)
        {
            SkillRuntime.Enter(battle);
        }
    }

    // AP 时钟沿用既有约定：挂 BattleView.Do Postfix，由 Do 前后的玩家 AP 差值推进。
    // 即时伤害事件由 RogueSkills.RequestPlaybackFlush 在播放结束后反射调 StartPlayback 排空。
    [HarmonyPatch("NightRun.BattleView", "Do")]
    internal static class BattleActionCostPatch
    {
        private static int _ap;

        private static void Prefix(Battle ____b)
        {
            _ap = ____b != null && ____b.Player != null ? ____b.Player.AP : -1;
        }

        private static void Postfix(Battle ____b)
        {
            int before = _ap;
            _ap = -1;
            if (before < 0 || ____b == null || ____b.Player == null)
                return;

            int after = ____b.Player.AP;
            if (after < before)
            {
                // 玩家做了别的动作（移动/攻击等）：取消落雷的预览状态与毒气炸弹的选向。
                RogueSkills.CancelThunderPreview();
                AlchemistSkills.CancelAim();
                SkillRuntime.OnPlayerApSpent(before - after);
            }
        }
    }
}
