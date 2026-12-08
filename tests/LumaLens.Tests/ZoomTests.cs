using System;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class ZoomTests
    {
        private static ZoomSettings Settings(float smoothing = 0.11f) =>
            new ZoomSettings(0.35f, 1.5f, 1f, 0.75f, 0.06f, 0.16f, smoothing);

        [Theory]
        [InlineData(20)]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(144)]
        [InlineData(240)]
        public void HoldAndSmoothingAreIndependentOfFrameRate(int rate)
        {
            var zoom = new ZoomMotion(1f);
            for (var frame = 0; frame < rate / 2; frame++)
                zoom.Step(Settings(), new ZoomButtons(true, false), 1f / rate);

            Assert.Equal(0.685f, zoom.Target, 5);
            var tapDecay = 0.06 * Math.Exp(-0.5 / 0.11);
            var holdLag = 0.75 * 0.11 * (1 - Math.Exp(-0.34 / 0.11));
            Assert.Equal((float)(0.685 + tapDecay + holdLag), zoom.Current, 5);
        }

        [Theory]
        [InlineData(true, false, 0.94f)]
        [InlineData(false, true, 1.06f)]
        public void ShortTapIsOneAdjustmentWithSmoothConvergence(bool zoomIn, bool zoomOut, float expected)
        {
            var zoom = new ZoomMotion(1f);
            zoom.Step(Settings(), new ZoomButtons(false, false, zoomIn, zoomOut), 1f / 60);
            Assert.Equal(expected, zoom.Target, 5);
            Assert.InRange(zoom.Current, Math.Min(expected, 1f), Math.Max(expected, 1f));
            Assert.NotEqual(expected, zoom.Current);
            for (var frame = 0; frame < 120; frame++)
                zoom.Step(Settings(), default, 1f / 60);
            Assert.Equal(expected, zoom.Current, 5);
        }

        [Fact]
        public void ReleasingAButtonStopsChangingTheSelectedDistance()
        {
            var zoom = new ZoomMotion(1f);
            zoom.Step(Settings(), new ZoomButtons(false, true), 0.3f);
            var selected = zoom.Target;
            zoom.Step(Settings(), default, 1f);
            Assert.Equal(selected, zoom.Target);
            Assert.Equal(selected, zoom.Current, 4);
        }

        [Fact]
        public void OpposingButtonsCancelAndReleaseDoesNotSynthesizeATap()
        {
            var zoom = new ZoomMotion(1f);
            zoom.Step(Settings(0), new ZoomButtons(true, true, true, true), 0.4f);
            Assert.Equal(1f, zoom.Target);
            zoom.Step(Settings(0), new ZoomButtons(false, true), 0.1f);
            Assert.Equal(1f, zoom.Target);
            zoom.Step(Settings(0), new ZoomButtons(false, true), 0.2f);
            Assert.Equal(1.105f, zoom.Target, 5);
            zoom.Step(Settings(0), new ZoomButtons(true, true), 5f);
            Assert.Equal(1.105f, zoom.Target, 5);
        }

        [Theory]
        [InlineData(true, false, 0.35f)]
        [InlineData(false, true, 1.5f)]
        public void LongHoldsSaturateWithoutOvershoot(bool zoomIn, bool zoomOut, float limit)
        {
            var zoom = new ZoomMotion(1f);
            for (var frame = 0; frame < 30; frame++)
            {
                var last = zoom.Current;
                zoom.Step(Settings(), new ZoomButtons(zoomIn, zoomOut), 0.2f);
                Assert.InRange(zoom.Current, Math.Min(last, limit), Math.Max(last, limit));
                Assert.InRange(zoom.Target, 0.35f, 1.5f);
            }

            Assert.Equal(limit, zoom.Current, 5);
            Assert.Equal(limit, zoom.Target);
        }

        [Fact]
        public void InvalidBoundsAndTuningAreSanitized()
        {
            var invalid = new ZoomSettings(4, -2, float.NaN, float.PositiveInfinity, float.NegativeInfinity, -1, float.NaN);
            Assert.Equal(ZoomSettings.HardMinimum, invalid.Min);
            Assert.Equal(ZoomSettings.HardMaximum, invalid.Max);
            Assert.Equal(1f, invalid.Initial);
            Assert.Equal(0.75f, invalid.Speed);
            Assert.Equal(0.06f, invalid.Tap);
            Assert.Equal(0f, invalid.Delay);
            Assert.Equal(0.11f, invalid.Smoothing);
        }

        [Fact]
        public void LiveRangeChangesClampCurrentAndTargetBeforeContinuing()
        {
            var zoom = new ZoomMotion(0.4f);
            var restricted = new ZoomSettings(0.6f, 0.95f, 1f, 0.75f, 0.06f, 0.16f, 0.11f);
            zoom.Step(restricted, default, 1f / 60);
            Assert.Equal(0.6f, zoom.Current);
            Assert.Equal(0.6f, zoom.Target);
        }

        [Theory]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        [InlineData(-1f)]
        public void InvalidDeltaTimeCannotDriveAContinuousHold(float time)
        {
            var zoom = new ZoomMotion(1f);
            zoom.Step(Settings(), new ZoomButtons(true, false), time);
            Assert.Equal(0.94f, zoom.Target, 5);
            Assert.Equal(1f, zoom.Current);
        }

        [Fact]
        public void ResetWinsOverHeldZoomAndReturnsToPreferred()
        {
            var settings = new ZoomSettings(0.35f, 1.5f, 1.2f, 0.75f, 0.06f, 0.16f, 0);
            var zoom = new ZoomMotion(0.45f);
            zoom.Step(settings, new ZoomButtons(true, false, resetPressed: true), 0.5f);
            Assert.Equal(1.2f, zoom.Target);
            Assert.Equal(1.2f, zoom.Current);
        }

        [Fact]
        public void SuspensionAndReenableKeepPreferenceAndRequireNeutralInput()
        {
            var zoom = new ZoomMotion(0.8f);
            zoom.CancelInput();
            zoom.ResumeFromVanilla(Settings());
            Assert.Equal(1f, zoom.Current);
            Assert.Equal(0.8f, zoom.Target);
            zoom.Step(Settings(), new ZoomButtons(true, false), 0.5f);
            Assert.Equal(0.8f, zoom.Target);
            zoom.Step(Settings(), default, 0.1f);
            zoom.Step(Settings(), new ZoomButtons(true, false), 0.01f);
            Assert.Equal(0.74f, zoom.Target, 5);
        }

        [Fact]
        public void NativeLevelDistanceAndSliderRemainIndependentFromPreference()
        {
            var zoom = new ZoomMotion(0.5f);
            var outside = CameraMath.ScaleDistance(8f * 0.9f, zoom.Current);
            var inside = CameraMath.ScaleDistance(6f * 0.9f, zoom.Current);
            var afterSlider = CameraMath.ScaleDistance(6f * 0.85f, zoom.Current);
            Assert.Equal(3.6f, outside, 5);
            Assert.Equal(2.7f, inside, 5);
            Assert.Equal(2.55f, afterSlider, 5);
            Assert.Equal(outside, CameraMath.ScaleDistance(8f * 0.9f, zoom.Current));
        }

        [Fact]
        public void InvalidDistanceCalculationPreservesNativeValue()
        {
            Assert.Equal(8, CameraMath.ScaleDistance(8, float.NaN));
            Assert.Equal(8, CameraMath.ScaleDistance(8, float.PositiveInfinity));
            Assert.Equal(8, CameraMath.ScaleDistance(8, 0));
            Assert.Equal(float.MaxValue, CameraMath.ScaleDistance(float.MaxValue, 3));
            Assert.Equal(float.Epsilon, CameraMath.ScaleDistance(float.Epsilon, 0.1f));
            Assert.True(float.IsNaN(CameraMath.ScaleDistance(float.NaN, 0.5f)));
        }
    }
}
