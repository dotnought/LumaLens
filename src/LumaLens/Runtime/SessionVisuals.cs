#if LUMALENS_DEV
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LumaLens.Runtime
{
    internal sealed class SessionVisuals
    {
        private readonly DiagnosticSession _session;
        private readonly Slot[] _slots = { new Slot(), new Slot(), new Slot() };
        private RenderTexture? _screen;
        private RenderTexture? _small;
        private int _pending;
        private bool _closed;
        private bool _failed;
        private float _next;

        internal SessionVisuals(DiagnosticSession session) => _session = session;

        internal void Capture(int frame, float seconds, int telemetryFrame, Pose? displayed, string camera, bool detailed, int maximumWidth)
        {
            if (!Due(seconds))
                return;

            // Do not leave a routine half-second gap at the beginning of a detail window.
            _next = seconds + (detailed ? 1f / 12f : 0.5f);
            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                _failed = true;
                _session.Record("visual-status", "\"reason\":\"asynchronous GPU readback unavailable\"", frame, seconds, true);
                return;
            }

            var slot = Array.Find(_slots, candidate => Interlocked.CompareExchange(ref candidate.Busy, 1, 0) == 0);
            if (slot == null)
            {
                _session.DropImage();
                return;
            }

            try
            {
                var sourceWidth = Screen.width;
                var sourceHeight = Screen.height;
                if (sourceWidth <= 0 || sourceHeight <= 0)
                {
                    slot.Free();
                    return;
                }
                var scale = Math.Min(1f, Math.Min((float)maximumWidth / sourceWidth, 640f / sourceHeight));
                var width = Math.Max(1, Mathf.RoundToInt(sourceWidth * scale));
                var height = Math.Max(1, Mathf.RoundToInt(sourceHeight * scale));
                if (!Prepare(sourceWidth, sourceHeight, width, height))
                {
                    slot.Free();
                    _session.DropImage();
                    return;
                }

                var bytes = checked(width * height * 4);
                if (slot.Bytes.Length != bytes)
                    slot.Bytes = new byte[bytes];
                var path = $"visuals/{frame:D9}.jpg";
                var pose = displayed is Pose known ? $",\"position\":{DiagnosticJson.V(known.position)},\"rotation\":{DiagnosticJson.Q(known.rotation)}" : "";
                var metadata = $"{{\"type\":\"image\",\"frame\":{frame},\"t\":{DiagnosticJson.N(seconds)},\"path\":\"{path}\"," +
                    $"\"width\":{width},\"height\":{height},\"telemetryFrame\":{telemetryFrame},\"displayCamera\":{DiagnosticJson.S(camera)}{pose}}}";

                ScreenCapture.CaptureScreenshotIntoRenderTexture(_screen!);
                Graphics.Blit(_screen, _small);
                _pending++;
                try
                {
                    AsyncGPUReadback.Request(_small!, 0, TextureFormat.RGBA32, request =>
                    {
                        try
                        {
                            if (_closed || request.hasError || !_session.CanImage)
                            {
                                slot.Free();
                                if (!_closed)
                                    _session.DropImage();
                                return;
                            }
                            request.GetData<byte>().CopyTo(slot.Bytes);
                            _session.Image(new DiagnosticSession.VisualFrame(path, metadata,
                                () => ImageConversion.EncodeArrayToJPG(slot.Bytes, GraphicsFormat.R8G8B8A8_UNorm,
                                    (uint)width, (uint)height, 0, 68), slot.Free));
                        }
                        catch (Exception error)
                        {
                            slot.Free();
                            _session.DropImage();
                            Disable(frame, seconds, error);
                        }
                        finally
                        {
                            if (--_pending == 0 && _closed)
                                ReleaseTextures();
                        }
                    });
                }
                catch
                {
                    _pending--;
                    throw;
                }
            }
            catch (Exception error)
            {
                slot.Free();
                _session.DropImage();
                Disable(frame, seconds, error);
            }
        }

        internal void Close()
        {
            if (_closed)
                return;
            _closed = true;
            for (var pending = 0; pending < _pending; pending++)
                _session.DropImage();
            if (_pending == 0)
                ReleaseTextures();
        }

        internal bool Due(float seconds) => !_closed && !_failed && _session.CanImage && seconds >= _next;

        internal void Prioritize(float seconds) => _next = Math.Min(_next, seconds + 0.08f);

        private bool Prepare(int screenWidth, int screenHeight, int width, int height)
        {
            if (_screen != null && _small != null && _screen.width == screenWidth && _screen.height == screenHeight &&
                _small.width == width && _small.height == height)
                return true;
            if (_pending > 0)
                return false;
            ReleaseTextures();
            _screen = NewTexture(screenWidth, screenHeight);
            _small = NewTexture(width, height);
            return true;
        }

        private static RenderTexture NewTexture(int width, int height)
        {
            var texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave };
            if (texture.Create())
                return texture;
            UnityEngine.Object.Destroy(texture);
            throw new InvalidOperationException("Render texture allocation failed.");
        }

        private void ReleaseTextures()
        {
            if (_screen != null)
                UnityEngine.Object.Destroy(_screen);
            if (_small != null)
                UnityEngine.Object.Destroy(_small);
            _screen = _small = null;
        }

        private void Disable(int frame, float seconds, Exception error)
        {
            _failed = true;
            _session.Record("visual-status", $"\"reason\":{DiagnosticJson.S(error.Message)}", frame, seconds, true);
        }

        private sealed class Slot
        {
            internal int Busy;
            internal byte[] Bytes = Array.Empty<byte>();
            internal void Free() => Volatile.Write(ref Busy, 0);
        }
    }
}
#endif
