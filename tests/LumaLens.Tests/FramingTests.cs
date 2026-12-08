using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class FramingTests
    {
        private static FramingSettings Default => new FramingSettings(true, 0.9f, 15f, 45f);

        [Theory]
        [InlineData(0f, 0.9f)]
        [InlineData(15f, 0.9f)]
        [InlineData(22.5f, 0.759375f)]
        [InlineData(30f, 0.45f)]
        [InlineData(37.5f, 0.140625f)]
        [InlineData(45f, 0f)]
        [InlineData(82f, 0f)]
        public void ElevationUsesSmoothstepBetweenFullAndNativeAngles(float angle, float expected)
        {
            Assert.Equal(expected, Default.Elevation(angle, null), 5);
        }

        [Fact]
        public void DiagnosticPitchIncludesTheConfiguredTerrainCorrection()
        {
            var nativeAngle = FramingSettings.ReconstructedPitch(45f, -37f, -10f, 1f);
            var halfCorrection = FramingSettings.ReconstructedPitch(45f, -37f, -10f, 0.5f);
            var manualAngle = FramingSettings.ReconstructedPitch(45f, -37f, -10f, 0f);

            Assert.Equal(35f, nativeAngle);
            Assert.Equal(21.5f, halfCorrection);
            Assert.Equal(8f, manualAngle);
        }

        [Theory]
        [InlineData(0f, 0f, 1f, 0f, 0.9f)]
        [InlineData(-1f, 0f, 0f, 0f, 0.9f)]
        [InlineData(0f, -0.08715574f, 0.9961947f, 5f, 0.9f)]
        [InlineData(0f, -0.5f, 0.8660254f, 30f, 0.45f)]
        [InlineData(0.6f, -1f, -0.8f, 45f, 0f)]
        [InlineData(0f, -0.8660254f, 0.5f, 60f, 0f)]
        [InlineData(0f, -1f, 0f, 90f, 0f)]
        [InlineData(0f, 1f, 0f, -90f, 0.9f)]
        public void PhysicalCameraDirectionsSelectTheExpectedElevation(float x, float y, float z, float degrees,
            float elevation)
        {
            var angle = FramingSettings.ViewingAngle(x, y, z);
            Assert.Equal(degrees, angle, 4);
            Assert.Equal(elevation, Default.Elevation(angle, null), 5);
        }

        [Fact]
        public void StaleNativePitchCanDisagreeWithThePoseIncludingTerrainCorrection()
        {
            var staleShallow = FramingSettings.ReconstructedPitch(45f, -40f, -40f, 1f);
            var steepPose = FramingSettings.ViewingAngle(0f, -0.8660254f, 0.5f);
            Assert.Equal(5f, staleShallow);
            Assert.Equal(0f, Default.Elevation(steepPose, null));

            var staleSteep = FramingSettings.ReconstructedPitch(45f, -40f, 30f, 1f);
            var levelPose = FramingSettings.ViewingAngle(0f, 0f, 1f);
            Assert.Equal(75f, staleSteep);
            Assert.Equal(0.9f, Default.Elevation(levelPose, null));
        }

        [Theory]
        [InlineData(0f, 0f, 0f)]
        [InlineData(float.NaN, 0f, 1f)]
        [InlineData(0f, float.NegativeInfinity, 1f)]
        public void MissingOrInvalidDirectionsKeepNativeFraming(float x, float y, float z)
        {
            var angle = FramingSettings.ViewingAngle(x, y, z);
            Assert.True(float.IsNaN(angle));
            Assert.Equal(0f, Default.Elevation(angle, null));
        }

        [Theory]
        [InlineData(45f, 15f)]
        [InlineData(20f, 20f)]
        [InlineData(100f, 40f)]
        public void InvertedOrCollapsedAnglesUseTheDefaultBlend(float full, float native)
        {
            var settings = new FramingSettings(true, 1.2f, full, native);
            Assert.Equal(15f, settings.FullAngle);
            Assert.Equal(45f, settings.NativeAngle);
            Assert.Equal(0.6f, settings.Elevation(30f, null));
        }

        [Fact]
        public void ConfigurationSanitizesHeightsAndAngles()
        {
            var nonFinite = new FramingSettings(true, float.NaN, float.NegativeInfinity, float.PositiveInfinity);
            var outOfBounds = new FramingSettings(true, 10f, -5f, 95f);
            Assert.Equal(0.9f, nonFinite.MaximumHeight);
            Assert.Equal(15f, nonFinite.FullAngle);
            Assert.Equal(45f, nonFinite.NativeAngle);
            Assert.Equal(3f, outOfBounds.MaximumHeight);
            Assert.Equal(0f, outOfBounds.FullAngle);
            Assert.Equal(90f, outOfBounds.NativeAngle);
            Assert.Equal(0f, new FramingSettings(true, -2f, 15f, 45f).Elevation(10f, null));
        }

        [Fact]
        public void ActualBodyScaleCanLowerTheConfiguredCap()
        {
            var smallCharacter = FramingSettings.TorsoRise(5f, 1f, 5f);
            var tallerCharacter = FramingSettings.TorsoRise(5f, 2f, 5f);
            Assert.Equal(0.6f, Default.Elevation(10f, smallCharacter), 5);
            Assert.Equal(0.9f, Default.Elevation(10f, tallerCharacter));
            Assert.Null(FramingSettings.TorsoRise(5f, 0f, 5f));
            Assert.Null(FramingSettings.TorsoRise(5f, float.NaN, 5f));
            Assert.Equal(0.9f, Default.Elevation(10f, null));
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(-0.2f)]
        [InlineData(0.02f)]
        [InlineData(float.NaN)]
        public void UnreliableTorsoEstimatesUseTheConfiguredHeight(float torsoRise)
        {
            var angle = FramingSettings.ViewingAngle(0f, 0f, 1f);
            Assert.Equal(0.9f, Default.Elevation(angle, torsoRise));
        }

        [Fact]
        public void PivotAboveEstimatedTorsoKeepsTheNegativeRiseForDiagnostics()
        {
            var rise = FramingSettings.TorsoRise(5f, 1f, 5.8f);
            Assert.Equal(-0.2f, rise!.Value, 4);
            Assert.Equal(0.9f, Default.HeightCap(rise));
        }

        [Fact]
        public void DisablingZeroHeightOrSteepPitchImmediatelyRestoresTheNativeInput()
        {
            const float elevated = 0.8f;
            var disabled = new FramingSettings(false, 0.9f, 15f, 45f);
            var zero = new FramingSettings(true, 0f, 15f, 45f);
            Assert.Equal(0f, FramingSettings.SmoothElevation(elevated, disabled.Elevation(5f, null), 0f));
            Assert.Equal(0f, FramingSettings.SmoothElevation(elevated, zero.Elevation(5f, null), 0f));
            Assert.Equal(0f, FramingSettings.SmoothElevation(elevated, Default.Elevation(45f, null), 0.016f));
            Assert.Equal(0f, Default.Elevation(float.NaN, null));
        }

        [Theory]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(144)]
        public void RiseIsSmoothIndependentOfFrameRateAndDoesNotAccumulate(int framesPerSecond)
        {
            var elevation = 0f;
            for (var frame = 0; frame < framesPerSecond; frame++)
            {
                var next = FramingSettings.SmoothElevation(elevation, Default.Elevation(15f, null), 1f / framesPerSecond);
                Assert.InRange(next, elevation, 0.9f);
                elevation = next;
            }

            Assert.Equal(0.9f, elevation, 3);
            Assert.Equal(0.45f, FramingSettings.SmoothElevation(elevation, Default.Elevation(30f, null), 0.016f));
        }
    }
}
