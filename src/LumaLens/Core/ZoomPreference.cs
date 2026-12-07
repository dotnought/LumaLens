using System.Globalization;

namespace LumaLens.Core
{
    internal sealed class ZoomPreference
    {
        private readonly double _debounce;
        private float? _saved;
        private float _observed;
        private double _changedAt;
        private bool _changed;

        internal ZoomPreference(float? saved, float initial, double debounce = 1.5)
        {
            _saved = saved;
            _observed = initial;
            _debounce = debounce;
        }

        internal static float? Parse(string text) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && CameraMath.Finite(value) && value > 0 ? value : (float?)null;

        internal static string Serialize(float value) => value.ToString("R", CultureInfo.InvariantCulture);

        internal void Observe(float target, double now)
        {
            if (target == _observed)
                return;

            _observed = target;
            _changedAt = now;
            _changed = true;
        }

        internal bool ShouldSave(double now, bool remember, bool busy, bool flush) =>
            remember && _changed && (!_saved.HasValue || _observed != _saved.Value)
                && (flush || (!busy && now - _changedAt >= _debounce));

        internal void Saved()
        {
            _saved = _observed;
            _changed = false;
        }
    }
}
