using System;
using System.Collections.Generic;
using UnityEngine;

namespace NightRunCharacterSkills
{
    // 通用待机 gif 帧加载：按角色 Id 缓存 8 帧（nrcs_idle_<id>_00..07）。
    // 供角色选择界面预览动画复用；战斗内各角色仍走各自的 Ensure*Frames（不改动已验收路径）。
    internal static class IdleFrames
    {
        public const int FrameCount = 8;
        public const float Fps = 8f;

        private static readonly Dictionary<string, Sprite[]> Cache = new Dictionary<string, Sprite[]>();
        private static readonly HashSet<string> Tried = new HashSet<string>();

        internal static Sprite[] Get(string characterId)
        {
            if (string.IsNullOrEmpty(characterId))
                return null;
            if (Cache.TryGetValue(characterId, out var cached))
                return cached;
            if (Tried.Contains(characterId))
                return null;
            Tried.Add(characterId);
            try
            {
                var frames = new Sprite[FrameCount];
                bool any = false;
                for (int i = 0; i < FrameCount; i++)
                {
                    frames[i] = RogueSkills.LoadFx("nrcs_idle_" + characterId + "_" + i.ToString("00"));
                    if (frames[i] != null)
                        any = true;
                }
                if (!any)
                    return null;
                Cache[characterId] = frames;
                return frames;
            }
            catch (Exception ex)
            {
                ModEntry.Log("加载待机帧失败 " + characterId + "：" + ex.Message);
                return null;
            }
        }
    }
}
