// ZipStorer, by Jaime Olivares
// Website: http://github.com/jaime-olivares/zipstorer

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace System.IO.Compression
{
    /// <summary>
    /// Encryption type used for ZIP entries.
    /// </summary>
    public enum ZipEncryptionType : byte
    {
        /// <summary>No encryption.</summary>
        None = 0,
        /// <summary>AES with a 128-bit key.</summary>
        Aes128 = 1,
        /// <summary>AES with a 192-bit key.</summary>
        Aes192 = 2,
        /// <summary>AES with a 256-bit key.</summary>
        Aes256 = 3,
        /// <summary>Traditional PKWARE ZipCrypto. Supported for extraction only.</summary>
        ZipCrypto = 4,
        /// <summary>An encrypted entry whose encryption is not supported.</summary>
        Unsupported = 255
    }

    internal sealed class ZipEncrypt : Stream
    {
        private const int SaltLength128 = 8;
        private const int SaltLength192 = 12;
        private const int SaltLength256 = 16;
        private const int PasswordVerifierLength = 2;
        private const int AuthenticationCodeLength = 10;

        private readonly Stream stream;
        private readonly bool writing;
        private readonly Aes algorithm;
        private readonly ICryptoTransform aes;
        private readonly HMACSHA1 hmac;
        private readonly byte[] counter = new byte[16];
        private readonly byte[] keyStream = new byte[16];
        private byte[] ciphertextBuffer = new byte[65535];
        private readonly byte[] authenticationCode = new byte[AuthenticationCodeLength];
        private uint counterValue = 1;
        private int keyStreamOffset = 16;
        private long ciphertextRemaining;
        private bool authenticated;
        private bool disposed;

        private ZipEncrypt(Stream stream, bool writing, Aes algorithm, ICryptoTransform aes, HMACSHA1 hmac, long ciphertextLength)
        {
            this.stream = stream;
            this.writing = writing;
            this.algorithm = algorithm;
            this.aes = aes;
            this.hmac = hmac;
            this.ciphertextRemaining = ciphertextLength;
        }

        [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "The WinZip AES format requires HMAC-SHA1 for its authentication code.")]
        internal static ZipEncrypt CreateEncryptor(Stream output, byte[] password, ZipEncryptionType type)
        {
            int keyLength = GetKeyLength(type);
            int saltLength = GetSaltLength(type);
            byte[] salt = new byte[saltLength];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
                random.GetBytes(salt);

            byte[] derived = DeriveKeys(password, salt, keyLength);
            byte[] encryptionKey = new byte[keyLength];
            byte[] authenticationKey = new byte[keyLength];
            Buffer.BlockCopy(derived, 0, encryptionKey, 0, keyLength);
            Buffer.BlockCopy(derived, keyLength, authenticationKey, 0, keyLength);

            output.Write(salt, 0, salt.Length);
            output.Write(derived, keyLength * 2, PasswordVerifierLength);

            Aes algorithm = CreateAes(encryptionKey);
            var aes = algorithm.CreateEncryptor();
            var hmac = new HMACSHA1(authenticationKey);
            Array.Clear(derived, 0, derived.Length);
            Array.Clear(encryptionKey, 0, encryptionKey.Length);
            Array.Clear(authenticationKey, 0, authenticationKey.Length);
            return new ZipEncrypt(output, true, algorithm, aes, hmac, 0);
        }

        [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "The WinZip AES format requires HMAC-SHA1 for its authentication code.")]
        internal static ZipEncrypt CreateDecryptor(Stream input, byte[] password, ZipEncryptionType type, long compressedSize)
        {
            int keyLength = GetKeyLength(type);
            int saltLength = GetSaltLength(type);
            long overhead = saltLength + PasswordVerifierLength + AuthenticationCodeLength;
            if (compressedSize < overhead)
                throw new InvalidDataException("Invalid WinZip AES entry size.");

            byte[] salt = new byte[saltLength];
            ReadExactly(input, salt, 0, salt.Length);
            byte[] passwordVerifier = new byte[PasswordVerifierLength];
            ReadExactly(input, passwordVerifier, 0, passwordVerifier.Length);

            byte[] derived = DeriveKeys(password, salt, keyLength);
            int verifierDifference = 0;
            for (int i = 0; i < PasswordVerifierLength; i++)
                verifierDifference |= passwordVerifier[i] ^ derived[keyLength * 2 + i];
            if (verifierDifference != 0)
            {
                Array.Clear(derived, 0, derived.Length);
                throw new CryptographicException("The password is incorrect.");
            }

            byte[] encryptionKey = new byte[keyLength];
            byte[] authenticationKey = new byte[keyLength];
            Buffer.BlockCopy(derived, 0, encryptionKey, 0, keyLength);
            Buffer.BlockCopy(derived, keyLength, authenticationKey, 0, keyLength);
            Array.Clear(derived, 0, derived.Length);

            Aes algorithm = CreateAes(encryptionKey);
            // WinZip AES uses CTR mode, which applies the forward AES block cipher for both encryption and decryption.
            var aes = algorithm.CreateEncryptor();
            var hmac = new HMACSHA1(authenticationKey);
            Array.Clear(encryptionKey, 0, encryptionKey.Length);
            Array.Clear(authenticationKey, 0, authenticationKey.Length);
            return new ZipEncrypt(input, false, algorithm, aes, hmac, compressedSize - overhead);
        }

        public override bool CanRead => !this.writing && !this.disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => this.writing && !this.disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            if (this.writing)
                this.stream.Flush();
        }

        [SuppressMessage("Performance", "CA1510:Use ArgumentNullException.ThrowIfNull", Justification = "ThrowIfNull is unavailable on the netstandard2.0 and net48 targets.")]
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (this.writing)
                throw new NotSupportedException();
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(nameof(count), "Invalid buffer range.");
            if (count == 0)
                return 0;

            if (this.ciphertextRemaining == 0)
            {
                this.VerifyAuthenticationCode();
                return 0;
            }

            int bytesToRead = (int)Math.Min(Math.Min(count, this.ciphertextBuffer.Length), this.ciphertextRemaining);
            int bytesRead = this.stream.Read(this.ciphertextBuffer, 0, bytesToRead);
            if (bytesRead == 0)
                throw new EndOfStreamException("Unexpected end of WinZip AES entry.");

            this.hmac.TransformBlock(this.ciphertextBuffer, 0, bytesRead, this.ciphertextBuffer, 0);
            this.Transform(this.ciphertextBuffer, 0, bytesRead, buffer, offset);
            this.ciphertextRemaining -= bytesRead;
            if (this.ciphertextRemaining == 0)
                this.VerifyAuthenticationCode();
            return bytesRead;
        }

        [SuppressMessage("Performance", "CA1510:Use ArgumentNullException.ThrowIfNull", Justification = "ThrowIfNull is unavailable on the netstandard2.0 and net48 targets.")]
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!this.writing)
                throw new NotSupportedException();
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(nameof(count), "Invalid buffer range.");

            if (count > this.ciphertextBuffer.Length)
                this.ciphertextBuffer = new byte[count];
            this.Transform(buffer, offset, count, this.ciphertextBuffer, 0);
            if (count > 0)
            {
                this.hmac.TransformBlock(this.ciphertextBuffer, 0, count, this.ciphertextBuffer, 0);
                this.stream.Write(this.ciphertextBuffer, 0, count);
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !this.disposed)
            {
                try
                {
                    if (this.writing)
                    {
                        this.hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        byte[] tag = this.hmac.Hash;
                        this.stream.Write(tag, 0, AuthenticationCodeLength);
                    }
                }
                finally
                {
                    Array.Clear(this.counter, 0, this.counter.Length);
                    Array.Clear(this.keyStream, 0, this.keyStream.Length);
                    Array.Clear(this.ciphertextBuffer, 0, this.ciphertextBuffer.Length);
                    Array.Clear(this.authenticationCode, 0, this.authenticationCode.Length);
                    this.aes.Dispose();
                    this.algorithm.Dispose();
                    this.hmac.Dispose();
                    this.disposed = true;
                }
            }
            base.Dispose(disposing);
        }

        private void Transform(byte[] input, int inputOffset, int count, byte[] output, int outputOffset)
        {
            for (int i = 0; i < count; i++)
            {
                if (this.keyStreamOffset == this.keyStream.Length)
                {
                    if (this.counterValue == 0)
                        throw new CryptographicException("WinZip AES counter overflow.");

                    Array.Clear(this.counter, 0, this.counter.Length);
                    this.counter[0] = (byte)this.counterValue;
                    this.counter[1] = (byte)(this.counterValue >> 8);
                    this.counter[2] = (byte)(this.counterValue >> 16);
                    this.counter[3] = (byte)(this.counterValue >> 24);
                    this.aes.TransformBlock(this.counter, 0, this.counter.Length, this.keyStream, 0);
                    this.counterValue++;
                    this.keyStreamOffset = 0;
                }

                output[outputOffset + i] = (byte)(input[inputOffset + i] ^ this.keyStream[this.keyStreamOffset++]);
            }
        }

        private void VerifyAuthenticationCode()
        {
            if (this.authenticated)
                return;

            this.hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            ReadExactly(this.stream, this.authenticationCode, 0, this.authenticationCode.Length);
            int difference = 0;
            for (int i = 0; i < AuthenticationCodeLength; i++)
                difference |= this.authenticationCode[i] ^ this.hmac.Hash[i];
            this.authenticated = true;
            if (difference != 0)
                throw new CryptographicException("WinZip AES authentication failed.");
        }

        private static Aes CreateAes(byte[] key)
        {
            Aes algorithm = Aes.Create();
            algorithm.Mode = CipherMode.ECB;
            algorithm.Padding = PaddingMode.None;
            algorithm.Key = key;
            return algorithm;
        }

        [SuppressMessage("Security", "CA5379:Use Stronger Hash Algorithms When Hashing Data", Justification = "The WinZip AES key derivation format specifies PBKDF2-HMAC-SHA1 with 1000 iterations.")]
        private static byte[] DeriveKeys(byte[] password, byte[] salt, int keyLength)
        {
#if NET8_0_OR_GREATER
            return Rfc2898DeriveBytes.Pbkdf2(password, salt, 1000, HashAlgorithmName.SHA1, keyLength * 2 + PasswordVerifierLength);
#else
#if NETSTANDARD2_0
            using (var derive = new Rfc2898DeriveBytes(password, salt, 1000))
#else
            using (var derive = new Rfc2898DeriveBytes(password, salt, 1000, HashAlgorithmName.SHA1))
#endif
                return derive.GetBytes(keyLength * 2 + PasswordVerifierLength);
#endif
        }

        private static int GetKeyLength(ZipEncryptionType type)
        {
            switch (type)
            {
                case ZipEncryptionType.Aes128: return 16;
                case ZipEncryptionType.Aes192: return 24;
                case ZipEncryptionType.Aes256: return 32;
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        private static int GetSaltLength(ZipEncryptionType type)
        {
            switch (type)
            {
                case ZipEncryptionType.Aes128: return SaltLength128;
                case ZipEncryptionType.Aes192: return SaltLength192;
                case ZipEncryptionType.Aes256: return SaltLength256;
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int bytesRead = stream.Read(buffer, offset, count);
                if (bytesRead == 0)
                    throw new EndOfStreamException("Unexpected end of WinZip AES entry.");
                offset += bytesRead;
                count -= bytesRead;
            }
        }
    }
}
