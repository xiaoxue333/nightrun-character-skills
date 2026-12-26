# 接手记录｜元气骑士：可能是长夜拓展｜2026-12-26

## 当前进度

本轮按要求遍历当前工程、对照长夜仓库与 Wiki 做只读检查。基线 **1.0.60**，ID `nightrun_character_skills`，工坊 [3856645461](https://steamcommunity.com/sharedfiles/filedetails/?id=3856645461)。[TODO.md](TODO.md#L13-L18) 记录本版已推送，ManifestID `8462991484477902608`；本轮没有重新发布，也未从工坊下载比对。

工程根目录：`元气骑士：可能是长夜拓展/`，29 个顶层 C# 文件，约 1.4 万行。入口 [ModEntry.cs](元气骑士：可能是长夜拓展/ModEntry.cs#L12-L33)。

- [CharacterCatalog.cs](元气骑士：可能是长夜拓展/CharacterCatalog.cs#L77-L268)：12 个角色共 36 个技能位；8 个角色已有 15 项可用技能。骑士、游侠、炼金术士各 3 项，刺客 2 项，法师、工程师、吸血鬼、圣骑士各 1 项。精灵、狼人、牧师、德鲁伊目前为占位角色。选择与外观由角色窗口、PlayerPrefs 和 HUD 配合。
- [SkillRuntime.cs](元气骑士：可能是长夜拓展/SkillRuntime.cs#L74-L198)：每战重置，0 AP 施放；玩家实际消耗与回合末补 1 AP 推进计时。击杀统一接 [downed](元气骑士：可能是长夜拓展/SkillRuntime.cs#L201-L269)，跳过预演，驱动持续延长与暗影之刃刷新。即时技能分派仍在 [RogueSkills.cs](元气骑士：可能是长夜拓展/RogueSkills.cs#L316-L399)。
- [PatchRegistry.cs](元气骑士：可能是长夜拓展/PatchRegistry.cs#L340-L369)：69 条长夜补丁独立挂载、失败单独记录。仍依赖 NightRun 类型，不能去掉前置。新补丁继续逐条登记，不能改回属性直挂。公开接口优先，不整体改 AP、回放、伤害或 AI。
- [Parcel.cs](元气骑士：可能是长夜拓展/Parcel.cs#L69-L125)：5 类解锁条件，快递 **4×4**，可拆，内部 **8×8**，随机池 26 把手枪，另有条件赠品。枪械合成有 4 种产物、5 组材料组合。

## 已改文件

仅新增本交接文件。未修改源码、现有笔记、清单、订阅目录、上传包或 Git 暂存区。未重建、安装、提交或推送。

## 验证结果

- 实际订阅长夜 0.3.8，与[上游提交 159ceaf](https://github.com/Eric-szh/nightrun/tree/159ceaf0596d1580f29c1316ffca5498a8b495ca)及 [API v6](https://nightrun-wiki.pages.dev/附属模组指南/版本和申请接口) 一致。另核对[原 Wiki](https://eric-szh.github.io/nightrun-wiki/)与[附属指南](https://nightrun-wiki.pages.dev/llms.txt)。
- 工程 Release、订阅目录 `D:\SteamLibrary\steamapps\workshop\content\4348910\3856645461`、正式上传内容 `C:\steamcmd\nrcs_upload\nightrun_character_skills` 的 DLL MD5 均为 `7E12097D763205765E43B10273F5E45C`，清单三处相同。订阅和正式上传的贴图、声音逐文件比较无差异。以 [publish.vdf](file:///C:/steamcmd/nrcs_upload/publish.vdf) 为发布入口；工程内旧 [manifest.xml](元气骑士：可能是长夜拓展/upload/nightrun_character_skills/manifest.xml#L6) 为 1.0.57，勿混用。
- 对现有订阅 DLL 跑两项 Cecil 成员访问检查，NightRun 和 Assembly-CSharp 均 `TOTAL 0`；读取 IL 确认 69 条登记、快递占格 4、容器宽高 8、存在 TryOpen。非本轮进游戏实测，不证明所有补丁均已挂载或技能无误。
- [公开留痕仓库](https://github.com/xiaoxue333/nightrun-character-skills) main 为 `34fa610`，对应旧工程清单 0.9.99。本地 HEAD `ae3784a` 领先一个提交，但新目录 29 个 C# 文件均为 `??`，旧工程项目文件显示删除。工坊有成品不等于 Git 有当前源码；不要执行清理或批量暂存整个工作区。

## 下一步清单（建议，不代表已获准修改）

1. **先保留当前源码基线**。确认跟踪范围，区分目录改名、源码改动、素材和旧上传包。仅在用户明确要求时提交或推送。
2. **首个独立修复建议：合成失败不吞材料**。[GunFusion.cs](元气骑士：可能是长夜拓展/GunFusion.cs#L140-L209) 下一帧先 Destroy 材料，再 SpawnItem 和入库；生成失败或全满时只记录日志，无回退。处理时保留材料原状态和位置，考虑移走材料后才腾出的空间，成功后再最终消耗。验证正常合成、只有腾位后可放、全满、生成失败、重复拖放，检查不丢不复制。拆包也有先摘标签再生成的同类风险，另案处理。
3. **独立验证护盾预演隔离**。[PaladinSkills.cs](元气骑士：可能是长夜拓展/PaladinSkills.cs#L141-L165) 只按 ID 判断，非攻击 [LoseHp 前缀](元气骑士：可能是长夜拓展/PaladinSkills.cs#L276-L287) 会写真实累计。上游 [Battle.cs](https://github.com/Eric-szh/nightrun/blob/159ceaf0596d1580f29c1316ffca5498a8b495ca/src/NightRun.Rules/Battle.cs#L508-L509) 克隆保留玩家 ID，[ModMoments.cs](https://github.com/Eric-szh/nightrun/blob/159ceaf0596d1580f29c1316ffca5498a8b495ca/src/NightRun.Rules/ModMoments.cs#L498-L506) 试跑 lose_hp 仍调用 Battle.LoseHp。区分模拟免伤与真实记账，验证反复悬停不升级、真受伤只记一次。另检查 [BurnEffects.cs](元气骑士：可能是长夜拓展/BurnEffects.cs#L494-L550) 在判 real 之前写 LastBattle。尚未在游戏复现。
4. **减少内部联系**：[官方示例](https://github.com/Eric-szh/nightrun/blob/159ceaf0596d1580f29c1316ffca5498a8b495ca/sample_mod/Examples/QueryExamples.cs)与[查询和消息](https://nightrun-wiki.pages.dev/附属模组指南/查询和消息)支持 Init 订阅 `nightrun:arrived` 重置护盾累计，替代 `_trip` 反射；离开时区分 `stale` 和 `departed`。验证同趟换房保留、新夜行清零、中途读档。新分身可先评估 [register_ally、place、take_back](https://nightrun-wiki.pages.dev/附属模组指南/友方)。
5. **性能与规则**：[BurnEffects.cs](元气骑士：可能是长夜拓展/BurnEffects.cs#L290-L371) 逐帧销毁特效层子对象后重画。先测多圈、炮台、护盾的对象分配和帧耗，再考虑复用。`ExtendActive` 只排除可中止技能，故护盾和影遁也有击杀 +1 AP；是否保留需确认，不按错误擅改。护盾结束日志打印基础冷却而非实际冷却。
6. **校正文案**：主 [manifest.xml](元气骑士：可能是长夜拓展/manifest.xml#L7) 仍写快递 3×3 不可拆及部分角色待实装；[项目速查.md](项目速查.md#L136) 写 2×2；[开发笔记.md](开发笔记.md#L19-L26)、[TODO.md](TODO.md#L13-L17) 有旧版信息。只更新当前概览，保留历史记录。占位技能卡目前仍能选择；技能说明按约定控制在约 80 字、两行内。

下次会话只做一个可独立验证的子任务。若改代码，先读对应实现，再按[项目速查.md](项目速查.md#L162-L175) 构建、用真实依赖做两项 Cecil 检查、同步订阅与正式上传包、核对哈希。不要用重建产物覆盖已验证版本后直接发布。
