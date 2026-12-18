using UnityEngine;
using HarmonyLib;

namespace TestMod
{
    // 实现 IMod 接口的入口类。加载器会调用 Init / OnEnable / OnDisable。
    public class ModEntry : IMod
    {
        private ModLog log;

        public void Init(ModManifest manifest)
        {
            log = new ModLog(manifest);
            log.Log("Hello from Test Mod! The modding system works!");
        }

        public void OnEnable()
        {
            log.Log("Test Mod enabled.");
        }

        public void OnDisable()
        {
            log.Log("Test Mod disabled. Goodbye!");
        }
    }
}
