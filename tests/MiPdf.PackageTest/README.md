# Package test

A .NET Framework 4.8 application that uses the NuGet packages miPDFlib, miPDFlib.Rendering and miPDFlib.PostScript
as users get them: the netstandard2.0 build of each package with its dependencies from nuget.org and the binding
redirects of the application. It checks that each assembly is the netstandard2.0 build, and creates, reads, renders,
converts PostScript, encrypts, signs and validates, and attaches a ZUGFeRD invoice. CI runs it on Windows and on
Mono (`ci.yml`, job `package`), and the release workflow on Mono with the packages it publishes.

```sh
dotnet pack src/MiPdf -c Release -p:Version=0.0.0-local.1 -o artifacts
dotnet pack src/MiPdf.Rendering -c Release -p:Version=0.0.0-local.1 -o artifacts
dotnet pack src/MiPdf.PostScript -c Release -p:Version=0.0.0-local.1 -o artifacts
dotnet build tests/MiPdf.PackageTest -c Release -p:MiPdfVersion=0.0.0-local.1
tests/MiPdf.PackageTest/bin/Release/net48/MiPdf.PackageTest.exe    # mono ... on Linux
```

Use a new version for every pack (or a separate `NUGET_PACKAGES` folder): NuGet takes a version it already has in
its package folder from there. The project is not part of `MiPdf.sln` and has no lock file, because its packages are
built just before.
