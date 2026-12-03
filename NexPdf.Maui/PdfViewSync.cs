namespace Nexdevit.NexPdf.Maui;

/// <summary>
/// Real-time collaboration for a <see cref="PdfView"/>: a <see cref="NexPdfSync"/> client for the document the
/// view shows. It shares the view's engine lock (rendering and sync never touch the document at the same
/// time), raises its events through the caller's <see cref="SynchronizationContext"/> (the UI thread when
/// created there), re-renders the view after remote changes, and reopens the server's document on
/// <see cref="NexPdfSync.Reload"/>.
/// </summary>
/// <example>
/// <code>
/// var options = new NexPdfSyncOptions(serverUrl) { Name = "Ana", Token = token };
/// using (var first = new NexPdfSync(options))                  // start from the server's copy
/// {
///     await view.LoadAsync(await first.DownloadDocumentAsync());
///     options.Since = first.Seq;
/// }
/// var live = view.CreateSync(options);
/// live.Presence += (_, peers) => ShowCursors(peers);
/// await live.ConnectAsync();
/// // after an edit of view.Document (hold live.EngineLock while editing): await view.ReloadAsync(); await live.FlushAsync();
/// </code>
/// </example>
public static class PdfViewSync
{
    /// <summary>Creates a sync client for <paramref name="view"/>'s document (load one first). The options'
    /// <see cref="NexPdfSyncOptions.EngineLock"/> is set to the view's; <see cref="NexPdfSyncOptions.EventContext"/>
    /// defaults to the current one. Call <see cref="NexPdfSync.ConnectAsync"/> to start.</summary>
    public static NexPdfSync CreateSync(this PdfView view, NexPdfSyncOptions options)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(options);
        if (view.Document is null) throw new InvalidOperationException("PdfView: load a document before CreateSync");
        options.EngineLock = view.EngineLock;
        options.EventContext ??= SynchronizationContext.Current;
        var sync = new NexPdfSync(new ViewEngine(view), options);
        sync.Remote += (_, _) => OnUi(view, () => view.ReloadAsync());
        sync.Reload += (_, _) => OnUi(view, async () =>
        {
            var bytes = await sync.DownloadDocumentAsync();
            await view.LoadAsync(bytes);
            if (view.Document is not null) sync.Attach(new ViewEngine(view));
        });
        return sync;
    }

    private static void OnUi(PdfView view, Func<Task> work)
    {
        var d = view.Dispatcher;
        if (d is null || !d.IsDispatchRequired) _ = work();
        else d.Dispatch(() => _ = work());
    }

    /// <summary>The view's current document (it changes on <see cref="PdfView.LoadAsync(byte[])"/>).</summary>
    private sealed class ViewEngine(PdfView view) : INexPdfSyncEngine
    {
        private INexPdfSyncEngine Doc => view.Document ?? throw new InvalidOperationException("PdfView has no document");

        public void SetClientId(string clientId) => Doc.SetClientId(clientId);
        public string ExportLocalJson(ulong sinceVersion) => Doc.ExportLocalJson(sinceVersion);
        public string ApplyJson(string changesJson) => Doc.ApplyJson(changesJson);
    }
}
