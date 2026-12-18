using UnityEngine;
using UnityEngine.UI;

namespace NightRunCharacterSkills
{
    // 挂在角色选择窗口预览 Image 上，每帧换待机 gif 的 sprite。
    // 窗口关闭时随 Image 一并销毁，无需手动清理；不触碰原版或其他模组系统。
    internal sealed class IdlePreviewAnimator : MonoBehaviour
    {
        private Image _image;
        private Sprite[] _frames;
        private float _fps;
        private int _lastFrame = -1;

        internal static void Attach(Image image, Sprite[] frames, float fps)
        {
            if (image == null || frames == null || frames.Length == 0)
                return;
            var anim = image.GetComponent<IdlePreviewAnimator>();
            if (anim == null)
                anim = image.gameObject.AddComponent<IdlePreviewAnimator>();
            anim._image = image;
            anim._frames = frames;
            anim._fps = fps;
            anim._lastFrame = -1;
            var first = frames[0];
            if (first != null)
                image.sprite = first;
        }

        private void Update()
        {
            if (_image == null || _frames == null || _frames.Length == 0 || _fps <= 0f)
                return;
            try
            {
                int frame = (int)(Time.unscaledTime * _fps) % _frames.Length;
                if (frame == _lastFrame)
                    return;
                _lastFrame = frame;
                var sprite = _frames[frame];
                if (sprite != null)
                    _image.sprite = sprite;
            }
            catch
            {
                // 吞掉换帧异常，避免影响 UI 线程。
            }
        }
    }
}
