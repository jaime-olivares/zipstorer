// ZipStorer, by Jaime Olivares
// Website: http://github.com/jaime-olivares/zipstorer

namespace System.IO.Compression
{
    /// <summary>
    /// Represents an entry in Zip file directory
    /// </summary>
    public class ZipFileEntry
    {
        /// <summary>Compression method</summary>
        public ZipStorer.Compression Method { get; set; }
        /// <summary>Full path and filename as stored in Zip</summary>
        public string FilenameInZip { get; set; }
        /// <summary>Original file size</summary>
        public long FileSize { get; set; }
        /// <summary>Compressed file size</summary>
        public long CompressedSize { get; set; }
        /// <summary>Offset of header information inside Zip storage</summary>
        public long HeaderOffset { get; set; }
        /// <summary>Offset of file inside Zip storage</summary>
        public long FileOffset { get; set; }
        /// <summary>Size of header information</summary>
        public uint HeaderSize { get; set; }
        /// <summary>32-bit checksum of entire file</summary>
        public uint Crc32 { get; set; }
        /// <summary>Last modification time of file</summary>
        public DateTime ModifyTime { get; set; }
        /// <summary>Creation time of file</summary>
        public DateTime CreationTime { get; set; }
        /// <summary>Last access time of file</summary>
        public DateTime AccessTime { get; set; }
        /// <summary>User comment for file</summary>
        public string Comment { get; set; }
        /// <summary>True if UTF8 encoding for filename and comments, false if default (CP 437)</summary>
        public bool EncodeUTF8 { get; set; }
        /// <summary>Encryption type used for the file contents.</summary>
        public ZipEncryptionType EncryptionType { get; internal set; }
        internal ushort AesVendorVersion { get; set; }
        internal byte ZipCryptoCheckByte { get; set; }

        /// <summary>Overriden method</summary>
        /// <returns>Filename in Zip</returns>
        public override string ToString()
        {
            return this.FilenameInZip;
        }

        public override bool Equals(object obj)
        {
            ZipFileEntry o = obj as ZipFileEntry;
            
            if (o is null) 
                return false;
            
            return this.HeaderOffset == o.HeaderOffset;
        }

        public override int GetHashCode()
        {
            return this.FilenameInZip.GetHashCode() + this.FileSize.GetHashCode();
        }

        public bool IsZip64ExtNeeded(byte mask)
        {
            bool zip64 = false;
            
            if ((mask & 1) != 0) 
                zip64 = this.FileSize >= 0xFFFFFFFF || this.CompressedSize >= 0xFFFFFFFF;
            
            if (!zip64 && (mask & 2) != 0) 
                zip64 = this.HeaderOffset >= 0xFFFFFFFF;
            
            return zip64;
        }

        internal bool LocalHeaderUsesZip64 { get; set; }
        internal bool LocalHeaderNeedsZip64Reservation { get; set; }

        public byte[] CreateExtraInfo(bool localHeader)
        {
            if (this.EncryptionType == ZipEncryptionType.Unsupported)
                throw new NotSupportedException("Cannot write an entry with unsupported encryption.");
            if (this.EncryptionType == ZipEncryptionType.ZipCrypto)
                throw new NotSupportedException("ZipCrypto is supported for extraction only.");

            bool localHeaderZip64Sizes = localHeader &&
                (this.LocalHeaderNeedsZip64Reservation || this.FileSize >= 0xFFFFFFFF || this.CompressedSize >= 0xFFFFFFFF);
            var zip64FileSize = this.FileSize >= 0xFFFFFFFF || localHeaderZip64Sizes;
            var zip64CompSize = this.CompressedSize >= 0xFFFFFFFF || localHeaderZip64Sizes;
            var zip64Offset = !localHeader && this.HeaderOffset >= 0xFFFFFFFF;
            int offset = (zip64FileSize ? 8 : 0) + (zip64CompSize ? 8 : 0) + (zip64Offset ? 8 : 0);
            
            if (offset != 0) 
                offset += 4;

            byte[] aesInfo = this.EncryptionType != ZipEncryptionType.None ? CreateAesExtraInfo() : Array.Empty<byte>();
            byte[] buffer = new byte[offset + 36 + aesInfo.Length];

            if (offset > 0)
            {
                BitConverter.GetBytes((ushort)0x0001).CopyTo(buffer, 0); // ZIP64 Information
                BitConverter.GetBytes((ushort)(offset - 4)).CopyTo(buffer, 2); // Length
                int fieldOffset = 4;
                if (zip64FileSize)
                {
                    BitConverter.GetBytes(this.FileSize).CopyTo(buffer, fieldOffset);
                    fieldOffset += 8;
                }
                if (zip64CompSize)
                {
                    BitConverter.GetBytes(this.CompressedSize).CopyTo(buffer, fieldOffset);
                    fieldOffset += 8;
                }
                if (zip64Offset)
                    BitConverter.GetBytes(this.HeaderOffset).CopyTo(buffer, fieldOffset);
            }

            BitConverter.GetBytes((ushort)0x000A).CopyTo(buffer, offset); // NTFS FileTime
            BitConverter.GetBytes((ushort)32).CopyTo(buffer, offset + 2); // Length
            BitConverter.GetBytes((uint)0).CopyTo(buffer, offset + 4); // Reserved
            BitConverter.GetBytes((ushort)0x0001).CopyTo(buffer, offset + 8); // Tag 1
            BitConverter.GetBytes((ushort)24).CopyTo(buffer, offset + 10); // Size 1
            BitConverter.GetBytes(this.ModifyTime.ToFileTime()).CopyTo(buffer, offset + 12); // MTime
            BitConverter.GetBytes(this.AccessTime.ToFileTime()).CopyTo(buffer, offset + 20); // ATime
            BitConverter.GetBytes(this.CreationTime.ToFileTime()).CopyTo(buffer, offset + 28); // CTime

            aesInfo.CopyTo(buffer, offset + 36);
            return buffer;
        }

