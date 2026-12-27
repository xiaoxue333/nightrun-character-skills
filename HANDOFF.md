# 接手记录｜元气骑士：可能是长夜拓展｜2026-12-27

## 当前进度（本会话结束状态）

- 版本 **1.0.71**，**已推送工坊**：ManifestID `5649629237598025901`（2026-12-27 14:05，item [3856645461](https://steamcommunity.com/sharedfiles/filedetails/?id=3856645461)）。
- **git 已推送**：`8522bce..6d93988`，随后文档提交 `6d93988..a0fb22b`，工作区干净。
- 三处 DLL 一致：`027EA7D2E41B87B65FFC9AE4496D050E`（工程 `bin/Release/netstandard2.1`、订阅目录 `...\4348910\3856645461`、上传包 `C:\steamcmd\nrcs_upload\nightrun_character_skills`）。
- **精灵一技能「专注射击」已由用户实机验收通过**（1.0.64→1.0.70 逐条反馈修正后的最终行为）。
- 本会话同时把圣骑士「能量护盾」技能描述精简为两行（与其它角色一致），并更新工坊简介/changenote（角色数改九个、补精灵条目）。

## 本轮改动文件（精灵一技能）

- [ElfSkills.cs](元气骑士：可能是长夜拓展/ElfSkills.cs)：新增。瞄准开关、选格射箭、逐帧箭矢飞行与爆炸、藤蔓/箭矢/绿环/红线绘制、弓跟指针旋转、藤蔓枯萎提示；文件尾部 3 个补丁类（命中率、`BattleView.Do` 拦动作、`Battle.Apply` 兜底）。
- [CharacterCatalog.cs](元气骑士：可能是长夜拓展/CharacterCatalog.cs)：`elf_skill1` 数值 `0,0,0,3,true,5` 与两行描述；`paladin_skill1` 描述精简为两行。
- [PatchRegistry.cs](元气骑士：可能是长夜拓展/PatchRegistry.cs)：新增 3 条登记（69→72）。
- [RogueSkills.cs](元气骑士：可能是长夜拓展/RogueSkills.cs)：`TryActivate` 加 `elf_skill1` 分支；无箭放行次数检查；`RogueLandingClickPatch` 最前加精灵点击分支。
- [SkillRuntime.cs](元气骑士：可能是长夜拓展/SkillRuntime.cs)：`Enter` 调 `ElfSkills.Reset()`。
- [BurnEffects.cs](元气骑士：可能是长夜拓展/BurnEffects.cs)：`DrawStep` 调 `ElfSkills.Poll()`；`AttackImpactPatch` 加藤蔓挡伤分支。
- [PaladinSkills.cs](元气骑士：可能是长夜拓展/PaladinSkills.cs)：`Battle.LoseHp` 前缀加藤蔓挡伤分支。
- [StatusEffects.cs](元气骑士：可能是长夜拓展/StatusEffects.cs)：`Draw` 调 `ElfSkills.Draw()`。
- [PlayerAppearance.cs](元气骑士：可能是长夜拓展/PlayerAppearance.cs)：瞄准时走 `DrawAimLook`（半蹲冻结帧 + 叠弓）。
- 素材：`Textures/Items/nrcs_elf_bow.png`（96×72）、`nrcs_elf_arrow.png`（72×24）、`nrcs_elf_vine.png`（80×28），已进工程、订阅目录与上传包。

## 定稿规则（精灵一技能）

- 0 AP；存储 3 支（进场满 3，每 5 AP 回 1 支，每战重置）；**射箭不消耗 AP**。
- 点按进入/退出瞄准，退出不进冷却、不自动补射；瞄准期间 `Move`/`Charge`/`Sprint` 整类拦下（`Charge.Cell` 是落脚点，不能按距离判断），近战只能走原版 `Melee`（周围 8 格）。
- 对未被掩体遮挡的敌人命中率 100%；有掩体走原判定。
- 点未被掩体遮挡的格子/敌人射箭：8 点基础、25% 暴击；命中或撞障碍爆炸，3×3 各 4 点（命中目标自身 8+4）。
- 落点只要求未被掩体遮挡（允许不可走格，撞障碍即爆）。
- 藤蔓：存在期间完全抵挡一次伤害（攻击/流血/环境，命中附加一并跳过）；瞄准中击杀敌人立即刷新。
- 瞄准点反射 `BattleView._hoverX/_hoverY`；弓 0.72 格每帧跟指针转；红线以「角色中心→瞄准格中心」中点为锚；无存箭不显示弓；半蹲为固定 `IdleFrames.Get("elf")[0]` 帧 + 下移 0.10 格；藤蔓被打掉时头顶「藤蔓枯萎」1.2 秒。

## 验证结果

- Release 构建 0 警告 0 错误；NightRun / Assembly-CSharp 两项 Cecil 均 `TOTAL 0`。
- 精灵一技能已实机验收通过（用户确认，无需再核对）。
- 圣骑士描述仅文案改动，无需实机核对。

## 下一步清单

1. 精灵二技能「箭雨」：等用户给机制与数值；可复用 ElfSkills 的箭矢/爆炸/绿环与 `DirectHit` 即时伤害方案。
2. 精灵三技能「守护精灵」：同上，待设定。
3. 其余角色占位技能（工程师 2/3、吸血鬼 2/3、圣骑士 2/3、狼人、牧师、德鲁伊）按用户优先级排。
4. 推送流程注意：本机 GitHub/Steam 连接时通时断；上传可直接用非交互命令（本机有缓存凭据）：
   `& "C:\steamcmd\steamcmd.exe" +login <account> +workshop_build_item "C:\steamcmd\nrcs_upload\publish.vdf" +quit`
   不要从工具进程 Start-Process 开交互窗口（拿不到独立控制台，`Read-Host` 立即 EOF 导致闪退）。

## 工作节奏约定（用户要求）

- 每个会话聚焦一个可独立验证的子任务，助手轮次尽量控制在 18~80 轮。
- 接近 60~75 轮或上下文较大时，先跑完当前验证，再更新本文件（进度、已改文件、验证结果、下一步），提醒用户新开会话继续。

改代码先读现有实现，再按 [项目速查.md](项目速查.md) 构建、两项 Cecil 检查、同步订阅与上传包、核对哈希；游戏关闭后再覆盖 DLL，不要用重建产物覆盖已验证版本后发布。
