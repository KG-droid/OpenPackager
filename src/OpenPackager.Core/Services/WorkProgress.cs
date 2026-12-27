using System.Globalization;

namespace OpenPackager.Core.Services;

/// <summary>Turns the bytes that were read or copied into progress, so a bar moves with the work rather than with the number of files.</summary>
/// <param name="what">What is going on, such as "Compressing files".</param>
/// <param name="total">All bytes there are to do.</param>
public sealed class WorkProgress(IProgress<BuildProgress>? progress, string what, long total)
{
    // Often enough to look smooth, and not so often that telling takes longer than the work.
    private const double Step = 0.005;
    private const long Milliseconds = 80;
    private readonly Lock gate = new();
    private long done, reportedAt;
    private double reported = -1;

    /// <summary>Counts bytes. Any thread may call this.</summary>
    public void Add(long bytes)
    {
        if (progress is null) return;
        lock (gate)
        {
            done += bytes;
            // What a file holds may have changed since it was measured.
            var fraction = total > 0 ? Math.Min(1, (double)done / total) : 1;
            if (fraction <= reported || reported >= 0 && fraction < 1 && fraction - reported < Step && Environment.TickCount64 - reportedAt < Milliseconds) return;
            (reported, reportedAt) = (fraction, Environment.TickCount64);
            progress.Report(new(total < 1_000_000 ? what : string.Create(CultureInfo.InvariantCulture, $"{what} ({Size(Math.Min(done, total))} of {Size(total)} MB)"), fraction));
        }
        string Size(long value) => (value / 1e6).ToString(total < 100_000_000 ? "0.0" : "N0", CultureInfo.InvariantCulture);
    }

    /// <summary>Copies a file with its times and attributes, and counts what was copied on the way.</summary>
    public void Copy(string from, string to, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var info = new FileInfo(from);
        if (progress is null || info is not { Exists: true, Length: > 1 << 20 }) { File.Copy(from, to, true); Add(info.Length); return; }
        using (var source = info.OpenRead())
        using (var target = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 0))
        {
            // Asking for the room at once keeps the file in one piece, and says right away when the disk is too small.
            target.SetLength(source.Length);
            var buffer = new byte[1 << 20];
            for (int read; (read = source.Read(buffer)) > 0; Add(read)) { cancellation.ThrowIfCancellationRequested(); target.Write(buffer, 0, read); }
            target.SetLength(target.Position);
        }
        File.SetLastWriteTimeUtc(to, info.LastWriteTimeUtc);
        File.SetAttributes(to, info.Attributes);
    }

    /// <summary>Opens a file for reading, and counts what is read from it.</summary>
    public Stream OpenRead(string path) => new Reader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16), this);

    /// <summary>A share of a longer task. What this gets as 0 to 1 becomes <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static IProgress<BuildProgress>? Part(IProgress<BuildProgress>? progress, double from, double to) => progress is null ? null : new Share(progress, from, to);

    /// <summary>For work that cannot be followed from inside: looks at how large the file it writes has become.</summary>
    public static void WhileWriting(IProgress<BuildProgress>? progress, string what, string path, long expected, Action work)
    {
        if (progress is null) { work(); return; }
        expected = Math.Max(2, expected);
        var meter = new WorkProgress(progress, what, expected);
        meter.Add(0);
        long seen = 0;
        void Look()
        {
            try { var length = File.Exists(path) ? new FileInfo(path).Length : 0; if (length > seen) { meter.Add(Math.Min(length, expected - 1) - seen); seen = Math.Min(length, expected - 1); } }
            catch (IOException) { }
        }
        using var end = new ManualResetEventSlim();
        var watcher = new Thread(() => { while (!end.Wait(100)) Look(); }) { IsBackground = true };
        watcher.Start();
        try { work(); }
        finally { end.Set(); watcher.Join(); }
        meter.Add(Math.Max(0, expected - seen));
    }

    private sealed class Share(IProgress<BuildProgress> progress, double from, double to) : IProgress<BuildProgress>
    {
        public void Report(BuildProgress value) => progress.Report(value.Fraction is { } f ? value with { Fraction = from + (to - from) * f } : value);
    }

    private sealed class Reader(FileStream file, WorkProgress meter) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => file.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) { var read = file.Read(buffer); meter.Add(read); return read; }
        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); base.Dispose(disposing); }
    }
}
