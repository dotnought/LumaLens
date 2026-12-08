using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class PredictiveCollisionTests
    {
        [Fact]
        public void FeelerEasesInBeforeAConfirmedObstacleThenClampsImmediately()
        {
            const float desired = 9.211f;
            var hit = new OrbitClearanceResult(0.309f, 0.300f, OrbitLimit.SweptContact);
            var soft = CameraMath.FeelerDistance(desired, desired, hit, 1f);
            var first = CameraMath.PredictiveDistance(desired, 0.30f, soft, desired, 0.016f, 0.12f, 0.25f);
            var second = CameraMath.PredictiveDistance(desired, 0.30f, soft, first, 0.016f, 0.12f, 0.25f);
            Assert.InRange(first, soft + 0.01f, desired - 0.01f);
            Assert.InRange(second, soft + 0.01f, first - 0.01f);
            Assert.Equal(0.309f, CameraMath.PredictiveDistance(0.309f, 0.30f, soft, second, 0.016f, 0.12f, 0.25f));
        }

        [Fact]
        public void OpenPathUsesUnchangedOutwardRecovery()
        {
            var open = new OrbitClearanceResult(9f, 0.40f, OrbitLimit.Clear);
            var soft = CameraMath.FeelerDistance(9f, 9f, open, 0.75f);
            Assert.Equal(9f, CameraMath.PredictiveDistance(9f, 0.40f, soft, 9f, 0.016f, 0.12f, 0.25f));
            Assert.Equal(CameraMath.RecoverDistance(9f, 9f, 3f, 0.016f, 0.25f),
                CameraMath.PredictiveDistance(9f, 0.40f, soft, 3f, 0.016f, 0.12f, 0.25f));
        }

        [Theory]
        [InlineData((int)OrbitLimit.NoClearPose)]
        [InlineData((int)OrbitLimit.PoseQuerySaturated)]
        [InlineData((int)OrbitLimit.EndOverlap)]
        public void UnverifiedGroundOverlapDoesNotInfluenceTheCamera(int limit)
        {
            var forecast = new OrbitClearanceResult(0.30f, float.NaN, (OrbitLimit)limit);
            Assert.Equal(9f, CameraMath.FeelerDistance(9f, 9f, forecast, 1f));
        }

        [Fact]
        public void RealVisibilityHitCanGuideDampingAndPoseFloorStillApplies()
        {
            var forecast = new OrbitClearanceResult(2f, 0.4f, OrbitLimit.Visibility);
            var soft = CameraMath.FeelerDistance(10f, 10f, forecast, 0.75f);
            Assert.Equal(4f, soft, 4);
            Assert.Equal(5f, CameraMath.PredictiveDistance(10f, 5f, soft, 7f, 1f, 0f, 0.25f));
            Assert.Equal(10f, CameraMath.FeelerDistance(10f, 10f,
                new OrbitClearanceResult(0.30f, float.NaN, OrbitLimit.Visibility), 1f));
        }
    }
}
