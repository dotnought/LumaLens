using System;

namespace LumaLens.Core
{
    internal readonly struct ZoomButtons
    {
        internal ZoomButtons(bool inHeld, bool outHeld, bool inPressed = false, bool outPressed = false,
            bool resetHeld = false, bool resetPressed = false)
        {
            InHeld = inHeld;
            OutHeld = outHeld;
            InPressed = inPressed;
            OutPressed = outPressed;
            ResetHeld = resetHeld;
            ResetPressed = resetPressed;
        }

        internal bool InHeld { get; }
        internal bool OutHeld { get; }
        internal bool InPressed { get; }
        internal bool OutPressed { get; }
        internal bool ResetHeld { get; }
        internal bool ResetPressed { get; }

        internal bool Any => InHeld || OutHeld || ResetHeld || InPressed || OutPressed || ResetPressed;
    }

    internal sealed class ZoomMotion
    {
        private double _target;
        private double _current;
        private double _heldFor;
        private int _lastDirection;
        private bool _opposed;
        private bool _resetHeld;
        private bool _needsNeutral;

        internal ZoomMotion(float initial)
        {
            _target = initial;
            _current = initial;
        }

        internal float Target => (float)_target;
        internal float Current => (float)_current;
        internal bool HasActiveButtons { get; private set; }

        internal void CancelInput()
        {
            _lastDirection = 0;
            _heldFor = 0;
            _opposed = false;
            _resetHeld = false;
            _needsNeutral = true;
            HasActiveButtons = false;
        }

        internal void ResumeFromVanilla(ZoomSettings settings) => _current = settings.Bound(1f);

        internal void Reset(ZoomSettings settings) => _target = settings.Initial;

        internal void Step(ZoomSettings settings, ZoomButtons input, float deltaTime)
        {
            _target = CameraMath.Clamp(_target, settings.Min, settings.Max);
            _current = CameraMath.Clamp(_current, settings.Min, settings.Max);
            var elapsed = CameraMath.Finite(deltaTime) ? Math.Max(0, deltaTime) : 0;

            if (_needsNeutral)
            {
                _needsNeutral = input.Any;
                input = default;
            }

            HasActiveButtons = input.Any;
            var zoomIn = input.InHeld || input.InPressed;
            var zoomOut = input.OutHeld || input.OutPressed;
            var direction = (zoomOut ? 1 : 0) - (zoomIn ? 1 : 0);
            var reset = input.ResetPressed || (input.ResetHeld && !_resetHeld);
            _resetHeld = input.ResetHeld;

            if (reset)
                Reset(settings);

            if (direction == 0 || reset || input.ResetHeld)
            {
                _lastDirection = 0;
                _heldFor = 0;
                _opposed = zoomIn && zoomOut;
                Follow(_target, elapsed, settings.Smoothing);
                return;
            }

            var held = direction < 0 ? input.InHeld : input.OutHeld;
            var pressed = direction < 0 ? input.InPressed : input.OutPressed;
            if (direction != _lastDirection)
            {
                if (!_opposed || pressed)
                    _target = CameraMath.Clamp(_target + direction * settings.Tap, settings.Min, settings.Max);
                _heldFor = 0;
            }

            _opposed = false;
            _lastDirection = held ? direction : 0;
            if (!held)
            {
                _heldFor = 0;
                Follow(_target, elapsed, settings.Smoothing);
                return;
            }

            var wait = Math.Min(elapsed, Math.Max(0, settings.Delay - _heldFor));
            if (wait > 0)
                Follow(_target, wait, settings.Smoothing);

            var movingTime = elapsed - wait;
            _heldFor = Math.Min(settings.Delay, _heldFor + elapsed);
            var limit = direction < 0 ? settings.Min : settings.Max;
            var travelTime = Math.Min(movingTime, Math.Abs(limit - _target) / settings.Speed);
            if (travelTime > 0)
            {
                var next = CameraMath.Clamp(_target + direction * settings.Speed * travelTime, settings.Min, settings.Max);
                Follow(next, travelTime, settings.Smoothing);
            }

            Follow(_target, movingTime - travelTime, settings.Smoothing);
            _current = CameraMath.Clamp(_current, settings.Min, settings.Max);
        }

        // Integrate an exponential filter against the linearly moving zoom target.
        private void Follow(double next, double seconds, double smoothing)
        {
            if (smoothing == 0)
                _current = next;
            else if (seconds > 0)
            {
                var decay = Math.Exp(-seconds / smoothing);
                var slope = (next - _target) / seconds;
                _current = next + (_current - _target) * decay - slope * smoothing * (1 - decay);
                if (Math.Abs(_current - next) < 0.000001 && slope == 0)
                    _current = next;
            }

            _target = next;
        }
    }
}
