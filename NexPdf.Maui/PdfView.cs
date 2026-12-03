using System.Collections.Concurrent;

namespace Nexdevit.NexPdf.Maui;

/// <summary>
/// A scrolling PDF view: pages stacked vertically, rendered in the background,
/// with pinch-to-zoom and double-tap zoom.
/// </summary>
/// <example>
/// <code>
/// var view = new PdfView();
/// await view.LoadAsync(File.ReadAllBytes(path));            // or LoadAsync(bytes, password)
/// view.PasswordRequired += (_, e) => AskForPassword(e.WrongPassword); // then set view.Password
/// view.PageChanged += (_, page) => Title = $"Page {page + 1}";
/// </code>
/// </example>
public class PdfView : ContentView, IDisposable
{
    public const double MinZoom = 0.5;
    public const double MaxZoom = 5.0;
    private const double PageGap = 12;

    private readonly ScrollView _scroll;
    private readonly VerticalStackLayout _pages;
    private List<(double W, double H)> _sizes = new();
    private readonly List<Image> _images = new();
    // Dpi each page's Image currently shows (UI thread only); pages outside the render window are released.
    private readonly Dictionary<int, int> _shown = new();
    private readonly ConcurrentDictionary<(int Page, int Dpi), byte[]> _cache = new();
    private NexPdfDocument? _doc;
    // Bumped by every (re)load and by Dispose: a render or reload that started under an older value is discarded.
    private int _generation;
    private int _disposed;
    // Largest bitmap a page is rendered to (pixels), so a long zoomed document cannot exhaust memory.
    private const double MaxPagePixels = 12_000_000;
    // Pages kept on screen beyond the render window; anything further has its image source released.
    private const int KeepBeyondWindow = 1;
    private readonly SemaphoreSlim _engine = new(1, 1);
    private CancellationTokenSource _renderCts = new();
    private double _zoom = 1, _pinchStart = 1;
    private int _currentPage = -1;

    public static readonly BindableProperty DocumentBytesProperty = BindableProperty.Create(
        nameof(DocumentBytes), typeof(byte[]), typeof(PdfView), null,
        propertyChanged: async (b, _, n) => { if (n is byte[] bytes) await ((PdfView)b).LoadAsync(bytes); });

    /// <summary>PDF bytes to show; setting it opens the document (with <see cref="Password"/>).</summary>
    public byte[]? DocumentBytes { get => (byte[]?)GetValue(DocumentBytesProperty); set => SetValue(DocumentBytesProperty, value); }

    public static readonly BindableProperty PasswordProperty = BindableProperty.Create(
        nameof(Password), typeof(string), typeof(PdfView), null,
        propertyChanged: async (b, _, n) =>
        {
            // A password given after an encrypted DocumentBytes failed to open retries it.
            var view = (PdfView)b;
            if (view._doc is null && view.DocumentBytes is byte[] bytes) await view.LoadAsync(bytes, (string?)n);
        });

    /// <summary>User or owner password for encrypted PDFs (RC4, AES-128, AES-256); null for none.
    /// Set it before <see cref="DocumentBytes"/>, or after a <see cref="PasswordRequired"/> to retry.</summary>
    public string? Password { get => (string?)GetValue(PasswordProperty); set => SetValue(PasswordProperty, value); }

    /// <summary>Raised when the document is encrypted and the password is missing
    /// (<see cref="PasswordRequiredEventArgs.WrongPassword"/> false) or wrong (true). <see cref="LoadFailed"/> is raised too.</summary>
    public event EventHandler<PasswordRequiredEventArgs>? PasswordRequired;

    /// <summary>Raised with the 0-based page index when the page at the top of the view changes.</summary>
    public event EventHandler<int>? PageChanged;

    /// <summary>Raised when a document fails to open.</summary>
    public event EventHandler<Exception>? LoadFailed;

    public int PageCount => _sizes.Count;
    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public int CurrentPage => Math.Max(_currentPage, 0);
    public double Zoom => _zoom;

    /// <summary>The open document, for edits; call <see cref="ReloadAsync"/> after changing it.</summary>
    public NexPdfDocument? Document => _disposed != 0 ? null : _doc;

    /// <summary>Held around every engine call of the view (loading, page sizes, rendering); a sync client of
    /// this view (<see cref="PdfViewSync.CreateSync"/>) holds it too.</summary>
    internal SemaphoreSlim EngineLock => _engine;

    public PdfView()
    {
        _pages = new VerticalStackLayout { Spacing = PageGap, Padding = new Thickness(PageGap), HorizontalOptions = LayoutOptions.Center };
        _scroll = new ScrollView { Orientation = ScrollOrientation.Both, Content = _pages, BackgroundColor = Color.FromArgb("#E7E5E4") };
        _scroll.Scrolled += (_, _) => { UpdateCurrentPage(); QueueRender(); };

        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += OnPinch;
        var doubleTap = new TapGestureRecognizer { NumberOfTapsRequired = 2 };
        doubleTap.Tapped += async (_, e) => await ZoomAtAsync(_zoom < 1.75 ? 2.5 : 1, e.GetPosition(_pages));
        _pages.GestureRecognizers.Add(pinch);
        _pages.GestureRecognizers.Add(doubleTap);

        Content = _scroll;
        SizeChanged += (_, _) => { Relayout(); QueueRender(); };
    }

