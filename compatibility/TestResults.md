# Compatibility report vs. SharpCompress
## SharpCompress sample archive results

Each archive is opened, its central directory is read, and every file entry is extracted to verify that its contents can be read. Directory entries are excluded from the file counts.
Encrypted entries are tried with the public SharpCompress fixture passwords (`test` and `12345678`) from [ZipEncryptedDataDescriptorTests.cs](https://github.com/adamhathcock/sharpcompress/blob/f13ee8245915f1acb0886d645c96922c543e865f/tests/SharpCompress.Test/Zip/ZipEncryptedDataDescriptorTests.cs) and [ZipArchiveTests.cs](https://github.com/adamhathcock/sharpcompress/blob/f13ee8245915f1acb0886d645c96922c543e865f/tests/SharpCompress.Test/Zip/ZipArchiveTests.cs).

| Archive | Result | Files read | Failure reasons | Failed |
| --- | --- | ---: | --- | ---: |
| Issue_685.zip | ✅ | 4/4 | — | — |
| Large.zip | ✅ | 1/1 | — | — |
| PrePostHeaders.zip | ✅ | 3/3 | — | — |
| test_477.zip | ✅ | 4/4 | — | — |
| WinZip26.zip | ✅ | 3/3 | — | — |
| WinZip26_BZip2.zipx | 🔴 | 0/3 | Unsupported compression method 12 (BZIP2) | 3 |
| WinZip26_LZMA.zipx | 🔴 | 0/3 | Unsupported compression method 14 (LZMA) | 3 |
| WinZip27_XZ.zipx | 🔴 | 0/3 | Unsupported compression method 95 (XZ) | 3 |
| WinZip27_ZSTD.zipx | 🔴 | 0/3 | Unsupported compression method 93 (Zstandard) | 3 |
| Zip.644.zip | ✅ | 1/1 | — | — |
| Zip.badlocalextra.zip | ✅ | 1/1 | — | — |
| Zip.bzip2.dd.zip | 🔴 | 0/3 | Unsupported compression method 12 (BZIP2) | 3 |
| Zip.bzip2.noEmptyDirs.zip | 🔴 | 0/3 | Unsupported compression method 12 (BZIP2) | 3 |
| Zip.bzip2.pkware.zip | 🔴 | 0/3 | Unsupported compression method 12 (BZIP2) | 3 |
| Zip.bzip2.zip | 🔴 | 0/3 | Unsupported compression method 12 (BZIP2) | 3 |
| Zip.deflate.aes128.datadescriptor.zip | ✅ | 3/3 | — | — |
| Zip.deflate.aes192.datadescriptor.zip | 🔴 | 0/3 | NotSupportedException: This encrypted ZIP entry uses an unsupported encryption format. | 3 |
| Zip.deflate.aes256.datadescriptor.zip | ✅ | 3/3 | — | — |
| Zip.deflate.dd-.zip | ✅ | 3/3 | — | — |
| Zip.deflate.dd.zip | ✅ | 3/3 | — | — |
| Zip.deflate.mod.zip | ✅ | 2/2 | — | — |
| Zip.deflate.mod2.zip | ✅ | 3/3 | — | — |
| Zip.deflate.noEmptyDirs.zip | ✅ | 3/3 | — | — |
| Zip.deflate.pkware.zip | ✅ | 1/1 | — | — |
| Zip.deflate.WinzipAES.zip | ✅ | 3/3 | — | — |
| Zip.deflate.WinzipAES2.zip | ✅ | 3/3 | — | — |
| Zip.deflate.zip | ✅ | 3/3 | — | — |
| Zip.deflate.zipcrypto.datadescriptor.zip | ✅ | 3/3 | — | — |
| Zip.deflate64.zip | 🔴 | 0/3 | Unsupported compression method 9 (Deflate64) | 3 |
| Zip.EntryComment.zip | ✅ | 1/1 | — | — |
| Zip.Evil.zip | ✅ | 2/2 | — | — |
| Zip.implode.zip | 🔴 | 1/3 | Unsupported compression method 6 (Implode) | 2 |
| Zip.LongComment.zip | ✅ | 1/1 | — | — |
| Zip.lzma.dd.zip | 🔴 | 0/3 | Unsupported compression method 14 (LZMA) | 3 |
| Zip.lzma.empty.zip | 🔴 | 0/1 | Unsupported compression method 14 (LZMA) | 1 |
| Zip.lzma.noEmptyDirs.zip | 🔴 | 0/3 | Unsupported compression method 14 (LZMA) | 3 |
| Zip.lzma.WinzipAES.zip | 🔴 | 0/3 | Unsupported compression method 14 (LZMA) | 3 |
| Zip.lzma.zip | 🔴 | 0/3 | Unsupported compression method 14 (LZMA) | 3 |
| Zip.many.aes256.datadescriptor.zip | ✅ | 40/40 | — | — |
| Zip.none.datadescriptors.zip | ✅ | 2/2 | — | — |
| Zip.none.encrypted.zip | ✅ | 2/2 | — | — |
| Zip.none.issue86.zip | ✅ | 5/5 | — | — |
| Zip.none.noEmptyDirs.zip | ✅ | 3/3 | — | — |
| Zip.none.zip | ✅ | 3/3 | — | — |
| Zip.ppmd.dd.zip | 🔴 | 0/3 | Unsupported compression method 98 (PPMd) | 3 |
| Zip.ppmd.noEmptyDirs.zip | 🔴 | 0/3 | Unsupported compression method 98 (PPMd) | 3 |
| Zip.ppmd.zip | 🔴 | 0/3 | Unsupported compression method 98 (PPMd) | 3 |
| Zip.reduce1.zip | 🔴 | 0/3 | Unsupported compression method 1 (Shrink)<br>Unsupported compression method 2 (Reduce (factor 1)) | 3 |
| Zip.reduce2.zip | 🔴 | 0/3 | Unsupported compression method 1 (Shrink)<br>Unsupported compression method 3 (Reduce (factor 2)) | 3 |
| Zip.reduce3.zip | 🔴 | 0/3 | Unsupported compression method 1 (Shrink)<br>Unsupported compression method 4 (Reduce (factor 3)) | 3 |
| Zip.reduce4.zip | 🔴 | 0/3 | Unsupported compression method 1 (Shrink)<br>Unsupported compression method 5 (Reduce (factor 4)) | 3 |
| Zip.shrink.zip | 🔴 | 1/3 | Unsupported compression method 1 (Shrink) | 2 |
| Zip.store.aes256.datadescriptor.zip | ✅ | 3/3 | — | — |
| Zip.store.zipcrypto.datadescriptor.zip | ✅ | 3/3 | — | — |
| Zip.uncompressed.zip | ✅ | 4/4 | — | — |
| Zip.UnicodePathExtra.zip | ✅ | 1/1 | — | — |
| Zip.zip64.compressedonly.zip | ✅ | 1/1 | — | — |
| Zip.zip64.zip | ✅ | 3/3 | — | — |
| Zip.zipx | 🔴 | 0/3 | Unsupported compression method 14 (LZMA) | 3 |
| Zip.zstd.WinzipAES.mixed.zip | 🔴 | 0/4 | Unsupported compression method 93 (Zstandard) | 4 |
| zipcrypto.zip | ✅ | 8/8 | — | — |

Summary: 61 archives opened, 0 failed to open. Within archives whose directory was read: 134/209 files read successfully, 75 failed.

## Reverse interoperability: SharpCompress reads ZipStorer archives

Each archive is written by ZipStorer, then extracted by SharpCompress and compared with the original payloads.

| ZipStorer format | Result | Verified files | Details |
| --- | --- | ---: | --- |
| Store | ✅ | 3/3 | All payloads matched. |
| Deflate | ✅ | 3/3 | All payloads matched. |
| Deflate + AES-128 | ✅ | 3/3 | All payloads matched. |
| Deflate + AES-256 | ✅ | 3/3 | All payloads matched. |
| Store + ZIP64 (65,535 entries) | ✅ | 65535/65535 | ZIP64 end records and all payloads verified. |

Summary: 5 writer scenarios passed, 0 failed.
