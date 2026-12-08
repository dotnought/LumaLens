#if LUMALENS_DEV
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
        private const long ExportLimit = 23 * MiB;
        private const int ChunkLines = 256;
        private const int ExportIncidentWindow = 8192;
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

        internal DiagnosticSession(string root, float imageLimitMiB, string manifest)
        {
            DirectoryPath = Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}Z-{Guid.NewGuid():N}");
            _imageLimit = (long)Math.Ceiling(imageLimitMiB * (double)MiB);
            _manifest = manifest;
            _worker = new Thread(WriteSession) { IsBackground = true, Name = "Luma Lens session writer" };
            _worker.Start();
            ThreadPool.QueueUserWorkItem(_ => RecoverExports(root, DirectoryPath));
        }

        internal string DirectoryPath { get; }
        internal bool Active => _running && Volatile.Read(ref _stopping) == 0;
        internal bool CanImage => Active && _canImage;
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
            _worker.Join(3000); // If the export needs longer, the next session can resume it.
        }

        private void WriteSession()
        {
            var chunkNo = 0;
            var incidentChunks = new Queue<int>();
            var lastIncidentChunk = -1;
            var inChunk = 0;
            var chunkBytes = 0;
            var texts = 0L;
            var visuals = 0L;
            var imageCount = 0;
            var lines = 0;
            var state = "complete";
            var exportQueued = false;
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
                                    else if (_imageLimit > 0 && visuals + bytes.Length > _imageLimit)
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
                        if (chunk == null || inChunk >= ChunkLines || chunkBytes + size > 256 * 1024)
                        {
                            chunk?.Dispose();
                            chunk = Writer($"timeline/{chunkNo++:D6}.ndjson");
                            inChunk = chunkBytes = 0;
                        }
                        chunk.WriteLine(row.Text);
                        if (row.Index)
                        {
                            if (chunkNo - 1 != lastIncidentChunk)
                            {
                                lastIncidentChunk = chunkNo - 1;
                                if (incidentChunks.Count == ExportIncidentWindow)
                                    incidentChunks.Dequeue();
                                incidentChunks.Enqueue(lastIncidentChunk);
                            }
                            if (events.BaseStream.Position < 4 * MiB)
                                events.WriteLine(row.Text);
                        }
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
                ReleaseImages();
                WriteSummary("pending");
                var pending = Path.Combine(DirectoryPath, "export.pending");
                File.WriteAllLines(pending + ".tmp", new[] { chunkNo.ToString(CultureInfo.InvariantCulture) }
                    .Concat(incidentChunks.Select(index => index.ToString(CultureInfo.InvariantCulture))), Utf8);
                File.Move(pending + ".tmp", pending);
                exportQueued = true;
                CompleteExport(DirectoryPath);
            }
            catch (Exception error)
            {
                state = "partial: " + error.Message;
            }
            finally
            {
                _running = false;
                _canImage = false;
                ReleaseImages();
                try
                {
                    chunk?.Dispose();
                    if (!exportQueued)
                        WriteSummary("unavailable");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            void ReleaseImages()
            {
                while (_images.TryTake(out var left))
                {
                    left.Release();
                    DropImage();
                }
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

        private static void RecoverExports(string root, string currentSession)
        {
            try
            {
                if (!Directory.Exists(root))
                    return;
                foreach (var directory in Directory.EnumerateDirectories(root))
                    if (directory != currentSession && File.Exists(Path.Combine(directory, "export.pending")))
                        CompleteExport(directory);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool CompleteExport(string directory)
        {
            var pending = Path.Combine(directory, "export.pending");
            try
            {
                var root = Path.GetPathRoot(directory);
                if (!string.IsNullOrEmpty(root) && new DriveInfo(root).AvailableFreeSpace < 64 * MiB)
                    return false;
                using (var journal = new StreamReader(new FileStream(pending, FileMode.Open, FileAccess.Read, FileShare.None), Utf8))
                {
                    var share = Path.Combine(directory, "share.zip");
                    var summaryPath = Path.Combine(directory, "summary.json");
                    var summary = File.ReadAllText(summaryPath, Utf8)
                        .Replace("\"export\":\"pending\"", "\"export\":\"share.zip\"");
                    if (!File.Exists(share))
                    {
                        if (!int.TryParse(journal.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out var chunks))
                            return false;
                        var incidents = new HashSet<int>();
                        string? line;
                        while ((line = journal.ReadLine()) != null)
                            if (int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < chunks)
                                incidents.Add(index);
                        Export(directory, chunks, incidents, summary);
                    }
                    File.WriteAllText(summaryPath + ".tmp", summary, Utf8);
                    File.Replace(summaryPath + ".tmp", summaryPath, null);
                }
                File.Delete(pending);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void Export(string directory, int chunkCount, HashSet<int> incidentChunks, string summary)
        {
            var temp = Path.Combine(directory, "share.zip.partial");
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                var omitted = false;
                using (var writer = new StreamWriter(zip.CreateEntry("summary.json").Open(), Utf8))
                    writer.Write(summary);
                foreach (var name in new[] { "session.json", "events.ndjson", "inspect.html" })
                {
                    var source = Path.Combine(directory, name);
                    if (File.Exists(source))
                        Add(source, name);
                }

                var context = new HashSet<int>();
                foreach (var index in incidentChunks)
                {
                    if (index > 0 && !incidentChunks.Contains(index - 1))
                        context.Add(index - 1);
                    if (index + 1 < chunkCount && !incidentChunks.Contains(index + 1))
                        context.Add(index + 1);
                }

                AddChunks(incidentChunks.OrderByDescending(index => index));
                AddChunks(context.OrderByDescending(index => index));
                foreach (var source in Directory.EnumerateFiles(Path.Combine(directory, "colliders"), "*.json"))
                {
                    if (output.Position > ExportLimit - MiB)
                    {
                        omitted = true;
                        break;
                    }
                    Add(source, "colliders/" + Path.GetFileName(source));
                }
                AddChunks(Enumerable.Range(0, chunkCount)
                    .Where(index => !incidentChunks.Contains(index) && !context.Contains(index)));

                using var note = new StreamWriter(zip.CreateEntry("export.txt").Open(), Utf8);
                note.Write(omitted
                    ? "Share size reached. Indexed incidents and their surrounding timeline chunks take priority. The local session retains all written telemetry and visuals."
                    : "All written timeline chunks included. Gameplay images remain in the local session.");

                void AddChunks(IEnumerable<int> indexes)
                {
                    foreach (var index in indexes)
                    {
                        if (output.Position > ExportLimit - MiB)
                        {
                            omitted = true;
                            break;
                        }
                        var name = $"timeline/{index:D6}.ndjson";
                        Add(Path.Combine(directory, name), name);
                    }
                }

                void Add(string source, string name)
                {
                    // Reserve room for the archive directory and compression overhead.
                    if (new FileInfo(source).Length > ExportLimit - MiB - output.Position)
                    {
                        omitted = true;
                        return;
                    }
                    zip.CreateEntryFromFile(source, name, CompressionLevel.Fastest);
                }
            }
            File.Move(temp, Path.Combine(directory, "share.zip"));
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
