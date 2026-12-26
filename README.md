# S3 Explorer

A free desktop app to browse and manage your S3 storage. It works with Amazon S3, MinIO, Ceph, RustFS,
Garage and other S3 compatible storage.

![Main window with buckets and files](screenshots/main.png)

## What you can do

- Browse buckets, and upload, download, move, rename and delete files
- Preview text, tables and images
- Copy files, folders and whole buckets from one account to another
- Edit bucket settings such as policies, versioning, lifecycle rules and encryption
- Sync a local folder with a bucket

| Preview a table | Choose the features of each storage |
| --- | --- |
| ![A CSV file shown as a table](screenshots/preview.png) | ![Check boxes for the features of each storage](screenshots/providers.png) |

## Install

Download the file for your system from the [Releases page](https://github.com/khunder/S3Explorer/releases)
and extract it. There is nothing else to install.

| System | File to download |
| --- | --- |
| Windows | `win-x64-small` (or `win-x64` if you use extra plugins) |
| Linux | `linux-x64`, or `linux-arm64` for ARM |
| macOS | `osx-arm64` for Apple silicon, `osx-x64` for Intel |

**Windows:** open `S3Explorer.exe`. Windows may show a warning the first time, because the app is not signed.
Keep the `plugins` folder next to it.

**Linux:** run `./S3Explorer/S3Explorer`.

**macOS:** the app is not signed by Apple, so allow it once before you start it:

    xattr -dr com.apple.quarantine S3Explorer
    ./S3Explorer/S3Explorer

The app is used and tested on Windows. The Linux and macOS versions are new and have only been tested
automatically, so please [report any problem](https://github.com/khunder/S3Explorer/issues).

## Copy between two windows

You can open several windows, each with its own account, and copy from one to the other.

![Files copied in the Office window and pasted in the Backup window](screenshots/copy-between-windows.png)

1. Open a second window: choose another account in the **Accounts** menu, or press Ctrl+Shift+N.
2. In the first window, select files, folders or a bucket and choose **Copy**.
3. In the second window, open the place to copy to and choose **Paste**.

If you paste a bucket that does not exist there yet, the app creates it after you confirm.

Good to know:

- When you copy to another account, the app downloads each file and uploads it again. The speed depends on
  your connection, and the app must stay open until the copy is finished.
- Tags and metadata are copied too. Permissions, old versions and bucket settings are not.
- If you use **Cut**, the original is deleted only after its copy has been checked.
- On Linux and macOS, connect once to the first account in the second window before you paste, because secret
  keys are not saved there.

## Supported S3 Storages

Choose the type of storage when you add an account. The app then shows only the features that storage has.

You can browse, upload, download, copy and preview files with all of them. The other features depend on the
storage:

| Feature | Amazon S3 | MinIO | Ceph | RustFS | Garage |
| --- | :---: | :---: | :---: | :---: | :---: |
| Lifecycle rules | ✅ | ✅ | ✅ | ✅ | ✅ |
| Bucket policy | ✅ | ✅ | ✅ | ✅ | |
| Versioning | ✅ | ✅ | ✅ | ✅ | |
| Encryption | ✅ | ✅ | ✅ | ✅ | |
| Object Lock | ✅ | ✅ | ✅ | ✅ | |
| Replication | ✅ | ✅ | ✅ | ✅ | |
| Tags | ✅ | ✅ | ✅ | ✅ | |
| CORS | ✅ | | ✅ | ✅ | ✅ |
| Static website | ✅ | | ✅ | ✅ | ✅ |
| Storage classes | ✅ | ✅ | ✅ | | |
| Permissions (ACL) | ✅ | | ✅ | | |
| Users and access keys | | ✅ | | | |

Is your storage not in the list? Choose **Other S3 compatible storage**.

Does your server support more or less than shown here? Change it in **Tools > Options > Providers**.

So far, only MinIO has been tested with a real server. The other columns come from the documentation of each
storage.

## Your accounts and keys

Your accounts are saved only on your computer:

| System | Folder |
| --- | --- |
| Windows | `%APPDATA%\S3Explorer` |
| Linux | `~/.config/S3Explorer` |
| macOS | `~/Library/Application Support/S3Explorer` |

On Windows, secret keys are saved encrypted. On Linux and macOS they are not saved, so you enter them again
each time you start the app.

## Not available yet

Some menu items are always grey because they are planned for later. The main ones are mounting a bucket as a
drive, the bucket sharing wizard, CloudFront, and Amazon users (IAM).

## Build it yourself

You need the .NET 11 SDK.

    dotnet run --project src/S3Explorer.App

## License

[MIT](LICENSE)
