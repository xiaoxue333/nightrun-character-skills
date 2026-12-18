using System;
using HarmonyLib;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    internal static class SkillHud
    {
        private const float RightSlotX = 1464f;
        private const float BadgeX = 30f;
        private const float BadgeY = 33f;
        private const float BadgeW = 24f;
        private const float BadgeH = 17f;
        private static CharacterButton _button;
        private static Image _icon;
        private static Image _badge;
        private static string _skillId;

        internal static void Refresh(RectTransform skillRoot, float rowY)
        {
            SkillRuntime.PollKills();
            if (skillRoot == null)
            {
                _button = null;
                return;
            }

            RectTransform parent = skillRoot.parent as RectTransform;
            if (parent == null)
                return;

            CharacterState.EnsureLoaded();
            ActiveSkillDefinition skill = CharacterState.SelectedSkill;
            if (_button != null && _skillId == skill.Id && _button.transform.parent == parent)
            {
                UpdateState(skill);
                return;
            }

            Close();
            _button = CharacterUi.Button(parent, RightSlotX, rowY, 56f, 52f, "技", 16f, false, true, () =>
            {
                if (SkillRuntime.TryActivate())
                    RefreshState();
            });
            _button.gameObject.name = "nrcs_selected_skill";
            _button.Accent = CharacterState.SelectedCharacter.Accent;
            _button.Apply();
            _icon = CharacterUi.DrawSkillIcon(_button.transform, skill, 3f, 1f, 50f, 50f);
            _badge = CharacterUi.Box(_button.transform, BadgeX, BadgeY, BadgeW, BadgeH, CharacterUi.PanelDark);
            _button.Label.rectTransform.pivot = new Vector2(0f, 1f);
            _button.Label.rectTransform.anchorMin = new Vector2(0f, 1f);
            _button.Label.rectTransform.anchorMax = new Vector2(0f, 1f);
            _button.Label.rectTransform.sizeDelta = new Vector2(BadgeW, BadgeH);
            _button.Label.rectTransform.anchoredPosition = new Vector2(BadgeX, -BadgeY);
            _button.Label.fontSize = 13f;
            _button.Label.transform.SetAsLastSibling();
            _skillId = skill.Id;
            UpdateState(skill);
            ModEntry.Log("局内技能 HUD 已创建：" + CharacterState.SelectedCharacter.Name + " / " + skill.Name);
        }

        private static void RefreshState()
        {
            CharacterState.EnsureLoaded();
            UpdateState(CharacterState.SelectedSkill);
        }

        private static void UpdateState(ActiveSkillDefinition skill)
        {
            if (_button == null || skill == null)
                return;

            Color accent = CharacterState.SelectedCharacter.Accent;
            bool active = SkillRuntime.IsActive(skill.Id);
            int cooldown = SkillRuntime.CooldownRemaining(skill.Id);
            int charges = SkillRuntime.ChargesRemaining(skill);
            bool exhausted = skill.Charges > 0 && charges <= 0;
            _button.Accent = accent;
            _button.Apply();

            Color edge = active ? Color.Lerp(accent, Color.white, 0.35f) : cooldown > 0 || exhausted ? CharacterUi.CyanDim : accent;
            if (_button.Border != null)
            {
                foreach (Image image in _button.Border)
                {
                    if (image != null)
                        image.color = edge;
                }
            }
            if (_icon != null)
                _icon.color = new Color(1f, 1f, 1f, (cooldown > 0 || exhausted) && !active ? 0.42f : 1f);

            if (_button.Label == null)
                return;
            if (active)
            {
                _button.Label.text = SkillRuntime.ActiveRemaining.ToString();
                _button.Label.color = Color.white;
                if (_badge != null)
                    _badge.color = accent;
            }
            else if (cooldown > 0)
            {
                _button.Label.text = cooldown.ToString();
                _button.Label.color = CharacterUi.CyanDim;
                if (_badge != null)
                    _badge.color = CharacterUi.PanelDark;
            }
            else if (skill.Charges > 0)
            {
                _button.Label.text = Math.Max(0, charges).ToString();
                _button.Label.color = exhausted ? CharacterUi.CyanDim : accent;
                if (_badge != null)
                    _badge.color = CharacterUi.PanelDark;
            }
            else
            {
                _button.Label.text = "技";
                _button.Label.color = accent;
                if (_badge != null)
                    _badge.color = CharacterUi.PanelDark;
            }
        }

        internal static void Close()
        {
            if (_button != null)
                UnityEngine.Object.Destroy(_button.gameObject);
            _button = null;
            _icon = null;
            _badge = null;
            _skillId = null;
        }
    }

    [HarmonyPatch("NightRun.BattleView", "SkillReserveW")]
    internal static class SkillHudReservePatch
    {
        private static void Postfix(ref float __result)
        {
            __result += 64f;
        }
    }

    [HarmonyPatch("NightRun.BattleView", "DrawSkillButtons")]
    internal static class SkillHudDrawPatch
    {
        private static void Postfix(RectTransform ____skillRoot, float ____barRowY, Battle ____b)
        {
            try
            {
                if (____b != null)
                    SkillRuntime.Enter(____b);
                SkillHud.Refresh(____skillRoot, ____barRowY);
            }
            catch (Exception ex)
            {
                ModEntry.Log("刷新局内技能 HUD 失败：" + ex);
                SkillHud.Close();
            }
        }
    }
}
