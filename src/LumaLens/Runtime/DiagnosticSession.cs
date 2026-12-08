#if LUMALENS_DEV
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace LumaLens.Runtime
{
    internal static class DiagnosticJson
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        internal static string N(float x) => float.IsNaN(x) || float.IsInfinity(x) ? "null" : x.ToString("R", Invariant);
        internal static string V(Vector3 v) => $"[{N(v.x)},{N(v.y)},{N(v.z)}]";
        internal static string Q(Quaternion q) => $"[{N(q.x)},{N(q.y)},{N(q.z)},{N(q.w)}]";
        internal static string S(string? value)
        {
            if (value == null)
                return "null";
            var buffer = new StringBuilder(value.Length + 2).Append('"');
            foreach (var ch in value)
            {
                if (ch == '\\' || ch == '"')
                    buffer.Append('\\').Append(ch);
                else if (ch < 32)
                    buffer.Append("\\u").Append(((int)ch).ToString("x4", Invariant));
                else
                    buffer.Append(ch);
            }
            return buffer.Append('"').ToString();
        }
    }

    internal sealed class DiagnosticSession
    {
        private const long MiB = 1024 * 1024;
        private const long TextLimit = 96 * MiB;
        private const long ExportLimit = 23 * MiB;
        private const int ChunkLines = 256;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly BlockingCollection<Row> _rows = new BlockingCollection<Row>(768);
        private readonly BlockingCollection<VisualFrame> _images = new BlockingCollection<VisualFrame>(3);
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Thread _worker;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly long _imageLimit;
        private readonly string _manifest;
        private int _stopping;
        private int _droppedRows;
        private int _droppedImages;
        private int _imageFaults;
        private volatile bool _canImage = true;
        private volatile bool _running = true;

        internal DiagnosticSession(string root, int imageLimitMiB, string manifest)
        {
            DirectoryPath = Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}Z-{Guid.NewGuid():N}");
            _imageLimit = imageLimitMiB * MiB;
            _manifest = manifest;
            _worker = new Thread(WriteSession) { IsBackground = true, Name = "Luma Lens session writer" };
            _worker.Start();
        }

        internal string DirectoryPath { get; }
        internal bool Active => _running && Volatile.Read(ref _stopping) == 0;
        internal bool CanImage => Active && _canImage && _imageLimit > 0;
        internal void DropImage() => Interlocked.Increment(ref _droppedImages);

        internal void Record(string kind, string fields, int frame, float seconds, bool index = false, int colliderId = 0)
        {
            if (!Active)
                return;
            var text = $"{{\"type\":{DiagnosticJson.S(kind)},\"frame\":{frame},\"t\":{DiagnosticJson.N(seconds)},{fields}}}";
            if (!_rows.TryAdd(new Row(text, index, colliderId)))
                Interlocked.Increment(ref _droppedRows);
            else
                _wake.Set();
        }

        internal void Image(VisualFrame frame)
        {
            if (!CanImage || !_images.TryAdd(frame))
            {
                frame.Release();
                DropImage();
            }
            else
                _wake.Set();
        }

        internal void Close()
        {
            if (Interlocked.Exchange(ref _stopping, 1) != 0)
                return;
            _wake.Set();
            _worker.Join(1500); // The Unity process can exit with the flushed chunks intact.
        }

        private void WriteSession()
        {
            var chunkNo = 0;
            var inChunk = 0;
            var chunkBytes = 0;
            var texts = 0L;
            var visuals = 0L;
            var imageCount = 0;
            var lines = 0;
            var state = "complete";
            var export = "pending";
            var visualStatus = "available";
            StreamWriter? chunk = null;
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                Directory.CreateDirectory(Path.Combine(DirectoryPath, "timeline"));
                Directory.CreateDirectory(Path.Combine(DirectoryPath, "visuals"));
                Directory.CreateDirectory(Path.Combine(DirectoryPath, "colliders"));
                File.WriteAllText(Path.Combine(DirectoryPath, "session.json"), _manifest, Utf8);
                using (var resource = typeof(DiagnosticSession).Assembly.GetManifestResourceStream("LumaLens.SessionViewer.html"))
                {
                    if (resource != null)
                    {
                        using var viewer = File.Create(Path.Combine(DirectoryPath, "inspect.html"));
                        resource.CopyTo(viewer);
                    }
                }

                var lastFlush = TimeSpan.Zero;
                var root = Path.GetPathRoot(DirectoryPath);
                DriveInfo? drive = string.IsNullOrEmpty(root) ? null : new DriveInfo(root);
                using (var events = Writer("events.ndjson"))
                {
                    while (Active || _rows.Count > 0 || _images.Count > 0)
                    {
                        var hasWork = false;
                        for (var i = 0; i < 64 && _rows.TryTake(out var row); i++)
                        {
                            Append(row);
                            hasWork = true;
                        }
                        if (_images.TryTake(out var frame))
                        {
                            hasWork = true;
                            try
                            {
                                if (_canImage)
                                {
                                    var bytes = frame.Encode();
                                    if (bytes == null || bytes.Length == 0)
                                    {
                                        DropImage();
                                        if (++_imageFaults >= 3)
                                        {
                                            visualStatus = "encoder failed";
                                            _canImage = false;
                                        }
                                    }
                                    else if (visuals + bytes.Length > _imageLimit)
                                    {
                                        visualStatus = "visual budget reached";
                                        _canImage = false;
                                        DropImage();
                                    }
                                    else
                                    {
                                        // A partial JPEG is never referenced by the timeline.
                                        var path = Path.Combine(DirectoryPath, frame.Path);
                                        File.WriteAllBytes(path + ".tmp", bytes);
                                        File.Move(path + ".tmp", path);
                                        visuals += bytes.Length;
                                        imageCount++;
                                        Append(new Row(frame.Metadata, false));
                                    }
                                }
                                else
                                    DropImage();
                            }
                            catch (Exception)
                            {
                                DropImage();
                                if (++_imageFaults >= 3)
                                {
                                    visualStatus = "visual write failed";
                                    _canImage = false;
                                }
                            }
                            finally
                            {
                                frame.Release();
                            }
                        }

                        if (_clock.Elapsed - lastFlush >= TimeSpan.FromSeconds(1))
                        {
                            chunk?.Flush();
                            events.Flush();
                            lastFlush = _clock.Elapsed;
                            if (drive != null)
                            {
                                try
                                {
                                    var free = drive.AvailableFreeSpace;
                                    if (free < 256 * MiB)
                                    {
                                        visualStatus = "disk reserve reached";
                                        _canImage = false;
                                    }
                                    if (free < 32 * MiB)
                                    {
                                        state = "low disk space";
                                        _running = false;
                                        break;
                                    }
                                }
                                catch (IOException) { drive = null; }
                            }
                        }
                        if (!hasWork)
                            _wake.WaitOne(150);
                    }

                    void Append(Row row)
                    {
                        var size = Utf8.GetByteCount(row.Text) + 1;
                        if (texts + size > TextLimit)
                        {
                            _canImage = false;
                            Interlocked.Increment(ref _droppedRows);
                            return;
                        }
                        if (chunk == null || inChunk >= ChunkLines || chunkBytes + size > 256 * 1024)
                        {
                            chunk?.Dispose();
                            chunk = Writer($"timeline/{chunkNo++:D6}.ndjson");
                            inChunk = chunkBytes = 0;
                        }
                        chunk.WriteLine(row.Text);
                        if (row.Index && events.BaseStream.Position < 4 * MiB)
                            events.WriteLine(row.Text);
                        if (row.ColliderId > 0)
                            File.WriteAllText(Path.Combine(DirectoryPath, $"colliders/{row.ColliderId}.json"), row.Text, Utf8);
                        texts += size;
                        inChunk++;
                        chunkBytes += size;
                        lines++;
                    }
                }

                chunk?.Dispose();
                chunk = null;
                WriteSummary("pending");
                export = Export();
            }
            catch (Exception error)
            {
                state = "partial: " + error.Message;
            }
            finally
            {
                _running = false;
                _canImage = false;
                while (_images.TryTake(out var left))
                {
                    left.Release();
                    DropImage();
                }
                try
                {
                    chunk?.Dispose();
                    WriteSummary(export);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            void WriteSummary(string exportStatus)
            {
                File.WriteAllText(Path.Combine(DirectoryPath, "summary.json"),
                    $"{{\"state\":{DiagnosticJson.S(state)},\"rows\":{lines},\"visuals\":{imageCount}," +
                    $"\"droppedRows\":{_droppedRows},\"droppedVisuals\":{_droppedImages},\"visualFailures\":{_imageFaults}," +
                    $"\"textBytes\":{texts},\"visualBytes\":{visuals},\"visualStatus\":{DiagnosticJson.S(visualStatus)},\"export\":{DiagnosticJson.S(exportStatus)}}}", Utf8);
            }
        }

        private StreamWriter Writer(string path) =>
            new StreamWriter(Path.Combine(DirectoryPath, path), false, Utf8) { NewLine = "\n" };

        private string Export()
        {
            var temp = Path.Combine(DirectoryPath, "share.zip.partial");
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "session.json", "summary.json", "events.ndjson", "inspect.html" })
                {
                    var source = Path.Combine(DirectoryPath, name);
                    if (File.Exists(source) && new FileInfo(source).Length < MiB)
                        zip.CreateEntryFromFile(source, name, CompressionLevel.Fastest);
                }
                var omitted = false;
                // Each timeline file is bounded at 256 KiB. Reserve room for one
                // additional file and the archive index before admitting a chunk.
                foreach (var source in Directory.EnumerateFiles(Path.Combine(DirectoryPath, "timeline"), "*.ndjson")
                    .OrderBy(path => path, StringComparer.Ordinal))
                {
                    if (output.Position > ExportLimit - MiB)
                    {
                        omitted = true;
                        break;
                    }
                    zip.CreateEntryFromFile(source, "timeline/" + Path.GetFileName(source), CompressionLevel.Fastest);
                }
                foreach (var source in Directory.EnumerateFiles(Path.Combine(DirectoryPath, "colliders"), "*.json"))
                {
                    if (output.Position > ExportLimit - MiB)
                        break;
                    zip.CreateEntryFromFile(source, "colliders/" + Path.GetFileName(source), CompressionLevel.Fastest);
                }
                using var note = new StreamWriter(zip.CreateEntry("export.txt").Open(), Utf8);
                note.Write(omitted
                    ? "Share size reached. The local session retains all written telemetry and visuals."
                    : "All written timeline chunks included. Gameplay images remain in the local session.");
            }
            File.Move(temp, Path.Combine(DirectoryPath, "share.zip"));
            return "share.zip";
        }

        private readonly struct Row
        {
            internal readonly string Text;
            internal readonly bool Index;
            internal readonly int ColliderId;
            internal Row(string text, bool index, int colliderId = 0) =>
                (Text, Index, ColliderId) = (text, index, colliderId);
        }

        internal sealed class VisualFrame
        {
            internal readonly string Path;
            internal readonly string Metadata;
            internal readonly Func<byte[]> Encode;
            internal readonly Action Release;
            internal VisualFrame(string path, string metadata, Func<byte[]> encode, Action release) =>
                (Path, Metadata, Encode, Release) = (path, metadata, encode, release);
        }
    }
}
#endif
