# ZipStorer
A Pure C# class for storing files in Zip format

[![NuGet](https://img.shields.io/nuget/v/ZipStorer.svg)](https://www.nuget.org/packages/ZipStorer/)
![downloads](https://img.shields.io/nuget/dt/ZipStorer)
![github](https://img.shields.io/github/stars/jaime-olivares/ZipStorer?style=flat&color=yellow)
![build](https://github.com/jaime-olivares/ZipStorer/actions/workflows/main.yml/badge.svg?branch=master)

ZipStorer is a minimalistic cross-platform .NET library to create ZIP files and store/retrieve files to/from them. It supports Deflate compression and uncompressed Store entries; no other compression methods are supported.

## :warning: Breaking changes

- Since version 4.1, as part of a major reorganization of the source code, `ZipFileEntry` is no longer a nested class inside `ZipStorer`.
Therefore, you should not prefix it with `ZipStorer.` anymore.
- Version 5 implements major improvements: AES encryption, AOT support, improved Zip64 support

## Advantages and usage
ZipStorer has the following advantages:

* No Interop calls, increments portability to Mono and other non-Windows platforms
* Async methods for storing and extracting files 
* Support for Zip64 (file sizes > 4GB) 
* Support for UTF8 and CP 437 Encodings
* WinZip AES encryption (128, 192, and 256)
* Trimming and Native AOT compatibility
* Available as a [nuget package](https://www.nuget.org/packages/ZipStorer/)

## Using the code
The `ZipStorer` class provides the operations needed to create, read, and update a ZIP archive. Each directory entry is represented by the top-level `ZipFileEntry` class (not a nested type). Both classes are in the `System.IO.Compression` namespace.

There is no default constructor. There are two ways to construct a new ZipStorer instance, depending on specific needs: use either the *Create()* or the *Open()* static method. To create a new Zip file, use the *Create()* method like this:

````csharp
ZipStorer zip = ZipStorer.Create(filename, comment);  // file-oriented version
ZipStorer zip = ZipStorer.Create(stream, comment, leaveOpen: true);  // stream-oriented version
````

It is required to specify the full path for the new zip file, or pass a valid stream, and optionally add a comment. Use *Open()* to read an existing archive or open it for appending, like the following:

````csharp
ZipStorer zip = ZipStorer.Open(filename, fileaccess);  // file-oriented version
ZipStorer zip = ZipStorer.Open(stream, fileaccess, leaveOpen: true);  // stream-oriented version
````

The read-only `zip.Comment` property contains the archive comment. ZIP does not
identify the comment's encoding. Set `zip.EncodeUTF8` before reading the
property: `true` selects UTF-8 and `false` selects CP 437. On opening an archive,
the existing entry flags may set `EncodeUTF8` to true; they do not establish the
archive comment's encoding. Existing comment bytes are preserved when entries
are appended or removed.

Where *fileaccess* should be of type *System.IO.FileAccess* enumeration type. Also, as now ZipStorer is derived from *IDisposable* interface, the using keyword can be used to ensure proper disposing of the storage resource:

````csharp
using (ZipStorer zip = ZipStorer.Create(filename, comment))
{
    // some operations with zip object
    //
}   // automatic close operation here
````

For adding files to an archive, use `AddFile` for a file on disk or `AddStream` for an existing stream:

````csharp
ZipFileEntry AddFile(ZipStorer.Compression method, string pathname, string filenameInZip, string comment = null);
ZipFileEntry AddStream(ZipStorer.Compression method, string filenameInZip, Stream source, DateTime modTime, string comment = null);
````
    
The first method allows adding an existing file to the storage. The first argument receives the compression method; it can be *Store* or *Deflate* enum values. The second argument admits the physical path name, the third one allows to change the path or file name to be stored in the Zip, and the last argument inserts a comment in the storage. Notice that the folder path in the *pathname* argument is not saved in the Zip file. Use the *filenameInZip* argument instead to specify the folder path and filename. It can be expressed with both slashes or backslashes.

`AddStream` accepts any readable `System.IO.Stream`. `AddFile` opens the source file and delegates to `AddStream`. The source stream is closed after `AddStream` completes.

Finally, it is required to close the storage with the *Close()* method. This will save the central directory information too. Alternatively, the *Dispose()* method can be used.

## ZIP encryption
New entries are encrypted with WinZip AES-256 when a password is set with `SetPassword("your password")`. To select AES-128 or AES-192, pass the desired encryption type explicitly to `SetPassword` before adding the entries:

````csharp
zip.SetPassword("your password", ZipEncryptionType.Aes128); // or Aes192 / Aes256
````

The password and type affect entries added after the call. For extraction, set the password before extracting an encrypted entry; ZipStorer detects the entry's encryption format from its ZIP metadata, so the encryption type does not need to be specified.

````csharp
using (ZipStorer zip = ZipStorer.Create(filename))
{
    zip.SetPassword("your password"); // AES-256
    zip.AddFile(ZipStorer.Compression.Deflate, sourcePath, "file.txt");
}

using (ZipStorer zip = ZipStorer.Open(filename, FileAccess.Read))
{
    zip.SetPassword("your password");
    ZipFileEntry entry = zip.ReadCentralDir()[0];
    zip.ExtractFile(entry, destinationPath);
}
````

Use `zip.SetPassword("your password", ZipEncryptionType.None)` to leave subsequently added entries unencrypted while retaining the password for extracting encrypted entries. Use `zip.SetPassword(null)` to clear the password. AES-encrypted entries are authenticated during extraction.

Traditional PKZIP/ZipCrypto entries can also be extracted after setting the password, but ZipCrypto is supported for reading only: it cannot be selected for new entries or preserved by `RemoveEntries`. ZipCrypto is a weak legacy format and should only be used when compatibility with existing archives is required. Other unsupported encryption formats cannot be extracted.

## Extracting stored files
For extracting a file, the zip directory shall be read first, by using the *ReadCentralDir()* method, and then the *ExtractFile()* method, like in the following minimal sample code:

````csharp
// Open an existing zip file for reading
ZipStorer zip = ZipStorer.Open(@"c:\data\sample.zip", FileAccess.Read);

// Read the central directory collection
List<ZipFileEntry> dir = zip.ReadCentralDir();

// Look for the desired file
foreach (ZipFileEntry entry in dir)
{
    if (Path.GetFileName(entry.FilenameInZip) == "sample.jpg")
    {
        // File found, extract it
        zip.ExtractFile(entry, @"c:\data\sample.jpg");
        break;
    }
}
zip.Close();
````

## Removal of entries
Removal of entries in a zip file is a resource-consuming task. The simplest way is to copy all non-removed files into a new zip storage. The *RemoveEntries()* static method will do this exactly and will construct the ZipStorer object again. For the sake of efficiency, *RemoveEntries()* will accept many entry references in a single call, as in the following example:

````csharp
List<ZipFileEntry> removeList = new List<ZipFileEntry>();

foreach (object sel in listBox4.SelectedItems)
{
    removeList.Add((ZipFileEntry)sel);
}

ZipStorer.RemoveEntries(ref zip, removeList);
````

## File and stream usage
The current release of ZipStorer supports both files and streams for creating and opening a zip storage. File-oriented methods are simpler because they open or create files internally. Stream-oriented methods allow ZIP archives to be managed in other seekable streams. The archive stream must support random access (`CanSeek = true`); `RemoveEntries` works only with archives backed by a `FileStream`.

````csharp
    // File-oriented methods:
    public static ZipStorer Create(string filename, string comment = null);
    public static ZipStorer Open(string filename, FileAccess access);
    public ZipFileEntry AddFile(Compression method, string pathname, string filenameInZip, string comment = null);
    public bool ExtractFile(ZipFileEntry zfe, string filename);
    public static bool RemoveEntries(ref ZipStorer zip, List<ZipFileEntry> zfes);

    // Stream-oriented methods:
    public static ZipStorer Create(Stream stream, string comment = null, bool leaveOpen = false);
    public static ZipStorer Open(Stream stream, FileAccess access, bool leaveOpen = false);
    public ZipFileEntry AddStream(Compression method, string filenameInZip, Stream source, DateTime modTime, string comment = null);
    public bool ExtractFile(ZipFileEntry zfe, Stream stream);

    // Async methods
    public Task<ZipFileEntry> AddStreamAsync(Compression method, string filenameInZip, Stream source, DateTime modTime, string comment = null);
    public Task<ZipFileEntry> AddStreamAsync(Compression method, string filenameInZip, Stream source, DateTime modTime, CancellationToken cancellationToken);
    public Task<ZipFileEntry> AddStreamAsync(Compression method, string filenameInZip, Stream source, DateTime modTime, string comment, CancellationToken cancellationToken);
    public Task<bool> ExtractFileAsync(ZipFileEntry zfe, Stream stream);
    public Task<bool> ExtractFileAsync(ZipFileEntry zfe, Stream stream, CancellationToken cancellationToken);
    public Task<List<ZipFileEntry>> ReadCentralDirAsync(CancellationToken cancellationToken);
    public Task<List<ZipFileEntry>> ReadCentralDirAsync(bool skipFileOffsetCalculation = false, CancellationToken cancellationToken = default);
````

Operations that access the archive stream are not generally thread-safe on the same `ZipStorer` instance; **do not run them concurrently**. Concurrent `ReadCentralDirAsync` calls are serialized with each other, but are not synchronized with other methods that access the archive stream.

For stream-based `Create` and `Open`, `leaveOpen: true` keeps the supplied stream open when the `ZipStorer` is closed or disposed. The default is `false`.

## Filename encoding
Traditionally, the ZIP format supported DOS encoding system (a.k.a. IBM Code Page 437) for filenames in header records, which is a serious limitation for using non-occidental and even some occidental characters. Since 2007, the ZIP format specification was improved to support Unicode's UTF-8 encoding system.

ZipStorer class detects UTF-8 encoding by reading the proper flag in each file's header information. For enforcing filenames to be encoded with UTF-8 system, set the *EncodeUTF8* member of ZipStorer class to true. All new filenames added will be encoded with UTF8. Notice this doesn't affect stored file contents at all. Also be aware that Windows Explorer's embedded Zip format facility does not recognize well the UTF-8 encoding system, as WinZip or WinRAR do.

## Compatibility benchmarking

The compatibility console app checks ZIP interoperability against [SharpCompress](https://github.com/adamhathcock/sharpcompress) with its sample files in both directions: 

- ZipStorer reads SharpCompress sample archives (as much as possible)
- SharpCompress reads archives written by ZipStorer. 

See the [latest compatibility results](compatibility/TestResults.md).
