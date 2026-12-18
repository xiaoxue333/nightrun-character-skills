using System;
using HarmonyLib;
using NightRun.Rules;
using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    [HarmonyPatch("NightRun.BattleView", "PlayerLook")]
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
                float width = ____cell;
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
    }
}
