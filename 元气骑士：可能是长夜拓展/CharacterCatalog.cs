using System.Collections.Generic;
using UnityEngine;

namespace NightRunCharacterSkills
{
    public sealed class ActiveSkillDefinition
    {
        public string Id { get; }
        public string Name { get; }
        public string Description { get; }
        public string IconKey { get; }
        public int DurationAp { get; }
        public int CooldownAp { get; }
        public int CostAp { get; }
        public int Charges { get; }
        public bool Instant { get; }
        public int ChargeRecoverAp { get; }
        public bool Stoppable { get; }
        public bool CooldownIsDuration { get; }

        public ActiveSkillDefinition(
            string id,
            string name,
            string description,
            string iconKey = null,
            int durationAp = 0,
            int cooldownAp = 0,
            int costAp = 0,
            int charges = 0,
            bool instant = false,
            int chargeRecoverAp = 0,
            bool stoppable = false,
            bool cooldownIsDuration = false)
        {
            Id = id;
            Name = name;
            Description = description;
            IconKey = iconKey;
            DurationAp = durationAp;
            CooldownAp = cooldownAp;
            CostAp = costAp;
            Charges = charges;
            Instant = instant;
            ChargeRecoverAp = chargeRecoverAp;
            Stoppable = stoppable;
            CooldownIsDuration = cooldownIsDuration;
        }
    }

    public sealed class CharacterDefinition
    {
        public string Id { get; }
        public string Name { get; }
        public string Title { get; }
        public string Description { get; }
        public Color Accent { get; }
        public string PreviewKey { get; set; }
        public IReadOnlyList<ActiveSkillDefinition> Skills { get; }

        public CharacterDefinition(
            string id,
            string name,
            string title,
            string description,
            Color accent,
            params ActiveSkillDefinition[] skills)
        {
            Id = id;
            Name = name;
            Title = title;
            Description = description;
            Accent = accent;
            Skills = skills;
        }
    }

