using System;
using System.IO;
using BepInEx.Logging;
using LumaLens.Core;

namespace LumaLens.Runtime
{
    internal sealed class PreferenceFile
    {
        private readonly string _path;
        private readonly string _temporary;
        private readonly ManualLogSource _log;
        private bool _reportedFailure;

        internal PreferenceFile(string path, ManualLogSource log)
        {
            _path = path;
            _temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            _log = log;
        }

        internal float? Read()
        {
            try
            {
                if (!File.Exists(_path))
                    return null;

                var preference = ZoomPreference.Parse(File.ReadAllText(_path));
                if (!preference.HasValue)
                    _log.LogWarning($"Zoom preference in '{_path}' is invalid. Using the configured preferred distance.");
                return preference;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                _log.LogWarning($"Could not read zoom preference '{_path}': {error.Message}");
                return null;
            }
        }

        internal bool Write(float target)
        {
            try
            {
                File.WriteAllText(_temporary, ZoomPreference.Serialize(target) + Environment.NewLine);
                if (File.Exists(_path))
                    File.Replace(_temporary, _path, null);
                else
                    File.Move(_temporary, _path);

                _reportedFailure = false;
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                if (!_reportedFailure)
                    _log.LogWarning($"Could not save zoom preference '{_path}': {error.Message}");
                _reportedFailure = true;
                return false;
            }
        }
    }
}
