# Changelog

All notable changes to **StangaNetLib.Storage** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]


## [2.0.0] - 2026-12-18

### Removed
- **Breaking:** drop the `net8.0` and `net9.0` target frameworks — .NET 8 and .NET 9 reached end of support on 2026-11-10. Projects on .NET 8/9 can keep using 1.1.1; the 1.x line is deprecated and receives no further updates.

### Changed
- Target `net10.0` and `net11.0`; build with .NET SDK 11. No public API changes.
- Update dependencies: `AWSSDK.S3` 4.0.104.12 → 4.1.100.1, `Azure.Storage.Blobs` 12.27.0 → 12.30.2, `Microsoft.Extensions.Configuration.Abstractions` 8.0.0 → 10.0.16, `Microsoft.Extensions.Configuration.Binder` 8.0.2 → 10.0.16, `Microsoft.Extensions.DependencyInjection.Abstractions` 8.0.2 → 10.0.16, `Microsoft.Extensions.Options` 8.0.2 → 10.0.16, `Microsoft.Extensions.Options.ConfigurationExtensions` 8.0.0 → 10.0.16, `Microsoft.Extensions.Options.DataAnnotations` 8.0.0 → 10.0.16, `StangaNetLib.Cryptography` 1.1.1 → 2.0.0, `StangaNetLib.Resilience` 1.0.2 → 2.0.0.
- Update test dependencies.

## [1.1.1] - 2026-12-18

### Security
- Local provider: reject container names and blob keys that resolve outside `LocalBasePath` (path traversal via `..`, `.`, rooted keys, backslashes, empty segments). Every operation — upload, download, delete, exists, metadata, list, copy/move, pre-signed URLs, container create/delete/exists — now validates and returns `Validation.ContainerName` / `Validation.BlobKey` (or `false` for exists checks) instead of touching the filesystem.
- Local provider: reject blob keys ending in `.storagemeta` so they cannot overwrite another blob's metadata sidecar.

### Changed
- Update dependencies: `AWSSDK.S3` 4.0.103.3 → 4.0.104.12, `Azure.Storage.Blobs` 12.22.2 → 12.27.0, `StangaNetLib.Cryptography` 1.1.0 → 1.1.1, `StangaNetLib.Resilience` 1.0.0 → 1.0.2.
- Update test dependencies and align repository tooling (EditorConfig, .gitattributes, .gitignore, Directory.Build.props).

## [1.1.0] - 2026-10-23

### Added
- Local-only profile helper `AddStangaNetLibStorageLocalOnly` (production-oriented Local backend).
- Optional at-rest encryption via `StorageSettings.Encryption` / `EncryptedBlobStorageService` (requires `StangaNetLib.Cryptography` `IAtRestEncryptionService`).

### Changed
- Document Local provider as a supported local-only / self-hosted profile (not “dev only”).

## [1.0.2] - 2026-10-23

### Changed
- Add `net10.0` target framework alongside `net8.0` and `net9.0`.
- Require .NET SDK 10 (global.json) to multi-target `net8.0` / `net9.0` / `net10.0`; opt in Microsoft.Testing.Platform as the `dotnet test` runner.

## [1.0.1] - 2026-10-18

### Fixed
- Republish with Microsoft.Extensions.* 8.x and Azure.Storage.Blobs 12.22.2 dependency graph. GitHub Packages retained a prior `1.0.0` nuspec that pulled ME 10.x / Blobs 12.29.x / Resilience 1.0.1, causing NU1605 downgrades in consumers (e.g. Media).

## [1.0.0] - 2026-10-17

### Added
- Unified blob storage abstraction: Local filesystem, AWS S3 / S3-compatible, Azure Blob.
- Streaming upload/download, metadata, list/copy/move, container lifecycle, pre-signed URLs.
- DI registration (`AddStangaNetLibStorage` / `AddStangaNetLibStorageLocal`) with options validation.
- Optional resilience via `StangaNetLib.Resilience` pipeline `"Storage"` on S3 and Azure providers.
- Dual targeting `net8.0` / `net9.0`, XML docs, symbols (`snupkg`), package icon, and MSBuild consumer metadata stamp.
- Depends on `StangaNetLib.Resilience` 1.0.0 (brings `StangaNetLib.Core`); Microsoft.Extensions.* pinned to 8.x.
- CI via shared StangaNet reusable workflow (push / PR / manual; publish outside PRs).

[Unreleased]: https://github.com/StangaNet/StangaNetLib.Storage/compare/v2.0.0...HEAD
[2.0.0]: https://github.com/StangaNet/StangaNetLib.Storage/compare/v1.1.1...v2.0.0
[1.1.1]: https://github.com/StangaNet/StangaNetLib.Storage/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/StangaNet/StangaNetLib.Storage/compare/v1.0.2...v1.1.0
[1.0.2]: https://github.com/StangaNet/StangaNetLib.Storage/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/StangaNet/StangaNetLib.Storage/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/StangaNet/StangaNetLib.Storage/releases/tag/v1.0.0
