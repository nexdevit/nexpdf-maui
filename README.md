# NexPDF for .NET MAUI (`NexPdf.Maui`)

> This repository holds the open-source (MIT) bindings and viewer components of **NexPDF**, a commercial PDF SDK.
> The NexPDF engine it calls is proprietary and distributed separately as binaries; viewing works
> without a key, and every other feature needs a NexPDF license key. The engine for each release is
> attached to this repository's [Releases](../../releases). Synced from the NexPDF source tree at
> commit `1fafee2`.


`PdfView` is a native PDF view for Android, iOS, Mac Catalyst and Windows. It stacks the pages vertically and renders them in the background with the NexPDF engine. It supports pinch-to-zoom and double-tap zoom, keeping the point under your finger in place.

```csharp
using Nexdevit.NexPdf.Maui;

NexPdfEngine.Activate(await LoadLicenseAsync(), AppInfo.PackageName);

var view = new PdfView();
view.PageChanged += (_, page) => Title = $"Page {page + 1} of {view.PageCount}";
Content = view;
await view.LoadAsync(await File.ReadAllBytesAsync(path));
```

In XAML: `<nex:PdfView DocumentBytes="{Binding Pdf}" />` with `xmlns:nex="clr-namespace:NexPdf.Maui;assembly=NexPdf.Maui"`.

- **Document:** `view.Document` is the full `NexPdfDocument`. Use it to render, save, export Markdown or DOCX, or for `AskDocumentJson()`, the offline retrieval behind the document assistant. Call `ReloadAsync()` after editing it.
- **Navigation:** `GoToPageAsync(page)`, `SetZoom(z)` (1 = fit width), `CurrentPage`, `PageCount`.
- **License:** the platform comes from the device (`ios`, `android`, `windows`, `macos`), and the app id is your bundle id or package name.

## Native engine

| Platform | What to build | Picked up from |
| --- | --- | --- |
| iOS, Mac Catalyst | `scripts/build-ios-xcframework.sh` | `sdks/swift/NexPdfCore.xcframework`, linked statically |
| Android | the Android SDK build | `sdks/android/src/main/jniLibs/<abi>/libnexpdf_ffi.so` |
| Windows | `cargo build --release -p nexpdf-ffi` | `target/release/nexpdf_ffi.dll` |

Build with the MAUI workload installed (`dotnet workload install maui`):

```bash
dotnet build sdks/maui/NexPdf.Maui -f net10.0-android
```

## Status

This is the first version: a viewer with zoom and the engine API. The editing UI (annotation tools, forms, signing) is still in the iOS, Android and web SDKs. Until that UI comes to MAUI, embed the web viewer in a `WebView` if you need it.
