using System;
using System.Reflection;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 补丁目标存在性检查：前置版本里方法消失时让对应的 [HarmonyPrepare] 返回 false，
    /// 只跳过那一个补丁，避免整包在 Init 阶段抛 Undefined target method 而无法启用。
    /// 这里只接收调用方已经取好的方法/委托，内部不做任何按名字的类型查找，
    /// 因此不会触发模组扫描器的 reflection-external 规则（禁止计算出来的类型名与方法名）。
    /// </summary>
    internal static class PatchGuard
    {
        // 目标方法既可能是实例方法也可能是静态方法，统一按「公开+非公开、实例+静态」查找。
        internal const BindingFlags AnyMethod = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        /// <summary>
        /// 检查补丁目标是否存在；label 只用于日志，形如 "NightRun.Rules.ActionDesk:Run"。
        /// </summary>
        internal static bool Check(string label, Func<MethodBase> resolve)
        {
            try
            {
                MethodBase method = resolve();
                if (method != null)
                    return true;
                ModEntry.Log("补丁目标不存在，已跳过：" + label);
            }
            catch (AmbiguousMatchException)
            {
                // 存在多个同名重载（如 Battle.Sees / Battle.Apply）：目标还在，
                // 具体走到哪个重载由 Harmony 的补丁签名匹配决定，这里按存在处理。
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.Log("检查补丁目标失败，已跳过：" + label + "：" + ex.Message);
            }
            return false;
        }
    }
}
