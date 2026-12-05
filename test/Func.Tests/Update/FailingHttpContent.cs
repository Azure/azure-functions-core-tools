// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;

namespace Azure.Functions.Cli.Tests.Update;

internal sealed class FailingHttpContent(Exception failure, bool failOnOpen, Action? beforeFailure = null) : HttpContent
{
    private readonly Exception _failure = failure ?? throw new ArgumentNullException(nameof(failure));

    protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
    {
        if (failOnOpen)
        {
            beforeFailure?.Invoke();
            return Task.FromException<Stream>(_failure);
        }

        return Task.FromResult<Stream>(new FailingReadStream(_failure, beforeFailure));
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => throw new NotSupportedException();

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    private sealed class FailingReadStream(Exception failure, Action? beforeFailure) : Stream
    {
        private readonly Exception _failure = failure;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            ThrowFailure();
            return 0;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            beforeFailure?.Invoke();
            return ValueTask.FromException<int>(_failure);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            beforeFailure?.Invoke();
            return Task.FromException<int>(_failure);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private void ThrowFailure()
        {
            beforeFailure?.Invoke();
            throw _failure;
        }
    }
}