    /// <summary>Opens a document from bytes (PDF, or pictures, Office files, EPUB / FictionBook / XPS books
    /// and CBZ comics the engine converts), with <see cref="Password"/> when it is encrypted.</summary>
    public Task LoadAsync(byte[] bytes) => LoadAsync(bytes, Password);

    /// <summary>Opens a document from bytes; <paramref name="password"/> opens an encrypted PDF.</summary>
    public async Task LoadAsync(byte[] bytes, string? password)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        // Cancel in-flight renders first: they hold the lock only for one page, so the wait below is short.
        Interlocked.Increment(ref _generation);
        _renderCts.Cancel();
        await _engine.WaitAsync();
        try
        {
            // The old document is freed only here, with no render using it (renders re-check under the lock).
            Interlocked.Exchange(ref _doc, null)?.Dispose();
            if (IsDisposed) return;
            var opened = await Task.Run(() => NexPdfDocument.OpenBytes(bytes, password));
            if (IsDisposed) { opened.Dispose(); return; }
            _doc = opened;
        }
        catch (Exception e)
        {
            if (IsDisposed) return;
            ClearPages();
            if (IsPasswordError(e)) PasswordRequired?.Invoke(this, new PasswordRequiredEventArgs(e.Message == "incorrect password"));
            LoadFailed?.Invoke(this, e);
            return;
        }
        finally { _engine.Release(); }
        await ReloadAsync();
    }

    /// <summary>True when an open failed because the password was missing or wrong.</summary>
    public static bool IsPasswordError(Exception e) => e.Message is "password required" or "incorrect password";

    /// <summary>Re-reads page sizes and re-renders, after the document was edited.</summary>
    public async Task ReloadAsync()
    {
        if (_doc is null || IsDisposed) return;
        var generation = Interlocked.Increment(ref _generation);
        _renderCts.Cancel();
        List<(double W, double H)> sizes;
        await _engine.WaitAsync();
        try
        {
            // A newer reload or load, or Dispose, started while this one waited: it owns the result.
            var doc = _doc;
            if (doc is null || IsDisposed || generation != Volatile.Read(ref _generation)) return;
            // Built locally and swapped in below, so overlapping reloads can never append to each other's list.
            sizes = await Task.Run(() => Enumerable.Range(0, doc.PageCount).Select(i => (doc.PageWidth(i), doc.PageHeight(i))).ToList());
            if (IsDisposed || generation != Volatile.Read(ref _generation)) return;
            _cache.Clear();
        }
        finally { _engine.Release(); }

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (IsDisposed || generation != Volatile.Read(ref _generation)) return;
            ClearPages();
            _sizes = sizes;
            foreach (var _ in _sizes)
            {
                var img = new Image { Aspect = Aspect.AspectFit, BackgroundColor = Colors.White };
                _images.Add(img);
                _pages.Children.Add(new Border { StrokeThickness = 0, Content = img, Shadow = new Shadow { Opacity = 0.18f, Radius = 6, Offset = new Point(0, 2) } });
            }
            Relayout();
            UpdateCurrentPage();
            QueueRender();
        });
    }

    /// <summary>Drops every page image (releasing their bitmaps) and the page list.</summary>
    private void ClearPages()
    {
        foreach (var img in _images) img.Source = null;
        _images.Clear();
        _shown.Clear();
        _pages.Children.Clear();
        _sizes = new();
        _currentPage = -1;
    }

    /// <summary>Scrolls to a 0-based page.</summary>
    public Task GoToPageAsync(int page, bool animated = true)
    {
        if (page < 0 || page >= _images.Count) return Task.CompletedTask;
        return _scroll.ScrollToAsync(_pages.Children[page] as Element, ScrollToPosition.Start, animated);
    }

    /// <summary>Sets the zoom (1 = page fits the view width).</summary>
    public void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Relayout();
        QueueRender();
    }

    private double FitScale(int page)
    {
        var avail = Math.Max(Width - PageGap * 2, 100);
        return avail / Math.Max(_sizes[page].W, 1);
    }

    private void Relayout()
    {
        if (Width <= 0) return;
        for (var i = 0; i < _images.Count; i++)
        {
            var s = FitScale(i) * _zoom;
            _images[i].WidthRequest = _sizes[i].W * s;
            _images[i].HeightRequest = _sizes[i].H * s;
        }
    }

    private void OnPinch(object? sender, PinchGestureUpdatedEventArgs e)
    {
        switch (e.Status)
        {
            case GestureStatus.Started:
                _pinchStart = _zoom;
                break;
            case GestureStatus.Running:
                // Scale the laid-out pages live; the crisp re-render happens when the pinch ends.
                _zoom = Math.Clamp(_zoom * e.Scale, MinZoom, MaxZoom);
                Relayout();
                break;
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                if (Math.Abs(_zoom - _pinchStart) > 0.01) QueueRender();
                break;
        }
    }

    private async Task ZoomAtAsync(double zoom, Point? at)
    {
        var old = _zoom;
        var ox = _scroll.ScrollX; var oy = _scroll.ScrollY;
        SetZoom(zoom);
        if (at is Point p && old > 0)
        {
            // Keep the tapped point under the finger.
            var k = _zoom / old;
            var x = Math.Max(0, p.X * k - (p.X - ox));
            var y = Math.Max(0, p.Y * k - (p.Y - oy));
            await Task.Yield();
            await _scroll.ScrollToAsync(x, y, false);
        }
    }

    private void UpdateCurrentPage()
    {
        if (_images.Count == 0) return;
        var y = _scroll.ScrollY + Height * 0.3;
        var top = PageGap;
        var page = _images.Count - 1;
        for (var i = 0; i < _images.Count; i++)
        {
            top += _images[i].HeightRequest + PageGap;
            if (top > y) { page = i; break; }
        }
        if (page != _currentPage)
        {
            _currentPage = page;
            PageChanged?.Invoke(this, page);
        }
    }

    private int DpiFor(int page, double density)
    {
        var dpi = Math.Clamp(Math.Round(72 * FitScale(page) * _zoom * density / 12) * 12, 36, 600);
        // Cap the bitmap: at 600 dpi a page is ~35 megapixels, which a long document multiplies out of memory.
        var (w, h) = _sizes[page];
        var area = Math.Max(w * h, 1);
        var cap = Math.Floor(72 * Math.Sqrt(MaxPagePixels / area) / 12) * 12;
        return (int)Math.Max(36, Math.Min(dpi, cap));
    }

    /// <summary>Renders the visible pages (and one either side) at the current zoom, and releases the
    /// images of pages far from the viewport (they are rendered again, from the byte cache, on return).</summary>
    private void QueueRender()
    {
        if (_doc is null || IsDisposed || _images.Count == 0 || Width <= 0) return;
        _renderCts.Cancel();
        _renderCts = new CancellationTokenSource();
        var token = _renderCts.Token;
        var generation = Volatile.Read(ref _generation);
        var density = DeviceDisplay.Current.MainDisplayInfo.Density;
        var first = Math.Max(0, CurrentPage - 1);
        var last = Math.Min(_images.Count - 1, CurrentPage + 2);

        for (var i = 0; i < _images.Count; i++)
        {
            if (i >= first - KeepBeyondWindow && i <= last + KeepBeyondWindow) continue;
            if (_shown.Remove(i)) _images[i].Source = null;
        }

        var jobs = Enumerable.Range(first, last - first + 1).Select(i => (Page: i, Dpi: DpiFor(i, density))).ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(60, token); // let scrolling and pinching settle
                foreach (var (page, dpi) in jobs)
                {
                    if (token.IsCancellationRequested) return;
                    if (!_cache.TryGetValue((page, dpi), out var png))
                    {
                        await _engine.WaitAsync(token);
                        try
                        {
                            // Dispose or a reload may have run while this waited: never touch a freed document.
                            var doc = _doc;
                            if (doc is null || IsDisposed || token.IsCancellationRequested || generation != Volatile.Read(ref _generation)) return;
                            png = doc.RenderPagePng(page, dpi);
                        }
                        finally { _engine.Release(); }
                        if (png.Length == 0) continue;
                        if (generation != Volatile.Read(ref _generation)) return;
                        _cache[(page, dpi)] = png;
                        TrimCache(page);
                    }
                    var bytes = png;
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (token.IsCancellationRequested || IsDisposed || generation != Volatile.Read(ref _generation) || page >= _images.Count) return;
                        if (_shown.TryGetValue(page, out var shownDpi) && shownDpi == dpi) return;
                        _shown[page] = dpi;
                        _images[page].Source = ImageSource.FromStream(() => new MemoryStream(bytes));
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }, token);
    }

    private void TrimCache(int around)
    {
        foreach (var key in _cache.Keys.Where(k => Math.Abs(k.Page - around) > 4).ToList())
            _cache.TryRemove(key, out _);
    }

    /// <summary>Frees the document once no render or reload is using it. Safe to call from the UI thread:
    /// when the engine is busy the free is queued behind it instead of blocking.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Increment(ref _generation);
        _renderCts.Cancel();
        if (_engine.Wait(0)) FreeDocumentAndRelease();
        else _ = Task.Run(async () => { await _engine.WaitAsync(); FreeDocumentAndRelease(); });
        _cache.Clear();
        foreach (var img in _images) img.Source = null;
        _shown.Clear();
        GC.SuppressFinalize(this);
    }

    // Called holding the engine lock: renders that queued behind it see IsDisposed and leave.
    private void FreeDocumentAndRelease()
    {
        try { Interlocked.Exchange(ref _doc, null)?.Dispose(); }
        finally { _engine.Release(); }
    }
}

/// <summary>Arguments of <see cref="PdfView.PasswordRequired"/>.</summary>
public sealed class PasswordRequiredEventArgs(bool wrongPassword) : EventArgs
{
    /// <summary>True when a password was given and it is wrong; false when none was given.</summary>
    public bool WrongPassword { get; } = wrongPassword;
}
