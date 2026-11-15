using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Input;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Resources;

namespace MewUI.Extended;

/// <summary>
/// 标注点。
/// 坐标始终使用原始图片像素坐标。
/// </summary>
public sealed class TaggingPoint
{
    public double X { get; set; }

    public double Y { get; set; }

    public TaggingPoint()
    {
    }

    public TaggingPoint(double x, double y)
    {
        X = x;
        Y = y;
    }

    public TaggingPoint Clone()
    {
        return new TaggingPoint(X, Y);
    }
}

/// <summary>
/// 一个闭合的标注多边形。
/// </summary>
public sealed class TaggingPolygon
{
    public List<TaggingPoint> Points { get; set; } = new();

    public TaggingPolygon()
    {
    }

    public TaggingPolygon(IEnumerable<TaggingPoint> points)
    {
        Points = points.Select(p => p.Clone()).ToList();
    }

    public TaggingPolygon Clone()
    {
        return new TaggingPolygon(Points);
    }
}

/// <summary>
/// 标注画板。
///
/// 功能：
/// 1. 显示背景图片。
/// 2. 左键逐点绘制多边形。
/// 3. 右键撤销最后一个临时点。
/// 4. 鼠标靠近第一个点时闭合多边形。
/// 5. 绘制完成后自动进入选择模式。
/// 6. 点击闭合多边形可以选中它。
/// 7. 删除选中的多边形。
/// 8. 清空所有标注。
/// 9. 导出和导入 JSON 标注数据。
/// 10. 支持缩放和拖动画布。
/// 11. 放大后自动显示横向和纵向滚动条。
///
/// 标注数据使用原图像素坐标，不受显示缩放影响。
/// </summary>
public sealed class ExTaggingBoard : Control
{
    // ============================================================
    // Properties
    // ============================================================

