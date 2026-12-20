# SharpCompress interoperability

This console project exercises both directions of ZIP interoperability:

- The sample archive report opens every `.zip` and `.zipx` fixture in SharpCompress's test corpus and attempts to extract every file entry using ZipStorer. Results, including grouped unsupported-method errors, are written to `TestResults.md`.
- The reverse interoperability check creates stored, deflated, AES-128-, AES-192-, and AES-256-encrypted archives with ZipStorer, then has SharpCompress extract and compare every entry's bytes. It also writes and reads a ZIP64 archive with 65,535 entries to exercise the ZIP64 end records. Its per-scenario results are appended to `TestResults.md`; the UTF-8 entry name and empty file are covered in each regular archive case.

The sample archives are copied from [`adamhathcock/sharpcompress`](https://github.com/adamhathcock/sharpcompress/tree/f13ee8245915f1acb0886d645c96922c543e865f/tests/TestArchives/Archives), pinned to commit `f13ee8245915f1acb0886d645c96922c543e865f`. Split-volume fixtures are omitted because ZipStorer does not implement multi-volume ZIPs. The SharpCompress project is MIT-licensed; refer to its repository for license and fixture provenance.

Download the sample archives and run the compatibility program with:

```sh
./compatibility/load-samples.sh
dotnet run --project compatibility/ZipStorer.Compatibility.csproj
```
