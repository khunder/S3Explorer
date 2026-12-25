# S3 Explorer

A desktop client for Amazon S3, MinIO, Ceph, RustFS, Garage and other S3 compatible storage, built with
.NET 11 and Avalonia.
Disabled menu items are planned but not implemented yet.

![Main window with buckets, files and tasks](https://raw.githubusercontent.com/khunder/S3Explorer/main/screenshots/main.png)

## Screenshots

| Table preview | Features per provider |
| --- | --- |
| ![A CSV file shown as a table](https://raw.githubusercontent.com/khunder/S3Explorer/main/screenshots/preview.png) | ![Check boxes for the features of each provider](https://raw.githubusercontent.com/khunder/S3Explorer/main/screenshots/providers.png) |

![Warning before deleting a bucket that is not empty](https://raw.githubusercontent.com/khunder/S3Explorer/main/screenshots/delete-bucket.png)

## Several windows

Run as many instances as you like, each connected to its own account. Choosing another account in the
Accounts menu opens it in a new window; Accounts > New window (Ctrl+Shift+N) opens another one.

Copy files, folders or a whole bucket in one window and paste them in another, also between different
accounts and providers:

- A bucket that does not exist in the target account is created, after you confirm.
- Content headers, metadata and tags are kept. Permissions, storage class, old versions and bucket
  settings are not copied.
- Between accounts, files pass through this computer.
- After Cut, a source file is deleted only once its copy has been checked.

## Platforms

| System | Status |
| --- | --- |
| Windows | Tested, with a ready-made download |
| Linux, macOS | Should work in theory, because .NET and Avalonia support them, but never tested. Run it from source. |

On Linux and macOS secret keys are not saved, so a new window asks for them again. File type icons are
the app's own, and the computer is not kept awake during transfers.

## Run

Windows: download the zip from [Releases](https://github.com/khunder/S3Explorer/releases), extract it and start
`S3Explorer.exe`. It needs no installation and no .NET. From source, with the .NET 11 SDK:

    dotnet run --project src/S3Explorer.App

Accounts are stored in `%APPDATA%\S3Explorer`. Set `S3EXPLORER_DATA` to use another folder.
Secret keys are encrypted with Windows DPAPI. On macOS and Linux they are not saved yet and
must be entered again after a restart.

## Account types

Each account has a type (Amazon S3, MinIO, Ceph, RustFS, Garage, other) that decides its icon and which
features are offered. To change what a type offers, use Options > Providers. To add a type, put a `providers.json` in the data folder, in the
format of `src/S3Explorer.Core/providers.json`:

    [{ "id": "garage", "name": "Garage", "icon": "p-garage", "server": "Garage", "features": ["website", "lifecycle", "cors"] }]

## Local test server

The tests use their own MinIO container, `s3explorer-test-minio`:

- S3: http://127.0.0.1:19700
- Web console: http://127.0.0.1:19701
- Credentials: `.env.test` (ignored by git)

Copying between accounts is tested with a second server, `s3explorer-test-minio2`, on
http://127.0.0.1:19710 with the same credentials:

    docker run -d --name s3explorer-test-minio2 --env-file .env.test -p 127.0.0.1:19710:9000 <image of s3explorer-test-minio> server /data

Start and stop the first one with `docker start s3explorer-test-minio` and
`docker stop s3explorer-test-minio`. Then:

    dotnet test tests/S3Explorer.Tests

Tests that need the server are skipped when `.env.test` is missing. They create and delete
their own buckets, users and keys. Screenshots are written to `TestResults/`.

## Write a plugin

1. Create a class library that references `S3Explorer.Abstractions` and set
   `EnableDynamicLoading` (copy the project file of `plugins/S3Explorer.Plugin.Minio`).
2. Implement `IPlugin`, and add commands or tabs through `IPluginHost`.
3. Copy the build output to `plugins/<AssemblyName>/` next to the app.

Plugins run with full trust and can read the active account's secret key. Install only
plugins you trust.

## License

[MIT](LICENSE)
