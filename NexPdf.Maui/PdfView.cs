using System.Collections.Concurrent;

namespace Nexdevit.NexPdf.Maui;

/// <summary>
/// A scrolling PDF view: pages stacked vertically, rendered in the background,
/// with pinch-to-zoom and double-tap zoom.
/// </summary>
/// <example>
/// <code>
/// var view = new PdfView();
/// await view.LoadAsync(File.ReadAllBytes(path));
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
    private readonly List<(double W, double H)> _sizes = new();
    private readonly List<Image> _images = new();
    private readonly ConcurrentDictionary<(int Page, int Dpi), byte[]> _cache = new();
    private NexPdfDocument? _doc;
    private readonly SemaphoreSlim _engine = new(1, 1);
    private CancellationTokenSource _renderCts = new();
    private double _zoom = 1, _pinchStart = 1;
    private int _currentPage = -1;

    public static readonly BindableProperty DocumentBytesProperty = BindableProperty.Create(
        nameof(DocumentBytes), typeof(byte[]), typeof(PdfView), null,
        propertyChanged: async (b, _, n) => { if (n is byte[] bytes) await ((PdfView)b).LoadAsync(bytes); });

    /// <summary>PDF bytes to show; setting it opens the document.</summary>
    public byte[]? DocumentBytes { get => (byte[]?)GetValue(DocumentBytesProperty); set => SetValue(DocumentBytesProperty, value); }

    /// <summary>Raised with the 0-based page index when the page at the top of the view changes.</summary>
    public event EventHandler<int>? PageChanged;

    /// <summary>Raised when a document fails to open.</summary>
    public event EventHandler<Exception>? LoadFailed;

    public int PageCount => _sizes.Count;
    public int CurrentPage => Math.Max(_currentPage, 0);
    public double Zoom => _zoom;

    /// <summary>The open document, for edits; call <see cref="ReloadAsync"/> after changing it.</summary>
    public NexPdfDocument? Document => _doc;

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

    /// <summary>Opens a document from bytes (PDF, or images and Office files the engine converts).</summary>
    public async Task LoadAsync(byte[] bytes)
    {
        await _engine.WaitAsync();
        try
        {
            _doc?.Dispose();
            _doc = null;
            _doc = await Task.Run(() => NexPdfDocument.OpenBytes(bytes));
        }
        catch (Exception e)
        {
            LoadFailed?.Invoke(this, e);
            return;
        }
        finally { _engine.Release(); }
        await ReloadAsync();
    }

    /// <summary>Re-reads page sizes and re-renders, after the document was edited.</summary>
    public async Task ReloadAsync()
    {
        if (_doc is null) return;
        _cache.Clear();
        _sizes.Clear();
        await _engine.WaitAsync();
        try
        {
            var doc = _doc;
            var sizes = await Task.Run(() => Enumerable.Range(0, doc.PageCount).Select(i => (doc.PageWidth(i), doc.PageHeight(i))).ToList());
            _sizes.AddRange(sizes);
        }
        finally { _engine.Release(); }

        _pages.Children.Clear();
        _images.Clear();
        foreach (var _ in _sizes)
        {
            var img = new Image { Aspect = Aspect.AspectFit, BackgroundColor = Colors.White };
            _images.Add(img);
            _pages.Children.Add(new Border { StrokeThickness = 0, Content = img, Shadow = new Shadow { Opacity = 0.18f, Radius = 6, Offset = new Point(0, 2) } });
        }
        _currentPage = -1;
        Relayout();
        UpdateCurrentPage();
        QueueRender();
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

    /// <summary>Renders the visible pages (and one either side) at the current zoom.</summary>
    private void QueueRender()
    {
        if (_doc is null || _images.Count == 0 || Width <= 0) return;
        _renderCts.Cancel();
        _renderCts = new CancellationTokenSource();
        var token = _renderCts.Token;
        var density = DeviceDisplay.Current.MainDisplayInfo.Density;
        var first = Math.Max(0, CurrentPage - 1);
        var last = Math.Min(_images.Count - 1, CurrentPage + 2);
        var jobs = Enumerable.Range(first, last - first + 1)
            .Select(i => (Page: i, Dpi: (int)Math.Clamp(Math.Round(72 * FitScale(i) * _zoom * density / 12) * 12, 36, 600)))
            .ToList();
        _ = Task.Run(async () =>
        {
            await Task.Delay(60, token); // let scrolling and pinching settle
            foreach (var (page, dpi) in jobs)
            {
                if (token.IsCancellationRequested) return;
                if (!_cache.TryGetValue((page, dpi), out var png))
                {
                    await _engine.WaitAsync(token);
                    try { png = _doc?.RenderPagePng(page, dpi) ?? Array.Empty<byte>(); }
                    finally { _engine.Release(); }
                    if (png.Length == 0) continue;
                    _cache[(page, dpi)] = png;
                    TrimCache(page);
                }
                var bytes = png;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!token.IsCancellationRequested && page < _images.Count)
                        _images[page].Source = ImageSource.FromStream(() => new MemoryStream(bytes));
                });
            }
        }, token);
    }

    private void TrimCache(int around)
    {
        foreach (var key in _cache.Keys.Where(k => Math.Abs(k.Page - around) > 4).ToList())
            _cache.TryRemove(key, out _);
    }

    public void Dispose()
    {
        _renderCts.Cancel();
        _doc?.Dispose();
        _doc = null;
        GC.SuppressFinalize(this);
    }
}
