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
        /// <summary>True if the file contents are encrypted.</summary>
        public bool IsEncrypted { get; internal set; }
        /// <summary>Encryption strength when the entry uses WinZip AES.</summary>
        public ZipEncryptionStrength EncryptionStrength { get; internal set; }
        internal ushort AesVendorVersion { get; set; }
        internal bool IsAesEncrypted =>
            this.EncryptionStrength == ZipEncryptionStrength.Aes128 ||
            this.EncryptionStrength == ZipEncryptionStrength.Aes256;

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

        public byte[] CreateExtraInfo(bool localHeader)
        {
            var zip64FileSize = this.FileSize >= 0xFFFFFFFF || localHeader && this.FileSize == 0;
            var zip64CompSize = this.CompressedSize >= 0xFFFFFFFF || localHeader && (this.FileSize == 0 || this.FileSize >= 0xFFFFFFFF);
            var zip64Offset = !localHeader && this.HeaderOffset >= 0xFFFFFFFF;
            int offset = (zip64FileSize ? 8 : 0) + (zip64CompSize ? 8 : 0) + (zip64Offset ? 8 : 0);
            
            if (offset != 0) 
                offset += 4;

            byte[] aesInfo = this.IsAesEncrypted ? CreateAesExtraInfo() : Array.Empty<byte>();
            byte[] buffer = new byte[offset + 36 + aesInfo.Length];

            if (offset > 0)
            {
                BitConverter.GetBytes((ushort)0x0001).CopyTo(buffer, 0); // ZIP64 Information
                BitConverter.GetBytes((ushort)(offset - 4)).CopyTo(buffer, 2); // Length
                BitConverter.GetBytes(zip64FileSize ? this.FileSize : zip64CompSize ? this.CompressedSize : this.HeaderOffset).CopyTo(buffer, 4);
                
                if (zip64CompSize || zip64Offset) 
                    BitConverter.GetBytes(zip64CompSize ? this.CompressedSize : this.HeaderOffset).CopyTo(buffer, 12);
                
                if (zip64Offset) 
                    BitConverter.GetBytes(this.HeaderOffset).CopyTo(buffer, 20);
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
                    while (fieldOffset + 8 <= Math.Min(length, 24))
                    {
                        var data = BitConverter.ToInt64(buffer, pos + 4 + fieldOffset);
                        if (this.FileSize == 0xFFFFFFFF)
                            this.FileSize = data;
                        else if (this.CompressedSize == 0xFFFFFFFF)
                            this.CompressedSize = data;
                        else if (this.HeaderOffset == 0xFFFFFFFF)
                            this.HeaderOffset = data;
                        fieldOffset += 8;
                    }
                }

                if (extraId == 0x9901) // WinZip AES
                {
                    if (length != 7 || buffer[pos + 6] != (byte)'A' || buffer[pos + 7] != (byte)'E')
                        throw new InvalidDataException("Invalid WinZip AES extra field.");
                    ushort vendorVersion = BitConverter.ToUInt16(buffer, pos + 4);
                    byte strength = buffer[pos + 8];
                    ushort compressionMethod = BitConverter.ToUInt16(buffer, pos + 9);
                    if (vendorVersion != 1 && vendorVersion != 2)
                        throw new InvalidDataException("Unsupported WinZip AES vendor version.");
                    if (strength != (byte)ZipEncryptionStrength.Aes128 && strength != (byte)ZipEncryptionStrength.Aes256)
                        throw new InvalidDataException("Unsupported WinZip AES strength.");

                    this.IsEncrypted = true;
                    this.EncryptionStrength = (ZipEncryptionStrength)strength;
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
            info[8] = (byte)this.EncryptionStrength;
            BitConverter.GetBytes((ushort)this.Method).CopyTo(info, 9);
            return info;
        }
    }
}
