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
| Windows (x64) | Tested and used |
| Linux (x64, ARM), macOS (Apple silicon, Intel) | Should work. Each build is started automatically and runs the tests that need no server, but nobody has used it by hand yet. |

On Linux and macOS secret keys are not saved, so a new window asks for them again. To copy between two
accounts there, first connect once to the source account in the window you paste into. File type icons
are the app's own, and the computer is not kept awake during transfers.

## Run

Download the file for your system from [Releases](https://github.com/khunder/S3Explorer/releases) and
extract it. It needs no installation and no .NET.

- **Windows:** start `S3Explorer.exe`. It is not signed, so Windows may show a warning the first time.
  The `-small` zip is the same app as one file of about 25 MB. Library code the app does not use is removed
  from it, so plugins other than the included one may not work there. Keep the `plugins` folder next to it.
- **Linux:** `tar -xzf S3Explorer-*-linux-x64.tar.gz && ./S3Explorer/S3Explorer`. It needs a desktop with
  X11 or XWayland, and fontconfig, which most desktops have.
- **macOS:** `osx-arm64` is for Apple silicon, `osx-x64` for Intel. It is not signed by Apple, so allow it once:

      tar -xzf S3Explorer-*-osx-arm64.tar.gz
      xattr -dr com.apple.quarantine S3Explorer
      ./S3Explorer/S3Explorer

From source, with the .NET 11 SDK:

    dotnet run --project src/S3Explorer.App
    dotnet publish src/S3Explorer.App -p:PublishProfile=small -o out/S3Explorer   # the small version

Accounts are stored in `%APPDATA%\S3Explorer` on Windows, `~/.config/S3Explorer` on Linux and
`~/Library/Application Support/S3Explorer` on macOS. Set `S3EXPLORER_DATA` to use another folder.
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

For the small version, also list the libraries your plugin references in
`src/S3Explorer.App/Properties/PublishProfiles/small.pubxml` and build it yourself.

Plugins run with full trust and can read the active account's secret key. Install only
plugins you trust.

## License

[MIT](LICENSE)
