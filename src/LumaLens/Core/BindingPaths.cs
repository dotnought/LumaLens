using System;
using System.Collections.Generic;

namespace LumaLens.Core
{
    internal static class BindingPaths
    {
        internal static string[] Parse(string text, Action<string> invalid)
        {
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in (text ?? "").Split(','))
            {
                var path = part.Trim();
                if (path.Length == 0)
                    continue;

                if (!ValidPath(path))
                    invalid(path);
                else if (seen.Add(path))
                    paths.Add(path);
            }

            return paths.ToArray();
        }

        internal static bool Keyboard(string path) =>
            path.StartsWith("<Keyboard>/", StringComparison.OrdinalIgnoreCase);

        private static bool ValidPath(string path)
        {
            const string gamepad = "<Gamepad>/";
            const string keyboard = "<Keyboard>/";
            var prefixLength = Keyboard(path) ? keyboard.Length
                : path.StartsWith(gamepad, StringComparison.OrdinalIgnoreCase) ? gamepad.Length : 0;

            if (prefixLength == 0 || prefixLength == path.Length)
                return false;

            var hasSegment = false;
            for (var i = prefixLength; i < path.Length; i++)
            {
                var character = path[i];
                if (character == '/')
                {
                    if (!hasSegment)
                        return false;
                    hasSegment = false;
                }
                else if (char.IsLetterOrDigit(character) || character == '_')
                    hasSegment = true;
                else
                    return false;
            }

            return hasSegment;
        }
    }
}
