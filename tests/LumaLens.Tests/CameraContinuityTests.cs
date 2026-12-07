using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class CameraContinuityTests
    {
        private static readonly CameraPerspective Selected = new CameraPerspective(24f, 350f, 8f, 0.8f);
        private static readonly CameraPerspective InteractionOverride = new CameraPerspective(72f, 10f, 12f, 0f);

        [Theory]
        [InlineData("Inventory")]
        [InlineData("Blueprint")]
        [InlineData("PauseMenu")]
        [InlineData("Dialogue")]
        [InlineData("Fishing")]
        public void CompatibleInteractionsHoldOrbitEvenWhenNativeValuesChange(string nativeContext)
        {
            var continuity = Start();
            var context = ContextRules.Classify(nativeContext, ContextRules.Names(""));
            var mode = CameraContinuity.Classify(context, eligible: true, namedScript: false,
                sameTrackingTarget: true, briefUnknownContext: false, uiOpen: false);

            Assert.Equal(CameraViewMode.Interaction, mode);
            Assert.Equal(CameraViewEvent.Held, Step(continuity, mode, InteractionOverride, 1f));
            var held = continuity.Projection!.Value;
            Assert.Equal(24f, held.Pitch);
            Assert.Equal(350f, held.Yaw);
            Assert.Equal(4f, held.Distance);
            Assert.Equal(0.8f, held.Elevation);
            Assert.False(ContextRules.InputAllowed(context, focused: true, uiOpen: false, allowOptional: false));

            Assert.Equal(CameraViewEvent.BlendStarted, Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 2f));
            Assert.Equal(4f, continuity.Projection!.Value.Distance);
            Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 2.15f);
            Assert.Equal(5f, continuity.Projection!.Value.Distance, 4);
            Assert.Equal(CameraViewEvent.BlendEnded, Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 2.4f));
            Assert.Equal(24f, continuity.ReapplyOrbit!.Value.Pitch);
            Assert.Equal(350f, continuity.ReapplyOrbit!.Value.Yaw);
            Assert.Equal(6f, continuity.ReapplyOrbit!.Value.Distance);
            continuity.CompleteRestore(Selected);
            Assert.Null(continuity.Projection);
        }

        [Fact]
        public void ActionMapOverlayCanFreezeProjectionWithoutChangingTheGameContext()
        {
            Assert.Equal(CameraViewMode.Interaction, CameraContinuity.Classify(ContextKind.Gameplay,
                eligible: true, namedScript: false, sameTrackingTarget: true, briefUnknownContext: false, uiOpen: true));
        }

        [Fact]
        public void TemporaryContextOrModeLossCanHoldOnlyTheSameOwnedTrackingTarget()
        {
            Assert.Equal(CameraViewMode.Interaction, CameraContinuity.Classify(ContextKind.Unknown,
                eligible: false, namedScript: false, sameTrackingTarget: true, briefUnknownContext: true, uiOpen: false));
            Assert.Equal(CameraViewMode.Native, CameraContinuity.Classify(ContextKind.Unknown,
                eligible: false, namedScript: false, sameTrackingTarget: true, briefUnknownContext: false, uiOpen: false));
            Assert.Equal(CameraViewMode.Native, CameraContinuity.Classify(ContextKind.OptionalActivity,
                eligible: false, namedScript: false, sameTrackingTarget: false, briefUnknownContext: true, uiOpen: false));
        }

        [Theory]
        [InlineData("Cutscene")]
        [InlineData("LoadingScreen")]
        [InlineData("Minigame")]
        public void ScriptedHandoffLeavesNativeStateAndRestoresFromNativeEndpoints(string name)
        {
            var continuity = Start();
            var context = ContextRules.Classify(name, ContextRules.Names(""));
            Assert.Equal(CameraViewMode.Native, CameraContinuity.Classify(context, eligible: false,
                namedScript: false, sameTrackingTarget: true, briefUnknownContext: true, uiOpen: true));
            Assert.Equal(CameraViewEvent.Handoff, continuity.Handoff(scripted: true));
            Assert.Null(continuity.Projection);
            Assert.True(continuity.HasSelection);

            Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 3f);
            Assert.Equal(72f, continuity.Projection!.Value.Pitch);
            Assert.Equal(12f, continuity.Projection!.Value.Distance);
            Assert.Equal(0f, continuity.Projection!.Value.Elevation);
            Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 3.15f);
            var halfway = continuity.Projection!.Value;
            Assert.Equal(48f, halfway.Pitch, 3);
            Assert.Equal(0f, halfway.Yaw, 3);
            Assert.Equal(9f, halfway.Distance, 3);
        }

        [Fact]
        public void ScriptedCameraModeTakesPriorityOverAnOrdinaryMenu()
        {
            Assert.Equal(CameraViewMode.Native, CameraContinuity.Classify(ContextKind.Overlay,
                eligible: false, namedScript: ContextRules.ScriptedMode("Cinematic"),
                sameTrackingTarget: true, briefUnknownContext: false, uiOpen: true));
        }

        [Fact]
        public void ScriptedPitchPreferenceAndIntentionalLookAreRespected()
        {
            var continuity = Start();
            continuity.Handoff(scripted: true);
            continuity.Step(CameraViewMode.Gameplay, InteractionOverride, 0.5f, 1f, 0.3f, false, 360f);
            Assert.Equal(72f, continuity.Projection!.Value.Pitch);
            Assert.True(float.IsNaN(continuity.InterruptRestore()!.Value.Pitch));

            var playerLook = new CameraPerspective(43f, 89f, 12f, 0f);
            Step(continuity, CameraViewMode.Gameplay, playerLook, 1.15f);
            Assert.Equal(43f, continuity.Projection!.Value.Pitch);
            Assert.Equal(89f, continuity.Projection!.Value.Yaw);
            Assert.Equal(9f, continuity.Projection!.Value.Distance, 4);
            Step(continuity, CameraViewMode.Gameplay, playerLook, 1.4f);
            Assert.True(float.IsNaN(continuity.ReapplyOrbit!.Value.Pitch));
            Assert.True(float.IsNaN(continuity.ReapplyOrbit!.Value.Yaw));
        }

        [Fact]
        public void ElapsedRealTimeProducesTheSameBlendRegardlessOfHowManyFramesWereProcessed()
        {
            var sparse = Start();
            var dense = Start();
            foreach (var continuity in new[] { sparse, dense })
            {
                continuity.Handoff(scripted: true);
                Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 10f);
            }
            for (var frame = 1; frame <= 8; frame++)
                Step(dense, CameraViewMode.Gameplay, InteractionOverride, 10f + frame / 60f);

            Step(sparse, CameraViewMode.Gameplay, InteractionOverride, 10.15f);
            Step(dense, CameraViewMode.Gameplay, InteractionOverride, 10.15f);
            Assert.Equal(sparse.Projection!.Value.Pitch, dense.Projection!.Value.Pitch);
            Assert.Equal(sparse.Projection!.Value.Distance, dense.Projection!.Value.Distance);
        }

        [Fact]
        public void AnInterruptedCommitKeepsTheSelectionAndSceneResetClearsIt()
        {
            var continuity = Start();
            Step(continuity, CameraViewMode.Interaction, InteractionOverride, 1f);
            Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 2f);
            Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 2.4f);
            Assert.True(continuity.ReapplyOrbit.HasValue);
            continuity.Handoff(scripted: true);
            Assert.True(continuity.HasSelection);
            Assert.Null(continuity.ReapplyOrbit);
            Assert.Null(continuity.Projection);
            continuity.Reset();
            Assert.False(continuity.HasSelection);
            Step(continuity, CameraViewMode.Gameplay, InteractionOverride, 3f);
            Assert.Null(continuity.Projection);
        }

        private static CameraContinuity Start()
        {
            var continuity = new CameraContinuity();
            Step(continuity, CameraViewMode.Gameplay, Selected, 0f);
            continuity.Capture(Selected);
            return continuity;
        }

        private static CameraViewEvent Step(CameraContinuity continuity, CameraViewMode mode, CameraPerspective native, float now) =>
            continuity.Step(mode, native, 0.5f, now, 0.3f, true, 360f);
    }
}
