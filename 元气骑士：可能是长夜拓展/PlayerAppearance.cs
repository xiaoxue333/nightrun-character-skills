using System;
using System.Reflection;
using HarmonyLib;
using NightRun;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    internal static class PlayerAppearancePatch
    {
        private static bool Prefix(
            RectTransform layer,
            Unit u,
            float px,
            float py,
            bool flip,
            bool down,
            ref bool __result,
            float ____cell)
        {
            if (u != null)
                BurnEffects.Draw(layer, u, px, py, ____cell);

            if (down)
                return true;

            // 地堂刀持续期间只画滚动动画，不再叠一层站立立绘。
            // 动画直接画在单位盒子 layer 上：与立绘同层，每帧随 UnitBox 一起被清空重画，
            // 且继承原版挂在单位盒子上的移动插值（Motion），主体平移时 gif 会一起跟随。
            // 抑制立绘与绘制动画放在同一帧内原子完成，避免激活/停止瞬间出现立绘残留或丢失。
            if (RogueSkills.GroundBladeActive)
            {
                Battle battle = SkillRuntime.CurrentBattle;
                if (battle != null && battle.Player != null && u != null && u.Id == battle.Player.Id)
                {
                    RogueSkills.DrawGroundBladeAnim(layer, px, py, ____cell);
                    __result = true;
                    return false;
                }
            }

            // 翻滚移动插值期间画翻滚动作 gif 替换立绘，跟随主体平滑位移。
            if (RogueSkills.RollAnimActive)
            {
                Battle battle = SkillRuntime.CurrentBattle;
                if (battle != null && battle.Player != null && u != null && u.Id == battle.Player.Id)
                {
                    RogueSkills.DrawRollAnim(layer, px, py, ____cell, flip);
                    __result = true;
                    return false;
                }
            }

            // 居合斩由剑光 gif 接管演出：站立立绘立即隐藏，gif 播完后在终点恢复。
            if (RogueSkills.IaiAnimActive)
            {
                Battle battle = SkillRuntime.CurrentBattle;
                if (battle != null && battle.Player != null && u != null && u.Id == battle.Player.Id)
                {
                    __result = true;
                    return false;
                }
            }

            try
            {
                // 原生「外观」自定义皮肤：玩家改过外观后，局内优先画原生外观棋子（所有角色通用）。
                if (TryDrawCustomLook(layer, u, px, py, flip, ____cell))
                {
                    __result = true;
                    return false;
                }

                CharacterState.EnsureLoaded();
                CharacterDefinition character = CharacterState.SelectedCharacter;
                if (string.IsNullOrEmpty(character.PreviewKey))
                    return true;

                // 待机常动 gif 替换静态立绘：游侠试点通过后推广到骑士、法师。
                if (character.Id == "rogue")
                {
                    RogueSkills.DrawIdleRogue(layer, px, py, ____cell, flip);
                    __result = true;
                    return false;
                }
                if (character.Id == "knight")
                {
                    RogueSkills.DrawIdleKnight(layer, px, py, ____cell, flip);
                    __result = true;
                    return false;
                }
                if (character.Id == "mage")
                {
                    // 施法动作优先级高于待机 gif：点技能后到动作播完都画施法帧。
                    if (RogueSkills.MageCastActive)
                        RogueSkills.DrawMageCast(layer, px, py, ____cell, flip);
                    else
                        RogueSkills.DrawIdleMage(layer, px, py, ____cell, flip);
                    __result = true;
                    return false;
                }

                if (character.Id == "assassin")
                {
                    RogueSkills.DrawIdleAssassin(layer, px, py, ____cell, flip);
                    __result = true;
                    return false;
                }

                // 精灵「专注射击」瞄准状态：待机立绘 + 手上的魔法弓。
                if (character.Id == "elf" && ElfSkills.Aiming)
                {
                    ElfSkills.DrawAimLook(layer, px, py, ____cell, flip, character.PreviewKey);
                    __result = true;
                    return false;
                }

                // 通用待机：其余角色只要提供了 nrcs_idle_<id>_00..07，就在局内播放待机动画。
                Sprite[] idleFrames = IdleFrames.Get(character.Id);
                if (idleFrames != null && idleFrames[0] != null)
                {
                    RogueSkills.DrawIdleGeneric(layer, px, py, ____cell, flip, character.Id, idleFrames);
                    __result = true;
                    return false;
                }

                Sprite sprite = CharacterUi.LoadSprite(ModEntry.ModId + ":" + character.PreviewKey);
                if (sprite == null)
                    return true;

                // 恢复调整前的局内尺寸：宽度沿用一格，高度按各角色素材的原始宽高比计算。
                // 骑士与游侠均水平居中、脚底对齐，不修改原图，也不影响角色选择预览。
                float width = RogueSkills.PortraitWidth(____cell);
                float height = width * (sprite.rect.height / sprite.rect.width);
                float x = px + (____cell - width) * 0.5f;
                float y = py + ____cell - height;
                Image image = CharacterUi.Box(layer, x, y, width, height, Color.white);
                image.gameObject.name = "nrcs_battle_" + character.Id;
                image.sprite = sprite;

                if (flip)
                {
                    RectTransform rect = image.rectTransform;
                    rect.pivot = new Vector2(0.5f, 1f);
                    rect.anchoredPosition = new Vector2(x + width / 2f, -y);
                    rect.localScale = new Vector3(-1f, 1f, 1f);
                }

                __result = true;
                return false;
            }
            catch (Exception ex)
            {
                ModEntry.Log("替换局内角色外观失败：" + ex.Message);
                return true;
            }
        }

        private static MethodInfo _handItemMethod;
        private static Func<int, GameItem> _handItem;
        private static FieldInfo _ambientField;
        private static FieldInfo _spriteBalanceField;
        private static MethodInfo _drawTokenMethod;
        private static PropertyInfo _lookCurrentProperty;
        private static FieldInfo _lookModeField;
        private static FieldInfo _lookBodyField;
        private static FieldInfo _lookSkinField;
        private static FieldInfo _lookHairField;
        private static FieldInfo _lookHairColorField;
        private static FieldInfo _lookShirtField;
        private static FieldInfo _lookPantsField;
        private static MethodInfo _tokenForMethod;
        private static FieldInfo _tokenSpriteField;
        private static FieldInfo _tokenMadeField;

        private static bool EnsureLookReflection()
        {
            if (_handItemMethod == null)
                _handItemMethod = typeof(RunSession).GetMethod("HandItem", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (_handItem == null && _handItemMethod != null)
                _handItem = (Func<int, GameItem>)Delegate.CreateDelegate(typeof(Func<int, GameItem>), _handItemMethod);
            if (_ambientField == null)
                _ambientField = typeof(BattleView).GetField("Ambient", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (_spriteBalanceField == null)
                _spriteBalanceField = typeof(BattleView).GetField("SpriteBalance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (_drawTokenMethod == null)
                _drawTokenMethod = typeof(LookWindow).GetMethod("DrawToken", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookCurrentProperty == null)
                _lookCurrentProperty = typeof(Looks).GetProperty("Current", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Type choiceType = typeof(LookChoice);
            if (_lookModeField == null)
                _lookModeField = choiceType.GetField("Mode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookBodyField == null)
                _lookBodyField = choiceType.GetField("Body", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookSkinField == null)
                _lookSkinField = choiceType.GetField("Skin", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookHairField == null)
                _lookHairField = choiceType.GetField("Hair", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookHairColorField == null)
                _lookHairColorField = choiceType.GetField("HairColor", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookShirtField == null)
                _lookShirtField = choiceType.GetField("Shirt", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_lookPantsField == null)
                _lookPantsField = choiceType.GetField("Pants", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_tokenForMethod == null)
                _tokenForMethod = typeof(Looks).GetMethod("TokenFor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Type tokenType = typeof(LookToken);
            if (_tokenSpriteField == null)
                _tokenSpriteField = tokenType.GetField("Sprite", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_tokenMadeField == null)
                _tokenMadeField = tokenType.GetField("Made", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return _handItem != null && _ambientField != null && _spriteBalanceField != null && _drawTokenMethod != null
                && _lookCurrentProperty != null && _lookModeField != null && _lookBodyField != null && _lookSkinField != null
                && _lookHairField != null && _lookHairColorField != null && _lookShirtField != null && _lookPantsField != null
                && _tokenForMethod != null && _tokenSpriteField != null && _tokenMadeField != null;
        }

        private static bool TryDrawCustomLook(RectTransform layer, Unit u, float px, float py, bool flip, float cell)
        {
            try
            {
                CharacterState.EnsureLoaded();
                if (!CharacterState.UseCustomLook)
                    return false;

                // 仅当玩家把原生外观改成非默认（改部件/颜色或上传图片）且开关开启时才替换。
                // Looks / LookChoice / LookToken 等在运行时是 internal，全部反射读取。
                if (!EnsureLookReflection())
                    return false;
                object look = _lookCurrentProperty.GetValue(null);
                if (look == null || IsDefaultLook(look))
                    return false;

                object token = _tokenForMethod.Invoke(null, new object[] { u.Hands, _handItem, false });
                if (token == null)
                    return false;
                Sprite sprite = (Sprite)_tokenSpriteField.GetValue(token);
                if (sprite == null)
                    return false;

                Color ambient = (Color)_ambientField.GetValue(null);
                Color balance = (Color)_spriteBalanceField.GetValue(null);
                bool made = (bool)_tokenMadeField.GetValue(token);
                Color tint = made ? (balance * ambient) : ambient;
                if (AssassinSkills.StealthActive)
                    tint.a *= AssassinSkills.StealthPortraitAlpha;
                _drawTokenMethod.Invoke(null, new object[] { layer, token, px, py, cell, flip, tint });
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("绘制自定义外观失败：" + ex.Message);
                return false;
            }
        }

        private static bool IsDefaultLook(object look)
        {
            string mode = (string)_lookModeField.GetValue(look);
            string body = (string)_lookBodyField.GetValue(look);
            int skin = (int)_lookSkinField.GetValue(look);
            string hair = (string)_lookHairField.GetValue(look);
            int hairColor = (int)_lookHairColorField.GetValue(look);
            int shirt = (int)_lookShirtField.GetValue(look);
            int pants = (int)_lookPantsField.GetValue(look);
            return mode != "upload" && body == "m" && skin == 0 && hair == "0"
                && hairColor == 0 && shirt == 0 && pants == 1;
        }
    }
}
