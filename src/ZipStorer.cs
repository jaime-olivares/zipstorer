// ZipStorer, by Jaime Olivares
// Website: http://github.com/jaime-olivares/zipstorer

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace System.IO.Compression
{
    /// <summary>
    /// Unique class for compression/decompression file. Represents a Zip file.
    /// </summary>
    public class ZipStorer : IDisposable
    {
        private const uint LocalFileHeaderSignature = 0x04034b50;
        private const uint CentralDirHeaderSignature = 0x02014b50;
        private const uint EndOfCentralDirSignature = 0x06054b50;
        private const uint Zip64EndOfCentralDirSignature = 0x06064b50;
        private const uint Zip64EndOfCentralDirLocatorSignature = 0x07064b50;
        private const long InMemoryVerificationStagingLimit = 1024 * 1024;

        /// <summary>
        /// Compression method enumeration
        /// </summary>
        public enum Compression : ushort
        {
            /// <summary>Uncompressed storage</summary>
            Store = 0,
            /// <summary>Deflate compression method</summary>
            Deflate = 8
        }

        #region Public properties
        /// <summary>True if UTF8 encoding for filename and comments, false if default (CP 437)</summary>
        public bool EncodeUTF8 { get; set; } = false;
        /// <summary>Force deflate algorithm even if it inflates the stored file. Off by default.</summary>
        public bool ForceDeflating { get; set; } = false;
        /// <summary>The archive comment. Existing comments are decoded using UTF-8 when <see cref="EncodeUTF8"/> is true, or CP 437 otherwise.</summary>
        public string Comment
        {
            get => CommentBytes == null
                ? CommentValue
                : (EncodeUTF8 ? Encoding.UTF8 : DefaultEncoding).GetString(CommentBytes);
            private set
            {
                CommentValue = value;
                CommentBytes = null;
            }
        }
        #endregion

        #region Private fields
        // List of files to store
        private readonly List<ZipFileEntry> Files = new List<ZipFileEntry>();
        // List of files in Central Directory
        private readonly List<ZipFileEntry> CentralDirectoryFiles = new List<ZipFileEntry>();
        // Filename of storage file
        private string FileName;
        // Stream object of storage file
        private Stream ZipFileStream;
        // General comment, as text for new archives or original bytes for opened archives
        private string CommentValue = string.Empty;
        private byte[] CommentBytes;
        // Central dir image
        private byte[] CentralDirImage = null;
        // Existing files in zip
        private long ExistingFiles = 0;
        // File access for Open method
        private FileAccess Access;
        // Close may be called explicitly and again during Dispose.
        private bool IsClosed;
        // Dispose control
        private bool IsDisposed = false;
        // Default filename encoder
        private static Encoding DefaultEncoding;
        // leave the stream open after the ZipStorer object is disposed
        private bool LeaveOpen;
        private readonly SemaphoreSlim ReadCentralDirAsyncLock = new SemaphoreSlim(1, 1);
        // Password bytes are retained only while this ZipStorer instance is in use.
        private byte[] PasswordBytes;
        private ZipEncryptionType EncryptionType = ZipEncryptionType.None;
        #endregion

        #region Public static methods
        static ZipStorer()
        {
            // Configure CP 437 encoding
#if NET5_0_OR_GREATER
            CodePagesEncodingProvider.Instance.GetEncoding(437);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
            DefaultEncoding = Encoding.GetEncoding(437);
        }

        /// <summary>
        /// Method to create a new storage file
        /// </summary>
        /// <param name="filename">Full path of Zip file to create</param>
        /// <param name="comment">General comment for Zip file</param>
        /// <returns>A valid ZipStorer object</returns>
        public static ZipStorer Create(string filename, string comment = null)
        {
            Stream stream = new FileStream(filename, FileMode.Create, FileAccess.ReadWrite);

            ZipStorer zip = Create(stream, comment);
            zip.Comment = comment ?? string.Empty;
            zip.FileName = filename;

            return zip;
        }

        /// <summary>
        /// Method to create a new zip storage in a stream
        /// </summary>
        /// <param name="stream"></param>
        /// <param name="comment"></param>
        /// <param name="leaveOpen">true to leave the stream open after the ZipStorer object is disposed; otherwise, false (default).</param>
        /// <returns>A valid ZipStorer object</returns>
        public static ZipStorer Create(Stream stream, string comment = null, bool leaveOpen = false)
        {
            ZipStorer zip = new ZipStorer()
            {
                Comment = comment ?? string.Empty,
                ZipFileStream = stream,
                Access = FileAccess.Write,
                LeaveOpen = leaveOpen,
                CentralDirImage = Array.Empty<byte>()
            };

            return zip;
        }

        /// <summary>
        /// Method to open an existing storage file
        /// </summary>
        /// <param name="filename">Full path of Zip file to open</param>
        /// <param name="access">File access mode as used in FileStream constructor</param>
        /// <returns>A valid ZipStorer object</returns>
        public static ZipStorer Open(string filename, FileAccess access)
        {
            Stream stream = null;
            ZipStorer zip = null;

            try
            {
                stream = new FileStream(filename, FileMode.Open, access == FileAccess.Read ? FileAccess.Read : FileAccess.ReadWrite);

                zip = Open(stream, access);
                zip.FileName = filename;
            }
            catch (Exception)
            {
                if (stream != null)
                {
                    stream.Dispose();
                    stream = null;
                }

                if (zip != null)
                {
                    zip.Dispose();
                    zip = null;
                }

                throw;
            }

            return zip;
        }

        /// <summary>
        /// Method to open an existing storage from stream
        /// </summary>
        /// <param name="stream">Already opened stream with zip contents</param>
        /// <param name="access">File access mode for stream operations</param>
        /// <param name="leaveOpen">true to leave the stream open after the ZipStorer object is disposed; otherwise, false (default).</param>
        /// <returns>A valid ZipStorer object</returns>
        public static ZipStorer Open(Stream stream, FileAccess access, bool leaveOpen = false)
        {
            if (!stream.CanSeek && access != FileAccess.Read)
                throw new InvalidOperationException("Stream cannot seek");

            ZipStorer zip = new ZipStorer()
            {
                ZipFileStream = stream,
                Access = access,
                LeaveOpen = leaveOpen
            };

            if (zip.readFileInfo())
            {
                zip.ReadCentralDir(true);
                return zip;
            }

            if (!leaveOpen)
                zip.Close();

            throw new System.IO.InvalidDataException();
        }
        #endregion

        #region Public methods
        /// <summary>
        /// Sets the password used to encrypt newly added entries and decrypt encrypted entries.
        /// New entries use WinZip AES-256 by default when a password is provided.
        /// </summary>
        /// <param name="password">Password, or null to disable encryption.</param>
        public void SetPassword(string password)
        {
            this.SetPassword(password, password == null ? ZipEncryptionType.None : ZipEncryptionType.Aes256);
        }

        /// <summary>
        /// Sets the password and encryption type used for newly added entries.
        /// Encrypted entries are decrypted using the type recorded in their ZIP metadata.
        /// </summary>
        /// <param name="password">Password, or null to disable encryption.</param>
        /// <param name="type">No encryption, AES-128, AES-192, or AES-256.</param>
        public void SetPassword(string password, ZipEncryptionType type)
        {
            if (type != ZipEncryptionType.None &&
                type != ZipEncryptionType.Aes128 &&
                type != ZipEncryptionType.Aes192 &&
                type != ZipEncryptionType.Aes256)
                throw new ArgumentOutOfRangeException(nameof(type));

            if (this.PasswordBytes != null)
                Array.Clear(this.PasswordBytes, 0, this.PasswordBytes.Length);

            this.PasswordBytes = password == null ? null : Encoding.UTF8.GetBytes(password);
            this.EncryptionType = password == null ? ZipEncryptionType.None : type;
        }

        /// <summary>
        /// Add full contents of a file into the Zip storage
        /// </summary>
        /// <param name="method">Compression method</param>
        /// <param name="pathname">Full path of file to add to Zip storage</param>
        /// <param name="filenameInZip">Filename and path as desired in Zip directory</param>
        /// <param name="comment">Comment for stored file</param>
        public ZipFileEntry AddFile(Compression method, string pathname, string filenameInZip, string comment = null)
        {
            if (Access == FileAccess.Read)
                throw new InvalidOperationException("Writing is not allowed");

            using (var stream = new FileStream(pathname, FileMode.Open, FileAccess.Read))
            {
                return this.AddStream(method, filenameInZip, stream, File.GetLastWriteTime(pathname), comment);
            }
        }

        /// <summary>
        /// Add full contents of a stream into the Zip storage
        /// </summary>
        /// <remarks>
        /// Synchronous wrapper over <see cref="AddStreamAsync(Compression, string, Stream, DateTime, string)"/> using
        /// <c>ConfigureAwait(false).GetAwaiter().GetResult()</c>. It blocks the calling thread and does not
        /// synchronize concurrent mutations on the underlying stream; prefer <see cref="AddStreamAsync"/> on async call paths.
        /// </remarks>
        public ZipFileEntry AddStream(Compression method, string filenameInZip, Stream source, DateTime modTime, string comment = null)
        {
            return this.AddStreamAsync(method, filenameInZip, source, modTime, comment)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }

        /// <summary>
        /// Add full contents of a stream into the Zip storage
        /// </summary>
        /// <param name="method">Compression method</param>
        /// <param name="filenameInZip">Filename and path as desired in Zip directory</param>
        /// <param name="source">Stream object containing the data to store in Zip</param>
        /// <param name="modTime">Modification time of the data to store</param>
        /// <param name="comment">Comment for stored file</param>
        public Task<ZipFileEntry> AddStreamAsync(Compression method, string filenameInZip, Stream source, DateTime modTime, string comment = null)
        {
            return this.AddStreamAsync(method, filenameInZip, source, modTime, comment, CancellationToken.None);
        }

        /// <summary>
        /// Add full contents of a stream into the Zip storage
        /// </summary>
        /// <param name="method">Compression method</param>
        /// <param name="filenameInZip">Filename and path as desired in Zip directory</param>
        /// <param name="source">Stream object containing the data to store in Zip</param>
        /// <param name="modTime">Modification time of the data to store</param>
        /// <param name="cancellationToken">Token to cancel the operation</param>
        public Task<ZipFileEntry> AddStreamAsync(Compression method, string filenameInZip, Stream source, DateTime modTime, CancellationToken cancellationToken)
        {
            return this.AddStreamAsync(method, filenameInZip, source, modTime, null, cancellationToken);
        }

        /// <summary>
        /// Add full contents of a stream into the Zip storage
        /// </summary>
        /// <param name="method">Compression method</param>
        /// <param name="filenameInZip">Filename and path as desired in Zip directory</param>
        /// <param name="source">Stream object containing the data to store in Zip</param>
        /// <param name="modTime">Modification time of the data to store</param>
        /// <param name="comment">Comment for stored file</param>
        /// <param name="cancellationToken">Token to cancel the operation</param>
        /// <remarks>Closes <paramref name="source"/> after writing. Seekable sources are read from their current position through the length captured when the call starts, so later appends are excluded. Not safe for concurrent calls on the same instance.</remarks>
        public async Task<ZipFileEntry> AddStreamAsync(Compression method, string filenameInZip, Stream source, DateTime modTime, string comment, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Access == FileAccess.Read)
                throw new InvalidOperationException("Writing is not allowed");

            long sourceLength = -1;
            if (source.CanSeek)
            {
                sourceLength = source.Length - source.Position;
                if (sourceLength < 0)
                    throw new InvalidDataException("The input stream position is beyond its length.");
            }

            // Prepare the fileinfo
            ZipFileEntry zfe = new ZipFileEntry()
            {
                Method = method,
                EncodeUTF8 = this.EncodeUTF8,
                FilenameInZip = normalizedFilename(filenameInZip),
                FileSize = sourceLength < 0 || ForceDeflating ? 0 : sourceLength,
                Comment = comment ?? string.Empty,
                Crc32 = 0,  // to be updated later
                HeaderOffset = this.ZipFileStream.Position,  // offset within file of the start of this local record
                LocalHeaderNeedsZip64Reservation = sourceLength < 0 ||
                    (ForceDeflating && sourceLength != 0) ||
                    (this.EncryptionType != ZipEncryptionType.None && sourceLength >= uint.MaxValue - 28),
                CreationTime = modTime,
                ModifyTime = modTime,
                AccessTime = modTime
            };

            if (this.EncryptionType != ZipEncryptionType.None)
            {
                zfe.EncryptionType = this.EncryptionType;
            }

            // Write local header
            this.writeLocalHeader(zfe);
            zfe.FileOffset = this.ZipFileStream.Position;

            // Read only the seekable stream length captured above so concurrent appends cannot exceed reserved header sizes.
            await this.storeAsync(zfe, source, sourceLength, cancellationToken).ConfigureAwait(false);

            if (!zfe.LocalHeaderUsesZip64 && zfe.IsZip64ExtNeeded(1))
                throw new InvalidDataException("The entry sizes exceed the local header's reserved ZIP64 size fields.");

            source.Close();
            this.updateCrcAndSizes(zfe);
            Files.Add(zfe);

            return zfe;
        }

        /// <summary>
        /// Add full contents of a directory into the Zip storage
        /// </summary>
        /// <param name="method">Compression method</param>
        /// <param name="pathname">Full path of directory to add to Zip storage</param>
        /// <param name="pathnameInZip">Path name as desired in Zip directory</param>
        /// <param name="comment">Comment for stored directory</param>
        public void AddDirectory(Compression method, string pathname, string pathnameInZip, string comment = null)
        {
            if (Access == FileAccess.Read)
                throw new InvalidOperationException("Writing is not allowed");

            string foldername;
            int pos = pathname.LastIndexOf(Path.DirectorySeparatorChar);
            string separator = Path.DirectorySeparatorChar.ToString();

            if (pos >= 0)
                foldername = pathname.Remove(0, pos + 1);
            else
                foldername = pathname;

            if (!string.IsNullOrEmpty(pathnameInZip))
                foldername = pathnameInZip + foldername;

            if (!foldername.EndsWith(separator, StringComparison.CurrentCulture))
                foldername = foldername + separator;

            // Process the list of files found in the directory.
            string[] fileEntries = Directory.GetFiles(pathname);

            foreach (string fileName in fileEntries)
                this.AddFile(method, fileName, foldername + Path.GetFileName(fileName), "");

            // Recurse into subdirectories of this directory.
            string[] subdirectoryEntries = Directory.GetDirectories(pathname);

            foreach (string subdirectory in subdirectoryEntries)
                this.AddDirectory(method, subdirectory, foldername, "");
        }

        /// <summary>
        /// Updates central directory (if pertinent) and close the Zip storage
        /// </summary>
        /// <remarks>This is a required step, unless automatic dispose is used</remarks>
        public void Close()
        {
            if (this.IsClosed)
                return;

            if (this.Access != FileAccess.Read && Files.Count > 0)
            {
                long centralOffset = this.ZipFileStream.Position;
                long centralSize = 0;

                if (this.CentralDirImage != null)
                    this.ZipFileStream.Write(CentralDirImage, 0, CentralDirImage.Length);

                for (int i = 0; i < Files.Count; i++)
                {
                    long pos = this.ZipFileStream.Position;
                    this.writeCentralDirRecord(Files[i]);
                    centralSize += this.ZipFileStream.Position - pos;
                }

                if (this.CentralDirImage != null)
                    this.writeEndRecord(centralSize + CentralDirImage.Length, centralOffset);
                else
                    this.writeEndRecord(centralSize, centralOffset);
            }

            if (this.ZipFileStream != null && !this.LeaveOpen)
            {
                this.ZipFileStream.Flush();
                this.ZipFileStream.Dispose();
                this.ZipFileStream = null;
            }

            this.IsClosed = true;
        }

        /// <summary>
        /// Read all the file records in the central directory
        /// </summary>
        /// <param name="skipFileOffsetCalculation">Delay file offset calculation</param>
        /// <returns>List of all entries in directory</returns>
        /// <remarks>The calculation of the file offsets can be delayed until files are actually extracted.
        /// This results in better performance, if only a few files are extracted.</remarks>
        public List<ZipFileEntry> ReadCentralDir(bool skipFileOffsetCalculation = false)
        {
            var lastPos = this.ZipFileStream.Position;

            if (this.CentralDirImage == null)
                throw new InvalidOperationException("Central directory currently does not exist");

            CentralDirectoryFiles.Clear();

            for (int pointer = 0; pointer < this.CentralDirImage.Length;)
            {
                uint signature = BitConverter.ToUInt32(CentralDirImage, pointer);

                if (signature != CentralDirHeaderSignature)
                    break;

                ushort flags = BitConverter.ToUInt16(CentralDirImage, pointer + 8);
                bool encodeUTF8 = (flags & 0x0800) != 0;
                ushort method = BitConverter.ToUInt16(CentralDirImage, pointer + 10);
                uint modifyTime = BitConverter.ToUInt32(CentralDirImage, pointer + 12);
                uint crc32 = BitConverter.ToUInt32(CentralDirImage, pointer + 16);
                long comprSize = BitConverter.ToUInt32(CentralDirImage, pointer + 20);
                long fileSize = BitConverter.ToUInt32(CentralDirImage, pointer + 24);
                ushort filenameSize = BitConverter.ToUInt16(CentralDirImage, pointer + 28);
                ushort extraSize = BitConverter.ToUInt16(CentralDirImage, pointer + 30);
                ushort commentSize = BitConverter.ToUInt16(CentralDirImage, pointer + 32);
                uint headerOffset = BitConverter.ToUInt32(CentralDirImage, pointer + 42);
                uint headerSize = (uint)(46 + filenameSize + extraSize + commentSize);
                DateTime modifyTimeDT = ZipDate.DosTimeToDateTime(modifyTime) ?? DateTime.Now;

                EncodeUTF8 |= encodeUTF8;
                Encoding encoder = encodeUTF8 ? Encoding.UTF8 : DefaultEncoding;

                bool isEncrypted = (flags & 0x41) != 0;
                ZipFileEntry zfe = new ZipFileEntry()
                {
                    Method = (Compression)method,
                    EncodeUTF8 = encodeUTF8,
                    Comment = string.Empty,
                    FilenameInZip = encoder.GetString(CentralDirImage, pointer + 46, filenameSize),
                    FileOffset = skipFileOffsetCalculation ? 0 : headerOffset == 0xFFFFFFFF ? 0 : this.getFileOffset(headerOffset),
                    FileSize = fileSize,
                    CompressedSize = comprSize,
                    HeaderOffset = headerOffset,
                    HeaderSize = headerSize,
                    Crc32 = crc32,
                    ModifyTime = modifyTimeDT,
                    CreationTime = modifyTimeDT,
                    AccessTime = DateTime.Now,
                };

                if (commentSize > 0)
                    zfe.Comment = encoder.GetString(CentralDirImage, pointer + 46 + filenameSize + extraSize, commentSize);

                if (extraSize > 0)
                {
                    zfe.ReadExtraInfo(CentralDirImage, pointer + 46 + filenameSize, extraSize);

                    if (!skipFileOffsetCalculation && headerOffset == 0xFFFFFFFF)
                        zfe.FileOffset = this.getFileOffset(zfe.HeaderOffset);
                }

                if (isEncrypted)
                {
                    if ((flags & 0x40) != 0)
                    {
                        zfe.EncryptionType = ZipEncryptionType.Unsupported;
                    }
                    else if (method == 99)
                    {
                        if (zfe.EncryptionType == ZipEncryptionType.None)
                            zfe.EncryptionType = ZipEncryptionType.Unsupported;
                    }
                    else if (zfe.EncryptionType == ZipEncryptionType.None &&
                        (method == (ushort)Compression.Store || method == (ushort)Compression.Deflate) &&
                        this.hasLocalEncryptionFlag(zfe.HeaderOffset))
                    {
                        zfe.EncryptionType = ZipEncryptionType.ZipCrypto;
                        zfe.ZipCryptoCheckByte = (flags & 0x0008) != 0
                            ? (byte)(modifyTime >> 8)
                            : (byte)(crc32 >> 24);
                    }
                    else
                    {
                        zfe.EncryptionType = ZipEncryptionType.Unsupported;
                    }
                }
                if (!isEncrypted && zfe.EncryptionType != ZipEncryptionType.None)
                    throw new InvalidDataException("Encrypted ZIP entry is missing the encryption flag.");

                CentralDirectoryFiles.Add(zfe);
                pointer += 46 + filenameSize + extraSize + commentSize;
            }

            this.ZipFileStream.Position = lastPos;

            return CentralDirectoryFiles;
        }

        /// <summary>
        /// Asynchronously read all the file records in the central directory.
        /// </summary>
        /// <param name="cancellationToken">Token to cancel the operation</param>
        /// <returns>List of all entries in directory</returns>
        public Task<List<ZipFileEntry>> ReadCentralDirAsync(CancellationToken cancellationToken)
        {
            return this.ReadCentralDirAsync(false, cancellationToken);
        }

        /// <summary>
        /// Asynchronously read all the file records in the central directory.
        /// </summary>
        /// <param name="skipFileOffsetCalculation">Delay file offset calculation</param>
        /// <param name="cancellationToken">Token to cancel the operation</param>
        /// <returns>List of all entries in directory</returns>
        /// <remarks>Concurrent calls to this method on the same instance are serialized. Do not call it concurrently with other methods that access the archive stream.</remarks>
        public async Task<List<ZipFileEntry>> ReadCentralDirAsync(bool skipFileOffsetCalculation = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await this.ReadCentralDirAsyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            long lastPos = 0;
            try
            {
                lastPos = this.ZipFileStream.Position;
                List<ZipFileEntry> entries = this.ReadCentralDir(true);
                try
                {
                    if (!skipFileOffsetCalculation)
                    {
                        foreach (ZipFileEntry entry in entries)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            entry.FileOffset = await this.getFileOffsetAsync(entry.HeaderOffset, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    return entries;
                }
                finally
                {
                    this.ZipFileStream.Position = lastPos;
                }
            }
            finally
            {
                this.ReadCentralDirAsyncLock.Release();
            }
        }

        /// <summary>
        /// Copy the contents of a stored file into a physical file
        /// </summary>
        /// <param name="zfe">Entry information of file to extract</param>
        /// <param name="filename">Name of file to store uncompressed data</param>
        /// <returns>True if success, false if not.</returns>
        /// <remarks>Unique compression methods are Store and Deflate</remarks>
        public bool ExtractFile(ZipFileEntry zfe, string filename)
        {
            if (zfe.EncryptionType == ZipEncryptionType.Unsupported)
                throw new NotSupportedException("This encrypted ZIP entry uses an unsupported encryption format.");

            // Make sure the parent directory exist
            string path = Path.GetDirectoryName(filename);

            if (!string.IsNullOrWhiteSpace(path) && !Directory.Exists(path))
                Directory.CreateDirectory(path);

            // Check if it is a directory. If so, do nothing.
            if (Directory.Exists(filename))
                return true;

            bool result;

            using (var output = new FileStream(filename, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                result = this.ExtractFile(zfe, output);
            }

            if (result)
            {
                File.SetCreationTime(filename, zfe.CreationTime);
                File.SetLastWriteTime(filename, zfe.ModifyTime);
                File.SetLastAccessTime(filename, zfe.AccessTime);
            }

            return result;
        }

        /// <summary>
        /// Copy the contents of a stored file into an opened stream
        /// </summary>
        /// <remarks>
        /// Synchronous wrapper over <see cref="ExtractFileAsync(ZipFileEntry, Stream)"/> using
        /// <c>ConfigureAwait(false).GetAwaiter().GetResult()</c>. It blocks the calling thread and does not
        /// synchronize concurrent seeks/reads on the underlying stream; prefer <see cref="ExtractFileAsync"/> on async call paths.
        /// </remarks>
        public bool ExtractFile(ZipFileEntry zfe, Stream stream)
        {
            return this.ExtractFileAsync(zfe, stream)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }

        /// <summary>
        /// Copy the contents of a stored file into an opened stream
        /// </summary>
        /// <param name="zfe">Entry information of file to extract</param>
        /// <param name="stream">Stream to store the uncompressed data</param>
        /// <returns>True if success, false if not.</returns>
        /// <remarks>Unique compression methods are Store and Deflate</remarks>
        public Task<bool> ExtractFileAsync(ZipFileEntry zfe, Stream stream)
        {
            return this.ExtractFileAsync(zfe, stream, CancellationToken.None);
        }

        /// <summary>
        /// Copy the contents of a stored file into an opened stream
        /// </summary>
        /// <param name="zfe">Entry information of file to extract</param>
        /// <param name="stream">Stream to store the uncompressed data</param>
        /// <param name="cancellationToken">Token to cancel the operation</param>
        /// <returns>True if success, false if not.</returns>
        /// <remarks>Unique compression methods are Store and Deflate. Not safe for concurrent calls on the same instance.</remarks>
        public async Task<bool> ExtractFileAsync(ZipFileEntry zfe, Stream stream, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!stream.CanWrite)
                throw new InvalidOperationException("Stream cannot be written");

            if (zfe.EncryptionType == ZipEncryptionType.Unsupported)
                throw new NotSupportedException("This encrypted ZIP entry uses an unsupported encryption format.");

            // check signature
            byte[] signature = new byte[4];
            this.ZipFileStream.Seek(zfe.HeaderOffset, SeekOrigin.Begin);
            int signatureBytesRead = 0;
            while (signatureBytesRead < signature.Length)
            {
                int bytesRead = await this.ZipFileStream.ReadAsync(signature, signatureBytesRead, signature.Length - signatureBytesRead, cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                    return false;
                signatureBytesRead += bytesRead;
            }

            if (BitConverter.ToUInt32(signature, 0) != LocalFileHeaderSignature)
                return false;

            if (zfe.FileOffset == 0)
                zfe.FileOffset = await this.getFileOffsetAsync(zfe.HeaderOffset, cancellationToken).ConfigureAwait(false);

            bool isEncrypted = zfe.EncryptionType != ZipEncryptionType.None;
            if (isEncrypted && this.PasswordBytes == null)
                throw new InvalidOperationException("Set a password before extracting an encrypted entry.");

            Stream decryptStream = null;
            ZipEncrypt aesDecryptStream = null;
            StagingStream verifiedOutput = null;
            try
            {
                Stream inputStream;
                Stream outputStream = stream;
                if (isEncrypted)
                {
                    // Stage decrypted data so failed password/MAC/CRC checks never write partial output.
                    verifiedOutput = new StagingStream();
                    this.ZipFileStream.Seek(zfe.FileOffset, SeekOrigin.Begin);
                    if (zfe.EncryptionType == ZipEncryptionType.ZipCrypto)
                    {
                        decryptStream = new ZipCryptoDecryptStream(this.ZipFileStream, this.PasswordBytes, zfe.CompressedSize, zfe.ZipCryptoCheckByte);
                    }
                    else
                    {
                        aesDecryptStream = ZipEncrypt.CreateDecryptor(this.ZipFileStream, this.PasswordBytes, zfe.EncryptionType, zfe.CompressedSize);
                        decryptStream = aesDecryptStream;
                    }
                    inputStream = decryptStream;
                    outputStream = verifiedOutput;
                }
                else
                {
                    this.ZipFileStream.Seek(zfe.FileOffset, SeekOrigin.Begin);
                    inputStream = this.ZipFileStream;
                }

                // Buffered copy
                byte[] buffer = new byte[65535];
                long bytesPending = zfe.FileSize;
                uint crc32 = 0 ^ 0xffffffff;
                if (zfe.Method == Compression.Store)
                {
                    while (bytesPending > 0)
                    {
                        int bytesRead = await inputStream.ReadAsync(buffer, 0, (int)Math.Min(bytesPending, buffer.Length), cancellationToken).ConfigureAwait(false);
                        if (bytesRead == 0)
                            throw new EndOfStreamException("Unexpected end of ZIP entry.");
                        await outputStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                        crc32 = ZipCrc32.UpdateCRC(crc32, buffer, bytesRead);
                        bytesPending -= bytesRead;
                    }
                }
                else if (zfe.Method == Compression.Deflate)
                {
                    using (var inStream = new DeflateStream(inputStream, CompressionMode.Decompress, true))
                    {
                        while (bytesPending > 0)
                        {
                            int bytesRead = await inStream.ReadAsync(buffer, 0, (int)Math.Min(bytesPending, buffer.Length), cancellationToken).ConfigureAwait(false);
                            if (bytesRead == 0)
                                throw new InvalidDataException("Unexpected end of compressed ZIP entry.");
                            await outputStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                            crc32 = ZipCrc32.UpdateCRC(crc32, buffer, bytesRead);
                            bytesPending -= bytesRead;
                        }
                    }
                }
                else
                {
                    return false;
                }

                if (decryptStream != null)
                {
                    while (await decryptStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false) > 0) { }
                    if ((aesDecryptStream != null && zfe.AesVendorVersion == 1 || zfe.EncryptionType == ZipEncryptionType.ZipCrypto) &&
                        (crc32 ^ 0xFFFFFFFF) != zfe.Crc32)
                        throw new InvalidDataException(zfe.EncryptionType == ZipEncryptionType.ZipCrypto
                            ? "ZipCrypto entry CRC check failed."
                            : "WinZip AES CRC check failed.");
                }
                else if ((crc32 ^ 0xFFFFFFFF) != zfe.Crc32)
                {
                    throw new InvalidDataException("ZIP entry CRC check failed.");
                }

                if (verifiedOutput != null)
                {
                    await verifiedOutput.FlushAsync(cancellationToken).ConfigureAwait(false);
                    verifiedOutput.Position = 0;
                    await verifiedOutput.CopyToAsync(stream, buffer.Length, cancellationToken).ConfigureAwait(false);
                }

                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            finally
            {
                if (decryptStream != null)
                    decryptStream.Dispose();
                if (verifiedOutput != null)
                    verifiedOutput.Dispose();
            }
        }

        /// <summary>
        /// Copy the contents of a stored file into a byte array
        /// </summary>
        /// <param name="zfe">Entry information of file to extract</param>
        /// <param name="file">Byte array with uncompressed data</param>
        /// <returns>True if success, false if not.</returns>
        /// <remarks>Unique compression methods are Store and Deflate</remarks>
        public bool ExtractFile(ZipFileEntry zfe, out byte[] file)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                if (ExtractFile(zfe, ms))
                {
                    file = ms.ToArray();
                    return true;
                }
                else
                {
                    file = null;
                    return false;
                }
            }
        }

        /// <summary>
        /// Removes one of many files in storage. It creates a new Zip file.
        /// </summary>
        /// <param name="zip">Reference to the current Zip object</param>
        /// <param name="zfes">List of Entries to remove from storage</param>
        /// <returns>True if the archive was successfully rewritten.</returns>
        /// <exception cref="IOException">The archive is corrupt or an I/O operation fails.</exception>
        /// <remarks>This method only works for storage of type FileStream</remarks>
        public static bool RemoveEntries(ref ZipStorer zip, List<ZipFileEntry> zfes)
        {
            if (!(zip.ZipFileStream is FileStream))
                throw new InvalidOperationException("RemoveEntries is allowed just over streams of type FileStream");

            foreach (ZipFileEntry entry in zip.CentralDirectoryFiles)
            {
                if (zfes.Contains(entry))
                    continue;
                if (entry.EncryptionType == ZipEncryptionType.Unsupported)
                    throw new NotSupportedException("Cannot preserve entries with unsupported encryption while removing entries.");
                if (entry.EncryptionType == ZipEncryptionType.ZipCrypto)
                    throw new NotSupportedException("Cannot preserve ZipCrypto entries while removing entries; ZipCrypto is supported for extraction only.");
            }

            // Just remove affected entries from the newly added files list
            zip.Files.RemoveAll(x => zfes.Contains(x));

            // either here if needed or in Create/Open for (file) streams
            zip.FileName = zip.FileName ?? ((FileStream)zip.ZipFileStream).Name;

            // In order to delete we need to create a copy of the zip file excluding the selected items
            var tempZipName = zip.FileName + ".tmp";

            try
            {
                using (var tempZip = Create(tempZipName, zip.Comment))
                {
                    tempZip.EncodeUTF8 = zip.EncodeUTF8;
                    tempZip.CommentBytes = zip.CommentBytes;

                    using (var br = new BinaryReader(zip.ZipFileStream, Encoding.UTF8, true))
                    {
                        long offset = 0;
                        for (int listIndex = 0; listIndex <= 1; listIndex++)
                        {
                            var list = listIndex == 0 ? zip.CentralDirectoryFiles : zip.Files;

                            for (int index = 0; index < list.Count; index++)
                            {
                                var zfe = list[index];

                                if (zfe.FileOffset == 0)
                                    zfe.FileOffset = zip.getFileOffset(zfe.HeaderOffset);

                                if (!zfes.Contains(zfe))
                                {
                                    // Copy local header and consider filename and extra field lengths.
                                    zip.ZipFileStream.Position = zfe.HeaderOffset;
                                    var bytes = readBytesExactly(br, 26);
                                    zfe.LocalHeaderUsesZip64 = BitConverter.ToUInt32(bytes, 18) == uint.MaxValue ||
                                        BitConverter.ToUInt32(bytes, 22) == uint.MaxValue;
                                    tempZip.ZipFileStream.Write(bytes, 0, bytes.Length);
                                    ushort filenameLength = br.ReadUInt16();
                                    ushort extraFieldLength = br.ReadUInt16();
                                    tempZip.ZipFileStream.Write(BitConverter.GetBytes(filenameLength), 0, 2);
                                    tempZip.ZipFileStream.Write(BitConverter.GetBytes(extraFieldLength), 0, 2);
                                    bytes = readBytesExactly(br, filenameLength + extraFieldLength);
                                    tempZip.ZipFileStream.Write(bytes, 0, bytes.Length);

                                    // Buffered copy
                                    byte[] buffer = new byte[65535];
                                    long bytesPending = zfe.CompressedSize;

                                    while (bytesPending > 0)
                                    {
                                        int bytesRead = zip.ZipFileStream.Read(buffer, 0, (int)Math.Min(bytesPending, buffer.Length));
                                        if (bytesRead == 0)
                                            throw new EndOfStreamException("Unexpected end of ZIP entry while removing entries.");
                                        tempZip.ZipFileStream.Write(buffer, 0, bytesRead);
                                        bytesPending -= bytesRead;
                                    }

                                    tempZip.ZipFileStream.Flush();

                                    // Adjust offsets
                                    zfe.HeaderOffset += offset;
                                    zfe.FileOffset += offset;

                                    // Add to new files list
                                    tempZip.Files.Add(zfe);
                                }
                                else
                                {
                                    // offset correction
                                    offset -= (zfe.FileOffset - zfe.HeaderOffset) + zfe.CompressedSize;
                                }
                            }
                        }
                    }
                }

                zip.Close();
                File.Replace(tempZipName, zip.FileName, null);

                zip = Open(zip.FileName, zip.Access);
            }
            finally
            {
                if (File.Exists(tempZipName))
                    File.Delete(tempZipName);
            }
            return true;
        }

        /// <summary>
        /// Returns a list of all file entries.
        /// </summary>
        /// <returns>List of all entries (central directory and newly added)</returns>
        public List<ZipFileEntry> GetEntries()
        {
            var list = new List<ZipFileEntry>(CentralDirectoryFiles);
            list.AddRange(Files);
            return list;
        }

        /// <summary>
        /// Returns the entry with the specified name.
        /// </summary>
        /// <param name="name">Name to search for</param>
        /// <param name="comparisonType">StringComparison enum value</param>
        /// <returns>ZipFileEntry found or null</returns>
        /// <remarks>Searching with IgnoreCase in a Linux zip archive returns only the first entry found.</remarks>
        public ZipFileEntry GetEntry(string name, StringComparison comparisonType = StringComparison.CurrentCultureIgnoreCase)
        {
            var entry = CentralDirectoryFiles.Where(x => x.FilenameInZip.Equals(name, comparisonType)).FirstOrDefault();
            if (entry is null) entry = Files.Where(x => x.FilenameInZip.Equals(name, comparisonType)).FirstOrDefault();
            return entry;
        }
        #endregion

        #region Private methods
        // Calculate the file offset by reading the corresponding local header
        private long getFileOffset(long headerOffset)
        {
            byte[] buffer = new byte[2];

            this.ZipFileStream.Seek(headerOffset + 26, SeekOrigin.Begin);
            readExactly(this.ZipFileStream, buffer);
            ushort filenameSize = BitConverter.ToUInt16(buffer, 0);
            readExactly(this.ZipFileStream, buffer);
            ushort extraSize = BitConverter.ToUInt16(buffer, 0);

            return 30 + filenameSize + extraSize + headerOffset;
        }

        private bool hasLocalEncryptionFlag(long headerOffset)
        {
            long lastPos = this.ZipFileStream.Position;
            try
            {
                if (headerOffset < 0 || headerOffset > this.ZipFileStream.Length - 8)
                    return false;

                this.ZipFileStream.Position = headerOffset;
                byte[] localHeader = new byte[8];
                readExactly(this.ZipFileStream, localHeader);
                return BitConverter.ToUInt32(localHeader, 0) == LocalFileHeaderSignature &&
                    (BitConverter.ToUInt16(localHeader, 6) & 0x0001) != 0;
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            finally
            {
                this.ZipFileStream.Position = lastPos;
            }
        }

        private static FileStream createTemporaryStream()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zipstorer.tmp");
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65535, FileOptions.DeleteOnClose);
        }

        private sealed class StagingStream : Stream
        {
            private Stream inner = new MemoryStream();

            public override bool CanRead => this.inner.CanRead;
            public override bool CanSeek => this.inner.CanSeek;
            public override bool CanWrite => this.inner.CanWrite;
            public override long Length => this.inner.Length;
            public override long Position
            {
                get => this.inner.Position;
                set => this.inner.Position = value;
            }

            public override void Flush() => this.inner.Flush();

            public override Task FlushAsync(CancellationToken cancellationToken) => this.inner.FlushAsync(cancellationToken);

            public override int Read(byte[] buffer, int offset, int count) => this.inner.Read(buffer, offset, count);

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                this.inner.ReadAsync(buffer, offset, count, cancellationToken);

#if NET8_0_OR_GREATER
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
                this.inner.ReadAsync(buffer, cancellationToken);
#endif

            public override long Seek(long offset, SeekOrigin origin) => this.inner.Seek(offset, origin);

            public override void SetLength(long value)
            {
                this.spillToFileIfNeeded(value);
                this.inner.SetLength(value);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                this.spillToFileIfNeeded(this.Position + count);
                this.inner.Write(buffer, offset, count);
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                this.spillToFileIfNeeded(this.Position + count);
                return this.inner.WriteAsync(buffer, offset, count, cancellationToken);
            }

#if NET8_0_OR_GREATER
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                this.spillToFileIfNeeded(this.Position + buffer.Length);
                return this.inner.WriteAsync(buffer, cancellationToken);
            }
#endif

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    this.inner.Dispose();
                base.Dispose(disposing);
            }

            private void spillToFileIfNeeded(long requiredLength)
            {
                if (!(this.inner is MemoryStream memory) || requiredLength <= InMemoryVerificationStagingLimit)
                    return;

                var file = createTemporaryStream();
                try
                {
                    long position = memory.Position;
                    memory.Position = 0;
                    memory.CopyTo(file);
                    file.Position = position;
                    this.inner = file;
                    memory.Dispose();
                }
                catch
                {
                    file.Dispose();
                    throw;
                }
            }
        }

        private async Task<long> getFileOffsetAsync(long headerOffset, CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[2];

            this.ZipFileStream.Seek(headerOffset + 26, SeekOrigin.Begin);
            await readExactlyAsync(this.ZipFileStream, buffer, cancellationToken).ConfigureAwait(false);
            ushort filenameSize = BitConverter.ToUInt16(buffer, 0);
            await readExactlyAsync(this.ZipFileStream, buffer, cancellationToken).ConfigureAwait(false);
            ushort extraSize = BitConverter.ToUInt16(buffer, 0);

            return 30 + filenameSize + extraSize + headerOffset;
        }

        private static void readExactly(Stream stream, byte[] buffer)
        {
            int bytesRead = 0;
            while (bytesRead < buffer.Length)
            {
                int count = stream.Read(buffer, bytesRead, buffer.Length - bytesRead);
                if (count == 0)
                    throw new EndOfStreamException("Unexpected end of ZIP data.");
                bytesRead += count;
            }
        }

        private static byte[] readBytesExactly(BinaryReader reader, int count)
        {
            byte[] buffer = reader.ReadBytes(count);
            if (buffer.Length != count)
                throw new EndOfStreamException("Unexpected end of ZIP data.");
            return buffer;
        }

        private static async Task readExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
        {
            int bytesRead = 0;
            while (bytesRead < buffer.Length)
            {
                int count = await stream.ReadAsync(buffer, bytesRead, buffer.Length - bytesRead, cancellationToken).ConfigureAwait(false);
                if (count == 0)
                    throw new EndOfStreamException("Unexpected end of ZIP entry header.");
                bytesRead += count;
            }
        }

        /* Local file header:
            local file header signature     4 bytes  (0x04034b50)
            version needed to extract       2 bytes
            general purpose bit flag        2 bytes
            compression method              2 bytes
            last mod file time              2 bytes
            last mod file date              2 bytes
            crc-32                          4 bytes
            compressed size                 4 bytes
            uncompressed size               4 bytes
            filename length                 2 bytes
            extra field length              2 bytes

            filename (variable size)
            extra field (variable size)
        */
        private void writeLocalHeader(ZipFileEntry zfe)
        {
            long pos = this.ZipFileStream.Position;
            Encoding encoder = zfe.EncodeUTF8 ? Encoding.UTF8 : DefaultEncoding;
            byte[] encodedFilename = encoder.GetBytes(zfe.FilenameInZip);
            byte[] extraInfo = zfe.CreateExtraInfo(true);
            zfe.LocalHeaderUsesZip64 = BitConverter.ToUInt16(extraInfo, 0) == 0x0001;

            this.ZipFileStream.Write(BitConverter.GetBytes(LocalFileHeaderSignature), 0, 4);  // header signature
            bool isAesEncrypted = zfe.EncryptionType != ZipEncryptionType.None;
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(isAesEncrypted ? 51 : zfe.LocalHeaderUsesZip64 || zfe.IsZip64ExtNeeded(3) ? 45 : zfe.Method == Compression.Deflate ? 20 : 10)), 0, 2); // version needed to extract
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)((zfe.EncodeUTF8 ? 0x0800 : 0) | (isAesEncrypted ? 1 : 0))), 0, 2); // flags
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(isAesEncrypted ? 99 : (ushort)zfe.Method)), 0, 2);  // zipping method
            this.ZipFileStream.Write(BitConverter.GetBytes(ZipDate.DateTimeToDosTime(zfe.ModifyTime)), 0, 4); // zipping date and time
            this.ZipFileStream.Write(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, 0, 12); // unused CRC, un/compressed size, updated later
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)encodedFilename.Length), 0, 2); // filename length
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)extraInfo.Length), 0, 2); // extra length

            this.ZipFileStream.Write(encodedFilename, 0, encodedFilename.Length);
            this.ZipFileStream.Write(extraInfo, 0, extraInfo.Length);
            zfe.HeaderSize = (uint)(this.ZipFileStream.Position - pos);
        }

        /* Central directory's File header:
            central file header signature   4 bytes  (0x02014b50)
            version made by                 2 bytes
            version needed to extract       2 bytes
            general purpose bit flag        2 bytes
            compression method              2 bytes
            last mod file time              2 bytes
            last mod file date              2 bytes
            crc-32                          4 bytes
            compressed size                 4 bytes
            uncompressed size               4 bytes
            filename length                 2 bytes
            extra field length              2 bytes
            file comment length             2 bytes
            disk number start               2 bytes
            internal file attributes        2 bytes
            external file attributes        4 bytes
            relative offset of local header 4 bytes

            filename (variable size)
            extra field (variable size)
            file comment (variable size)
        */
        private void writeCentralDirRecord(ZipFileEntry zfe)
        {
            Encoding encoder = zfe.EncodeUTF8 ? Encoding.UTF8 : DefaultEncoding;
            byte[] encodedFilename = encoder.GetBytes(zfe.FilenameInZip);
            byte[] encodedComment = encoder.GetBytes(zfe.Comment);
            byte[] extraInfo = zfe.CreateExtraInfo(false);
            var isZip64 = zfe.LocalHeaderUsesZip64 || zfe.IsZip64ExtNeeded(3);

            this.ZipFileStream.Write(BitConverter.GetBytes(CentralDirHeaderSignature), 0, 4);  // header signature
            bool isAesEncrypted = zfe.EncryptionType != ZipEncryptionType.None;
            this.ZipFileStream.Write(new byte[] { (byte)(isZip64 ? 45 : 23), 0x0, (byte)(isAesEncrypted ? 51 : isZip64 ? 45 : zfe.Method == Compression.Deflate ? 20 : 10), 0 }, 0, 4);  // version made by / needed to extract
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)((zfe.EncodeUTF8 ? 0x0800 : 0) | (isAesEncrypted ? 1 : 0))), 0, 2); // flags
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(isAesEncrypted ? 99 : (ushort)zfe.Method)), 0, 2);  // zipping method
            this.ZipFileStream.Write(BitConverter.GetBytes(ZipDate.DateTimeToDosTime(zfe.ModifyTime)), 0, 4);  // zipping date and time
            this.ZipFileStream.Write(BitConverter.GetBytes(isAesEncrypted && zfe.AesVendorVersion != 1 ? 0u : zfe.Crc32), 0, 4); // file CRC
            this.ZipFileStream.Write(BitConverter.GetBytes(get32bitSize(zfe.CompressedSize)), 0, 4); // compressed file size
            this.ZipFileStream.Write(BitConverter.GetBytes(get32bitSize(zfe.FileSize)), 0, 4); // uncompressed file size
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)encodedFilename.Length), 0, 2); // Filename in zip
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)extraInfo.Length), 0, 2); // extra length
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)encodedComment.Length), 0, 2);

            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)0), 0, 2); // disk=0
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)0), 0, 2); // Internal file attributes
            this.ZipFileStream.Write(BitConverter.GetBytes((uint)0), 0, 4); // External file attributes (normal/readable)
            this.ZipFileStream.Write(BitConverter.GetBytes(get32bitSize(zfe.HeaderOffset)), 0, 4);  // Offset of header

            this.ZipFileStream.Write(encodedFilename, 0, encodedFilename.Length);
            this.ZipFileStream.Write(extraInfo, 0, extraInfo.Length);
            this.ZipFileStream.Write(encodedComment, 0, encodedComment.Length);
        }

        /* 
        Zip64 end of central directory record
            zip64 end of central dir 
            signature                       4 bytes  (0x06064b50)
            size of zip64 end of central
            directory record                8 bytes
            version made by                 2 bytes
            version needed to extract       2 bytes
            number of this disk             4 bytes
            number of the disk with the 
            start of the central directory  4 bytes
            total number of entries in the
            central directory on this disk  8 bytes
            total number of entries in the
            central directory               8 bytes
            size of the central directory   8 bytes
            offset of start of central
            directory with respect to
            the starting disk number        8 bytes
            zip64 extensible data sector    (variable size)        
        
        Zip64 end of central directory locator

            zip64 end of central dir locator 
            signature                       4 bytes  (0x07064b50)
            number of the disk with the
            start of the zip64 end of 
            central directory               4 bytes
            relative offset of the zip64
            end of central directory record 8 bytes
            total number of disks           4 bytes

        End of central dir record:
            end of central dir signature    4 bytes  (0x06054b50)
            number of this disk             2 bytes
            number of the disk with the
            start of the central directory  2 bytes
            total number of entries in
            the central dir on this disk    2 bytes
            total number of entries in
            the central dir                 2 bytes
            size of the central directory   4 bytes
            offset of start of central
            directory with respect to
            the starting disk number        4 bytes
            zipfile comment length          2 bytes
            zipfile comment (variable size)
        */
        private void writeEndRecord(long size, long offset)
        {
            if (this.ZipFileStream.Length > this.ZipFileStream.Position)
            {
                try
                {
                    this.ZipFileStream.SetLength(this.ZipFileStream.Position);
                }
                catch (NotSupportedException)
                {
                    // Keep the end records at EOF for seekable streams that cannot be truncated.
                    this.ZipFileStream.Position = this.ZipFileStream.Length;
                }
            }

            long entries = Files.Count + ExistingFiles;
            // All-ones values are reserved sentinels, so values at the boundary require ZIP64 too.
            bool zip64Entries = entries >= ushort.MaxValue;
            bool zip64Size = size >= uint.MaxValue;
            bool zip64Offset = offset >= uint.MaxValue;
            bool requiresZip64 = zip64Entries || zip64Size || zip64Offset;

            if (requiresZip64)
            {
                long dirOffset = this.ZipFileStream.Position;

                // Zip64 end of central directory record
                this.ZipFileStream.Write(new byte[] { 80, 75, 6, 6 }, 0, 4);
                this.ZipFileStream.Write(BitConverter.GetBytes((Int64)44), 0, 8); // size of zip64 end of central directory
                this.ZipFileStream.Write(BitConverter.GetBytes((UInt16)45), 0, 2); // version made by
                this.ZipFileStream.Write(BitConverter.GetBytes((UInt16)45), 0, 2); // version needed to extract
                this.ZipFileStream.Write(BitConverter.GetBytes((UInt32)0), 0, 4); // current disk
                this.ZipFileStream.Write(BitConverter.GetBytes((UInt32)0), 0, 4); // start of central directory
                this.ZipFileStream.Write(BitConverter.GetBytes(entries), 0, 8); // total number of entries on disk
                this.ZipFileStream.Write(BitConverter.GetBytes(entries), 0, 8); // total number of entries
                this.ZipFileStream.Write(BitConverter.GetBytes(size), 0, 8); // size of the central directory
                this.ZipFileStream.Write(BitConverter.GetBytes(offset), 0, 8); // offset of the central directory

                // Zip64 end of central directory locator
                this.ZipFileStream.Write(new byte[] { 80, 75, 6, 7 }, 0, 4);
                this.ZipFileStream.Write(BitConverter.GetBytes((UInt32)0), 0, 4); // number of the disk
                this.ZipFileStream.Write(BitConverter.GetBytes(dirOffset), 0, 8); // offset of the Zip64 end record
                this.ZipFileStream.Write(BitConverter.GetBytes((UInt32)1), 0, 4); // total number of disks
            }

            Encoding encoder = this.EncodeUTF8 ? Encoding.UTF8 : DefaultEncoding;
            byte[] encodedComment = this.CommentBytes ?? encoder.GetBytes(this.Comment);

            this.ZipFileStream.Write(new byte[] { 80, 75, 5, 6, 0, 0, 0, 0 }, 0, 8);
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(zip64Entries ? ushort.MaxValue : entries)), 0, 2); // entries on this disk
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(zip64Entries ? ushort.MaxValue : entries)), 0, 2); // total entries
            this.ZipFileStream.Write(BitConverter.GetBytes(zip64Size ? uint.MaxValue : (uint)size), 0, 4); // central directory size
            this.ZipFileStream.Write(BitConverter.GetBytes(zip64Offset ? uint.MaxValue : (uint)offset), 0, 4); // central directory offset
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)encodedComment.Length), 0, 2);
            this.ZipFileStream.Write(encodedComment, 0, encodedComment.Length);
        }

        // Copies all the source file into the zip storage
        private async Task<Compression> storeAsync(ZipFileEntry zfe, Stream source, long sourceLength, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool encrypt = this.EncryptionType != ZipEncryptionType.None;
            if (sourceLength == 0 && !encrypt)
            {
                zfe.FileSize = 0;
                zfe.CompressedSize = 0;
                zfe.Crc32 = 0;
                zfe.Method = Compression.Store;
                return zfe.Method;
            }

            byte[] buffer = new byte[16384];
            int bytesRead;
            long totalRead = 0;
            Stream outStream;

            long posStart = this.ZipFileStream.Position;
            long sourceStart = source.CanSeek ? source.Position : 0;

            ZipEncrypt encryptStream = encrypt
                ? ZipEncrypt.CreateEncryptor(this.ZipFileStream, this.PasswordBytes, zfe.EncryptionType)
                : null;

            if (zfe.Method == Compression.Store)
                outStream = (Stream)encryptStream ?? this.ZipFileStream;
            else
                outStream = new DeflateStream((Stream)encryptStream ?? this.ZipFileStream, CompressionMode.Compress, true);

            zfe.Crc32 = 0 ^ 0xffffffff;

            try
            {
                while (sourceLength < 0 || totalRead < sourceLength)
                {
                    int count = sourceLength < 0 ? buffer.Length : (int)Math.Min(buffer.Length, sourceLength - totalRead);
                    bytesRead = await source.ReadAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        if (sourceLength >= 0 && totalRead < sourceLength)
                            throw new EndOfStreamException("The input stream ended before its captured length.");
                        break;
                    }

                    await outStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);

                    zfe.Crc32 = ZipCrc32.UpdateCRC(zfe.Crc32, buffer, bytesRead);

                    totalRead += bytesRead;
                }

                await outStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (zfe.Method == Compression.Deflate)
                    outStream.Dispose();
                if (encryptStream != null)
                    encryptStream.Dispose();
            }

            zfe.Crc32 ^= 0xFFFFFFFF;
            zfe.FileSize = (long)totalRead;
            zfe.CompressedSize = this.ZipFileStream.Position - posStart;

            // Verify for real compression
            if (zfe.Method == Compression.Deflate && !this.ForceDeflating && source.CanSeek && zfe.CompressedSize > zfe.FileSize)
            {
                // Start operation again with Store algorithm
                zfe.Method = Compression.Store;
                this.ZipFileStream.Position = posStart;
                this.ZipFileStream.SetLength(posStart);
                source.Position = sourceStart;

                return await this.storeAsync(zfe, source, sourceLength, cancellationToken).ConfigureAwait(false);
            }

            return zfe.Method;
        }

        private void updateCrcAndSizes(ZipFileEntry zfe)
        {
            long lastPos = this.ZipFileStream.Position;  // remember position

            this.ZipFileStream.Position = zfe.HeaderOffset + 4;
            bool isAesEncrypted = zfe.EncryptionType != ZipEncryptionType.None;
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(isAesEncrypted ? 51 : zfe.LocalHeaderUsesZip64 || zfe.IsZip64ExtNeeded(3) ? 45 : zfe.Method == Compression.Deflate ? 20 : 10)), 0, 2);  // version needed

            this.ZipFileStream.Position = zfe.HeaderOffset + 8;
            this.ZipFileStream.Write(BitConverter.GetBytes((ushort)(isAesEncrypted ? 99 : (ushort)zfe.Method)), 0, 2);  // zipping method

            var zip64Sizes = updateLocalHeaderExtraFields(zfe);

            this.ZipFileStream.Position = zfe.HeaderOffset + 14;

            this.ZipFileStream.Write(BitConverter.GetBytes(isAesEncrypted ? 0u : zfe.Crc32), 0, 4);  // Update CRC
            this.ZipFileStream.Write(BitConverter.GetBytes(zip64Sizes ? 0xFFFFFFFF : zfe.CompressedSize), 0, 4);  // Compressed size
            this.ZipFileStream.Write(BitConverter.GetBytes(zip64Sizes ? 0xFFFFFFFF : zfe.FileSize), 0, 4);  // Uncompressed size

            this.ZipFileStream.Position = lastPos;  // restore position
        }

        private bool updateLocalHeaderExtraFields(ZipFileEntry zfe)
        {
            this.ZipFileStream.Position = zfe.HeaderOffset + 26;

            bool zip64Sizes = false;
            var buffer = new byte[4];
            readExactly(this.ZipFileStream, buffer);
            var fileNameLength = BitConverter.ToUInt16(buffer, 0);
            var extraFieldLength = BitConverter.ToUInt16(buffer, 2);

            if (extraFieldLength > 0)
            {
                this.ZipFileStream.Seek(fileNameLength, SeekOrigin.Current);
                var extraFieldsBuffer = new byte[extraFieldLength];
                readExactly(this.ZipFileStream, extraFieldsBuffer);

                int pos = 0;
                while (pos < extraFieldsBuffer.Length - 4)
                {
                    uint extraId = BitConverter.ToUInt16(extraFieldsBuffer, pos);
                    uint length = BitConverter.ToUInt16(extraFieldsBuffer, pos + 2);

                    if (extraId == 0x0001) // ZIP64 Information
                    {
                        zip64Sizes = true;
                        this.ZipFileStream.Position = zfe.HeaderOffset + 30 + fileNameLength + 4 + pos;
                        this.ZipFileStream.Write(BitConverter.GetBytes((ulong)zfe.FileSize), 0, 8);
                        this.ZipFileStream.Write(BitConverter.GetBytes((ulong)zfe.CompressedSize), 0, 8);
                    }
                    else if (extraId == 0x9901 && length >= 7)
                    {
                        this.ZipFileStream.Position = zfe.HeaderOffset + 30 + fileNameLength + pos + 9;
                        this.ZipFileStream.Write(BitConverter.GetBytes((ushort)zfe.Method), 0, 2);
                    }
                    pos += (int)length + 4;
                }
            }
            return zip64Sizes;
        }

        // Reads the end-of-central-directory record
        private bool readFileInfo()
        {
            if (this.ZipFileStream.Length < 22)
                return false;

            this.ZipFileStream.Seek(0, SeekOrigin.Begin);

            var br = new BinaryReader(this.ZipFileStream);
            UInt32 headerSig = br.ReadUInt32();

            if (headerSig != LocalFileHeaderSignature && headerSig != EndOfCentralDirSignature)
            {
                // not PK.. signature header and not 'end of central directory record' (empty ZIP files)
                return false;
            }

            try
            {
                long firstPosition = Math.Max(0, this.ZipFileStream.Length - 22 - ushort.MaxValue);
                for (long position = this.ZipFileStream.Length - 22; position >= firstPosition; position--)
                {
                    this.ZipFileStream.Position = position;
                    UInt32 sig = br.ReadUInt32();

                    if (sig == EndOfCentralDirSignature) // It is central dir
                    {
                        long dirPosition = position;

                        br.ReadUInt16(); // disk number
                        br.ReadUInt16(); // disk containing the central directory
                        ushort entriesOnDisk32 = br.ReadUInt16();
                        ushort entries32 = br.ReadUInt16();
                        uint centralSize32 = br.ReadUInt32();
                        uint centralDirOffset32 = br.ReadUInt32();
                        UInt16 commentSize = br.ReadUInt16();
                        long entries = entries32;
                        long centralSize = centralSize32;
                        long centralDirOffset = centralDirOffset32;

                        var commentPosition = ZipFileStream.Position;

                        // The comment must end at the end of the file. A signature
                        // inside the comment may otherwise look like an end record.
                        if (commentPosition + commentSize != this.ZipFileStream.Length)
                            continue;

                        bool hasZip64Sentinel = entriesOnDisk32 == ushort.MaxValue ||
                            entries32 == ushort.MaxValue ||
                            centralSize32 == uint.MaxValue ||
                            centralDirOffset32 == uint.MaxValue;
                        bool hasZip64Locator = false;
                        if (dirPosition >= 20)
                        {
                            this.ZipFileStream.Position = dirPosition - 20;
                            hasZip64Locator = br.ReadUInt32() == Zip64EndOfCentralDirLocatorSignature;
                            this.ZipFileStream.Position = commentPosition;
                        }

                        if (hasZip64Sentinel || hasZip64Locator)
                        {
                            this.ZipFileStream.Position = dirPosition - 20;

                            sig = br.ReadUInt32();

                            if (sig != Zip64EndOfCentralDirLocatorSignature) // Not a Zip64 central dir locator
                                return false;

                            this.ZipFileStream.Seek(4, SeekOrigin.Current);

                            long dir64Position = br.ReadInt64();
                            this.ZipFileStream.Position = dir64Position;

                            sig = br.ReadUInt32();

                            if (sig != Zip64EndOfCentralDirSignature) // Not a Zip64 central dir record
                                return false;

                            this.ZipFileStream.Seek(28, SeekOrigin.Current);
                            entries = br.ReadInt64();
                            centralSize = br.ReadInt64();
                            centralDirOffset = br.ReadInt64();
                        }

                        if (centralSize < 0 || centralSize > int.MaxValue || centralDirOffset < 0)
                            return false;

                        this.ZipFileStream.Position = commentPosition;
                        this.CommentBytes = br.ReadBytes(commentSize);
                        if (this.CommentBytes.Length != commentSize)
                            return false;

                        // Copy entire central directory to a memory buffer
                        this.ExistingFiles = entries;
                        this.CentralDirImage = new byte[(int)centralSize];
                        this.ZipFileStream.Seek(centralDirOffset, SeekOrigin.Begin);
                        readExactly(this.ZipFileStream, this.CentralDirImage);

                        // Leave the pointer at the begining of central dir, to append new files
                        this.ZipFileStream.Seek(centralDirOffset, SeekOrigin.Begin);
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        // Replaces backslashes with slashes to store in zip header
        private static string normalizedFilename(string filename)
        {
            string filename1 = filename.Replace('\\', '/');

            int pos = filename1.IndexOf(':');

            if (pos >= 0)
                filename1 = filename1.Remove(0, pos + 1);

            return filename1.Trim('/');
        }

        // Returns filesize or 0xFFFFFFFF, if greater
        private static uint get32bitSize(long size)
        {
            return size >= 0xFFFFFFFF ? 0xFFFFFFFF : (uint)size;
        }
        #endregion

        #region IDisposable implementation
        /// <summary>
        /// Closes the Zip file stream
        /// </summary>
        public void Dispose()
        {
            Dispose(true);

            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!IsDisposed)
            {
                if (disposing)
                {
                    this.Close();
                    if (this.PasswordBytes != null)
                    {
                        Array.Clear(this.PasswordBytes, 0, this.PasswordBytes.Length);
                        this.PasswordBytes = null;
                    }
                    this.ReadCentralDirAsyncLock.Dispose();
                }

                IsDisposed = true;
            }
        }
        #endregion
    }
}
