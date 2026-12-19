using System;
using System.Reflection;
using TMPro;
using UnityEngine;

namespace NightRunCharacterSkills
{
    internal static class CharacterWindow
    {
        private const float LeftWidth = 734f;
        private const float RightX = 750f;
        private const float RightWidth = 342f;

        private static GameObject _holder;
        private static RectTransform _window;

        internal static bool IsOpen => _holder != null;

        internal static bool Open()
        {
            CharacterState.EnsureLoaded();
            Close();
            Draw();
            return _holder != null;
        }

        internal static void Close()
        {
            if (_holder != null)
                UnityEngine.Object.Destroy(_holder);
            _holder = null;
            _window = null;
        }

        private static void QueueRedraw()
        {
            ModHelper.Delay(ModEntry.ModId, 0.02f, () =>
            {
                if (_holder != null)
                    Draw();
            });
        }

        private static void Draw()
        {
            Close();
            RectTransform layer = CharacterUi.Layer("nightrun_character_skills", out _holder);
            if (layer == null)
                return;

            _window = CharacterUi.Window(layer, "角色  /  CHARACTER");
            CharacterDefinition character = CharacterState.SelectedCharacter;

            Text(_window, 8f, 54f, 690f, 34f, 18f, (TextAlignmentOptions)513, CharacterUi.White,
                character.Name + "  /  " + character.Title, false);
            Text(_window, 710f, 54f, 382f, 34f, 14f, (TextAlignmentOptions)516, CharacterUi.Dim,
                "选择角色与一项主动技能", false);

            DrawSkills(character);
            DrawPreview(character);
            CharacterUi.Button(_window, 8f, 608f, 140f, 36f, "外观", 15f, false, true, OpenNativeLook);
            CharacterUi.Button(_window, 156f, 608f, 232f, 36f,
                "启用自己外观：" + (CharacterState.UseCustomLook ? "开" : "关"), 14f,
                CharacterState.UseCustomLook, true, () =>
                {
                    CharacterState.ToggleCustomLook();
                    QueueRedraw();
                });
            CharacterUi.Button(_window, 892f, 608f, 200f, 36f, "关闭", 15f, false, true, Close);
        }

        private static MethodInfo _lookOpenMethod;
        private static MethodInfo _setShownMethod;
        private static MethodInfo _showBoardMethod;
        private static PropertyInfo _activeProperty;
        private static FieldInfo _routeField;

        private static void OpenNativeLook()
        {
            try
            {
                // 不能调用 RunSession.OpenLook：它被本模组的 Prefix 拦截会回到角色窗口。
                // 这里直接打开原生 LookWindow，并复刻 OpenLook 的目标板显隐逻辑。
                Close();
                if (_lookOpenMethod == null)
                    _lookOpenMethod = typeof(NightRun.LookWindow).GetMethod("Open", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_setShownMethod == null)
                    _setShownMethod = typeof(NightRun.TargetBoard).GetMethod("SetShown", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_showBoardMethod == null)
                    _showBoardMethod = typeof(NightRun.RunSession).GetMethod("ShowBoard", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_activeProperty == null)
                    _activeProperty = typeof(NightRun.RunSession).GetProperty("Active", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_routeField == null)
                    _routeField = typeof(NightRun.RunSession).GetField("_route", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_lookOpenMethod == null || _setShownMethod == null)
                {
                    ModEntry.Log("打开外观窗口失败：找不到原生方法。");
                    return;
                }

                bool opened = (bool)_lookOpenMethod.Invoke(null, new object[] { (Action)OnNativeLookClosed });
                if (!opened)
                {
                    ModEntry.Log("打开外观窗口失败：原生 LookWindow.Open 返回 false。");
                    return;
                }
                _setShownMethod.Invoke(null, new object[] { false });
            }
            catch (Exception ex)
            {
                ModEntry.Log("打开外观窗口失败：" + ex);
            }
        }

        private static void OnNativeLookClosed()
        {
            try
            {
                bool active = _activeProperty != null && (bool)_activeProperty.GetValue(null);
                bool noRoute = _routeField == null || _routeField.GetValue(null) == null;
                if (!active || !noRoute)
                    return;
                _setShownMethod.Invoke(null, new object[] { true });
                if (_showBoardMethod != null)
                    _showBoardMethod.Invoke(null, null);
            }
            catch (Exception ex)
            {
                ModEntry.Log("关闭外观窗口后恢复目标板失败：" + ex);
            }
        }

        private static void DrawSkills(CharacterDefinition character)
        {
            float y = CharacterUi.Section(_window, 8f, 96f, LeftWidth, 504f, "主动技能");
            Text(_window, 24f, y, 702f, 38f, 14f, (TextAlignmentOptions)513,
                CharacterUi.Dim, character.Description, true);
            y += 44f;

            bool compact = character.Skills.Count >= 3;
            float cardHeight = compact ? 88f : 104f;
            float gap = compact ? 6f : 10f;
            for (int i = 0; i < character.Skills.Count; i++)
            {
                DrawSkill(character, i, 24f, y, 702f, cardHeight, compact);
                y += cardHeight + gap;
            }

            float configY = compact ? 462f : 452f;
            CharacterUi.Box(_window, 24f, configY, 702f, 40f, CharacterUi.PanelDark);
            Text(_window, 38f, configY, 674f, 40f, 15f, (TextAlignmentOptions)513,
                character.Accent, "当前配置  /  " + character.Name + " · " + CharacterState.SelectedSkill.Name, false);
            Text(_window, 24f, configY + 50f, 702f, 44f, 13f, (TextAlignmentOptions)513,
                CharacterUi.Warn, "冷却与次数按行动点推进。", true);
        }

