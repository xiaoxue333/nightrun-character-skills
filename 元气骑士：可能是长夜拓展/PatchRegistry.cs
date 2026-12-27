using System;
using System.Reflection;
using HarmonyLib;

namespace NightRunCharacterSkills
{
    /// <summary>
    /// 目标是长夜（NightRun）内部类型的补丁统一在这里手工挂载：
    /// 前置更新后目标方法可能被删除、新增重载导致歧义或签名变化，逐条 Patch + try/catch，
    /// 单条失败只跳过该补丁并写日志，避免模组加载器对整个 DLL 执行 PatchAll 时整包 Init 失败。
    /// 目标是 Assembly-CSharp 的补丁仍保留 [HarmonyPatch] 属性，由 PatchAll 处理。
    /// </summary>
    internal static class PatchRegistry
    {
        private static readonly Harmony _harmony = new Harmony(ModEntry.ModId + ".patches");

        private static int _applied;
        private static int _skipped;

        /// <summary>
        /// 逐条登记所有「长夜目标」补丁。目标表达式与原 [HarmonyPrepare] 里的一致（字面量 typeof + 字面量方法名），
        /// 补丁方法固定按 Prefix / Postfix / Transpiler 的字面量名取，类里没有的传 null。
        /// </summary>
        internal static void ApplyAll()
        {
            _applied = 0;
            _skipped = 0;

            // ModEntry.cs
            Apply("OpenCharacterWindowPatch@NightRun.RunSession:OpenLook",
                () => typeof(NightRun.RunSession).GetMethod("OpenLook", PatchGuard.AnyMethod),
                typeof(OpenCharacterWindowPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("ReplaceLookLabelPatch@NightRun.Rules.Loc:T",
                () => typeof(NightRun.Rules.Loc).GetMethod("T", PatchGuard.AnyMethod),
                null,
                typeof(ReplaceLookLabelPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // RogueSkills.cs
            Apply("RogueLandingClickPatch@NightRun.BattleView:OnCellClick",
                () => typeof(NightRun.BattleView).GetMethod("OnCellClick", PatchGuard.AnyMethod),
                typeof(RogueLandingClickPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("RogueLandingPickPatch@NightRun.BattleView:PickMove",
                () => typeof(NightRun.BattleView).GetMethod("PickMove", PatchGuard.AnyMethod),
                typeof(RogueLandingPickPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("RogueLandingDoPatch@NightRun.BattleView:Do",
                () => typeof(NightRun.BattleView).GetMethod("Do", PatchGuard.AnyMethod),
                typeof(RogueLandingDoPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(RogueLandingDoPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("RogueAttackScopePatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                typeof(RogueAttackScopePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(RogueAttackScopePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("RogueCritRollPatch@NightRun.Rules.AttackResolver:RollCrit",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("RollCrit", PatchGuard.AnyMethod),
                typeof(RogueCritRollPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("RogueDodgePatch@NightRun.Rules.AttackResolver:LuckDodge",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("LuckDodge", PatchGuard.AnyMethod),
                null,
                typeof(RogueDodgePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("RogueRoundStartPatch@NightRun.Rules.Battle:StartRound",
                () => typeof(NightRun.Rules.Battle).GetMethod("StartRound", PatchGuard.AnyMethod),
                null,
                typeof(RogueRoundStartPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("RogueMoveCellsPatch@NightRun.Rules.Battle:MoveCellsOf",
                () => typeof(NightRun.Rules.Battle).GetMethod("MoveCellsOf", PatchGuard.AnyMethod),
                null,
                typeof(RogueMoveCellsPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("RogueGroundBladeLockPatch@NightRun.BattleView:Do",
                () => typeof(NightRun.BattleView).GetMethod("Do", PatchGuard.AnyMethod),
                typeof(RogueGroundBladeLockPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("RogueGroundBladeCheckPatch@NightRun.Rules.ActionDesk:CheckMove",
                () => typeof(NightRun.Rules.ActionDesk).GetMethod("CheckMove", PatchGuard.AnyMethod),
                typeof(RogueGroundBladeCheckPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("RogueGroundBladeWalkPatch@NightRun.Rules.ActionDesk:Run",
                () => typeof(NightRun.Rules.ActionDesk).GetMethod("Run", PatchGuard.AnyMethod),
                typeof(RogueGroundBladeWalkPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("RogueGroundBladeMovePatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                typeof(RogueGroundBladeMovePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(RogueGroundBladeMovePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // BurnEffects.cs
            Apply("AttackImpactPatch@NightRun.Rules.AttackResolver:Impact",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("Impact", PatchGuard.AnyMethod),
                typeof(AttackImpactPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AttackSpecTrackerPatch@NightRun.Rules.AttackResolver:Resolve",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("Resolve", PatchGuard.AnyMethod, null,
                    new Type[] { typeof(NightRun.Rules.Battle), typeof(NightRun.Rules.AttackSpec) }, null),
                typeof(AttackSpecTrackerPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(AttackSpecTrackerPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("BurnTickPatch@NightRun.Rules.Battle:StartRound",
                () => typeof(NightRun.Rules.Battle).GetMethod("StartRound", PatchGuard.AnyMethod),
                typeof(BurnTickPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("BurnEventPatch@NightRun.Rules.Battle:Emit",
                () => typeof(NightRun.Rules.Battle).GetMethod("Emit", PatchGuard.AnyMethod),
                typeof(BurnEventPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("BattleStepFxPatch@NightRun.BattleView:Step",
                () => typeof(NightRun.BattleView).GetMethod("Step", PatchGuard.AnyMethod),
                null,
                typeof(BattleStepFxPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // CourierNpc.cs

            // VampireSkills.cs
            Apply("VampireFlightLockDoPatch@NightRun.BattleView:Do",
                () => typeof(NightRun.BattleView).GetMethod("Do", PatchGuard.AnyMethod),
                typeof(VampireFlightLockDoPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("VampireFlightLockApplyPatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                typeof(VampireFlightLockApplyPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);

            // StatusEffects.cs
            Apply("SlowMovePatch@NightRun.Rules.Battle:MoveOf",
                () => typeof(NightRun.Rules.Battle).GetMethod("MoveOf", PatchGuard.AnyMethod),
                null,
                typeof(SlowMovePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // SkillRuntime.cs
            Apply("BattleOpenPatch@NightRun.BattleView:Open",
                () => typeof(NightRun.BattleView).GetMethod("Open", PatchGuard.AnyMethod),
                null,
                typeof(BattleOpenPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("BattleActionCostPatch@NightRun.BattleView:Do",
                () => typeof(NightRun.BattleView).GetMethod("Do", PatchGuard.AnyMethod),
                typeof(BattleActionCostPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(BattleActionCostPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // SkillHud.cs
            Apply("SkillHudReservePatch@NightRun.BattleView:SkillReserveW",
                () => typeof(NightRun.BattleView).GetMethod("SkillReserveW", PatchGuard.AnyMethod),
                null,
                typeof(SkillHudReservePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("SkillHudDrawPatch@NightRun.BattleView:DrawSkillButtons",
                () => typeof(NightRun.BattleView).GetMethod("DrawSkillButtons", PatchGuard.AnyMethod),
                null,
                typeof(SkillHudDrawPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // SkillCombat.cs
            Apply("SkillExtraAttackPatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                typeof(SkillExtraAttackPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(SkillExtraAttackPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // PlayerAppearance.cs
            Apply("PlayerAppearancePatch@NightRun.BattleView:PlayerLook",
                () => typeof(NightRun.BattleView).GetMethod("PlayerLook", PatchGuard.AnyMethod),
                typeof(PlayerAppearancePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);

            // HoneyBrew.cs
            Apply("HoneyBrewEatOrDrinkPatch@NightRun.RunSession:EatOrDrink",
                () => typeof(NightRun.RunSession).GetMethod("EatOrDrink", PatchGuard.AnyMethod),
                typeof(HoneyBrewEatOrDrinkPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(HoneyBrewEatOrDrinkPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("HoneyBrewConsumePatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                null,
                typeof(HoneyBrewConsumePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("HoneyBrewFxPatch@NightRun.Provisions:Fx",
                () => typeof(NightRun.Provisions).GetMethod("Fx", PatchGuard.AnyMethod),
                null,
                typeof(HoneyBrewFxPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // EngineerSkills.cs
            Apply("EngineerMeleeAttackPatch@NightRun.Rules.Battle:EnemyAttack",
                () => typeof(NightRun.Rules.Battle).GetMethod("EnemyAttack", PatchGuard.AnyMethod),
                typeof(EngineerMeleeAttackPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(EngineerMeleeAttackPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("EngineerWaylayMeleePatch@NightRun.Rules.Battle:WaylaySwing",
                () => typeof(NightRun.Rules.Battle).GetMethod("WaylaySwing", PatchGuard.AnyMethod),
                typeof(EngineerWaylayMeleePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(EngineerWaylayMeleePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("EngineerCaptainMeleePatch@NightRun.Rules.Battle:CaptainRespond",
                () => typeof(NightRun.Rules.Battle).GetMethod("CaptainRespond", PatchGuard.AnyMethod),
                typeof(EngineerCaptainMeleePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(EngineerCaptainMeleePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // ChristmasBgm.cs
            Apply("ChristmasBgmClosePatch@NightRun.BattleView:Close",
                () => typeof(NightRun.BattleView).GetMethod("Close", PatchGuard.AnyMethod),
                null,
                typeof(ChristmasBgmClosePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            // AssassinSkills.cs
            Apply("AssassinDoMovePatch@NightRun.Rules.ActionDesk:Run",
                () => typeof(NightRun.Rules.ActionDesk).GetMethod("Run", PatchGuard.AnyMethod),
                typeof(AssassinDoMovePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(AssassinDoMovePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AssassinCheckMovePatch@NightRun.Rules.ActionDesk:CheckMove",
                () => typeof(NightRun.Rules.ActionDesk).GetMethod("CheckMove", PatchGuard.AnyMethod),
                typeof(AssassinCheckMovePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(AssassinCheckMovePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AssassinApplyPatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                null,
                typeof(AssassinApplyPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AssassinMoveCellsPatch@NightRun.Rules.Battle:MoveCellsOf",
                () => typeof(NightRun.Rules.Battle).GetMethod("MoveCellsOf", PatchGuard.AnyMethod),
                null,
                typeof(AssassinMoveCellsPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AssassinShadowStepApplyPatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepApplyPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepApplyPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AssassinShadowStepSeesPatch@Battle:Sees",
                () => typeof(NightRun.Rules.Battle).GetMethod("Sees", PatchGuard.AnyMethod, null,
                    new Type[] { typeof(NightRun.Rules.Unit), typeof(NightRun.Rules.Pos), typeof(bool), typeof(int) }, null),
                typeof(AssassinShadowStepSeesPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepAlertPatch@NightRun.Rules.Battle:Alert",
                () => typeof(NightRun.Rules.Battle).GetMethod("Alert", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepAlertPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepRaiseAlertPatch@NightRun.Rules.Battle:RaiseAlert",
                () => typeof(NightRun.Rules.Battle).GetMethod("RaiseAlert", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepRaiseAlertPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepMoveAlertPatch@Battle:MoveAlertParts",
                () => typeof(NightRun.Rules.Battle).GetMethod("MoveAlertParts", PatchGuard.AnyMethod, null,
                    new Type[] { typeof(NightRun.Rules.Unit), typeof(System.Collections.Generic.List<NightRun.Rules.Pos>), typeof(int) }, null),
                typeof(AssassinShadowStepMoveAlertPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepCritPatch@NightRun.Rules.AttackResolver:RollCrit",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("RollCrit", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepCritPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepTargetPatch@NightRun.Rules.Battle:TargetFor",
                () => typeof(NightRun.Rules.Battle).GetMethod("TargetFor", PatchGuard.AnyMethod),
                null,
                typeof(AssassinShadowStepTargetPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AssassinShadowStepCanSeePatch@NightRun.Rules.Battle:CanSee",
                () => typeof(NightRun.Rules.Battle).GetMethod("CanSee", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepCanSeePatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepGunPlanPatch@NightRun.Rules.GunBrain:Plan",
                () => typeof(NightRun.Rules.GunBrain).GetMethod("Plan", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepGunPlanPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepGunActPatch@NightRun.Rules.GunBrain:Act",
                () => typeof(NightRun.Rules.GunBrain).GetMethod("Act", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepGunActPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepMeleePlanPatch@NightRun.Rules.MeleeBrain:Plan",
                () => typeof(NightRun.Rules.MeleeBrain).GetMethod("Plan", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepMeleePlanPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepMeleeActPatch@NightRun.Rules.MeleeBrain:Act",
                () => typeof(NightRun.Rules.MeleeBrain).GetMethod("Act", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepMeleeActPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepResidentPlanPatch@NightRun.Rules.ResidentBrain:Plan",
                () => typeof(NightRun.Rules.ResidentBrain).GetMethod("Plan", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepResidentPlanPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepResidentActPatch@NightRun.Rules.ResidentBrain:Act",
                () => typeof(NightRun.Rules.ResidentBrain).GetMethod("Act", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepResidentActPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepCaptainPlanPatch@NightRun.Rules.CaptainBrain:Plan",
                () => typeof(NightRun.Rules.CaptainBrain).GetMethod("Plan", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepCaptainPlanPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepCaptainActPatch@NightRun.Rules.CaptainBrain:Act",
                () => typeof(NightRun.Rules.CaptainBrain).GetMethod("Act", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepCaptainActPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepCarrierPlanPatch@NightRun.Rules.CarrierBrain:Plan",
                () => typeof(NightRun.Rules.CarrierBrain).GetMethod("Plan", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepCarrierPlanPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepCarrierActPatch@NightRun.Rules.CarrierBrain:Act",
                () => typeof(NightRun.Rules.CarrierBrain).GetMethod("Act", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepCarrierActPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepDummyPlanPatch@NightRun.Rules.DummyBrain:Plan",
                () => typeof(NightRun.Rules.DummyBrain).GetMethod("Plan", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepDummyPlanPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("AssassinShadowStepDummyActPatch@NightRun.Rules.DummyBrain:Act",
                () => typeof(NightRun.Rules.DummyBrain).GetMethod("Act", PatchGuard.AnyMethod),
                typeof(AssassinShadowStepDummyActPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);

            // PaladinSkills.cs
            Apply("PaladinLoseHpPatch@NightRun.Rules.Battle:LoseHp",
                () => typeof(NightRun.Rules.Battle).GetMethod("LoseHp", PatchGuard.AnyMethod),
                typeof(PaladinLoseHpPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("PaladinBleedPatch@NightRun.Rules.BleedState:Start",
                () => typeof(NightRun.Rules.BleedState).GetMethod("Start", PatchGuard.AnyMethod),
                typeof(PaladinBleedPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("PaladinSuppressLayerPatch@NightRun.Rules.SuppressedState:Pin",
                () => typeof(NightRun.Rules.SuppressedState).GetMethod("Pin", PatchGuard.AnyMethod),
                typeof(PaladinSuppressLayerPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("PaladinSuppressApPatch@NightRun.Rules.SuppressedState:PinAp",
                () => typeof(NightRun.Rules.SuppressedState).GetMethod("PinAp", PatchGuard.AnyMethod),
                typeof(PaladinSuppressApPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("PaladinFlashStunPatch@NightRun.Rules.AttackResolver:FlashStun",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("FlashStun", PatchGuard.AnyMethod),
                typeof(PaladinFlashStunPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("PaladinSlamStunPatch@NightRun.Rules.AttackResolver:SlamStun",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("SlamStun", PatchGuard.AnyMethod),
                typeof(PaladinSlamStunPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("PaladinPainPatch@NightRun.Rules.AttackResolver:AddPain",
                () => typeof(NightRun.Rules.AttackResolver).GetMethod("AddPain", PatchGuard.AnyMethod),
                typeof(PaladinPainPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);

            // ElfSkills.cs
            // YourOdds 有带 by/不带 by 两个重载，必须带显式参数类型，否则 GetMethod 会因歧义失败。
            Apply("ElfAimOddsPatch@NightRun.Rules.Battle:YourOdds",
                () => typeof(NightRun.Rules.Battle).GetMethod("YourOdds", PatchGuard.AnyMethod, null,
                    new Type[] { typeof(NightRun.Rules.Unit), typeof(int), typeof(double), typeof(NightRun.Rules.Unit) }, null),
                null,
                typeof(ElfAimOddsPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("ElfAimLockDoPatch@NightRun.BattleView:Do",
                () => typeof(NightRun.BattleView).GetMethod("Do", PatchGuard.AnyMethod),
                typeof(ElfAimLockDoPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);
            Apply("ElfAimLockApplyPatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                typeof(ElfAimLockApplyPatch).GetMethod("Prefix", PatchGuard.AnyMethod),
                null, null);

            // AlchemistSkills.cs
            Apply("AlchemistMoveCellsPatch@NightRun.Rules.Battle:MoveCellsOf",
                () => typeof(NightRun.Rules.Battle).GetMethod("MoveCellsOf", PatchGuard.AnyMethod),
                null,
                typeof(AlchemistMoveCellsPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AlchemistMoveConsumePatch@NightRun.Rules.ActionDesk:Run",
                () => typeof(NightRun.Rules.ActionDesk).GetMethod("Run", PatchGuard.AnyMethod),
                null,
                typeof(AlchemistMoveConsumePatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);
            Apply("AlchemistEndTurnPatch@NightRun.Rules.Battle:Apply",
                () => typeof(NightRun.Rules.Battle).GetMethod("Apply", PatchGuard.AnyMethod),
                null,
                typeof(AlchemistEndTurnPatch).GetMethod("Postfix", PatchGuard.AnyMethod), null);

            ModEntry.Log("补丁已挂载 " + _applied + " 条，跳过 " + _skipped + " 条。");
        }

        /// <summary>
        /// 挂载单条补丁：目标解析为空（方法被删/改名）或 Patch 抛异常时只记录并跳过，向上绝不抛出。
        /// </summary>
        private static void Apply(string label, Func<MethodBase> target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler)
        {
            try
            {
                MethodBase m = target();
                if (m == null)
                {
                    _skipped++;
                    ModEntry.Log("补丁目标不存在，已跳过：" + label);
                    return;
                }

                _harmony.Patch(m,
                    prefix == null ? null : new HarmonyMethod(prefix),
                    postfix == null ? null : new HarmonyMethod(postfix),
                    transpiler == null ? null : new HarmonyMethod(transpiler));
                _applied++;
            }
            catch (Exception ex)
            {
                _skipped++;
                ModEntry.Log("补丁挂载失败，已跳过：" + label + "：" + ex.Message);
            }
        }
    }
}
