namespace ShotDetector;

/// <summary>
/// A Stream that can seek, read in place as a file (an mp4 with its headers last), from <paramref name="origin"/>, where
/// the caller handed it over. Each reader gets a view with a position of its own, so the probe, the decoder and a second
/// read start at the origin and never move each other. <see cref="Spill"/> copies it to a temporary file for the ffmpeg
/// executable, which can't seek a pipe. The caller's stream isn't disposed.
/// </summary>
internal sealed class SeekableSource(Stream stream, long origin) : IDisposable
{
    readonly Lock _gate = new();
    TempFile? _spilled;
    Exception? _error;

    /// <summary>What it is called in messages (a Stream has no path).</summary>
    public const string Name = "the stream";

    /// <summary>The source from its first byte: seekable, its size known.</summary>
    public Stream Open() => new View(this);

    /// <summary>
    /// Fails if reading the stream has. FFmpeg takes a failed read while it lists the packets for the end of the file, which
    /// would leave the timestamps cut short.
    /// </summary>
    /// <exception cref="ShotDetectionException">A read failed.</exception>
    public void ThrowIfFailed()
    {
        if (_error is { } e)
            throw new ShotDetectionException(ShotDetectionError.DecodeFailed, $"Reading the stream failed: {e.Message}", e);
    }

    /// <summary>The source in a temporary file (copied once), deleted on Dispose.</summary>
    public string Spill(CancellationToken cancellationToken)
    {
        if (_spilled is null)
        {
            using var view = Open();
            _spilled = VideoReader.Spill([], view, cancellationToken);
        }

        return _spilled.Path;
    }

    /// <inheritdoc/>
    public void Dispose() => _spilled?.Dispose();

    int Read(long position, Span<byte> buffer)
    {
        lock (_gate)
        {
            try
            {
                if (stream.Position != origin + position)
                    stream.Position = origin + position;
                return stream.Read(buffer);
            }
            catch (Exception e)
            {
                _error ??= e;
                throw;
            }
        }
    }

    long Length
    {
        get
        {
            lock (_gate)
                return stream.Length - origin;
        }
    }

    sealed class View(SeekableSource source) : Stream
    {
        long _position;

        /// <inheritdoc/>
        public override bool CanRead => true;

        /// <inheritdoc/>
        public override bool CanSeek => true;

        /// <inheritdoc/>
        public override bool CanWrite => false;

        /// <inheritdoc/>
        public override long Length => source.Length;

        /// <inheritdoc/>
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <inheritdoc/>
        public override int Read(Span<byte> buffer)
        {
            int n = source.Read(_position, buffer);
            _position += n;
            return n;
        }

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin)
        {
            long to = offset + origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => _position,
                _ => Length,
            };
            if (to < 0)
                throw new IOException("A seek before the start of the stream.");
            return _position = to;
        }

        /// <inheritdoc/>
        public override void Flush()
        {
        }

        /// <inheritdoc/>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
