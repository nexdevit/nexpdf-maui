# NexPDF for .NET MAUI (`NexPdf.Maui`)

> This repository holds the open-source (MIT) bindings and viewer components of **NexPDF**, a commercial PDF SDK.
> The NexPDF engine it calls is proprietary and distributed separately as binaries; viewing works
> without a key, and every other feature needs a NexPDF license key. The engine for each release is
> attached to this repository's [Releases](../../releases). Synced from the NexPDF source tree at
> commit `b61e37f`.


`PdfView` is a native PDF view for Android, iOS, Mac Catalyst and Windows. It stacks the pages vertically and renders them in the background with the NexPDF engine. It supports pinch-to-zoom and double-tap zoom, keeping the point under your finger in place.

```csharp
using Nexdevit.NexPdf.Maui;

NexPdfEngine.Activate(await LoadLicenseAsync(), AppInfo.PackageName);

var view = new PdfView();
view.PageChanged += (_, page) => Title = $"Page {page + 1} of {view.PageCount}";
Content = view;
await view.LoadAsync(await File.ReadAllBytesAsync(path));
```

In XAML: `<nex:PdfView DocumentBytes="{Binding Pdf}" />` with `xmlns:nex="clr-namespace:Nexdevit.NexPdf.Maui;assembly=NexPdf.Maui"`.

- **Document:** `view.Document` is the full `NexPdfDocument`. Use it to render, save, export Markdown or DOCX, or for `AskDocumentJson()`, the offline retrieval behind the document assistant. Call `ReloadAsync()` after editing it.
- **Encrypted PDFs:** set `view.Password` (bindable) or call `LoadAsync(bytes, password)`. A missing or wrong password raises `PasswordRequired` (with `WrongPassword`) as well as `LoadFailed`; setting `Password` afterwards retries the open.
- **Navigation:** `GoToPageAsync(page)`, `SetZoom(z)` (1 = fit width), `CurrentPage`, `PageCount`.
- **Collaboration:** `view.CreateSync(new NexPdfSyncOptions(url) { Name = "Ana" })` returns a `NexPdfSync` (see the .NET SDK README) for the view's document. It shares the view's engine lock, raises events on the calling thread's `SynchronizationContext`, re-renders the view after remote changes and reopens the server's document on `Reload`.
- **License:** the platform comes from the device (`ios`, `android`, `windows`, `macos`), and the app id is your bundle id or package name.

## Native engine

The project links the NexPDF engine from `native/` next to it (or from `-p:NexPdfNativeDir=<folder>`). Download the assets of the matching release from the [Releases](https://github.com/nexdevit/nexpdf-maui/releases) of `nexdevit/nexpdf-maui` and unpack them:

| Platform | Release asset | Unpack to |
| --- | --- | --- |
| iOS, Mac Catalyst | `NexPdfCore.xcframework.zip` | `native/NexPdfCore.xcframework` (linked statically) |
| Android | `nexpdf-android-<version>.aar` (its `jni/` folder) | `native/android/jni/<abi>/libnexpdf_ffi.so` |
| Windows | `nexpdf-ffi-<version>-windows-x64.zip` (`lib/nexpdf_ffi.dll`) | `native/windows/nexpdf_ffi.dll` |

`native/README.md` has the commands. The build stops with a message naming the missing folder when the engine for the target platform is not there. In the NexPDF source tree, the engine builds are used instead (`scripts/build-ios-xcframework.sh`, the Android SDK build, `cargo build --release -p nexpdf-ffi`).

Build with the MAUI workload installed (`dotnet workload install maui`):

```bash
dotnet build NexPdf.Maui -f net10.0-android
```

## Status

This is the first version: a viewer with zoom and the engine API. The editing UI (annotation tools, forms, signing) is still in the iOS, Android and web SDKs. Until that UI comes to MAUI, embed the web viewer in a `WebView` if you need it.
