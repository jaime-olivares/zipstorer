// ZipStorer, by Jaime Olivares
// Website: http://github.com/jaime-olivares/zipstorer

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace System.IO.Compression
{
    /// <summary>
    /// Decrypts the traditional PKWARE ZipCrypto stream format.
    /// </summary>
    internal sealed class ZipCryptoDecryptStream : Stream
    {
        private const int EncryptionHeaderLength = 12;
        private const uint InitialKey0 = 0x12345678;
        private const uint InitialKey1 = 0x23456789;
        private const uint InitialKey2 = 0x34567890;
        private const uint KeyMultiplier = 134775813;

        private readonly Stream stream;
        private long bytesRemaining;
        private uint key0 = InitialKey0;
        private uint key1 = InitialKey1;
        private uint key2 = InitialKey2;
        private bool disposed;

        [SuppressMessage("Performance", "CA1510:Use ArgumentNullException.ThrowIfNull", Justification = "ThrowIfNull is unavailable on the netstandard2.0 and net48 targets.")]
        internal ZipCryptoDecryptStream(Stream stream, byte[] password, long compressedSize, byte checkByte)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));
            if (password == null)
                throw new ArgumentNullException(nameof(password));
            if (compressedSize < EncryptionHeaderLength)
                throw new InvalidDataException("Invalid ZipCrypto entry size.");

            this.stream = stream;
            this.bytesRemaining = compressedSize - EncryptionHeaderLength;
            foreach (byte value in password)
                this.updateKeys(value);

            byte[] header = new byte[EncryptionHeaderLength];
            readExactly(stream, header);
            byte decryptedCheckByte = 0;
            for (int i = 0; i < header.Length; i++)
            {
                byte value = this.decryptByte(header[i]);
                if (i == header.Length - 1)
                    decryptedCheckByte = value;
            }

            if (decryptedCheckByte != checkByte)
                throw new CryptographicException("The password is incorrect or the ZipCrypto header is invalid.");
        }

        public override bool CanRead => !this.disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            validateBuffer(buffer, offset, count);
            this.throwIfDisposed();
            if (count == 0 || this.bytesRemaining == 0)
                return 0;

            int bytesToRead = (int)Math.Min(count, this.bytesRemaining);
            int bytesRead = this.stream.Read(buffer, offset, bytesToRead);
            if (bytesRead == 0)
                throw new EndOfStreamException("Unexpected end of ZipCrypto entry.");

            this.decrypt(buffer, offset, bytesRead);
            this.bytesRemaining -= bytesRead;
            return bytesRead;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            validateBuffer(buffer, offset, count);
            this.throwIfDisposed();
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<int>(cancellationToken);
            if (count == 0 || this.bytesRemaining == 0)
                return Task.FromResult(0);

            return this.readAsync(buffer, offset, (int)Math.Min(count, this.bytesRemaining), cancellationToken);
        }

#if NET8_0_OR_GREATER
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            this.throwIfDisposed();
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<int>(cancellationToken);
            if (buffer.Length == 0 || this.bytesRemaining == 0)
                return ValueTask.FromResult(0);

            return this.readAsync(buffer.Slice(0, (int)Math.Min(buffer.Length, this.bytesRemaining)), cancellationToken);
        }
#endif

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                this.disposed = true;
            base.Dispose(disposing);
        }

        private async Task<int> readAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int bytesRead = await this.stream.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
                throw new EndOfStreamException("Unexpected end of ZipCrypto entry.");

            this.decrypt(buffer, offset, bytesRead);
            this.bytesRemaining -= bytesRead;
            return bytesRead;
        }

#if NET8_0_OR_GREATER
        private async ValueTask<int> readAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            int bytesRead = await this.stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
                throw new EndOfStreamException("Unexpected end of ZipCrypto entry.");

            this.decrypt(buffer.Slice(0, bytesRead));
            this.bytesRemaining -= bytesRead;
            return bytesRead;
        }
#endif

        private void decrypt(byte[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                buffer[offset + i] = this.decryptByte(buffer[offset + i]);
        }

#if NET8_0_OR_GREATER
        private void decrypt(Memory<byte> buffer)
        {
            for (int i = 0; i < buffer.Length; i++)
                buffer.Span[i] = this.decryptByte(buffer.Span[i]);
        }
#endif

        private byte decryptByte(byte value)
        {
            uint temp = this.key2 | 2;
            byte plain = (byte)(value ^ unchecked((byte)((temp * (temp ^ 1)) >> 8)));
            this.updateKeys(plain);
            return plain;
        }

        private void updateKeys(byte value)
        {
            this.key0 = ZipCrc32.UpdateCRC(this.key0, value);
            this.key1 = unchecked((this.key1 + (byte)this.key0) * KeyMultiplier + 1);
            this.key2 = ZipCrc32.UpdateCRC(this.key2, (byte)(this.key1 >> 24));
        }

        [SuppressMessage("Performance", "CA1510:Use ArgumentNullException.ThrowIfNull", Justification = "ThrowIfNull is unavailable on the netstandard2.0 and net48 targets.")]
        private static void validateBuffer(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(nameof(count), "Invalid buffer range.");
        }

        [SuppressMessage("Performance", "CA1513:Use ObjectDisposedException.ThrowIf", Justification = "ThrowIf is unavailable on the netstandard2.0 and net48 targets.")]
        private void throwIfDisposed()
        {
            if (this.disposed)
                throw new ObjectDisposedException(nameof(ZipCryptoDecryptStream));
        }

        private static void readExactly(Stream stream, byte[] buffer)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int bytesRead = stream.Read(buffer, offset, buffer.Length - offset);
                if (bytesRead == 0)
                    throw new EndOfStreamException("Unexpected end of ZipCrypto encryption header.");
                offset += bytesRead;
            }
        }
    }
}
