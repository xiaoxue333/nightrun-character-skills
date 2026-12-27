using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NightRun.Rules;

namespace NightRunCharacterSkills
{
    internal static class SkillRuntime
    {
        private static readonly Dictionary<string, int> Cooldowns = new Dictionary<string, int>();
        private const string KillMomentName = "nrcs_kill";
        private static bool _killMomentReady;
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
            BurnEffects.Reset();
            RogueSkills.Reset();
            AssassinSkills.Reset();
            AlchemistSkills.Reset();
            HoneyBrew.Reset();
            EngineerSkills.Reset();
            VampireSkills.Reset();
            ElfSkills.Reset();
            PaladinSkills.Reset();
        }

        // 技能自行结算冷却（蝙蝠突袭等按实际完成攻击数缩减冷却的技能用）。
        internal static void SetCooldown(string skillId, int ap)
        {
            if (string.IsNullOrEmpty(skillId))
                return;
            if (ap <= 0)
                Cooldowns.Remove(skillId);
            else
                Cooldowns[skillId] = ap;
        }

        internal static bool TryActivate()
        {
            CharacterState.EnsureLoaded();
            ActiveSkillDefinition skill = CharacterState.SelectedSkill;
            if (skill == null || _battle == null || _battle.IsOver || _battle.Player == null)
                return false;

            if (VampireSkills.IsFlying)
            {
                ModEntry.Log("蝙蝠突袭：蝙蝠尚未全部飞回，暂时无法使用技能。");
                return false;
            }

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
            RogueSkills.OnActiveStart(skill);
            PaladinSkills.OnActiveStart(skill);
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

        // 把击杀事件挂到长夜的 downed 时机（接口版本 6 起，名字不会变）：
        // 一条登记同时喂给「持续型技能击杀延长」和刺客「暗影之刃」的击杀刷新。
        // 长夜在敌人生命归零时叫一次，流血、误伤倒地都算，敌人逃走不算。
        internal static bool InstallKillMoment()
        {
            if (_killMomentReady)
                return true;

            try
            {
                Action<string, string, string, Dictionary<string, object>, Action<Dictionary<string, object>>> register =
                    ModHelper.Lookup<Action<string, string, string, Dictionary<string, object>, Action<Dictionary<string, object>>>>(
                        "nightrun", "register_moment");
                if (register == null)
                {
                    ModEntry.Log("击杀时机：长夜没有提供 register_moment（前置版本过旧），击杀延长与暗影之刃刷新都不可用。");
                    return false;
                }

                register(ModEntry.ModId, KillMomentName, "downed", null, OnNightRunDowned);
                _killMomentReady = true;
                ModEntry.Log("击杀时机已挂到长夜的 downed（持续型技能延长 + 暗影之刃刷新）。");
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("击杀时机：挂载 downed 失败：" + ex.Message);
                return false;
            }
        }

        // 长夜叫来的击杀事件。试跑（preview）里只是预演，不能改动持续时间、刷新额度与连击。
        private static void OnNightRunDowned(Dictionary<string, object> ctx)
        {
            try
            {
                object preview;
                if (ctx != null && ctx.TryGetValue("preview", out preview) && preview is bool && (bool)preview)
                    return;

                OnEnemyDowned();
                AssassinSkills.OnEnemyKilled();
                ElfSkills.OnEnemyKilled();
            }
            catch (Exception ex)
            {
                ModEntry.Log("击杀时机处理失败：" + ex.Message);
            }
        }

        // 持续型技能：击杀延长持续时间（火力全开、全力攻击等）。
        internal static void OnEnemyDowned()
        {
            if (_activeId == null || _battle == null || _battle.IsOver)
                return;

            ExtendActive(1);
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
            // 圣骑士护盾的吸收升级会按层数削减本技能冷却。
            if (skill != null)
                cooldown = PaladinSkills.AdjustCooldown(skill, cooldown);
            if (skill != null && cooldown > 0)
                Cooldowns[skill.Id] = cooldown;

            RogueSkills.OnActiveEnd(skill);
            PaladinSkills.OnActiveEnd(skill);
            ModEntry.Log("技能结束：" + (skill != null ? skill.Name : _activeId)
                + (cooldown > 0 ? "，进入 " + cooldown + " 行动点冷却。" : string.Empty));

            _activeId = null;
            _activeLeft = 0;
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

    internal static class BattleOpenPatch
    {
        private static void Postfix(Battle battle)
        {
            SkillRuntime.Enter(battle);
        }
    }

    // AP 时钟沿用既有约定：挂 BattleView.Do Postfix，由 Do 前后的玩家 AP 差值推进。
    // 即时伤害事件由 RogueSkills.RequestPlaybackFlush 在播放结束后反射调 StartPlayback 排空。
    internal static class BattleActionCostPatch
    {
        private static int _ap;

        private static void Prefix()
        {
            Battle battle = SkillRuntime.CurrentBattle;
            _ap = battle != null && battle.Player != null ? battle.Player.AP : -1;
        }

        private static void Postfix()
        {
            int before = _ap;
            _ap = -1;
            Battle battle = SkillRuntime.CurrentBattle;
            if (before < 0 || battle == null || battle.Player == null)
                return;

            int after = battle.Player.AP;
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