        private static void DrawSkill(CharacterDefinition character, int index, float x, float y, float w, float h, bool compact)
        {
            ActiveSkillDefinition skill = character.Skills[index];
            bool selected = CharacterState.SelectedSkill.Id == skill.Id;
            CharacterButton button = CharacterUi.Button(_window, x, y, w, h, "", 16f, selected, true, () =>
            {
                CharacterState.SelectSkill(index);
                QueueRedraw();
            });
            button.Accent = character.Accent;
            button.Apply();
            Transform row = button.transform;

            CharacterUi.Frame(row, 0f, 0f, w, h, 2f, selected ? character.Accent : CharacterUi.CyanDim);
            bool hasIcon = !string.IsNullOrEmpty(skill.IconKey);
            float contentX = 16f;
            if (hasIcon)
            {
                CharacterUi.Box(row, 10f, 10f, 68f, 68f, CharacterUi.PanelDark);
                CharacterUi.DrawSkillIcon(row, skill, 12f, 12f, 64f, 64f);
                CharacterUi.Frame(row, 10f, 10f, 68f, 68f, 1f,
                    selected ? character.Accent : CharacterUi.CyanDim);
                contentX = 88f;
            }

            float nameY = compact ? 7f : 9f;
            Text(row, contentX, nameY, w - contentX - 214f, 30f, compact ? 18f : 20f, (TextAlignmentOptions)513,
                selected ? character.Accent : CharacterUi.White, skill.Name, false);
            Text(row, w - 206f, nameY, 190f, 30f, 13f, (TextAlignmentOptions)516,
                selected ? character.Accent : CharacterUi.Dim, selected ? "当前选择" : "点击选择", false);
            Text(row, contentX, compact ? 40f : 43f, w - contentX - 16f, compact ? 34f : 38f,
                compact ? 13f : 14f, (TextAlignmentOptions)513, CharacterUi.Dim, skill.Description, true);
            if (!compact)
            {
                Text(row, contentX, h - 22f, w - contentX - 16f, 18f, 11f, (TextAlignmentOptions)513,
                    CharacterUi.Dim, "ACTIVE  /  冷却待定", false);
            }
        }

        private static void DrawPreview(CharacterDefinition character)
        {
            bool hasCustomPreview = !string.IsNullOrEmpty(character.PreviewKey);
            float y = CharacterUi.Section(_window, RightX, 96f, RightWidth, 504f, "人物预览");
            CharacterUi.Box(_window, RightX + 8f, y, 326f, 258f, CharacterUi.MapBg);
            CharacterUi.Frame(_window, RightX + 8f, y, 326f, 258f, 2f, character.Accent);
            Text(_window, RightX + 18f, y + 8f, 306f, 24f, 12f, (TextAlignmentOptions)513,
                CharacterUi.Dim, hasCustomPreview ? "PREVIEW  /  " + character.Name : "PREVIEW  /  占位预览", false);
            CharacterUi.Box(_window, RightX + 99f, y + 219f, 144f, 18.72f,
                new Color(0.04f, 0.03f, 0.06f, 0.35f));
            if (!CharacterUi.DrawCharacterPreview(_window, character, RightX + 83f, y + 39f, 176f))
            {
                Text(_window, RightX + 58f, y + 90f, 226f, 90f, 20f, (TextAlignmentOptions)514,
                    CharacterUi.Dim, "角色素材\n待补充", true);
            }

            Text(_window, RightX + 8f, 406f, 326f, 38f, 24f, (TextAlignmentOptions)514,
                character.Accent, character.Name, false);
            Text(_window, RightX + 20f, 444f, 302f, 46f, 14f, (TextAlignmentOptions)513,
                CharacterUi.Dim, hasCustomPreview ? character.Title + " · 角色素材已接入" : character.Title + " · 角色素材待替换", true);

            CharacterUi.Button(_window, RightX + 8f, 500f, 48f, 38f, "<", 18f, false, true, () =>
            {
                CharacterState.StepCharacter(-1);
                QueueRedraw();
            });
            Text(_window, RightX + 56f, 500f, 230f, 38f, 16f, (TextAlignmentOptions)514,
                CharacterUi.White,
                (CharacterState.SelectedCharacterIndex + 1).ToString("00") + " / " + CharacterCatalog.Characters.Count.ToString("00"), false);
            CharacterUi.Button(_window, RightX + 286f, 500f, 48f, 38f, ">", 18f, false, true, () =>
            {
                CharacterState.StepCharacter(1);
                QueueRedraw();
            });
            Text(_window, RightX + 12f, 548f, 318f, 34f, 13f, (TextAlignmentOptions)514,
                CharacterUi.Dim, "已选技能：" + CharacterState.SelectedSkill.Name, false);
        }

        private static void Text(
            Transform parent,
            float x,
            float y,
            float w,
            float h,
            float size,
            TextAlignmentOptions alignment,
            Color color,
            string text,
            bool wrapping)
        {
            TextMeshProUGUI label = CharacterUi.Text(parent, x, y, w, h, size, alignment, color, text);
            label.enableWordWrapping = wrapping;
        }
    }
}
