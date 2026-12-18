using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    internal static class CharacterUi
    {
        internal static readonly Color Ink = new Color(0.93f, 0.9f, 0.84f);
        internal static readonly Color Dim = new Color(0.62f, 0.58f, 0.55f);
        internal static readonly Color Panel = new Color(0.192f, 0.165f, 0.227f);
        internal static readonly Color PanelLight = new Color(0.262f, 0.231f, 0.31f);
        internal static readonly Color PanelDark = new Color(0.137f, 0.118f, 0.165f);
        internal static readonly Color Cyan = new Color(0.541f, 0.749f, 0.733f);
        internal static readonly Color CyanDim = new Color(0.3f, 0.37f, 0.4f);
        internal static readonly Color Warn = new Color(0.9f, 0.76f, 0.3f);
        internal static readonly Color WinBg = new Color(35f / 255f, 31f / 255f, 46f / 255f);
        internal static readonly Color TitleBar = PanelLight;
        internal static readonly Color SecBg = new Color(42f / 255f, 34f / 255f, 53f / 255f);
        internal static readonly Color SecHead = new Color(58f / 255f, 51f / 255f, 67f / 255f);
        internal static readonly Color White = new Color(225f / 255f, 222f / 255f, 230f / 255f);
        internal static readonly Color MapBg = new Color(41f / 255f, 35f / 255f, 52f / 255f);

        private static TMP_FontAsset _font;
        private static bool _fontTried;
        private static RectTransform _host;

        internal static RectTransform Layer(string name, out GameObject holder)
        {
            EnsureFont();
            RectTransform host = Host();
            if (host == null)
            {
                holder = null;
                return null;
            }

            holder = new GameObject(name, typeof(RectTransform));
            RectTransform root = (RectTransform)holder.transform;
            root.SetParent(host, false);
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.offsetMin = Vector2.zero;
            root.offsetMax = Vector2.zero;
            root.SetAsLastSibling();

            Image blocker = holder.AddComponent<Image>();
            blocker.color = new Color(0f, 0f, 0f, 0.12f);
            blocker.raycastTarget = true;

            RectTransform design = new GameObject("design", typeof(RectTransform)).transform as RectTransform;
            design.SetParent(root, false);
            design.pivot = new Vector2(0.5f, 0.5f);
            design.anchorMin = new Vector2(0.5f, 0.5f);
            design.anchorMax = new Vector2(0.5f, 0.5f);
            design.sizeDelta = new Vector2(1920f, 1080f);
            return design;
        }

        internal static RectTransform Window(Transform parent, string title)
        {
            RectTransform window = Rect(parent, "character_select", 410f, 214f, 1100f, 652f);
            Image background = window.gameObject.AddComponent<Image>();
            background.color = WinBg;
            background.raycastTarget = true;
            Box(window, 8f, 8f, 1084f, 40f, TitleBar);
            Text(window, 18f, 12f, 1064f, 30f, 16f, (TextAlignmentOptions)513, Ink, title).enableWordWrapping = false;
            Frame(window, 0f, 0f, 1100f, 652f, 2f, Cyan);
            return window;
        }

        internal static float Section(Transform parent, float x, float y, float w, float h, string title)
        {
            Box(parent, x, y, w, h, SecBg);
            Box(parent, x, y, w, 32f, SecHead);
            Text(parent, x + 8f, y, w - 16f, 32f, 16f, (TextAlignmentOptions)514, White, title).enableWordWrapping = false;
            return y + 40f;
        }

        internal static Image Box(Transform parent, float x, float y, float w, float h, Color color, bool raycast = false)
        {
            Image image = Rect(parent, "box", x, y, w, h).gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = raycast;
            return image;
        }

        internal static Image[] Frame(Transform parent, float x, float y, float w, float h, float thickness, Color color)
        {
            return new[]
            {
                Box(parent, x, y, w, thickness, color),
                Box(parent, x, y + h - thickness, w, thickness, color),
                Box(parent, x, y + thickness, thickness, h - 2f * thickness, color),
                Box(parent, x + w - thickness, y + thickness, thickness, h - 2f * thickness, color)
            };
        }

        internal static TextMeshProUGUI Text(
            Transform parent,
            float x,
            float y,
            float w,
            float h,
            float size,
            TextAlignmentOptions alignment,
            Color color,
            string text)
        {
            TextMeshProUGUI label = Rect(parent, "text", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
            EnsureFont();
            if (_font != null)
                label.font = _font;
            label.fontSize = size;
            label.alignment = alignment;
            label.color = color;
            label.raycastTarget = false;
            label.enableWordWrapping = true;
            label.overflowMode = TextOverflowModes.Overflow;
            label.text = text;
            return label;
        }

        internal static CharacterButton Button(
            Transform parent,
            float x,
            float y,
            float w,
            float h,
            string label,
            float size,
            bool primary,
            bool usable,
            Action onClick)
        {
            Image image = Box(parent, x, y, w, h, PanelLight, true);
            CharacterButton button = image.gameObject.AddComponent<CharacterButton>();
            button.Bg = image;
            button.Border = Frame(image.transform, 0f, 0f, w, h, 2f, Cyan);
            button.Label = Text(image.transform, 4f, 0f, w - 8f, h, size, (TextAlignmentOptions)514, Ink, label);
            button.OnClick = onClick;
            button.Usable = usable;
            button.Primary = primary;
            button.Apply();
            return button;
        }

        internal static bool DrawCharacterPreview(Transform parent, CharacterDefinition character, float x, float y, float cell)
        {
            // 优先播放待机 gif：骑士/游侠/法师均已接入 nrcs_idle_<id>_00..07。
            Sprite[] frames = IdleFrames.Get(character.Id);
            if (frames != null && frames[0] != null)
            {
                Sprite first = frames[0];
                first.texture.filterMode = FilterMode.Point;
                first.texture.Apply(false, false);
                float height = cell * first.rect.height / first.rect.width;
                Image image = Box(parent, x, y + cell - height, cell, height, Color.white);
                image.preserveAspect = true;
                image.raycastTarget = false;
                IdlePreviewAnimator.Attach(image, frames, IdleFrames.Fps);
                return true;
            }

            // 回退：静态预览（原版 nr_player 或角色 PreviewKey）。
            bool custom = !string.IsNullOrEmpty(character.PreviewKey);
            string key = custom ? ModEntry.ModId + ":" + character.PreviewKey : "nightrun:nr_player";
            Sprite sprite = LoadSprite(key);
            if (sprite == null)
                return false;

            if (custom)
            {
                sprite.texture.filterMode = FilterMode.Point;
                sprite.texture.Apply(false, false);
            }

            float h = cell * sprite.rect.height / sprite.rect.width;
            Image img = Box(parent, x, y + cell - h, cell, h, Color.white);
            img.sprite = sprite;
            return true;
        }

        internal static Image DrawSkillIcon(Transform parent, ActiveSkillDefinition skill, float x, float y, float w, float h)
        {
            if (string.IsNullOrEmpty(skill.IconKey))
                return null;
            Sprite sprite = LoadSprite(ModEntry.ModId + ":" + skill.IconKey);
            if (sprite == null)
                return null;

            Image image = Box(parent, x, y, w, h, Color.white);
            image.sprite = sprite;
            image.preserveAspect = true;
            return image;
        }

        internal static Sprite LoadSprite(string key)
        {
            try
            {
                return CustomUIManager.Instance != null ? CustomUIManager.Instance.GetSprite(key, true) : null;
            }
            catch (Exception ex)
            {
                ModEntry.Log("读取贴图 " + key + " 失败：" + ex.Message);
                return null;
            }
        }

        private static RectTransform Rect(Transform parent, string name, float x, float y, float w, float h)
        {
            RectTransform rect = new GameObject(name, typeof(RectTransform)).transform as RectTransform;
            rect.SetParent(parent, false);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.sizeDelta = new Vector2(w, h);
            rect.anchoredPosition = new Vector2(x, -y);
            return rect;
        }

        private static void EnsureFont()
        {
            if (_font != null || _fontTried || CustomUIManager.Instance == null)
                return;
            _fontTried = true;

            const string probeId = "nightrun_character_skills_font";
            CustomUIBuilder builder = CustomUIManager.Window(probeId, " ", "overlay");
            builder.SetSize(60f, 60f);
            builder.AddLabel(" ", "nrcs_font");
            builder.SetPosition(new Vector2(-5000f, 0f));
            CustomUIWindow window = builder.Show();
            CustomUIElement element = window.Get("nrcs_font");
            if (element != null && element.text != null)
                _font = element.text.font;
            CustomUIManager.Instance.CloseWindow(probeId);
        }

        private static RectTransform Host()
        {
            if (_host != null)
                return _host;

            Canvas canvas = FindCanvas();
            if (canvas == null)
                return null;

            RectTransform canvasRect = (RectTransform)canvas.transform;
            float scale = canvasRect.rect.height > 1f ? canvasRect.rect.height / 1080f : 1f;
            _host = new GameObject("nightrun_character_skills_host", typeof(RectTransform)).transform as RectTransform;
            _host.SetParent(canvas.transform, false);
            _host.pivot = new Vector2(0.5f, 0.5f);
            _host.anchorMin = new Vector2(0.5f, 0.5f);
            _host.anchorMax = new Vector2(0.5f, 0.5f);
            _host.sizeDelta = new Vector2(1920f, 1080f);
            _host.localScale = new Vector3(scale, scale, 1f);
            _host.SetAsLastSibling();
            return _host;
        }

        private static Canvas FindCanvas()
        {
            PixelWindow afterhour = EmporiumEntry.Instance != null ? EmporiumEntry.Instance.afterhourWindow : null;
            Canvas canvas = afterhour != null ? afterhour.rectTransform.GetComponentInParent<Canvas>(true) : null;
            if (Usable(canvas))
                return canvas.rootCanvas;

            canvas = RenderHandler.current != null ? RenderHandler.current.windowUICanvas : null;
            if (Usable(canvas))
                return canvas.rootCanvas;

            if (CustomUIManager.Instance != null)
            {
                RectTransform overlay = CustomUIManager.Instance.GetLayerRoot("overlay");
                canvas = overlay != null ? overlay.GetComponentInParent<Canvas>(true) : null;
                if (Usable(canvas))
                    return canvas.rootCanvas;
            }
            return null;
        }

        private static bool Usable(Canvas canvas)
        {
            if (canvas == null)
                return false;
            canvas = canvas.rootCanvas;
            return ((RectTransform)canvas.transform).rect.height >= 1f && canvas.GetComponent<GraphicRaycaster>() != null;
        }
    }

    internal sealed class CharacterButton : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        internal Image Bg;
        internal TextMeshProUGUI Label;
        internal Image[] Border;
        internal Action OnClick;
        internal bool Usable;
        internal bool Primary;
        internal Color Accent = CharacterUi.Cyan;

        private bool _down;
        private bool _hover;
        private static float _lastClick = -1f;

        internal void Apply()
        {
            if (Bg == null)
                return;

            Color color = !Usable ? CharacterUi.PanelDark : Primary ? Color.Lerp(CharacterUi.Panel, Accent, 0.28f) : CharacterUi.Panel;
            if (_down)
                color = Color.Lerp(color, Color.black, 0.45f);
            else if (_hover)
                color = Color.Lerp(color, Color.white, 0.18f);
            Bg.color = color;

            if (Border != null)
            {
                foreach (Image image in Border)
                {
                    if (image != null)
                        image.color = Usable ? Accent : CharacterUi.CyanDim;
                }
            }
            if (Label != null)
                Label.color = !Usable ? CharacterUi.CyanDim : Primary ? Accent : CharacterUi.Cyan;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (!Usable || eventData.button != PointerEventData.InputButton.Left || Time.unscaledTime - _lastClick < 0.15f)
                return;
            _lastClick = Time.unscaledTime;
            OnClick?.Invoke();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _hover = true;
            Apply();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _hover = false;
            _down = false;
            Apply();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
            {
                _down = true;
                Apply();
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _down = false;
            Apply();
        }
    }
}
