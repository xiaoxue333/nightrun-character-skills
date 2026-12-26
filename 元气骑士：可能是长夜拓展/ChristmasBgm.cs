using System;
using System.Reflection;
using HarmonyLib;
using NightRun;
using NightRun.Rules;
using UnityEngine;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 圣诞彩蛋：现实时间 12 月 24 日，长夜战斗中玩家生命首次低于等于 25% 时播放《雨爱》BGM，
    /// 同一天晚上（同一游戏日）只触发一次，放完或返回店铺（关闭战斗界面）即停止。
    /// </summary>
    internal static class ChristmasBgm
    {
        private const string SoundKey = "fx_xmas_rain";
        private static AudioSource _source;
        private static AudioClip _clip;
        private static bool _playing;
        private static int _triggeredDay = int.MinValue;
        private static float _lastDateCheck = -10f;
        private static bool _isChristmasEve;

        internal static void Poll()
        {
            try
            {
                if (_playing)
                {
                    if (_source == null || !_source.isPlaying)
                        _playing = false;
                    return;
                }

                if (Time.unscaledTime - _lastDateCheck >= 1f)
                {
                    _lastDateCheck = Time.unscaledTime;
                    DateTime now = DateTime.Now;
                    _isChristmasEve = now.Month == 12 && now.Day == 24;
                }
                if (!_isChristmasEve)
                    return;

                Battle battle = SkillRuntime.CurrentBattle;
                if (battle == null || battle.Player == null)
                    return;
                Unit player = battle.Player;
                if (player.MaxHp <= 0 || player.Hp <= 0)
                    return;
                if (player.Hp * 4 > player.MaxHp)
                    return;

                int day = StoreStation.Instance != null ? StoreStation.Instance.dayCounter : 0;
                if (_triggeredDay == day)
                    return;
                _triggeredDay = day;

                Play();
            }
            catch (Exception ex)
            {
                _playing = false;
                ModEntry.Log("圣诞彩蛋播放失败：" + ex);
            }
        }

        internal static void Stop()
        {
            try
            {
                if (_source != null)
                    _source.Stop();
            }
            catch (Exception ex)
            {
                ModEntry.Log("圣诞彩蛋停止失败：" + ex.Message);
            }
            _playing = false;
        }

        private static void Play()
        {
            if (_clip == null)
            {
                if (!AudioManager.Exists || AudioManager.Instance == null || AudioManager.Instance.audioDirectory == null)
                    return;
                string id = ModHelper.GetSoundIdentifier(ModEntry.ModId, SoundKey);
                if (!AudioManager.Instance.audioDirectory.HasAudioClip(id))
                {
                    ModEntry.Log("圣诞彩蛋缺少音频：" + id);
                    return;
                }
                _clip = AudioManager.Instance.audioDirectory.GetAudioClip(id);
            }
            if (_clip == null)
                return;

            if (_source == null)
            {
                GameObject go = new GameObject("nrcs_christmas_bgm");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _source = go.AddComponent<AudioSource>();
                _source.playOnAwake = false;
                _source.loop = false;
                _source.spatialBlend = 0f;
                _source.volume = 1f;
            }
            _source.clip = _clip;
            _source.Play();
            _playing = true;
            ModEntry.Log("圣诞彩蛋：生命首次低于等于 25%，播放《雨爱》。");
        }
    }

    // 返回店铺/收起战斗界面时停止彩蛋音频。
    internal static class ChristmasBgmClosePatch
    {
        private static void Postfix()
        {
            ChristmasBgm.Stop();
        }
    }
}
