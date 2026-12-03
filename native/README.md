# Native engine

NexPdf.Maui links the NexPDF engine from this folder (or from `-p:NexPdfNativeDir=<folder>`).
Download the assets of the matching release from this repository's Releases page and unpack them:

```bash
v=1.1.1
gh release download "v$v" --repo nexdevit/nexpdf-maui --dir /tmp/nexpdf-$v
unzip -q /tmp/nexpdf-$v/NexPdfCore.xcframework.zip -d native/               # iOS, Mac Catalyst
unzip -q /tmp/nexpdf-$v/nexpdf-android-$v.aar 'jni/*' -d native/android/    # Android
unzip -q -j /tmp/nexpdf-$v/nexpdf-ffi-$v-windows-x64.zip '*/lib/nexpdf_ffi.dll' -d native/windows/  # Windows
```

Resulting layout:

```
native/NexPdfCore.xcframework/
native/android/jni/<abi>/libnexpdf_ffi.so
native/windows/nexpdf_ffi.dll
```

The engine is proprietary software under the NexPDF license terms; see NOTICE.