    public static class CharacterCatalog
    {
        public static readonly IReadOnlyList<CharacterDefinition> Characters = new[]
        {
            new CharacterDefinition(
                "knight",
                "骑士",
                "初始角色",
                "从三项主动技能中选择其一；技能按消耗的行动点持续，击杀敌人可延长持续时间。",
                new Color(0.95f, 0.67f, 0.22f),
                new ActiveSkillDefinition(
                    "full_firepower", "火力全开", "攻击行动连续结算两次，命中与伤害分别判定；持续 5 行动点，冷却 8 行动点。",
                    "nrcs_skill_full_firepower", 5, 8),
                new ActiveSkillDefinition(
                    "full_attack", "全力攻击", "同时用左右手各攻击一次，空手则以拳击判定；持续 5 行动点，冷却 8 行动点。",
                    "nrcs_skill_full_attack", 5, 8),
                new ActiveSkillDefinition(
                    "chaos_strike", "混沌打击", "短时间内武器命中敌人会触发随机效果，击败敌人增加技能持续时间。",
                    "nrcs_skill_chaos_strike", 5, 6))
            {
                PreviewKey = "nrcs_knight"
            },
            new CharacterDefinition(
                "rogue",
                "游侠",
                "突进 / 爆发",
                "用位移换取输出窗口的高机动角色；技能即时生效，冷却与次数按消耗的行动点换算。",
                new Color(0.52f, 0.82f, 0.62f),
                new ActiveSkillDefinition(
                    "rogue_roll", "翻滚", "3×3 内任选一格翻滚，免费移动，可斜向。本回合下次攻击暴击 +50%，敌人回合首次受击 50% 免疫（流血除外）。冷却 1 行动点。",
                    "nrcs_skill_rogue_roll", 0, 1, 0, 0, true),
                new ActiveSkillDefinition(
                    "rogue_iai", "居合斩", "选方向突进至多 4 格（可斜向），穿过路径敌人并各造成 8 点；终点有敌人时与其错位，将其强制移到身后。初始 4 次，每 4 行动点恢复 1 次。",
                    "nrcs_skill_rogue_iai", 0, 0, 0, 4, true, 4),
                new ActiveSkillDefinition(
                    "rogue_ground_blade", "地堂刀", "无敌 6 行动点：持续期间只能移动或再次点击结束，移动翻倍、八方向位移，撞人 3 点；结束回旋斩，伤害 = 持续 +3（上限 9）。",
                    "nrcs_skill_rogue_ground_blade", 6, 6, 0, 0, false, 0, true, true))
            {
                PreviewKey = "nrcs_rogue"
            },
            new CharacterDefinition(
                "mage",
                "法师",
                "元素 / 施法",
                "操控元素之力的远程施法者。一技能「奥术闪电」已实装，其余技能待实装。",
                new Color(0.55f, 0.45f, 0.85f),
                new ActiveSkillDefinition(
                    "mage_thunder", "奥术闪电",
                    "点击显示 7×7 打击范围，再次点击施法（隔墙可命中、房门阻挡），命中附加可叠加的感电并有 25% 概率眩晕，闪电链最多传导 4 次。不消耗行动点，冷却 4 行动点。",
                    "nrcs_skill_mage_thunder", 0, 4, 0, 0, true),
                new ActiveSkillDefinition("mage_skill2", "寒冰穿刺", "技能机制尚未设定。", "nrcs_skill_mage_ice"),
                new ActiveSkillDefinition("mage_skill3", "火焰飓风", "技能机制尚未设定。", "nrcs_skill_mage_fire"))
            {
                PreviewKey = "nrcs_mage"
            },
            new CharacterDefinition(
                "assassin",
                "刺客",
                "潜行 / 爆发",
                "以暗影为掩护的贴身杀手。一、三技能已实装，其余技能待实装。",
                new Color(0.58f, 0.4f, 0.72f),
                new ActiveSkillDefinition(
                    "assassin_shadow_blade", "暗影之刃",
                    "不消耗行动点，立即进入 8 行动点冷却。蓄势期间移动免费且距离翻倍，落点附近有敌人时自动索敌横扫 12 点（30% 暴击）。本回合内任何击杀都会刷新冷却，连击叠加伤害、暴击与范围。",
                    "nrcs_skill_assassin_shadow_blade", 0, 8, 0, 0, true),
                new ActiveSkillDefinition("assassin_clone", "分身术", "技能机制尚未设定。", "nrcs_skill_assassin_clone"),
                new ActiveSkillDefinition(
                    "assassin_shadow_step", "影遁",
                    "立即隐身 6 行动点：不被发现、不涨警觉，移动 +50%；攻击或交互破隐。隐身结束后本回合下次攻击伤害 ×150%、暴击率 +100%。冷却 4 行动点。",
                    "nrcs_skill_assassin_shadow_step", 6, 4))
            {
                PreviewKey = "nrcs_assassin"
            },
            // ── 占位角色（2026-12-16 批量注册，技能仅登记名称/图标，机制待实装）──
            // 立绘已接入：PreviewKey = nrcs_<id>，待机帧 nrcs_idle_<id>_00..07（选择界面与局内均会动）。
            // 技能数值全 0 → 点击只打「技能数值尚未设定」。
            new CharacterDefinition(
                "alchemist",
                "炼金术士",
                "炼金术士",
                "以毒气与药剂控场的炼金术士。一、二、三技能已实装。",
                new Color(0.45f, 0.8f, 0.45f),
                new ActiveSkillDefinition(
                    "alchemist_skill1", "毒气炸弹",
                    "选方向扇形投出 3 个毒瓶，落地生成 3×3 毒圈 6 行动点；圈内敌人每行动点掉血并升毒层（3/4/5）、受 80% 减速，紫毒传染绿毒。不耗行动点，冷却 4 行动点。",
                    "nrcs_skill_alchemist_skill1", 0, 4, 0, 0, true),
                new ActiveSkillDefinition(
                    "alchemist_skill2", "元素药剂",
                    "按充能一次投1~3瓶（每瓶耗1充能），顺序毒/火/冰；命中最近敌人爆炸生成元素圈与异常，命中异常可弹跳2次（7×7），均中异常则弹回，下次移动+2并返还1AP冷却。不耗AP，可存3次，每5AP回1次。",
                    "nrcs_skill_alchemist_skill2", 0, 0, 0, 3, true, 5),
                new ActiveSkillDefinition(
                    "alchemist_skill3", "蜜汁饮剂",
                    "不耗行动点，最多储存4次（每4行动点回1次）。点按消耗全部储存，在地面放置一瓶2×2蜜汁饮剂：瓶内分4层填4种随机分层色，每层抽1条食物词条，始终补充水分，价值为0。",
                    "nrcs_skill_alchemist_skill3", 0, 0, 0, 4, true, 4))
            {
                PreviewKey = "nrcs_alchemist"
            },
            new CharacterDefinition(
                "engineer",
                "工程师",
                "工程师",
                "以炮台与机械火力压制敌人的工程师。一技能「工程炮台」已实装，其余技能待实装。",
                new Color(0.95f, 0.7f, 0.3f),
                new ActiveSkillDefinition(
                    "engineer_skill1", "工程炮台",
                    "不耗行动点，冷却 7 行动点。脚下放置炮台（12 血，持续 10 行动点，最多 3 个），11×11 索敌；每行动点 6 发 2 伤子弹，攻击 2 行动点休息 1 行动点，每循环随机发射追踪导弹（4 伤，3×3 爆炸，12.5% 灼烧）；炮台可挡子弹。",
                    "nrcs_skill_engineer_skill1", 0, 7, 0, 0, true),
                new ActiveSkillDefinition("engineer_skill2", "机甲武装", "占位技能，机制尚未设定。", "nrcs_skill_engineer_skill2"),
                new ActiveSkillDefinition("engineer_skill3", "迎击炮台", "占位技能，机制尚未设定。", "nrcs_skill_engineer_skill3"))
            {
                PreviewKey = "nrcs_engineer"
            },
            new CharacterDefinition(
                "vampire",
                "吸血鬼",
                "吸血鬼",
                "以蝙蝠与血液作战的吸血鬼。一技能「蝙蝠突袭」已实装，其余技能待实装。",
                new Color(0.75f, 0.25f, 0.35f),
                new ActiveSkillDefinition(
                    "vampire_skill1", "蝙蝠突袭",
                    "0 AP，冷却 6 AP。召唤 10 只蝙蝠（11×11 均分索敌），每只 5 伤；目标已死算未攻击。每吸收 3 只完成攻击蝙蝠回 10 血（满血 +5 饥饿/水分），全未攻击无冷却。",
                    "nrcs_skill_vampire_skill1", 0, 6, 0, 0, true),
                new ActiveSkillDefinition("vampire_skill2", "不朽之躯", "占位技能，机制尚未设定。", "nrcs_skill_vampire_skill2"),
                new ActiveSkillDefinition("vampire_skill3", "异界旋涡", "占位技能，机制尚未设定。", "nrcs_skill_vampire_skill3"))
            {
                PreviewKey = "nrcs_vampire"
            },
            new CharacterDefinition(
                "paladin",
                "圣骑士",
                "圣骑士",
                "以圣光护盾自守的圣骑士。一技能「能量护盾」已实装，其余技能待实装。",
                new Color(0.95f, 0.85f, 0.4f),
                new ActiveSkillDefinition(
                    "paladin_skill1", "能量护盾",
                    "不耗行动点。展开 2×2 护盾跟随自身，持续 4 行动点，期间免疫伤害与新负面效果，结束冷却 10 行动点。护盾吸收伤害可升级，每级少 5% 冷却，最多 10 级。",
                    "nrcs_skill_paladin_skill1", 4, 10, 0, 0, false),
                new ActiveSkillDefinition("paladin_skill2", "爆裂飞盾", "占位技能，机制尚未设定。", "nrcs_skill_paladin_skill2"),
                new ActiveSkillDefinition("paladin_skill3", "神化", "占位技能，机制尚未设定。", "nrcs_skill_paladin_skill3"))
            {
                PreviewKey = "nrcs_paladin"
            },
            new CharacterDefinition(
                "elf",
                "精灵",
                "精灵",
                "以魔法弓守望森林的精灵。一技能「专注射击」已实装，其余技能待实装。",
                new Color(0.4f, 0.85f, 0.55f),
                new ActiveSkillDefinition(
                    "elf_skill1", "专注射击",
                    "不耗行动点。点按进入瞄准：藤蔓缠脚不能移动、可抵挡一次伤害，对无掩体敌人命中 100%，点格射魔法箭（8 伤、25% 暴击，命中爆 3×3 绿波各 4 伤），击杀立即刷新藤蔓。存 3 支每 5 行动点回 1 支，再点退出。",
                    "nrcs_skill_elf_skill1", 0, 0, 0, 3, true, 5),
                new ActiveSkillDefinition("elf_skill2", "箭雨", "占位技能，机制尚未设定。", "nrcs_skill_elf_skill2"),
                new ActiveSkillDefinition("elf_skill3", "守护精灵", "占位技能，机制尚未设定。", "nrcs_skill_elf_skill3"))
            {
                PreviewKey = "nrcs_elf"
            },
            new CharacterDefinition(
                "werewolf",
                "狼人",
                "狼人",
                "占位角色，技能机制尚未设定。一技能「狂化」、二技能「嗜血斩击」、三技能「吞噬」。",
                new Color(0.6f, 0.5f, 0.4f),
                new ActiveSkillDefinition("werewolf_skill1", "狂化", "占位技能，机制尚未设定。", "nrcs_skill_werewolf_skill1"),
                new ActiveSkillDefinition("werewolf_skill2", "嗜血斩击", "占位技能，机制尚未设定。", "nrcs_skill_werewolf_skill2"),
                new ActiveSkillDefinition("werewolf_skill3", "吞噬", "占位技能，机制尚未设定。", "nrcs_skill_werewolf_skill3"))
            {
                PreviewKey = "nrcs_werewolf"
            },
            new CharacterDefinition(
                "priest",
                "牧师",
                "牧师",
                "占位角色，技能机制尚未设定。一技能「恢复法阵」、二技能「祈祷」、三技能「月影之息」。",
                new Color(0.9f, 0.92f, 0.85f),
                new ActiveSkillDefinition("priest_skill1", "恢复法阵", "占位技能，机制尚未设定。", "nrcs_skill_priest_skill1"),
                new ActiveSkillDefinition("priest_skill2", "祈祷", "占位技能，机制尚未设定。", "nrcs_skill_priest_skill2"),
                new ActiveSkillDefinition("priest_skill3", "月影之息", "占位技能，机制尚未设定。", "nrcs_skill_priest_skill3"))
            {
                PreviewKey = "nrcs_priest"
            },
            new CharacterDefinition(
                "druid",
                "德鲁伊",
                "德鲁伊",
                "占位角色，技能机制尚未设定。一技能「霜烬狼袭」、二技能「剧毒藤蔓」、三技能「召唤巨熊」。",
                new Color(0.5f, 0.7f, 0.4f),
                new ActiveSkillDefinition("druid_skill1", "霜烬狼袭", "占位技能，机制尚未设定。", "nrcs_skill_druid_skill1"),
                new ActiveSkillDefinition("druid_skill2", "剧毒藤蔓", "占位技能，机制尚未设定。", "nrcs_skill_druid_skill2"),
                new ActiveSkillDefinition("druid_skill3", "召唤巨熊", "占位技能，机制尚未设定。", "nrcs_skill_druid_skill3"))
            {
                PreviewKey = "nrcs_druid"
            }
        };
    }