        public void ReadExtraInfo(byte[] buffer, int offset, int extraSize)
        {
#if NET8_0_OR_GREATER
            ArgumentNullException.ThrowIfNull(buffer);
#else
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
#endif
            if (offset < 0 || extraSize < 0 || offset > buffer.Length - extraSize)
                throw new InvalidDataException("Invalid ZIP extra field bounds.");

            int pos = offset;
            int end = offset + extraSize;
            uint tag, size;

            while (pos <= end - 4)
            {
                uint extraId = BitConverter.ToUInt16(buffer, pos);
                uint length = BitConverter.ToUInt16(buffer, pos + 2);
                if (pos + 4 + length > end)
                    throw new InvalidDataException("Invalid ZIP extra field length.");

                if (extraId == 0x0001) // ZIP64 Information
                {
                    int fieldOffset = 0;
                    bool readFileSize = this.FileSize == 0xFFFFFFFF;
                    bool readCompressedSize = this.CompressedSize == 0xFFFFFFFF;
                    bool readHeaderOffset = this.HeaderOffset == 0xFFFFFFFF;
                    if (readFileSize && fieldOffset + 8 <= length)
                    {
                        this.FileSize = BitConverter.ToInt64(buffer, pos + 4 + fieldOffset);
                        fieldOffset += 8;
                    }
                    if (readCompressedSize && fieldOffset + 8 <= length)
                    {
                        this.CompressedSize = BitConverter.ToInt64(buffer, pos + 4 + fieldOffset);
                        fieldOffset += 8;
                    }
                    if (readHeaderOffset && fieldOffset + 8 <= length)
                        this.HeaderOffset = BitConverter.ToInt64(buffer, pos + 4 + fieldOffset);
                }

                if (extraId == 0x9901) // WinZip AES
                {
                    if (length != 7 || buffer[pos + 6] != (byte)'A' || buffer[pos + 7] != (byte)'E')
                        throw new InvalidDataException("Invalid WinZip AES extra field.");
                    ushort vendorVersion = BitConverter.ToUInt16(buffer, pos + 4);
                    byte encryptionType = buffer[pos + 8];
                    ushort compressionMethod = BitConverter.ToUInt16(buffer, pos + 9);
                    this.EncryptionType = (vendorVersion == 1 || vendorVersion == 2) &&
                        (encryptionType == (byte)ZipEncryptionType.Aes128 ||
                            encryptionType == (byte)ZipEncryptionType.Aes192 ||
                            encryptionType == (byte)ZipEncryptionType.Aes256)
                        ? (ZipEncryptionType)encryptionType : ZipEncryptionType.Unsupported;
                    this.AesVendorVersion = vendorVersion;
                    this.Method = (ZipStorer.Compression)compressionMethod;
                }

                if (extraId == 0x000A) // NTFS FileTime
                {
                    tag = length >= 8 ? BitConverter.ToUInt16(buffer, pos + 8) : 0u;
                    size = length >= 10 ? BitConverter.ToUInt16(buffer, pos + 10) : 0u;

                    if (length >= 32 && tag == 1 && size == 24)
                    {
                        this.ModifyTime = DateTime.FromFileTime(BitConverter.ToInt64(buffer, pos + 12));
                        this.AccessTime = DateTime.FromFileTime(BitConverter.ToInt64(buffer, pos + 20));
                        this.CreationTime = DateTime.FromFileTime(BitConverter.ToInt64(buffer, pos + 28));
                    }
                }

                pos += (int)length + 4;
            }
        }

        private byte[] CreateAesExtraInfo()
        {
            byte[] info = new byte[11];
            BitConverter.GetBytes((ushort)0x9901).CopyTo(info, 0);
            BitConverter.GetBytes((ushort)7).CopyTo(info, 2);
            BitConverter.GetBytes(this.AesVendorVersion == 0 ? (ushort)2 : this.AesVendorVersion).CopyTo(info, 4);
            info[6] = (byte)'A';
            info[7] = (byte)'E';
            info[8] = (byte)this.EncryptionType;
            BitConverter.GetBytes((ushort)this.Method).CopyTo(info, 9);
            return info;
        }
    }
}