    public static readonly MewProperty<Color> PenColorProperty =
        MewProperty<Color>.Register<ExTaggingBoard>(
            nameof(PenColor),
            Color.FromRgb(0, 255, 0),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<Color> SelectedColorProperty =
        MewProperty<Color>.Register<ExTaggingBoard>(
            nameof(SelectedColor),
            Color.FromRgb(255, 80, 40),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<Color> CanvasBackgroundProperty =
        MewProperty<Color>.Register<ExTaggingBoard>(
            nameof(CanvasBackground),
            Color.FromRgb(35, 35, 35),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<double> LineWidthProperty =
        MewProperty<double>.Register<ExTaggingBoard>(
            nameof(LineWidth),
            2.0,
            MewPropertyOptions.AffectsRender);

    public Color PenColor
    {
        get => GetValue(PenColorProperty);
        set => SetValue(PenColorProperty, value);
    }

    public Color SelectedColor
    {
        get => GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    public Color CanvasBackground
    {
        get => GetValue(CanvasBackgroundProperty);
        set => SetValue(CanvasBackgroundProperty, value);
    }

    public double LineWidth
    {
        get => GetValue(LineWidthProperty);
        set
        {
            if (!double.IsFinite(value) || value <= 0 || value > 32)
                throw new ArgumentOutOfRangeException(nameof(value));

            SetValue(LineWidthProperty, value);
        }
    }

    /// <summary>
    /// 是否正在绘制多边形。
    /// </summary>
    public bool IsTagging => _isTagging;

    /// <summary>
    /// 当前闭合多边形数量。
    /// </summary>
    public int PolygonCount => _polygons.Count;

    /// <summary>
    /// 当前临时点数量。
    /// </summary>
    public int DraftPointCount => _draftPoints.Count;

    /// <summary>
    /// 当前选中的多边形索引。
    /// 未选中时为 -1。
    /// </summary>
    public int SelectedIndex => _selectedIndex;

    /// <summary>
    /// 当前缩放倍率。
    /// 1.0 表示适应控件大小后的初始比例。
    /// </summary>
    public double Zoom => _zoom;

    /// <summary>
    /// 原始图片宽度。
    /// </summary>
    public double ImageWidth => _imageWidth;

    /// <summary>
    /// 原始图片高度。
    /// </summary>
    public double ImageHeight => _imageHeight;

    /// <summary>
    /// 横向滚动条是否可见。
    /// </summary>
    public bool IsHorizontalScrollBarVisible =>
        HasImage && _imageWidth * GetActualScale() > GetViewportWidth() + 0.5;

    /// <summary>
    /// 纵向滚动条是否可见。
    /// </summary>
    public bool IsVerticalScrollBarVisible =>
        HasImage && _imageHeight * GetActualScale() > GetViewportHeight() + 0.5;

    // ============================================================
    // Events
    // ============================================================

    /// <summary>
    /// 鼠标在图片区域内移动时触发。
    /// 参数为原图像素坐标。
    /// </summary>
    public event Action<double, double>? ImageMouseMoved;

    /// <summary>
    /// 选中多边形时触发。
    /// 参数为多边形索引。
    /// 未选中任何多边形时传入 -1。
    /// </summary>
    public event Action<int>? PathSelected;

    /// <summary>
    /// 标注数据发生变化时触发。
    /// </summary>
    public event Action? DataChanged;

    // ============================================================
    // Internal State
    // ============================================================

    private IImageSource? _imageSource;
    private IImage? _renderImage;

    private double _imageWidth;
    private double _imageHeight;

    private readonly List<TaggingPolygon> _polygons = new();

    private readonly List<TaggingPoint> _draftPoints = new();

    private bool _isTagging;

    private int _selectedIndex = -1;

    private TaggingPoint? _mouseImagePoint;

    // 鼠标是否悬停在多边形起始点的闭合范围内。
    private bool _isHoveringClosePoint;

    // 显示缩放倍率。
    private double _zoom = 1.0;

    // 平移偏移，单位 DIP。
    private double _panX;
    private double _panY;

    // 拖动平移状态。
    private bool _isPanning;
    private Point _lastPanPoint;

    // 滚动条拖动状态。
    private bool _isDraggingHorizontalScrollBar;
    private bool _isDraggingVerticalScrollBar;

    // 鼠标按下位置相对于滑块起点的偏移。
    private double _scrollBarDragOffset;

    private const double BorderWidth = 1.0;

    private const double ImagePadding = 8.0;

    // 闭合起点的屏幕距离阈值。
    private const double CloseTolerance = 10.0;

    // 顶点绘制尺寸。
    private const double VertexSize = 4.0;

    // 滚动条样式。
    private const double ScrollBarThickness = 6.0;
    private const double ScrollBarInset = 8.0;
    private const double ScrollBarMinThumbLength = 24.0;
    private const double ScrollBarHitTolerance = 10.0;

    // 滚动条与画板边缘的间距。
    private const double ScrollBarCornerSpace = 14.0;

    // ============================================================
    // Constructor
    // ============================================================

    static ExTaggingBoard()
    {
        FocusableProperty.OverrideDefaultValue<ExTaggingBoard>(true);
    }

    public ExTaggingBoard()
    {
        PenColor = Color.FromRgb(0, 255, 0);
        SelectedColor = Color.FromRgb(255, 80, 40);
        CanvasBackground = Color.FromRgb(35, 35, 35);
        LineWidth = 2.0;
    }

    // ============================================================
    // Layout
    // ============================================================

    protected override Size MeasureContent(Size availableSize)
    {
        return new Size(640, 480);
    }

    /// <summary>
    /// 获取内部可视区域宽度。
    /// </summary>
    private double GetViewportWidth()
    {
        return Math.Max(1, Bounds.Width - BorderWidth * 2);
    }

    /// <summary>
    /// 获取内部可视区域高度。
    /// </summary>
    private double GetViewportHeight()
    {
        return Math.Max(1, Bounds.Height - BorderWidth * 2);
    }

    // ============================================================
    // Image
    // ============================================================

    /// <summary>
    /// 设置背景图片。
    ///
    /// imageSource 由调用方创建。
    /// imagePixelWidth/imagePixelHeight 必须是图片原始像素尺寸。
    /// </summary>
    public ExTaggingBoard SetBackground(
        IImageSource imageSource,
        double imagePixelWidth,
        double imagePixelHeight)
    {
        ArgumentNullException.ThrowIfNull(imageSource);

        if (!double.IsFinite(imagePixelWidth) ||
            !double.IsFinite(imagePixelHeight) ||
            imagePixelWidth <= 0 ||
            imagePixelHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(imagePixelWidth),
                "图片宽高必须大于 0。");
        }

        _imageSource = imageSource;
        _renderImage = null;

        _imageWidth = imagePixelWidth;
        _imageHeight = imagePixelHeight;

        _zoom = 1.0;
        _panX = 0;
        _panY = 0;

        _isDraggingHorizontalScrollBar = false;
        _isDraggingVerticalScrollBar = false;

        _draftPoints.Clear();
        _isTagging = false;
        _selectedIndex = -1;
        _mouseImagePoint = null;
        _isHoveringClosePoint = false;
        InvalidateVisual();

        return this;
    }

    /// <summary>
    /// 清除背景图片。
    /// 同时清除当前标注。
    /// </summary>
    public void ClearBackground()
    {
        _imageSource = null;
        _renderImage = null;

        _imageWidth = 0;
        _imageHeight = 0;

        _zoom = 1.0;
        _panX = 0;
        _panY = 0;

        _isDraggingHorizontalScrollBar = false;
        _isDraggingVerticalScrollBar = false;

        _polygons.Clear();
        _draftPoints.Clear();

        _isTagging = false;
        _selectedIndex = -1;
        _mouseImagePoint = null;

        InvalidateVisual();

        DataChanged?.Invoke();
    }

    private bool HasImage =>
        _imageSource != null &&
        _imageWidth > 0 &&
        _imageHeight > 0;

    private IImage? GetRenderImage()
    {
        if (_imageSource == null)
            return null;

        _renderImage ??= _imageSource.CreateImage(GetGraphicsFactory());

        return _renderImage;
    }

    // ============================================================
    // Coordinate Transform
    // ============================================================

    /// <summary>
    /// 获取图片适应控件尺寸时的基础缩放比例。
    /// </summary>
    private double GetFitScale()
    {
        if (!HasImage)
            return 1.0;

        double availableWidth = Math.Max(
            1,
            GetViewportWidth() - ImagePadding * 2);

        double availableHeight = Math.Max(
            1,
            GetViewportHeight() - ImagePadding * 2);

        return Math.Min(
            availableWidth / _imageWidth,
            availableHeight / _imageHeight);
    }

    /// <summary>
    /// 当前实际缩放比例。
    /// </summary>
    private double GetActualScale()
    {
        return GetFitScale() * _zoom;
    }

    /// <summary>
    /// 原图坐标转换为控件局部显示坐标。
    /// </summary>
    public Point ImageToView(double imageX, double imageY)
    {
        double scale = GetActualScale();

        double centerX = Bounds.Width / 2.0 + _panX;
        double centerY = Bounds.Height / 2.0 + _panY;

        return new Point(
            centerX + (imageX - _imageWidth / 2.0) * scale,
            centerY + (imageY - _imageHeight / 2.0) * scale);
    }

    /// <summary>
    /// 控件局部显示坐标转换为原图坐标。
    /// </summary>
    public TaggingPoint ViewToImage(double viewX, double viewY)
    {
        double scale = GetActualScale();

        if (scale <= 0)
            return new TaggingPoint();

        double centerX = Bounds.Width / 2.0 + _panX;
        double centerY = Bounds.Height / 2.0 + _panY;

        return new TaggingPoint(
            (viewX - centerX) / scale + _imageWidth / 2.0,
            (viewY - centerY) / scale + _imageHeight / 2.0);
    }

    /// <summary>
    /// 判断显示坐标是否处于图片范围内。
    /// </summary>
    private bool IsInsideImage(double viewX, double viewY)
    {
        if (!HasImage)
            return false;

        var p = ViewToImage(viewX, viewY);

        return p.X >= 0 &&
               p.Y >= 0 &&
               p.X < _imageWidth &&
               p.Y < _imageHeight;
    }

    // ============================================================
    // Zoom / Pan
    // ============================================================

    /// <summary>
    /// 恢复图片适应控件的显示比例。
    /// </summary>
    public void FitImage()
    {
        _zoom = 1.0;
        _panX = 0;
        _panY = 0;

        _isDraggingHorizontalScrollBar = false;
        _isDraggingVerticalScrollBar = false;

        InvalidateVisual();
    }

    /// <summary>
    /// 在指定控件局部坐标处缩放。
    ///
    /// factor 大于 1：放大。
    /// factor 小于 1：缩小。
    ///
    /// anchorX/anchorY 是控件局部坐标。
    /// </summary>
    public void ZoomAt(
        double factor,
        double anchorX,
        double anchorY)
    {
        if (!HasImage ||
            !double.IsFinite(factor) ||
            factor <= 0)
        {
            return;
        }

        var imagePoint = ViewToImage(anchorX, anchorY);

        double oldZoom = _zoom;

        _zoom = Math.Clamp(
            _zoom * factor,
            0.05,
            30.0);

        if (Math.Abs(_zoom - oldZoom) < 0.000001)
            return;

        double scale = GetActualScale();

        double newCenterX =
            anchorX - (imagePoint.X - _imageWidth / 2.0) * scale;

        double newCenterY =
            anchorY - (imagePoint.Y - _imageHeight / 2.0) * scale;

        _panX = newCenterX - Bounds.Width / 2.0;
        _panY = newCenterY - Bounds.Height / 2.0;

        ClampPanToImage();

        InvalidateVisual();
    }

    /// <summary>
    /// 按给定比例缩放。
    /// 以控件中心作为缩放中心。
    /// </summary>
    public void ZoomBy(double factor)
    {
        ZoomAt(
            factor,
            Bounds.Width / 2.0,
            Bounds.Height / 2.0);
    }

    /// <summary>
    /// 平移画布。
    /// dx/dy 单位为 DIP。
    /// </summary>
    public void PanBy(double dx, double dy)
    {
        _panX += dx;
        _panY += dy;

        ClampPanToImage();

        InvalidateVisual();
    }

    /// <summary>
    /// 限制平移范围。
    ///
    /// 图片大于视口时，保证图片至少覆盖视口。
    /// 图片小于视口时，保持图片居中。
    /// </summary>
    private void ClampPanToImage()
    {
        if (!HasImage)
        {
            _panX = 0;
            _panY = 0;
            return;
        }

        double displayWidth = _imageWidth * GetActualScale();
        double displayHeight = _imageHeight * GetActualScale();

        double maxPanX = Math.Max(
            0,
            (displayWidth - GetViewportWidth()) / 2.0);

        double maxPanY = Math.Max(
            0,
            (displayHeight - GetViewportHeight()) / 2.0);

        _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
        _panY = Math.Clamp(_panY, -maxPanY, maxPanY);
    }

    // ============================================================
    // Tagging Mode
    // ============================================================

    /// <summary>
    /// 开始绘制多边形。
    /// </summary>
    public void StartTagging()
    {
        if (!HasImage)
            return;

        _draftPoints.Clear();
        _isHoveringClosePoint = false;
        _isTagging = true;
        _selectedIndex = -1;
       
        PathSelected?.Invoke(-1);

        InvalidateVisual();
    }

    /// <summary>
    /// 结束绘制。
    ///
    /// 未闭合的临时多边形将被丢弃。
    /// </summary>
    public void StopTagging()
    {
        _isTagging = false;
        _isHoveringClosePoint = false;
        _draftPoints.Clear();
        _mouseImagePoint = null;

        InvalidateVisual();
    }

    // ============================================================
    // Polygon Data
    // ============================================================

    /// <summary>
    /// 获取标注数据副本。
    /// </summary>
    public IReadOnlyList<TaggingPolygon> GetData()
    {
        return _polygons
            .Select(p => p.Clone())
            .ToList();
    }

    /// <summary>
    /// 设置标注数据。
    ///
    /// 数据坐标必须是原图像素坐标。
    /// </summary>
    public void SetData(IEnumerable<TaggingPolygon> polygons)
    {
        ArgumentNullException.ThrowIfNull(polygons);

        _polygons.Clear();

        foreach (var polygon in polygons)
        {
            if (polygon == null ||
                polygon.Points == null ||
                polygon.Points.Count < 3)
            {
                continue;
            }

            var clone = polygon.Clone();

            if (clone.Points.Any(p =>
                    !double.IsFinite(p.X) ||
                    !double.IsFinite(p.Y)))
            {
                continue;
            }

            _polygons.Add(clone);
        }

        _draftPoints.Clear();
        _isTagging = false;
        _selectedIndex = -1;

        InvalidateVisual();

        DataChanged?.Invoke();
    }

    /// <summary>
    /// 清空所有多边形和临时点。
    /// </summary>
    public void Clear()
    {
        _polygons.Clear();
        _draftPoints.Clear();

        _isTagging = false;
        _selectedIndex = -1;
        _mouseImagePoint = null;
        _isHoveringClosePoint = false;
        PathSelected?.Invoke(-1);

        InvalidateVisual();

        DataChanged?.Invoke();
    }

    /// <summary>
    /// 删除当前选中的多边形。
    /// </summary>
    public bool DeleteSelected()
    {
        if (_selectedIndex < 0 ||
            _selectedIndex >= _polygons.Count)
        {
            return false;
        }

        _polygons.RemoveAt(_selectedIndex);

        _selectedIndex = -1;

        PathSelected?.Invoke(-1);

        InvalidateVisual();

        DataChanged?.Invoke();

        return true;
    }

    /// <summary>
    /// 根据索引删除多边形。
    /// </summary>
    public bool DeletePath(int index)
    {
        if (index < 0 || index >= _polygons.Count)
            return false;

        _polygons.RemoveAt(index);

        if (_selectedIndex == index)
        {
            _selectedIndex = -1;
            PathSelected?.Invoke(-1);
        }
        else if (_selectedIndex > index)
        {
            _selectedIndex--;
            PathSelected?.Invoke(_selectedIndex);
        }

        InvalidateVisual();

        DataChanged?.Invoke();

        return true;
    }

    // ============================================================
    // JSON
    // ============================================================

    /// <summary>
    /// 导出标注 JSON。
    /// </summary>
    public string GetDataJson(bool indented = true)
    {
        return JsonSerializer.Serialize(
            _polygons,
            new JsonSerializerOptions
            {
                WriteIndented = indented
            });
    }

    /// <summary>
    /// 从 JSON 导入标注。
    /// </summary>
    public void LoadDataJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException("JSON 数据不能为空。", nameof(json));

        var polygons =
            JsonSerializer.Deserialize<List<TaggingPolygon>>(json);

        SetData(polygons ?? new List<TaggingPolygon>());
    }

    // ============================================================
    // Hit Test
    // ============================================================

    /// <summary>
    /// 判断一个原图坐标是否在多边形内部。
    /// </summary>
    private static bool IsPointInPolygon(
        double x,
        double y,
        IReadOnlyList<TaggingPoint> points)
    {
        if (points.Count < 3)
            return false;

        bool inside = false;

        int j = points.Count - 1;

        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[j];

            bool intersect =
                ((a.Y > y) != (b.Y > y)) &&
                (x < (b.X - a.X) * (y - a.Y) /
                     ((b.Y - a.Y) == 0 ? 0.000001 : b.Y - a.Y) + a.X);

            if (intersect)
                inside = !inside;

            j = i;
        }

        return inside;
    }

    /// <summary>
    /// 获取指定图片坐标命中的多边形索引。
    /// 从后向前检测，优先选中后绘制的多边形。
    /// </summary>
    private int HitTestPolygon(double imageX, double imageY)
    {
        for (int i = _polygons.Count - 1; i >= 0; i--)
        {
            if (IsPointInPolygon(
                    imageX,
                    imageY,
                    _polygons[i].Points))
            {
                return i;
            }
        }

        return -1;
    }

    // ============================================================
    // Add / Close Draft Polygon
    // ============================================================

    private void AddDraftPoint(double viewX, double viewY)
    {
        if (!IsInsideImage(viewX, viewY))
            return;

        // 至少有三个点后，才允许点击起点闭合。
        if (_draftPoints.Count >= 3 &&
            IsNearDraftStartPoint(viewX, viewY))
        {
            CloseDraftPolygon();
            return;
        }

        var imagePoint = ViewToImage(viewX, viewY);

        _draftPoints.Add(imagePoint);

        _isHoveringClosePoint = false;

        InvalidateVisual();
    }

    /// <summary>
    /// 判断鼠标是否靠近临时多边形的第一个顶点。
    /// 使用屏幕 DIP 坐标计算距离，因此不受图片缩放倍率影响。
    /// </summary>
    private bool IsNearDraftStartPoint(double viewX, double viewY)
    {
        if (_draftPoints.Count < 3)
            return false;

        var firstView = ImageToView(
            _draftPoints[0].X,
            _draftPoints[0].Y);

        double dx = viewX - firstView.X;
        double dy = viewY - firstView.Y;

        return dx * dx + dy * dy <=
               CloseTolerance * CloseTolerance;
    }

    private void CloseDraftPolygon()
    {
        if (_draftPoints.Count < 3)
            return;

        var polygon = new TaggingPolygon(_draftPoints);

        _polygons.Add(polygon);

        _draftPoints.Clear();

        _isHoveringClosePoint = false;

        // 闭合后自动结束本次绘制。
        _isTagging = false;

        _selectedIndex = _polygons.Count - 1;

        PathSelected?.Invoke(_selectedIndex);

        InvalidateVisual();

        DataChanged?.Invoke();
    }

    private void UndoDraftPoint()
    {
        if (_draftPoints.Count == 0)
            return;

        _draftPoints.RemoveAt(_draftPoints.Count - 1);

        InvalidateVisual();
    }

    // ============================================================
    // Scroll Bar Geometry
    // ============================================================

    /// <summary>
    /// 获取横向滚动条轨道和滑块的位置。
    /// 所有坐标均为画板局部坐标。
    /// </summary>
    private void GetHorizontalScrollBarGeometry(
        out double trackStart,
        out double trackEnd,
        out double thumbStart,
        out double thumbEnd,
        out double centerY)
    {
        trackStart = ScrollBarInset;

        trackEnd = Math.Max(
            trackStart,
            Bounds.Width - ScrollBarInset -
            (IsVerticalScrollBarVisible ? ScrollBarCornerSpace : 0));

        centerY = Bounds.Height - ScrollBarInset - ScrollBarThickness / 2.0;

        double trackLength = trackEnd - trackStart;

        double displayWidth = _imageWidth * GetActualScale();

        double thumbLength = 0;

        if (trackLength > 0 && displayWidth > 0)
        {
            double ratio = GetViewportWidth() / displayWidth;

            thumbLength = Math.Clamp(
                trackLength * ratio,
                Math.Min(ScrollBarMinThumbLength, trackLength),
                trackLength);
        }

        double overflow = Math.Max(
            0,
            displayWidth - GetViewportWidth());

        double imageLeft =
            (Bounds.Width - displayWidth) / 2.0 + _panX;

        double position = overflow <= 0
            ? 0
            : Math.Clamp(
                -imageLeft / overflow,
                0,
                1);

        double thumbTravel = Math.Max(
            0,
            trackLength - thumbLength);

        thumbStart = trackStart + thumbTravel * position;
        thumbEnd = thumbStart + thumbLength;
    }

    /// <summary>
    /// 获取纵向滚动条轨道和滑块的位置。
    /// </summary>
    private void GetVerticalScrollBarGeometry(
        out double trackStart,
        out double trackEnd,
        out double thumbStart,
        out double thumbEnd,
        out double centerX)
    {
        trackStart = ScrollBarInset;

        trackEnd = Math.Max(
            trackStart,
            Bounds.Height - ScrollBarInset -
            (IsHorizontalScrollBarVisible ? ScrollBarCornerSpace : 0));

        centerX = Bounds.Width - ScrollBarInset - ScrollBarThickness / 2.0;

        double trackLength = trackEnd - trackStart;

        double displayHeight = _imageHeight * GetActualScale();

        double thumbLength = 0;

        if (trackLength > 0 && displayHeight > 0)
        {
            double ratio = GetViewportHeight() / displayHeight;

            thumbLength = Math.Clamp(
                trackLength * ratio,
                Math.Min(ScrollBarMinThumbLength, trackLength),
                trackLength);
        }

        double overflow = Math.Max(
            0,
            displayHeight - GetViewportHeight());

        double imageTop =
            (Bounds.Height - displayHeight) / 2.0 + _panY;

        double position = overflow <= 0
            ? 0
            : Math.Clamp(
                -imageTop / overflow,
                0,
                1);

        double thumbTravel = Math.Max(
            0,
            trackLength - thumbLength);

        thumbStart = trackStart + thumbTravel * position;
        thumbEnd = thumbStart + thumbLength;
    }

    // ============================================================
    // Scroll Bar Drawing
    // ============================================================

    /// <summary>
    /// 绘制滚动条。
    /// </summary>
    private void DrawScrollBars(
        IGraphicsContext context,
        Rect bounds)
    {
        if (!HasImage)
            return;

        Color trackColor = Color.FromRgb(75, 75, 75);
        Color thumbColor = Color.FromRgb(190, 190, 190);

        // 横向滚动条。
        if (IsHorizontalScrollBarVisible)
        {
            GetHorizontalScrollBarGeometry(
                out double trackStart,
                out double trackEnd,
                out double thumbStart,
                out double thumbEnd,
                out double centerY);

            double y = bounds.Y + centerY;

            context.DrawLine(
                new Point(bounds.X + trackStart, y),
                new Point(bounds.X + trackEnd, y),
                trackColor,
                ScrollBarThickness);

            context.DrawLine(
                new Point(bounds.X + thumbStart, y),
                new Point(bounds.X + thumbEnd, y),
                thumbColor,
                ScrollBarThickness);
        }

        // 纵向滚动条。
        if (IsVerticalScrollBarVisible)
        {
            GetVerticalScrollBarGeometry(
                out double trackStart,
                out double trackEnd,
                out double thumbStart,
                out double thumbEnd,
                out double centerX);

            double x = bounds.X + centerX;

            context.DrawLine(
                new Point(x, bounds.Y + trackStart),
                new Point(x, bounds.Y + trackEnd),
                trackColor,
                ScrollBarThickness);

            context.DrawLine(
                new Point(x, bounds.Y + thumbStart),
                new Point(x, bounds.Y + thumbEnd),
                thumbColor,
                ScrollBarThickness);
        }
    }

    // ============================================================
    // Scroll Bar Interaction
    // ============================================================

    /// <summary>
    /// 判断鼠标是否按下滚动条。
    /// 如果点击的是轨道，则直接将滑块移动到点击位置。
    /// </summary>
    private bool TryBeginScrollBarDrag(Point p)
    {
        // 横向滚动条。
        if (IsHorizontalScrollBarVisible)
        {
            GetHorizontalScrollBarGeometry(
                out double trackStart,
                out double trackEnd,
                out double thumbStart,
                out double thumbEnd,
                out double centerY);

            if (Math.Abs(p.Y - centerY) <= ScrollBarHitTolerance &&
                p.X >= trackStart - ScrollBarHitTolerance &&
                p.X <= trackEnd + ScrollBarHitTolerance)
            {
                double thumbLength = thumbEnd - thumbStart;

                if (p.X >= thumbStart && p.X <= thumbEnd)
                {
                    _scrollBarDragOffset = p.X - thumbStart;
                }
                else
                {
                    _scrollBarDragOffset = thumbLength / 2.0;
                }

                _isDraggingHorizontalScrollBar = true;
                _isDraggingVerticalScrollBar = false;

                UpdateHorizontalScrollBarFromPointer(p.X);

                return true;
            }
        }

        // 纵向滚动条。
        if (IsVerticalScrollBarVisible)
        {
            GetVerticalScrollBarGeometry(
                out double trackStart,
                out double trackEnd,
                out double thumbStart,
                out double thumbEnd,
                out double centerX);

            if (Math.Abs(p.X - centerX) <= ScrollBarHitTolerance &&
                p.Y >= trackStart - ScrollBarHitTolerance &&
                p.Y <= trackEnd + ScrollBarHitTolerance)
            {
                double thumbLength = thumbEnd - thumbStart;

                if (p.Y >= thumbStart && p.Y <= thumbEnd)
                {
                    _scrollBarDragOffset = p.Y - thumbStart;
                }
                else
                {
                    _scrollBarDragOffset = thumbLength / 2.0;
                }

                _isDraggingVerticalScrollBar = true;
                _isDraggingHorizontalScrollBar = false;

                UpdateVerticalScrollBarFromPointer(p.Y);

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 根据鼠标位置更新横向滚动位置。
    /// </summary>
    private void UpdateHorizontalScrollBarFromPointer(double pointerX)
    {
        GetHorizontalScrollBarGeometry(
            out double trackStart,
            out double trackEnd,
            out double thumbStart,
            out double thumbEnd,
            out _);

        double trackLength = trackEnd - trackStart;
        double thumbLength = thumbEnd - thumbStart;

        double travel = trackLength - thumbLength;

        if (travel <= 0)
            return;

        double position = Math.Clamp(
            (pointerX - _scrollBarDragOffset - trackStart) / travel,
            0,
            1);

        double displayWidth = _imageWidth * GetActualScale();

        double overflow = Math.Max(
            0,
            displayWidth - GetViewportWidth());

        // position = 0：显示图片最左侧。
        // position = 1：显示图片最右侧。
        _panX = (0.5 - position) * overflow;

        InvalidateVisual();
    }

    /// <summary>
    /// 根据鼠标位置更新纵向滚动位置。
    /// </summary>
    private void UpdateVerticalScrollBarFromPointer(double pointerY)
    {
        GetVerticalScrollBarGeometry(
            out double trackStart,
            out double trackEnd,
            out double thumbStart,
            out double thumbEnd,
            out _);

        double trackLength = trackEnd - trackStart;
        double thumbLength = thumbEnd - thumbStart;

        double travel = trackLength - thumbLength;

        if (travel <= 0)
            return;

        double position = Math.Clamp(
            (pointerY - _scrollBarDragOffset - trackStart) / travel,
            0,
            1);

        double displayHeight = _imageHeight * GetActualScale();

        double overflow = Math.Max(
            0,
            displayHeight - GetViewportHeight());

        _panY = (0.5 - position) * overflow;

        InvalidateVisual();
    }

    // ============================================================
    // Mouse Input
    // ============================================================

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (!IsEffectivelyEnabled)
            return;

        var p = e.GetPosition(this);

        // 滚动条优先处理。
        // 避免点击滚动条时误创建标注点或选中多边形。
        if (e.Button == MouseButton.Left &&
            TryBeginScrollBarDrag(p))
        {
            Focus();
            e.Handled = true;
            return;
        }

        if (e.Button == MouseButton.Right)
        {
            if (_isTagging)
            {
                UndoDraftPoint();
                e.Handled = true;
            }

            return;
        }

        if (e.Button != MouseButton.Left)
            return;

        Focus();

        if (_isTagging)
        {
            AddDraftPoint(p.X, p.Y);
            e.Handled = true;
            return;
        }

        // 选择模式。
        if (IsInsideImage(p.X, p.Y))
        {
            var imagePoint = ViewToImage(p.X, p.Y);

            int hit = HitTestPolygon(
                imagePoint.X,
                imagePoint.Y);

            _selectedIndex = hit;

            PathSelected?.Invoke(hit);

            InvalidateVisual();

            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        var p = e.GetPosition(this);

        // 正在拖动横向滚动条。
        if (_isDraggingHorizontalScrollBar)
        {
            UpdateHorizontalScrollBarFromPointer(p.X);
            e.Handled = true;
            return;
        }

        // 正在拖动纵向滚动条。
        if (_isDraggingVerticalScrollBar)
        {
            UpdateVerticalScrollBarFromPointer(p.Y);
            e.Handled = true;
            return;
        }

        if (IsInsideImage(p.X, p.Y))
        {
            var imagePoint = ViewToImage(p.X, p.Y);

            ImageMouseMoved?.Invoke(
                imagePoint.X,
                imagePoint.Y);

            _mouseImagePoint = imagePoint;
        }
        else
        {
            _mouseImagePoint = null;
        }

        if (_isTagging)
        {
            // 至少有三个点时，检测鼠标是否进入起始点附近。
            bool hoveringClosePoint =
                IsInsideImage(p.X, p.Y) &&
                IsNearDraftStartPoint(p.X, p.Y);

            if (_isHoveringClosePoint != hoveringClosePoint)
            {
                _isHoveringClosePoint = hoveringClosePoint;
            }

            // 鼠标移动时刷新闭合圆圈。
            InvalidateVisual();

            e.Handled = true;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (e.Button == MouseButton.Left &&
            (_isDraggingHorizontalScrollBar ||
             _isDraggingVerticalScrollBar))
        {
            _isDraggingHorizontalScrollBar = false;
            _isDraggingVerticalScrollBar = false;

            e.Handled = true;
        }
    }

    // ============================================================
    // Mouse Wheel
    // ============================================================

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);

        if (!IsEffectivelyEnabled || e.Delta.Y == 0)
            return;

        // 只有按住 Ctrl 才执行缩放。
        if (!e.Modifiers.HasFlag(ModifierKeys.Control))
            return;

        var local = e.GetPosition(this);

        // 向上滚轮放大，向下滚轮缩小。
        double factor = e.Delta.Y > 0
            ? 1.2
            : 1.0 / 1.2;

        // 以鼠标所在位置为缩放中心。
        ZoomAt(factor, local.X, local.Y);

        e.Handled = true;
    }

    // ============================================================
    // Rendering
    // ============================================================

    protected override void OnRender(IGraphicsContext context)
    {
        var bounds = GetSnappedBorderBounds(Bounds);

        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        DrawBackgroundAndBorder(
            context,
            bounds,
            CanvasBackground,
            Theme.Palette.ControlBorder,
            BorderWidth,
            0);

        var clipBounds = new Rect(
            bounds.X + BorderWidth,
            bounds.Y + BorderWidth,
            Math.Max(0, bounds.Width - BorderWidth * 2),
            Math.Max(0, bounds.Height - BorderWidth * 2));

        context.Save();

        try
        {
            context.SetClipRoundedRect(
                LayoutRounding.MakeClipRect(
                    clipBounds,
                    context.DpiScale),
                0,
                0);

            DrawBackgroundImage(context, bounds);

            DrawAllPolygons(context, bounds);

            DrawDraftPolygon(context, bounds);
        }
        finally
        {
            context.Restore();
        }

        // 滚动条绘制在图片和标注上方。
        DrawScrollBars(context, bounds);
    }

    // ============================================================
    // Draw Background Image
    // ============================================================

    private void DrawBackgroundImage(
        IGraphicsContext context,
        Rect bounds)
    {
        var image = GetRenderImage();

        if (image == null)
            return;

        int pixelWidth = image.PixelWidth;
        int pixelHeight = image.PixelHeight;

        if (pixelWidth <= 0 || pixelHeight <= 0)
            return;

        double scale = GetActualScale();

        double displayWidth = _imageWidth * scale;
        double displayHeight = _imageHeight * scale;

        double left =
            bounds.X +
            (bounds.Width - displayWidth) / 2.0 +
            _panX;

        double top =
            bounds.Y +
            (bounds.Height - displayHeight) / 2.0 +
            _panY;

        var destination = new Rect(
            left,
            top,
            displayWidth,
            displayHeight);

        context.DrawImageOriented(
            image,
            ImageOrientation.Normal,
            pixelWidth,
            pixelHeight,
            new Rect(0, 0, pixelWidth, pixelHeight),
            destination);
    }

    // ============================================================
    // Draw Polygon
    // ============================================================

    private void DrawAllPolygons(
        IGraphicsContext context,
        Rect bounds)
    {
        for (int i = 0; i < _polygons.Count; i++)
        {
            var polygon = _polygons[i];

            if (polygon.Points.Count < 3)
                continue;

            Color color = i == _selectedIndex
                ? SelectedColor
                : PenColor;

            DrawPolygon(
                context,
                bounds,
                polygon.Points,
                color,
                true);
        }
    }

    private void DrawPolygon(
        IGraphicsContext context,
        Rect bounds,
        IReadOnlyList<TaggingPoint> points,
        Color color,
        bool closed)
    {
        if (points.Count == 0)
            return;

        // 连接多边形边。
        for (int i = 1; i < points.Count; i++)
        {
            DrawImageLine(
                context,
                bounds,
                points[i - 1],
                points[i],
                color);
        }

        // 闭合最后一条边。
        if (closed && points.Count >= 3)
        {
            DrawImageLine(
                context,
                bounds,
                points[^1],
                points[0],
                color);
        }

        // 绘制顶点标记。
        foreach (var point in points)
        {
            DrawVertex(
                context,
                bounds,
                point,
                color);
        }
    }

    private void DrawImageLine(
        IGraphicsContext context,
        Rect bounds,
        TaggingPoint a,
        TaggingPoint b,
        Color color)
    {
        var p1 = ImageToView(a.X, a.Y);
        var p2 = ImageToView(b.X, b.Y);

        context.DrawLine(
            new Point(
                bounds.X + p1.X,
                bounds.Y + p1.Y),
            new Point(
                bounds.X + p2.X,
                bounds.Y + p2.Y),
            color,
            LineWidth);
    }

    private void DrawVertex(
        IGraphicsContext context,
        Rect bounds,
        TaggingPoint point,
        Color color)
    {
        var p = ImageToView(point.X, point.Y);

        double x = bounds.X + p.X;
        double y = bounds.Y + p.Y;

        // 用两条短线绘制十字标记。
        context.DrawLine(
            new Point(x - VertexSize, y),
            new Point(x + VertexSize, y),
            color,
            LineWidth);

        context.DrawLine(
            new Point(x, y - VertexSize),
            new Point(x, y + VertexSize),
            color,
            LineWidth);
    }

    // ============================================================
    // Draw Draft Polygon
    // ============================================================

    private void DrawDraftPolygon(
        IGraphicsContext context,
        Rect bounds)
    {
        if (_draftPoints.Count == 0)
            return;

        // 绘制已经添加的临时顶点和线段。
        DrawPolygon(
            context,
            bounds,
            _draftPoints,
            PenColor,
            false);

        // 从最后一个点连接到鼠标当前位置。
        if (_mouseImagePoint != null)
        {
            var last = _draftPoints[^1];

            DrawImageLine(
                context,
                bounds,
                last,
                _mouseImagePoint,
                PenColor);
        }

        // 至少三个点，并且鼠标进入起始点范围时，
        // 在第一个顶点上绘制圆形闭合提示。
        if (_draftPoints.Count >= 3 &&
            _isHoveringClosePoint)
        {
            DrawClosePointIndicator(
                context,
                bounds,
                _draftPoints[0]);
        }
    }

    /// <summary>
    /// 在多边形起始顶点绘制圆形闭合提示。
    /// 圆圈使用屏幕 DIP 尺寸，不随图片缩放而改变大小。
    /// </summary>
    private void DrawClosePointIndicator(
        IGraphicsContext context,
        Rect bounds,
        TaggingPoint point)
    {
        var p = ImageToView(point.X, point.Y);

        double x = bounds.X + p.X;
        double y = bounds.Y + p.Y;

        const double radius = 9.0;

        // 使用多条线段绘制圆形轮廓，
        // 不依赖额外的椭圆绘制 API。
        const int segments = 24;

        Point previous = new(
            x + radius,
            y);

        for (int i = 1; i <= segments; i++)
        {
            double angle = Math.PI * 2.0 * i / segments;

            Point current = new(
                x + Math.Cos(angle) * radius,
                y + Math.Sin(angle) * radius);

            context.DrawLine(
                previous,
                current,
                SelectedColor,
                2.0);

            previous = current;
        }
    }
}