    public static class CharacterState
    {
        private static int _characterIndex;
        private static bool _loaded;
        private const string PreferencePrefix = "NightRunCharacterSkills.Selection.";
        private static readonly int[] SkillIndices = new int[CharacterCatalog.Characters.Count];

        public static CharacterDefinition SelectedCharacter => CharacterCatalog.Characters[_characterIndex];
        public static int SelectedCharacterIndex => _characterIndex;
        public static ActiveSkillDefinition SelectedSkill => SelectedCharacter.Skills[SkillIndices[_characterIndex]];
        public static bool UseCustomLook { get; private set; } = true;

        public static void EnsureLoaded()
        {
            if (_loaded)
                return;
            Load();
            _loaded = true;
        }

        private static void Load()
        {
            // ModHelper.ModData 只属于当前 run；角色/技能选择是用户偏好，
            // 用 PlayerPrefs 跨新档与游戏重启保存。角色存 ID，避免以后增删角色导致索引错位。
            string savedCharacter = PlayerPrefs.GetString(PreferencePrefix + "character", "");
            for (int i = 0; i < CharacterCatalog.Characters.Count; i++)
            {
                if (CharacterCatalog.Characters[i].Id == savedCharacter)
                {
                    _characterIndex = i;
                    break;
                }
            }

            for (int i = 0; i < CharacterCatalog.Characters.Count; i++)
            {
                CharacterDefinition character = CharacterCatalog.Characters[i];
                int savedSkill;
                if (int.TryParse(PlayerPrefs.GetString(PreferencePrefix + "skill." + character.Id, "0"), out savedSkill))
                    SkillIndices[i] = Mathf.Clamp(savedSkill, 0, character.Skills.Count - 1);
            }

            UseCustomLook = PlayerPrefs.GetString(PreferencePrefix + "use_custom_look", "1") != "0";
        }

        public static void ToggleCustomLook()
        {
            UseCustomLook = !UseCustomLook;
            PlayerPrefs.SetString(PreferencePrefix + "use_custom_look", UseCustomLook ? "1" : "0");
            PlayerPrefs.Save();
        }

        public static void StepCharacter(int direction)
        {
            int count = CharacterCatalog.Characters.Count;
            _characterIndex = ((_characterIndex + direction) % count + count) % count;
            PlayerPrefs.SetString(PreferencePrefix + "character", SelectedCharacter.Id);
            PlayerPrefs.Save();
        }

        public static void SelectSkill(int index)
        {
            SkillIndices[_characterIndex] = Mathf.Clamp(index, 0, SelectedCharacter.Skills.Count - 1);
            PlayerPrefs.SetString(PreferencePrefix + "skill." + SelectedCharacter.Id, SkillIndices[_characterIndex].ToString());
            PlayerPrefs.Save();
        }
    }
}
