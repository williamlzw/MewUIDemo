using System;
using System.Collections.Generic;
using System.Linq;

using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Input;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Resources;

namespace MewUI.Extended;

// ============================================================
// Models
// ============================================================

public enum PrototypeBoardMode
{
    Select,
    Move,
    DrawPath
}

public enum PrototypeShapeType
{
    Line,
    Rectangle,
    Ellipse,
    Path,
    Text,
    Image
}

public enum PrototypeDrawTool
{
    Select,
    Line,
    Rectangle,
    Ellipse,
    Text,
    Image,
    Path
}

public sealed class PrototypePoint
{
    public double X { get; set; }
    public double Y { get; set; }

    public PrototypePoint()
    {
    }

    public PrototypePoint(double x, double y)
    {
        X = x;
        Y = y;
    }

    public PrototypePoint Clone() => new(X, Y);
}

public sealed class PrototypeLayer
{
    public string Name { get; set; } = "图层";

    public Color Color { get; set; } = Color.FromRgb(30, 144, 255);

    public bool IsVisible { get; set; } = true;

    public bool IsLocked { get; set; }

    public List<PrototypeShape> Shapes { get; } = new();
}

public sealed class PrototypeShape
{
    private static int _nextId;

    public int Id { get; } = ++_nextId;

    public PrototypeShapeType Type { get; set; }

    // 所有图形数据统一使用世界坐标。
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    public List<PrototypePoint> Points { get; } = new();

    public bool IsClosed { get; set; }

    /// <summary>
    /// 图形独立描边颜色。
    /// null 表示使用所属图层颜色。
    /// </summary>
    public Color? StrokeColor { get; set; }

    public string Text { get; set; } = "文本";

    public double FontSize { get; set; } = 16;

    public Color TextColor { get; set; } = Color.FromRgb(30, 30, 30);

    public IImageSource? ImageSource { get; set; }

    public IImage? RenderImage { get; set; }

    public double ImageWidth { get; set; }

    public double ImageHeight { get; set; }

    public bool KeepImageAspectRatio { get; set; } = true;

    public bool IsSelected { get; set; }

    public bool IsLocked { get; set; }

    public double Left => Math.Min(X1, X2);

    public double Top => Math.Min(Y1, Y2);

    public double Right => Math.Max(X1, X2);

    public double Bottom => Math.Max(Y1, Y2);

    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public void Move(double dx, double dy)
    {
        X1 += dx;
        Y1 += dy;
        X2 += dx;
        Y2 += dy;

        foreach (var point in Points)
        {
            point.X += dx;
            point.Y += dy;
        }
    }

    public void SetImage(IImageSource source, double width, double height)
    {
        ImageSource = source;
        RenderImage = null;
        ImageWidth = width;
        ImageHeight = height;

        if (!KeepImageAspectRatio || width <= 0 || height <= 0)
            return;

        double ratio = width / height;
        double rectRatio = Math.Abs(Width) / Math.Max(0.001, Math.Abs(Height));

        if (ratio > rectRatio)
        {
            double newHeight = Width / ratio;
            double centerY = (Y1 + Y2) / 2;

            Y1 = centerY - newHeight / 2;
            Y2 = centerY + newHeight / 2;
        }
        else
        {
            double newWidth = Height * ratio;
            double centerX = (X1 + X2) / 2;

            X1 = centerX - newWidth / 2;
            X2 = centerX + newWidth / 2;
        }
    }
}

// ============================================================
// PrototypeBoard
// ============================================================

/// <summary>
/// MewUI 原型画板。
///
/// 支持：
/// 1. 矩形、直线、椭圆、自由路径。
/// 2. 文本框、图片框。
/// 3. 单选、多选、框选。
/// 4. 拖动图形、调整图形尺寸。
/// 5. 图层管理。
/// 6. Ctrl + 滚轮缩放。
/// 7. 移动模式拖动画布。
/// 8. 坐标标尺和网格。
/// 9. 水平、垂直滚动条。
///
/// 所有图形数据均使用世界坐标。
/// 世界坐标左上边界固定为 (0,0)，不允许图形进入负坐标区域。
/// </summary>
public sealed class PrototypeBoard : Control
{
    // ========================================================
    // MewUI Properties
    // ========================================================

    public static readonly MewProperty<Color> CanvasBackgroundProperty =
        MewProperty<Color>.Register<PrototypeBoard>(
            nameof(CanvasBackground),
            Color.FromRgb(238, 240, 243),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<Color> GridColorProperty =
        MewProperty<Color>.Register<PrototypeBoard>(
            nameof(GridColor),
            Color.FromRgb(222, 225, 230),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<Color> RulerBackgroundProperty =
        MewProperty<Color>.Register<PrototypeBoard>(
            nameof(RulerBackground),
            Color.FromRgb(247, 248, 250),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<Color> SelectedColorProperty =
        MewProperty<Color>.Register<PrototypeBoard>(
            nameof(SelectedColor),
            Color.FromRgb(0, 120, 215),
            MewPropertyOptions.AffectsRender);

    public static readonly MewProperty<double> LineWidthProperty =
        MewProperty<double>.Register<PrototypeBoard>(
            nameof(LineWidth),
            2.0,
            MewPropertyOptions.AffectsRender);

    public Color CanvasBackground
    {
        get => GetValue(CanvasBackgroundProperty);
        set => SetValue(CanvasBackgroundProperty, value);
    }

    public Color GridColor
    {
        get => GetValue(GridColorProperty);
        set => SetValue(GridColorProperty, value);
    }

    public Color RulerBackground
    {
        get => GetValue(RulerBackgroundProperty);
        set => SetValue(RulerBackgroundProperty, value);
    }

    public Color SelectedColor
    {
        get => GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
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

    // ========================================================
    // Public State
    // ========================================================

    public PrototypeBoardMode Mode { get; private set; } =
        PrototypeBoardMode.Select;

    public PrototypeDrawTool CurrentTool { get; private set; } =
        PrototypeDrawTool.Select;

    public double Zoom => _zoom;

    public int LayerCount => _layers.Count;

    public int ShapeCount => _layers.Sum(x => x.Shapes.Count);

    public int SelectedCount => _selectedShapes.Count;

    public int CurrentLayerIndex => _currentLayerIndex;

    public IReadOnlyList<PrototypeLayer> Layers => _layers;

    public IReadOnlyCollection<PrototypeShape> SelectedShapes =>
        _selectedShapes;

    // ========================================================
    // Events
    // ========================================================

    public event Action? DataChanged;

    public event Action? SelectionChanged;

    public event Action<PrototypeShape>? ShapeCreated;

    public event Action<PrototypeShape>? ShapeSelected;

    public event Action<double, double>? WorldMouseMoved;

    public event Action<int>? CurrentLayerChanged;

    // ========================================================
    // Internal State
    // ========================================================

    private readonly List<PrototypeLayer> _layers = new();

    private readonly HashSet<PrototypeShape> _selectedShapes = new();

    private int _currentLayerIndex;

    private double _zoom = 1.0;

    private double _baseScale = 1.0;

    private double _panX;

    private double _panY;

    private bool _hasInitialLayout;

    private bool _isMouseDown;

    private bool _isPanning;

    private bool _isDraggingShapes;

    private bool _isResizing;

    private bool _isSelecting;

    private bool _isDrawingShape;

    private bool _isDrawingPath;

    private bool _shiftPressed;

    // 以下鼠标位置统一使用窗口绝对坐标。
    private Point _mouseDownPoint;

    private Point _lastMousePoint;

    // 世界坐标。
    private PrototypePoint _mouseWorldPoint = new();

    private PrototypePoint _drawStart = new();

    private PrototypePoint _drawCurrent = new();

    private PrototypePoint _dragLastWorld = new();

    private PrototypePoint _resizeStartWorld = new();

    private PrototypePoint _resizeOriginalTopLeft = new();

    private PrototypePoint _resizeOriginalBottomRight = new();

    private readonly List<PrototypePoint> _draftPath = new();

    private PrototypeShape? _resizingShape;

    private ResizeCorner _resizeCorner = ResizeCorner.None;

    private const double RulerSize = 24;

    // 初始设计画布的世界坐标范围。
    // 左上边界固定为 0，右下边界可以动态扩展。
    private const double DesignCanvasWidth = 1000;
    private const double DesignCanvasHeight = 800;

    private const double GridUnit = 100;

    private const double MinorGridUnit = 10;

    private const double HandleSize = 8;

    private const double HandleHitRadius = 9;

    // 闭合提示的屏幕像素容差。
    private const double PathCloseTolerance = 10;

    private const double HitTolerance = 7;

    private const double MinZoom = 0.05;

    private const double MaxZoom = 20;

    // ========================================================
    // Scrollbar State
    // ========================================================

    private const double ScrollbarSize = 13;

    private const double ScrollbarMinThumbSize = 28;

    private bool _showHorizontalScrollbar;

    private bool _showVerticalScrollbar;

    private bool _isDraggingHorizontalScrollbar;

    private bool _isDraggingVerticalScrollbar;

    private double _scrollDragStartPoint;

    private double _scrollDragStartPan;

    private enum ResizeCorner
    {
        None,
        TopLeft,
        TopRight,
        BottomRight,
        BottomLeft
    }

    // ========================================================
    // Constructor
    // ========================================================

    static PrototypeBoard()
    {
        FocusableProperty.OverrideDefaultValue<PrototypeBoard>(true);
    }

    public PrototypeBoard()
    {
        LineWidth = 2;

        _layers.Add(new PrototypeLayer
        {
            Name = "图层 1",
            Color = Color.FromRgb(30, 144, 255)
        });
    }

    protected override Size MeasureContent(Size availableSize)
    {
        return new Size(640, 480);
    }

    // ========================================================
    // Layer Management
    // ========================================================

    public PrototypeLayer AddLayer(
        string? name = null,
        Color? color = null)
    {
        var layer = new PrototypeLayer
        {
            Name = string.IsNullOrWhiteSpace(name)
                ? $"图层 {_layers.Count + 1}"
                : name,
            Color = color ?? Color.FromRgb(30, 144, 255)
        };

        _layers.Add(layer);
        _currentLayerIndex = _layers.Count - 1;

        CurrentLayerChanged?.Invoke(_currentLayerIndex);
        InvalidateVisual();

        return layer;
    }

    public bool RemoveLayer(int index)
    {
        if (_layers.Count <= 1 ||
            index < 0 ||
            index >= _layers.Count)
        {
            return false;
        }

        foreach (var shape in _layers[index].Shapes)
            _selectedShapes.Remove(shape);

        _layers.RemoveAt(index);

        _currentLayerIndex = Math.Clamp(
            _currentLayerIndex,
            0,
            _layers.Count - 1);

        SelectionChanged?.Invoke();
        CurrentLayerChanged?.Invoke(_currentLayerIndex);
        DataChanged?.Invoke();

        UpdateScrollMetrics();
        InvalidateVisual();

        return true;
    }

    public bool SetCurrentLayer(int index)
    {
        if (index < 0 || index >= _layers.Count)
            return false;

        _currentLayerIndex = index;
        CurrentLayerChanged?.Invoke(index);

        InvalidateVisual();
        return true;
    }

    public void SetLayerVisible(int index, bool visible)
    {
        if (index < 0 || index >= _layers.Count)
            return;

        _layers[index].IsVisible = visible;

        UpdateScrollMetrics();
        InvalidateVisual();
    }

    public void SetLayerLocked(int index, bool locked)
    {
        if (index < 0 || index >= _layers.Count)
            return;

        _layers[index].IsLocked = locked;
        InvalidateVisual();
    }

    public void SetLayerColor(int index, Color color)
    {
        if (index < 0 || index >= _layers.Count)
            return;

        _layers[index].Color = color;
        InvalidateVisual();
    }

    public bool MoveLayer(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 ||
            oldIndex >= _layers.Count ||
            newIndex < 0 ||
            newIndex >= _layers.Count ||
            oldIndex == newIndex)
        {
            return false;
        }

        var layer = _layers[oldIndex];

        _layers.RemoveAt(oldIndex);
        _layers.Insert(newIndex, layer);

        if (_currentLayerIndex == oldIndex)
            _currentLayerIndex = newIndex;
        else if (oldIndex < _currentLayerIndex &&
                 newIndex >= _currentLayerIndex)
            _currentLayerIndex--;
        else if (oldIndex > _currentLayerIndex &&
                 newIndex <= _currentLayerIndex)
            _currentLayerIndex++;

        CurrentLayerChanged?.Invoke(_currentLayerIndex);
        InvalidateVisual();

        return true;
    }

    private PrototypeLayer CurrentLayer =>
        _layers[_currentLayerIndex];

    // ========================================================
    // Mode / Tool
    // ========================================================

    public void SetMode(PrototypeBoardMode mode)
    {
        Mode = mode;

        _isMouseDown = false;
        _isPanning = false;
        _isDraggingShapes = false;
        _isResizing = false;
        _isSelecting = false;
        _isDrawingShape = false;

        if (mode != PrototypeBoardMode.DrawPath)
            _draftPath.Clear();

        if (mode != PrototypeBoardMode.Select)
            ClearSelection();

        if (mode == PrototypeBoardMode.DrawPath)
        {
            CurrentTool = PrototypeDrawTool.Path;
            _draftPath.Clear();
            _isDrawingPath = true;
        }
        else
        {
            _isDrawingPath = false;
        }

        InvalidateVisual();
    }

    public void SetTool(PrototypeDrawTool tool)
    {
        CurrentTool = tool;

        if (tool == PrototypeDrawTool.Path)
        {
            SetMode(PrototypeBoardMode.DrawPath);
            return;
        }

        SetMode(PrototypeBoardMode.Select);
        InvalidateVisual();
    }

    // ========================================================
    // Coordinate Transform
    // ========================================================

    private double ViewportWidth =>
        Math.Max(
            1,
            Bounds.Width -
            RulerSize -
            (_showVerticalScrollbar ? ScrollbarSize : 0));

    private double ViewportHeight =>
        Math.Max(
            1,
            Bounds.Height -
            RulerSize -
            (_showHorizontalScrollbar ? ScrollbarSize : 0));

    private double ActualScale =>
        Math.Max(0.0001, _baseScale * _zoom);

    /// <summary>
    /// 世界坐标转换为窗口绝对坐标。
    /// </summary>
    private Point WorldToView(double x, double y)
    {
        return new Point(
            Bounds.X + RulerSize + _panX + x * ActualScale,
            Bounds.Y + RulerSize + _panY + y * ActualScale);
    }

    /// <summary>
    /// 限制世界坐标，确保不进入负数区域。
    /// </summary>
    private static PrototypePoint ClampWorldPoint(
        double x,
        double y)
    {
        return new PrototypePoint(
            Math.Max(0, x),
            Math.Max(0, y));
    }

    /// <summary>
    /// 将世界坐标转换为非负坐标。
    /// </summary>
    private static void ClampShapeCoordinates(PrototypeShape shape)
    {
        shape.X1 = Math.Max(0, shape.X1);
        shape.Y1 = Math.Max(0, shape.Y1);
        shape.X2 = Math.Max(0, shape.X2);
        shape.Y2 = Math.Max(0, shape.Y2);

        foreach (var point in shape.Points)
        {
            point.X = Math.Max(0, point.X);
            point.Y = Math.Max(0, point.Y);
        }
    }

    // ========================================================
    // Scrollbar Content Bounds
    // ========================================================

    private bool TryGetContentBounds(
        out double minX,
        out double minY,
        out double maxX,
        out double maxY)
    {
        // 世界坐标左上边界始终固定为 0。
        // 不允许通过负数图形或负数 margin 扩展内容范围。
        minX = 0;
        minY = 0;

        maxX = DesignCanvasWidth;
        maxY = DesignCanvasHeight;

        const double outsideMargin = 40;

        foreach (var layer in _layers)
        {
            if (!layer.IsVisible)
                continue;

            foreach (var shape in layer.Shapes)
            {
                maxX = Math.Max(
                    maxX,
                    shape.Right > DesignCanvasWidth
                        ? shape.Right + outsideMargin
                        : shape.Right);

                maxY = Math.Max(
                    maxY,
                    shape.Bottom > DesignCanvasHeight
                        ? shape.Bottom + outsideMargin
                        : shape.Bottom);

                if (shape.Type == PrototypeShapeType.Path)
                {
                    foreach (var point in shape.Points)
                    {
                        maxX = Math.Max(
                            maxX,
                            point.X > DesignCanvasWidth
                                ? point.X + outsideMargin
                                : point.X);

                        maxY = Math.Max(
                            maxY,
                            point.Y > DesignCanvasHeight
                                ? point.Y + outsideMargin
                                : point.Y);
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// 重新计算滚动条状态和画布平移边界。
    ///
    /// 左上边界固定在世界坐标 0。
    /// 因此允许的平移范围为：
    ///
    /// 最大平移值 = 0
    /// 最小平移值 = 视口尺寸 - 内容尺寸
    ///
    /// 内容尺寸不足视口时，保持设计画布居中。
    /// </summary>
    private void UpdateScrollMetrics()
    {
        if (Bounds.Width <= RulerSize ||
            Bounds.Height <= RulerSize)
        {
            _showHorizontalScrollbar = false;
            _showVerticalScrollbar = false;
            return;
        }

        if (!TryGetContentBounds(
            out _,
            out _,
            out double maxX,
            out double maxY))
        {
            _showHorizontalScrollbar = false;
            _showVerticalScrollbar = false;
            return;
        }

        bool horizontal = _showHorizontalScrollbar;
        bool vertical = _showVerticalScrollbar;

        // 两个滚动条会互相占用视口空间。
        for (int i = 0; i < 4; i++)
        {
            double viewportWidth =
                Math.Max(
                    1,
                    Bounds.Width -
                    RulerSize -
                    (vertical ? ScrollbarSize : 0));

            double viewportHeight =
                Math.Max(
                    1,
                    Bounds.Height -
                    RulerSize -
                    (horizontal ? ScrollbarSize : 0));

            double contentWidth = maxX * ActualScale;
            double contentHeight = maxY * ActualScale;

            bool newHorizontal =
                contentWidth > viewportWidth + 0.5;

            bool newVertical =
                contentHeight > viewportHeight + 0.5;

            if (newHorizontal == horizontal &&
                newVertical == vertical)
            {
                break;
            }

            horizontal = newHorizontal;
            vertical = newVertical;
        }

        _showHorizontalScrollbar = horizontal;
        _showVerticalScrollbar = vertical;

        // 正在拖动图形时不改变平移值。
        // 否则鼠标对应的世界坐标会在拖动过程中跳变。
        if (_isDraggingShapes)
            return;

        double finalViewportWidth = ViewportWidth;
        double finalViewportHeight = ViewportHeight;

        double scaledContentWidth = maxX * ActualScale;
        double scaledContentHeight = maxY * ActualScale;

        if (_showHorizontalScrollbar)
        {
            double minPanX =
                finalViewportWidth - scaledContentWidth;

            // 左边界固定为 0，最大 pan 只能是 0。
            _panX = Math.Clamp(
                _panX,
                minPanX,
                0);
        }
        else
        {
            // 内容不再超出视口时，恢复居中状态。
            // 这也会清除之前残留的负平移量。
            _panX = Math.Max(
                0,
                (finalViewportWidth -
                 DesignCanvasWidth * ActualScale) / 2);
        }

        if (_showVerticalScrollbar)
        {
            double minPanY =
                finalViewportHeight - scaledContentHeight;

            _panY = Math.Clamp(
                _panY,
                minPanY,
                0);
        }
        else
        {
            _panY = Math.Max(
                0,
                (finalViewportHeight -
                 DesignCanvasHeight * ActualScale) / 2);
        }
    }

    private (Rect Track, Rect Thumb)
        GetHorizontalScrollbarGeometry()
    {
        double x = Bounds.X + RulerSize;
        double y = Bounds.Bottom - ScrollbarSize;

        double width =
            Bounds.Width -
            RulerSize -
            (_showVerticalScrollbar ? ScrollbarSize : 0);

        var track = new Rect(
            x,
            y,
            Math.Max(0, width),
            ScrollbarSize);

        if (!_showHorizontalScrollbar ||
            !TryGetContentBounds(
                out _,
                out _,
                out double maxX,
                out _))
        {
            return (track, new Rect());
        }

        double contentWidth = maxX * ActualScale;
        double viewportWidth = ViewportWidth;

        double thumbWidth = Math.Max(
            ScrollbarMinThumbSize,
            track.Width * viewportWidth /
            Math.Max(1, contentWidth));

        thumbWidth = Math.Min(track.Width, thumbWidth);

        double thumbTravel =
            Math.Max(0, track.Width - thumbWidth);

        double maxScroll =
            Math.Max(0, contentWidth - viewportWidth);

        // 原点固定为 0，因此滚动偏移就是 -pan。
        double scrollOffset = -_panX;

        double ratio = maxScroll <= 0
            ? 0
            : Math.Clamp(scrollOffset / maxScroll, 0, 1);

        double thumbX = track.X + thumbTravel * ratio;

        var thumb = new Rect(
            thumbX,
            track.Y + 2,
            thumbWidth,
            Math.Max(0, track.Height - 4));

        return (track, thumb);
    }

    private (Rect Track, Rect Thumb)
        GetVerticalScrollbarGeometry()
    {
        double x = Bounds.Right - ScrollbarSize;
        double y = Bounds.Y + RulerSize;

        double height =
            Bounds.Height -
            RulerSize -
            (_showHorizontalScrollbar ? ScrollbarSize : 0);

        var track = new Rect(
            x,
            y,
            ScrollbarSize,
            Math.Max(0, height));

        if (!_showVerticalScrollbar ||
            !TryGetContentBounds(
                out _,
                out _,
                out _,
                out double maxY))
        {
            return (track, new Rect());
        }

        double contentHeight = maxY * ActualScale;
        double viewportHeight = ViewportHeight;

        double thumbHeight = Math.Max(
            ScrollbarMinThumbSize,
            track.Height * viewportHeight /
            Math.Max(1, contentHeight));

        thumbHeight = Math.Min(track.Height, thumbHeight);

        double thumbTravel =
            Math.Max(0, track.Height - thumbHeight);

        double maxScroll =
            Math.Max(0, contentHeight - viewportHeight);

        double scrollOffset = -_panY;

        double ratio = maxScroll <= 0
            ? 0
            : Math.Clamp(scrollOffset / maxScroll, 0, 1);

        double thumbY = track.Y + thumbTravel * ratio;

        var thumb = new Rect(
            track.X + 2,
            thumbY,
            Math.Max(0, track.Width - 4),
            thumbHeight);

        return (track, thumb);
    }

    private void DrawScrollbars(IGraphicsContext context)
    {
        var trackColor = Color.FromRgb(225, 228, 233);
        var thumbColor = Color.FromRgb(155, 161, 170);
        var borderColor = Color.FromRgb(135, 142, 152);

        if (_showHorizontalScrollbar)
        {
            var geometry = GetHorizontalScrollbarGeometry();

            context.FillRectangle(
                geometry.Track,
                trackColor);

            context.FillRectangle(
                geometry.Thumb,
                thumbColor);

            var r = geometry.Thumb;

            context.DrawLine(
                new Point(r.X, r.Y),
                new Point(r.Right, r.Y),
                borderColor,
                1);

            context.DrawLine(
                new Point(r.X, r.Bottom),
                new Point(r.Right, r.Bottom),
                borderColor,
                1);
        }

        if (_showVerticalScrollbar)
        {
            var geometry = GetVerticalScrollbarGeometry();

            context.FillRectangle(
                geometry.Track,
                trackColor);

            context.FillRectangle(
                geometry.Thumb,
                thumbColor);

            var r = geometry.Thumb;

            context.DrawLine(
                new Point(r.X, r.Y),
                new Point(r.Right, r.Y),
                borderColor,
                1);

            context.DrawLine(
                new Point(r.X, r.Bottom),
                new Point(r.Right, r.Bottom),
                borderColor,
                1);
        }

        if (_showHorizontalScrollbar &&
            _showVerticalScrollbar)
        {
            context.FillRectangle(
                new Rect(
                    Bounds.Right - ScrollbarSize,
                    Bounds.Bottom - ScrollbarSize,
                    ScrollbarSize,
                    ScrollbarSize),
                Color.FromRgb(235, 237, 241));
        }
    }

    /// <summary>
    /// 窗口绝对坐标转换为世界坐标。
    /// </summary>
    private PrototypePoint ViewToWorld(double x, double y)
    {
        double localX =
            x - Bounds.X - RulerSize - _panX;

        double localY =
            y - Bounds.Y - RulerSize - _panY;

        return new PrototypePoint(
            localX / ActualScale,
            localY / ActualScale);
    }

    private Point GetAbsolutePointer(MouseEventArgs e)
    {
        var p = e.GetPosition(this);

        return new Point(
            Bounds.X + p.X,
            Bounds.Y + p.Y);
    }

    private bool IsInsideViewport(Point p)
    {
        double right =
            Bounds.X + RulerSize + ViewportWidth;

        double bottom =
            Bounds.Y + RulerSize + ViewportHeight;

        return p.X >= Bounds.X + RulerSize &&
               p.Y >= Bounds.Y + RulerSize &&
               p.X <= right &&
               p.Y <= bottom;
    }

    private static bool IsPointInsideRect(Point point, Rect rect)
    {
        return point.X >= rect.X &&
               point.X <= rect.Right &&
               point.Y >= rect.Y &&
               point.Y <= rect.Bottom;
    }

    private void BeginHorizontalScrollbarDrag(Point pointer)
    {
        _isDraggingHorizontalScrollbar = true;
        _scrollDragStartPoint = pointer.X;
        _scrollDragStartPan = _panX;
    }

    private void BeginVerticalScrollbarDrag(Point pointer)
    {
        _isDraggingVerticalScrollbar = true;
        _scrollDragStartPoint = pointer.Y;
        _scrollDragStartPan = _panY;
    }

    private void UpdateHorizontalScrollbarDrag(Point pointer)
    {
        if (!TryGetContentBounds(
            out _,
            out _,
            out double maxX,
            out _))
        {
            return;
        }

        var geometry = GetHorizontalScrollbarGeometry();

        double thumbTravel =
            geometry.Track.Width -
            geometry.Thumb.Width;

        if (thumbTravel <= 0)
            return;

        double contentWidth = maxX * ActualScale;

        double maxScroll =
            Math.Max(0, contentWidth - ViewportWidth);

        double delta =
            pointer.X - _scrollDragStartPoint;

        _panX = _scrollDragStartPan -
                delta * maxScroll / thumbTravel;

        UpdateScrollMetrics();
        InvalidateVisual();
    }

    private void UpdateVerticalScrollbarDrag(Point pointer)
    {
        if (!TryGetContentBounds(
            out _,
            out _,
            out _,
            out double maxY))
        {
            return;
        }

        var geometry = GetVerticalScrollbarGeometry();

        double thumbTravel =
            geometry.Track.Height -
            geometry.Thumb.Height;

        if (thumbTravel <= 0)
            return;

        double contentHeight = maxY * ActualScale;

        double maxScroll =
            Math.Max(0, contentHeight - ViewportHeight);

        double delta =
            pointer.Y - _scrollDragStartPoint;

        _panY = _scrollDragStartPan -
                delta * maxScroll / thumbTravel;

        UpdateScrollMetrics();
        InvalidateVisual();
    }

    private void UpdateInitialScale()
    {
        if (Bounds.Width <= RulerSize ||
            Bounds.Height <= RulerSize)
        {
            return;
        }

        _baseScale = Math.Min(
            ViewportWidth / DesignCanvasWidth,
            ViewportHeight / DesignCanvasHeight);

        _baseScale = Math.Max(0.1, _baseScale);

        _panX = Math.Max(
            0,
            (ViewportWidth -
             DesignCanvasWidth * _baseScale) / 2);

        _panY = Math.Max(
            0,
            (ViewportHeight -
             DesignCanvasHeight * _baseScale) / 2);

        _hasInitialLayout = true;
    }

    // ========================================================
    // Zoom / Pan
    // ========================================================

    public void ZoomAt(double factor, double viewX, double viewY)
    {
        if (!double.IsFinite(factor) || factor <= 0)
            return;

        var world = ViewToWorld(viewX, viewY);

        double oldZoom = _zoom;

        _zoom = Math.Clamp(
            _zoom * factor,
            MinZoom,
            MaxZoom);

        if (Math.Abs(oldZoom - _zoom) < 0.000001)
            return;

        _panX = viewX -
                Bounds.X -
                RulerSize -
                world.X * ActualScale;

        _panY = viewY -
                Bounds.Y -
                RulerSize -
                world.Y * ActualScale;

        UpdateScrollMetrics();
        InvalidateVisual();
    }

    public void ZoomBy(double factor)
    {
        ZoomAt(
            factor,
            Bounds.X + Bounds.Width / 2,
            Bounds.Y + Bounds.Height / 2);
    }

    public void ResetZoom()
    {
        _zoom = 1;

        UpdateInitialScale();
        UpdateScrollMetrics();

        InvalidateVisual();
    }

    public void PanBy(double dx, double dy)
    {
        _panX += dx;
        _panY += dy;

        UpdateScrollMetrics();
        InvalidateVisual();
    }

    // ========================================================
    // Shape Creation
    // ========================================================

    private bool CanDraw =>
        _currentLayerIndex >= 0 &&
        _currentLayerIndex < _layers.Count &&
        !CurrentLayer.IsLocked;

    private void AddShape(PrototypeShape shape)
    {
        if (!CanDraw)
            return;

        // 所有新图形在加入画布前进行一次边界检查。
        ClampShapeCoordinates(shape);

        CurrentLayer.Shapes.Add(shape);

        UpdateScrollMetrics();

        ShapeCreated?.Invoke(shape);
        DataChanged?.Invoke();

        InvalidateVisual();
    }

    public PrototypeShape? AddRectangle(
        double x,
        double y,
        double width,
        double height)
    {
        if (!CanDraw || width == 0 || height == 0)
            return null;

        var shape = new PrototypeShape
        {
            Type = PrototypeShapeType.Rectangle,
            X1 = Math.Max(0, x),
            Y1 = Math.Max(0, y),
            X2 = Math.Max(0, x + width),
            Y2 = Math.Max(0, y + height)
        };

        if (shape.Width <= 0 || shape.Height <= 0)
            return null;

        AddShape(shape);
        return shape;
    }

    public PrototypeShape? AddLine(
        double x1,
        double y1,
        double x2,
        double y2)
    {
        if (!CanDraw)
            return null;

        var shape = new PrototypeShape
        {
            Type = PrototypeShapeType.Line,
            X1 = Math.Max(0, x1),
            Y1 = Math.Max(0, y1),
            X2 = Math.Max(0, x2),
            Y2 = Math.Max(0, y2)
        };

        AddShape(shape);
        return shape;
    }

    public PrototypeShape? AddEllipse(
        double x,
        double y,
        double width,
        double height)
    {
        if (!CanDraw || width == 0 || height == 0)
            return null;

        var shape = new PrototypeShape
        {
            Type = PrototypeShapeType.Ellipse,
            X1 = Math.Max(0, x),
            Y1 = Math.Max(0, y),
            X2 = Math.Max(0, x + width),
            Y2 = Math.Max(0, y + height)
        };

        if (shape.Width <= 0 || shape.Height <= 0)
            return null;

        AddShape(shape);
        return shape;
    }

    public PrototypeShape? AddTextBox(
        double x,
        double y,
        double width,
        double height,
        string text = "文本")
    {
        if (!CanDraw || width == 0 || height == 0)
            return null;

        var shape = new PrototypeShape
        {
            Type = PrototypeShapeType.Text,
            X1 = Math.Max(0, x),
            Y1 = Math.Max(0, y),
            X2 = Math.Max(0, x + width),
            Y2 = Math.Max(0, y + height),
            Text = text
        };

        if (shape.Width <= 0 || shape.Height <= 0)
            return null;

        AddShape(shape);
        return shape;
    }

    public PrototypeShape? AddImageBox(
        double x,
        double y,
        double width,
        double height)
    {
        if (!CanDraw || width == 0 || height == 0)
            return null;

        var shape = new PrototypeShape
        {
            Type = PrototypeShapeType.Image,
            X1 = Math.Max(0, x),
            Y1 = Math.Max(0, y),
            X2 = Math.Max(0, x + width),
            Y2 = Math.Max(0, y + height)
        };

        if (shape.Width <= 0 || shape.Height <= 0)
            return null;

        AddShape(shape);
        return shape;
    }

    public void SetTextToSelected(string text)
    {
        foreach (var shape in _selectedShapes)
        {
            if (shape.Type == PrototypeShapeType.Text)
                shape.Text = text;
        }

        DataChanged?.Invoke();
        InvalidateVisual();
    }

    public void SetImageToSelected(
        IImageSource imageSource,
        double imageWidth,
        double imageHeight,
        bool keepAspectRatio = true)
    {
        ArgumentNullException.ThrowIfNull(imageSource);

        foreach (var shape in _selectedShapes)
        {
            if (shape.Type != PrototypeShapeType.Image)
                continue;

            shape.KeepImageAspectRatio = keepAspectRatio;
            shape.SetImage(imageSource, imageWidth, imageHeight);

            ClampShapeCoordinates(shape);
        }

        UpdateScrollMetrics();
        DataChanged?.Invoke();
        InvalidateVisual();
    }

    // ========================================================
    // Path Drawing
    // ========================================================

    public void StartPathDrawing()
    {
        SetMode(PrototypeBoardMode.DrawPath);
    }

    public void CancelPathDrawing()
    {
        _draftPath.Clear();
        _isDrawingPath = false;

        InvalidateVisual();
    }

    public void UndoPathPoint()
    {
        if (_draftPath.Count > 0)
            _draftPath.RemoveAt(_draftPath.Count - 1);

        InvalidateVisual();
    }

    /// <summary>
    /// 判断鼠标是否进入路径起点的闭合提示范围。
    /// 使用屏幕坐标计算，确保不同缩放比例下容差一致。
    /// </summary>
    private bool IsPathCloseHover()
    {
        if (Mode != PrototypeBoardMode.DrawPath ||
            _draftPath.Count < 3)
        {
            return false;
        }

        var first = _draftPath[0];

        var startView = WorldToView(first.X, first.Y);
        var mouseView = WorldToView(
            _mouseWorldPoint.X,
            _mouseWorldPoint.Y);

        return Distance(
            startView.X,
            startView.Y,
            mouseView.X,
            mouseView.Y) <= PathCloseTolerance;
    }

    private void AddPathPoint(PrototypePoint point)
    {
        if (!CanDraw)
            return;

        // 路径点也不能进入负坐标区域。
        point = ClampWorldPoint(point.X, point.Y);

        if (_draftPath.Count >= 3)
        {
            // 点击起始点才真正闭合。
            // 鼠标悬停只负责显示提示圆圈。
            var first = _draftPath[0];

            double distance = Distance(
                point.X,
                point.Y,
                first.X,
                first.Y);

            if (distance * ActualScale <= PathCloseTolerance)
            {
                FinishPath();
                return;
            }
        }

        _draftPath.Add(point.Clone());

        InvalidateVisual();
    }

    public void FinishPath()
    {
        if (_draftPath.Count < 2)
        {
            _draftPath.Clear();
            InvalidateVisual();
            return;
        }

        var shape = new PrototypeShape
        {
            Type = PrototypeShapeType.Path,
            IsClosed = true,
            StrokeColor = Color.FromRgb(40, 180, 90)
        };

        foreach (var point in _draftPath)
        {
            shape.Points.Add(
                ClampWorldPoint(point.X, point.Y));
        }

        shape.X1 = shape.Points.Min(p => p.X);
        shape.Y1 = shape.Points.Min(p => p.Y);
        shape.X2 = shape.Points.Max(p => p.X);
        shape.Y2 = shape.Points.Max(p => p.Y);

        AddShape(shape);

        _draftPath.Clear();

        InvalidateVisual();
    }

    // ========================================================
    // Selection
    // ========================================================

    public void ClearSelection()
    {
        foreach (var shape in _selectedShapes)
            shape.IsSelected = false;

        _selectedShapes.Clear();

        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void DeleteSelected()
    {
        if (_selectedShapes.Count == 0)
            return;

        foreach (var layer in _layers)
            layer.Shapes.RemoveAll(x => _selectedShapes.Contains(x));

        _selectedShapes.Clear();

        UpdateScrollMetrics();

        SelectionChanged?.Invoke();
        DataChanged?.Invoke();

        InvalidateVisual();
    }

    public void Clear()
    {
        foreach (var layer in _layers)
            layer.Shapes.Clear();

        _draftPath.Clear();
        _selectedShapes.Clear();

        UpdateScrollMetrics();

        SelectionChanged?.Invoke();
        DataChanged?.Invoke();

        InvalidateVisual();
    }

    private void SelectShape(
        PrototypeShape? shape,
        bool additive)
    {
        if (!additive)
        {
            foreach (var old in _selectedShapes)
                old.IsSelected = false;

            _selectedShapes.Clear();
        }

        if (shape != null)
        {
            if (additive && _selectedShapes.Contains(shape))
            {
                _selectedShapes.Remove(shape);
                shape.IsSelected = false;
            }
            else
            {
                _selectedShapes.Add(shape);
                shape.IsSelected = true;
                ShapeSelected?.Invoke(shape);
            }
        }

        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    private PrototypeShape? HitTestShape(
        double worldX,
        double worldY)
    {
        for (int layerIndex = _layers.Count - 1;
             layerIndex >= 0;
             layerIndex--)
        {
            var layer = _layers[layerIndex];

            if (!layer.IsVisible)
                continue;

            for (int i = layer.Shapes.Count - 1; i >= 0; i--)
            {
                var shape = layer.Shapes[i];

                if (HitTest(shape, worldX, worldY))
                    return shape;
            }
        }

        return null;
    }

    private bool HitTest(
        PrototypeShape shape,
        double x,
        double y)
    {
        double tolerance = HitTolerance / ActualScale;

        switch (shape.Type)
        {
            case PrototypeShapeType.Rectangle:
            case PrototypeShapeType.Text:
            case PrototypeShapeType.Image:
                return x >= shape.Left - tolerance &&
                       x <= shape.Right + tolerance &&
                       y >= shape.Top - tolerance &&
                       y <= shape.Bottom + tolerance;

            case PrototypeShapeType.Ellipse:
                {
                    double rx = Math.Max(0.001, shape.Width / 2);
                    double ry = Math.Max(0.001, shape.Height / 2);

                    double cx = (shape.X1 + shape.X2) / 2;
                    double cy = (shape.Y1 + shape.Y2) / 2;

                    double nx = (x - cx) / (rx + tolerance);
                    double ny = (y - cy) / (ry + tolerance);

                    return nx * nx + ny * ny <= 1.0;
                }

            case PrototypeShapeType.Line:
                return DistanceToSegment(
                    x, y,
                    shape.X1, shape.Y1,
                    shape.X2, shape.Y2) <= tolerance;

            case PrototypeShapeType.Path:
                for (int i = 1; i < shape.Points.Count; i++)
                {
                    var a = shape.Points[i - 1];
                    var b = shape.Points[i];

                    if (DistanceToSegment(
                        x, y, a.X, a.Y, b.X, b.Y) <= tolerance)
                    {
                        return true;
                    }
                }

                if (shape.IsClosed && shape.Points.Count >= 3)
                {
                    var a = shape.Points[^1];
                    var b = shape.Points[0];

                    if (DistanceToSegment(
                        x, y, a.X, a.Y, b.X, b.Y) <= tolerance)
                    {
                        return true;
                    }

                    return PointInPolygon(shape.Points, x, y);
                }

                return false;
        }

        return false;
    }

    private static bool PointInPolygon(
        IReadOnlyList<PrototypePoint> points,
        double x,
        double y)
    {
        bool inside = false;

        for (int i = 0, j = points.Count - 1;
             i < points.Count;
             j = i++)
        {
            var a = points[i];
            var b = points[j];

            bool intersect =
                ((a.Y > y) != (b.Y > y)) &&
                (x < (b.X - a.X) * (y - a.Y) /
                     ((b.Y - a.Y) + 0.000001) + a.X);

            if (intersect)
                inside = !inside;
        }

        return inside;
    }

    // ========================================================
    // Resize
    // ========================================================

    private ResizeCorner HitTestResizeHandle(
        PrototypeShape shape,
        Point pointer)
    {
        var topLeft = WorldToView(shape.Left, shape.Top);
        var topRight = WorldToView(shape.Right, shape.Top);
        var bottomRight = WorldToView(shape.Right, shape.Bottom);
        var bottomLeft = WorldToView(shape.Left, shape.Bottom);

        if (Near(pointer, topLeft))
            return ResizeCorner.TopLeft;

        if (Near(pointer, topRight))
            return ResizeCorner.TopRight;

        if (Near(pointer, bottomRight))
            return ResizeCorner.BottomRight;

        if (Near(pointer, bottomLeft))
            return ResizeCorner.BottomLeft;

        return ResizeCorner.None;
    }

    private bool Near(Point a, Point b)
    {
        return Distance(a.X, a.Y, b.X, b.Y) <= HandleHitRadius;
    }

    private void BeginResize(
        PrototypeShape shape,
        ResizeCorner corner,
        PrototypePoint world)
    {
        _resizingShape = shape;
        _resizeCorner = corner;
        _resizeStartWorld = world.Clone();

        _resizeOriginalTopLeft = new PrototypePoint(
            shape.Left,
            shape.Top);

        _resizeOriginalBottomRight = new PrototypePoint(
            shape.Right,
            shape.Bottom);

        _isResizing = true;
    }

    private void UpdateResize(PrototypePoint world)
    {
        if (!_isResizing || _resizingShape == null)
            return;

        var shape = _resizingShape;

        double dx = world.X - _resizeStartWorld.X;
        double dy = world.Y - _resizeStartWorld.Y;

        double left = _resizeOriginalTopLeft.X;
        double top = _resizeOriginalTopLeft.Y;
        double right = _resizeOriginalBottomRight.X;
        double bottom = _resizeOriginalBottomRight.Y;

        switch (_resizeCorner)
        {
            case ResizeCorner.TopLeft:
                left += dx;
                top += dy;
                break;

            case ResizeCorner.TopRight:
                right += dx;
                top += dy;
                break;

            case ResizeCorner.BottomRight:
                right += dx;
                bottom += dy;
                break;

            case ResizeCorner.BottomLeft:
                left += dx;
                bottom += dy;
                break;
        }

        const double minSize = 2;

        // 左上角不能越过世界坐标 0。
        left = Math.Max(0, left);
        top = Math.Max(0, top);

        if (right - left < minSize)
            right = left + minSize;

        if (bottom - top < minSize)
            bottom = top + minSize;

        shape.X1 = left;
        shape.Y1 = top;
        shape.X2 = right;
        shape.Y2 = bottom;

        UpdateScrollMetrics();
        InvalidateVisual();
    }

    // ========================================================
    // Mouse Input
    // ========================================================

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (!IsEffectivelyEnabled)
            return;

        var pointer = GetAbsolutePointer(e);

        if (e.Button == MouseButton.Right)
        {
            if (Mode == PrototypeBoardMode.DrawPath)
            {
                UndoPathPoint();
                e.Handled = true;
            }

            return;
        }

        if (e.Button != MouseButton.Left)
            return;

        Focus();

        _isMouseDown = true;
        _shiftPressed = e.Modifiers.HasFlag(ModifierKeys.Shift);
        _mouseDownPoint = pointer;
        _lastMousePoint = pointer;

        if (FindVisualRoot() is Window window)
            window.CaptureMouse(this);

        UpdateScrollMetrics();

        if (_showHorizontalScrollbar)
        {
            var horizontal = GetHorizontalScrollbarGeometry();

            if (IsPointInsideRect(pointer, horizontal.Thumb))
            {
                BeginHorizontalScrollbarDrag(pointer);
                e.Handled = true;
                return;
            }
        }

        if (_showVerticalScrollbar)
        {
            var vertical = GetVerticalScrollbarGeometry();

            if (IsPointInsideRect(pointer, vertical.Thumb))
            {
                BeginVerticalScrollbarDrag(pointer);
                e.Handled = true;
                return;
            }
        }

        if (Mode == PrototypeBoardMode.Move)
        {
            _isPanning = true;
            e.Handled = true;
            return;
        }

        if (!IsInsideViewport(pointer))
            return;

        var world = ViewToWorld(pointer.X, pointer.Y);

        _mouseWorldPoint = world;

        if (Mode == PrototypeBoardMode.DrawPath)
        {
            AddPathPoint(world);
            e.Handled = true;
            return;
        }

        if (CurrentTool != PrototypeDrawTool.Select)
        {
            if (!CanDraw)
                return;

            // 新图形的起点不能进入负坐标区域。
            _isDrawingShape = true;

            _drawStart = ClampWorldPoint(
                world.X,
                world.Y);

            _drawCurrent = _drawStart.Clone();

            e.Handled = true;
            InvalidateVisual();

            return;
        }

        if (_selectedShapes.Count == 1)
        {
            var selected = _selectedShapes.First();

            if (!selected.IsLocked &&
                !_layers.Any(l =>
                    l.IsLocked &&
                    l.Shapes.Contains(selected)))
            {
                var corner = HitTestResizeHandle(
                    selected,
                    pointer);

                if (corner != ResizeCorner.None)
                {
                    BeginResize(selected, corner, world);
                    e.Handled = true;
                    return;
                }
            }
        }

        var hitShape = HitTestShape(world.X, world.Y);

        bool additive = e.Modifiers.HasFlag(ModifierKeys.Shift);

        if (hitShape != null)
        {
            if (!additive && !_selectedShapes.Contains(hitShape))
                SelectShape(hitShape, false);
            else if (additive)
                SelectShape(hitShape, true);

            bool isLayerLocked = _layers.Any(
                l => l.IsLocked && l.Shapes.Contains(hitShape));

            if (_selectedShapes.Contains(hitShape) &&
                !hitShape.IsLocked &&
                !isLayerLocked)
            {
                _isDraggingShapes = true;
                _dragLastWorld = world.Clone();
            }

            e.Handled = true;
            InvalidateVisual();

            return;
        }

        if (!additive)
            ClearSelection();

        _isSelecting = true;
        e.Handled = true;

        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        var pointer = GetAbsolutePointer(e);

        if (_isDraggingHorizontalScrollbar)
        {
            UpdateHorizontalScrollbarDrag(pointer);
            e.Handled = true;
            return;
        }

        if (_isDraggingVerticalScrollbar)
        {
            UpdateVerticalScrollbarDrag(pointer);
            e.Handled = true;
            return;
        }

        if (_isSelecting)
            _lastMousePoint = pointer;

        if (IsInsideViewport(pointer))
        {
            var world = ViewToWorld(pointer.X, pointer.Y);

            _mouseWorldPoint = world;

            WorldMouseMoved?.Invoke(world.X, world.Y);

            if (Mode == PrototypeBoardMode.DrawPath &&
                _draftPath.Count > 0)
            {
                // 这里会刷新闭合提示圆圈。
                InvalidateVisual();
            }
        }

        if (_isPanning)
        {
            double dx = pointer.X - _lastMousePoint.X;
            double dy = pointer.Y - _lastMousePoint.Y;

            _panX += dx;
            _panY += dy;

            _lastMousePoint = pointer;

            // 移动画布也必须受到世界坐标边界限制。
            UpdateScrollMetrics();

            InvalidateVisual();
            e.Handled = true;

            return;
        }

        if (_isResizing)
        {
            var world = ViewToWorld(pointer.X, pointer.Y);

            UpdateResize(world);

            e.Handled = true;
            return;
        }

        if (_isDraggingShapes)
        {
            var world = ViewToWorld(pointer.X, pointer.Y);

            double dx = world.X - _dragLastWorld.X;
            double dy = world.Y - _dragLastWorld.Y;

            // 多选时统一计算所有可移动图形的最小坐标。
            // 这样不会因为某一个图形碰到边界而破坏相对位置。
            double minLeft = double.MaxValue;
            double minTop = double.MaxValue;

            foreach (var shape in _selectedShapes)
            {
                if (shape.IsLocked)
                    continue;

                minLeft = Math.Min(minLeft, shape.Left);
                minTop = Math.Min(minTop, shape.Top);

                if (shape.Type == PrototypeShapeType.Path)
                {
                    foreach (var point in shape.Points)
                    {
                        minLeft = Math.Min(minLeft, point.X);
                        minTop = Math.Min(minTop, point.Y);
                    }
                }
            }

            if (minLeft != double.MaxValue && dx < 0)
                dx = Math.Max(dx, -minLeft);

            if (minTop != double.MaxValue && dy < 0)
                dy = Math.Max(dy, -minTop);

            foreach (var shape in _selectedShapes)
            {
                if (!shape.IsLocked)
                    shape.Move(dx, dy);
            }

            // 即使鼠标继续越过边界，也更新鼠标基准位置。
            // 避免鼠标反向移动时图形产生突然跳跃。
            _dragLastWorld = world;

            UpdateScrollMetrics();
            InvalidateVisual();

            e.Handled = true;
            return;
        }

        if (_isDrawingShape)
        {
            var world = ViewToWorld(pointer.X, pointer.Y);

            _drawCurrent = ClampWorldPoint(
                world.X,
                world.Y);

            InvalidateVisual();

            e.Handled = true;
            return;
        }

        if (_isSelecting && _isMouseDown)
        {
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (e.Button != MouseButton.Left)
            return;

        var pointer = GetAbsolutePointer(e);

        if (_isDrawingShape)
        {
            var world = ViewToWorld(pointer.X, pointer.Y);

            var end = ClampWorldPoint(
                world.X,
                world.Y);

            double left = Math.Min(_drawStart.X, end.X);
            double top = Math.Min(_drawStart.Y, end.Y);
            double width = Math.Abs(end.X - _drawStart.X);
            double height = Math.Abs(end.Y - _drawStart.Y);

            switch (CurrentTool)
            {
                case PrototypeDrawTool.Line:
                    AddLine(
                        _drawStart.X,
                        _drawStart.Y,
                        end.X,
                        end.Y);
                    break;

                case PrototypeDrawTool.Rectangle:
                    AddRectangle(left, top, width, height);
                    break;

                case PrototypeDrawTool.Ellipse:
                    AddEllipse(left, top, width, height);
                    break;

                case PrototypeDrawTool.Text:
                    AddTextBox(left, top, width, height);
                    break;

                case PrototypeDrawTool.Image:
                    AddImageBox(left, top, width, height);
                    break;
            }
        }

        if (_isSelecting)
        {
            var end = ViewToWorld(pointer.X, pointer.Y);

            var start = ViewToWorld(
                _mouseDownPoint.X,
                _mouseDownPoint.Y);

            double left = Math.Min(start.X, end.X);
            double top = Math.Min(start.Y, end.Y);
            double right = Math.Max(start.X, end.X);
            double bottom = Math.Max(start.Y, end.Y);

            if (Distance(
                _mouseDownPoint.X,
                _mouseDownPoint.Y,
                pointer.X,
                pointer.Y) > 4)
            {
                bool additive = _shiftPressed;

                if (!additive)
                    ClearSelection();

                foreach (var layer in _layers)
                {
                    if (!layer.IsVisible || layer.IsLocked)
                        continue;

                    foreach (var shape in layer.Shapes)
                    {
                        if (shape.Right >= left &&
                            shape.Left <= right &&
                            shape.Bottom >= top &&
                            shape.Top <= bottom)
                        {
                            if (_selectedShapes.Add(shape))
                                shape.IsSelected = true;
                        }
                    }
                }

                SelectionChanged?.Invoke();
            }
        }

        _isMouseDown = false;
        _isPanning = false;
        _isDraggingShapes = false;
        _isResizing = false;
        _isSelecting = false;
        _isDrawingShape = false;

        _isDraggingHorizontalScrollbar = false;
        _isDraggingVerticalScrollbar = false;

        _resizingShape = null;
        _resizeCorner = ResizeCorner.None;

        if (FindVisualRoot() is Window window)
            window.ReleaseMouseCapture();

        // 拖动结束后重新计算内容范围和滚动边界。
        // 如果图形回到了初始画布范围，pan 会被正确复位。
        UpdateScrollMetrics();

        DataChanged?.Invoke();

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);

        if (!IsEffectivelyEnabled || e.Delta.Y == 0)
            return;

        if (!e.Modifiers.HasFlag(ModifierKeys.Control))
            return;

        var local = e.GetPosition(this);

        double factor = e.Delta.Y > 0
            ? 1.1
            : 1.0 / 1.1;

        ZoomAt(
            factor,
            Bounds.X + local.X,
            Bounds.Y + local.Y);

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (!IsEffectivelyEnabled)
            return;

        if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelPathDrawing();
            SetMode(PrototypeBoardMode.Select);
            e.Handled = true;
        }
    }

    // ========================================================
    // Rendering
    // ========================================================

    protected override void OnRender(IGraphicsContext context)
    {
        var bounds = GetSnappedBorderBounds(Bounds);

        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (!_hasInitialLayout)
            UpdateInitialScale();

        UpdateScrollMetrics();

        DrawBackgroundAndBorder(
            context,
            bounds,
            CanvasBackground,
            Theme.Palette.ControlBorder,
            1,
            0);

        context.Save();

        try
        {
            var viewport = new Rect(
                bounds.X + RulerSize,
                bounds.Y + RulerSize,
                ViewportWidth,
                ViewportHeight);

            context.SetClip(viewport);

            DrawGrid(context, viewport);
            DrawMarquee(context);
            DrawAllShapes(context);
            DrawPathPreview(context);
            DrawShapePreview(context);
            DrawSelection(context);
        }
        finally
        {
            context.Restore();
        }

        DrawRulers(context, bounds);
        DrawScrollbars(context);
    }

    // ========================================================
    // Grid
    // ========================================================

    private void DrawGrid(
        IGraphicsContext context,
        Rect viewport)
    {
        context.FillRectangle(viewport, CanvasBackground);

        double scale = ActualScale;

        double minorStep = MinorGridUnit * scale;
        double majorStep = GridUnit * scale;

        if (minorStep < 4)
            return;

        double startX =
            Bounds.X + RulerSize + _panX;

        double startY =
            Bounds.Y + RulerSize + _panY;

        double left = viewport.X;
        double top = viewport.Y;
        double right = viewport.Right;
        double bottom = viewport.Bottom;

        double firstX = startX +
            Math.Floor((left - startX) / minorStep) * minorStep;

        double firstY = startY +
            Math.Floor((top - startY) / minorStep) * minorStep;

        for (double x = firstX; x <= right; x += minorStep)
        {
            double worldX = (x - startX) / scale;

            // 不绘制世界坐标负数区域的网格。
            if (worldX < -0.001)
                continue;

            bool major = Math.Abs(
                (x - startX) / majorStep -
                Math.Round((x - startX) / majorStep)) < 0.001;

            context.DrawLine(
                new Point(x, top),
                new Point(x, bottom),
                major
                    ? Color.FromRgb(195, 200, 208)
                    : GridColor,
                major ? 1.0 : 0.5);
        }

        for (double y = firstY; y <= bottom; y += minorStep)
        {
            double worldY = (y - startY) / scale;

            if (worldY < -0.001)
                continue;

            bool major = Math.Abs(
                (y - startY) / majorStep -
                Math.Round((y - startY) / majorStep)) < 0.001;

            context.DrawLine(
                new Point(left, y),
                new Point(right, y),
                major
                    ? Color.FromRgb(195, 200, 208)
                    : GridColor,
                major ? 1.0 : 0.5);
        }
    }

    // ========================================================
    // Rulers
    // ========================================================

    private void DrawRulers(
        IGraphicsContext context,
        Rect bounds)
    {
        var topRuler = new Rect(
            bounds.X,
            bounds.Y,
            bounds.Width,
            RulerSize);

        var leftRuler = new Rect(
            bounds.X,
            bounds.Y + RulerSize,
            RulerSize,
            Math.Max(0, bounds.Height - RulerSize));

        context.FillRectangle(topRuler, RulerBackground);
        context.FillRectangle(leftRuler, RulerBackground);

        var borderColor = Color.FromRgb(180, 185, 192);
        var textColor = Color.FromRgb(80, 85, 95);

        context.DrawLine(
            new Point(bounds.X, bounds.Y + RulerSize),
            new Point(bounds.Right, bounds.Y + RulerSize),
            borderColor,
            1);

        context.DrawLine(
            new Point(bounds.X + RulerSize, bounds.Y),
            new Point(bounds.X + RulerSize, bounds.Bottom),
            borderColor,
            1);

        context.FillRectangle(
            new Rect(bounds.X, bounds.Y, RulerSize, RulerSize),
            Color.FromRgb(235, 237, 241));

        double step = GridUnit * ActualScale;

        if (step < 12)
            return;

        double originX =
            bounds.X + RulerSize + _panX;

        double originY =
            bounds.Y + RulerSize + _panY;

        double firstX = originX +
            Math.Floor(
                (bounds.X + RulerSize - originX) / step) * step;

        for (double x = firstX; x < bounds.Right; x += step)
        {
            double worldX = (x - originX) / ActualScale;

            // 标尺不显示负刻度。
            if (worldX < -0.001)
                continue;

            context.DrawLine(
                new Point(x, bounds.Y + RulerSize - 7),
                new Point(x, bounds.Y + RulerSize),
                borderColor,
                1);

            DrawEngineText(
                context,
                Math.Round(worldX).ToString(),
                new Rect(
                    x + 2,
                    bounds.Y + 1,
                    48,
                    RulerSize - 2),
                textColor,
                TextAlignment.Left,
                TextAlignment.Center,
                TextWrapping.NoWrap);
        }

        double firstY = originY +
            Math.Floor(
                (bounds.Y + RulerSize - originY) / step) * step;

        for (double y = firstY; y < bounds.Bottom; y += step)
        {
            double worldY = (y - originY) / ActualScale;

            if (worldY < -0.001)
                continue;

            context.DrawLine(
                new Point(bounds.X + RulerSize - 7, y),
                new Point(bounds.X + RulerSize, y),
                borderColor,
                1);

            DrawEngineText(
                context,
                Math.Round(worldY).ToString(),
                new Rect(
                    bounds.X + 1,
                    y + 1,
                    RulerSize - 2,
                    40),
                textColor,
                TextAlignment.Left,
                TextAlignment.Center,
                TextWrapping.NoWrap);
        }
    }

    // ========================================================
    // Shape Rendering
    // ========================================================

    private void DrawAllShapes(IGraphicsContext context)
    {
        foreach (var layer in _layers)
        {
            if (!layer.IsVisible)
                continue;

            foreach (var shape in layer.Shapes)
            {
                Color color = shape.IsSelected
                    ? SelectedColor
                    : shape.StrokeColor ?? layer.Color;

                DrawShape(context, shape, color);
            }
        }
    }

    private void DrawShape(
        IGraphicsContext context,
        PrototypeShape shape,
        Color color)
    {
        switch (shape.Type)
        {
            case PrototypeShapeType.Line:
                {
                    var a = WorldToView(shape.X1, shape.Y1);
                    var b = WorldToView(shape.X2, shape.Y2);

                    context.DrawLine(a, b, color, LineWidth);
                    break;
                }

            case PrototypeShapeType.Rectangle:
                DrawRectangle(
                    context,
                    shape.Left,
                    shape.Top,
                    shape.Right,
                    shape.Bottom,
                    color,
                    LineWidth);
                break;

            case PrototypeShapeType.Ellipse:
                DrawEllipse(
                    context,
                    shape.Left,
                    shape.Top,
                    shape.Right,
                    shape.Bottom,
                    color,
                    LineWidth);
                break;

            case PrototypeShapeType.Path:
                DrawPath(
                    context,
                    shape.Points,
                    shape.IsClosed,
                    color);
                break;

            case PrototypeShapeType.Text:
                DrawTextShape(context, shape, color);
                break;

            case PrototypeShapeType.Image:
                DrawImageShape(context, shape, color);
                break;
        }
    }

    private void DrawRectangle(
        IGraphicsContext context,
        double left,
        double top,
        double right,
        double bottom,
        Color color,
        double thickness)
    {
        var p1 = WorldToView(left, top);
        var p2 = WorldToView(right, top);
        var p3 = WorldToView(right, bottom);
        var p4 = WorldToView(left, bottom);

        context.DrawLine(p1, p2, color, thickness);
        context.DrawLine(p2, p3, color, thickness);
        context.DrawLine(p3, p4, color, thickness);
        context.DrawLine(p4, p1, color, thickness);
    }

    private void DrawEllipse(
        IGraphicsContext context,
        double left,
        double top,
        double right,
        double bottom,
        Color color,
        double thickness)
    {
        double cx = (left + right) / 2;
        double cy = (top + bottom) / 2;
        double rx = Math.Abs(right - left) / 2;
        double ry = Math.Abs(bottom - top) / 2;

        const int segments = 64;

        Point? previous = null;

        for (int i = 0; i <= segments; i++)
        {
            double angle = Math.PI * 2 * i / segments;

            double x = cx + Math.Cos(angle) * rx;
            double y = cy + Math.Sin(angle) * ry;

            var current = WorldToView(x, y);

            if (previous.HasValue)
            {
                context.DrawLine(
                    previous.Value,
                    current,
                    color,
                    thickness);
            }

            previous = current;
        }
    }

    private void DrawPath(
        IGraphicsContext context,
        IReadOnlyList<PrototypePoint> points,
        bool closed,
        Color color)
    {
        if (points.Count == 0)
            return;

        for (int i = 1; i < points.Count; i++)
        {
            context.DrawLine(
                WorldToView(points[i - 1].X, points[i - 1].Y),
                WorldToView(points[i].X, points[i].Y),
                color,
                LineWidth);
        }

        if (closed && points.Count >= 3)
        {
            context.DrawLine(
                WorldToView(points[^1].X, points[^1].Y),
                WorldToView(points[0].X, points[0].Y),
                color,
                LineWidth);
        }

        foreach (var point in points)
        {
            var p = WorldToView(point.X, point.Y);

            context.DrawLine(
                new Point(p.X - 3, p.Y),
                new Point(p.X + 3, p.Y),
                color,
                1.5);

            context.DrawLine(
                new Point(p.X, p.Y - 3),
                new Point(p.X, p.Y + 3),
                color,
                1.5);
        }
    }

    private void DrawTextShape(
        IGraphicsContext context,
        PrototypeShape shape,
        Color borderColor)
    {
        var topLeft = WorldToView(shape.Left, shape.Top);
        var bottomRight = WorldToView(shape.Right, shape.Bottom);

        var rect = new Rect(
            topLeft.X,
            topLeft.Y,
            Math.Max(1, bottomRight.X - topLeft.X),
            Math.Max(1, bottomRight.Y - topLeft.Y));

        DrawRectangle(
            context,
            shape.Left,
            shape.Top,
            shape.Right,
            shape.Bottom,
            borderColor,
            1);

        DrawEngineText(
            context,
            shape.Text,
            rect,
            shape.TextColor,
            TextAlignment.Center,
            TextAlignment.Center,
            TextWrapping.Wrap);
    }

    private void DrawImageShape(
        IGraphicsContext context,
        PrototypeShape shape,
        Color borderColor)
    {
        if (shape.ImageSource != null)
        {
            shape.RenderImage ??=
                shape.ImageSource.CreateImage(GetGraphicsFactory());
        }

        if (shape.RenderImage != null &&
            shape.ImageWidth > 0 &&
            shape.ImageHeight > 0)
        {
            double left = shape.Left;
            double top = shape.Top;
            double right = shape.Right;
            double bottom = shape.Bottom;

            if (shape.KeepImageAspectRatio)
            {
                double imageRatio =
                    shape.ImageWidth / shape.ImageHeight;

                double rectRatio =
                    Math.Max(0.001, shape.Width) /
                    Math.Max(0.001, shape.Height);

                if (imageRatio > rectRatio)
                {
                    double newHeight = shape.Width / imageRatio;
                    double centerY = (top + bottom) / 2;

                    top = centerY - newHeight / 2;
                    bottom = centerY + newHeight / 2;
                }
                else
                {
                    double newWidth = shape.Height * imageRatio;
                    double centerX = (left + right) / 2;

                    left = centerX - newWidth / 2;
                    right = centerX + newWidth / 2;
                }
            }

            var p1 = WorldToView(left, top);
            var p2 = WorldToView(right, bottom);

            var image = shape.RenderImage;

            context.DrawImageOriented(
                image,
                ImageOrientation.Normal,
                image.PixelWidth,
                image.PixelHeight,
                new Rect(
                    0,
                    0,
                    image.PixelWidth,
                    image.PixelHeight),
                new Rect(
                    p1.X,
                    p1.Y,
                    p2.X - p1.X,
                    p2.Y - p1.Y));
        }
        else
        {
            DrawRectangle(
                context,
                shape.Left,
                shape.Top,
                shape.Right,
                shape.Bottom,
                Color.FromRgb(150, 155, 165),
                1);
        }

        DrawRectangle(
            context,
            shape.Left,
            shape.Top,
            shape.Right,
            shape.Bottom,
            borderColor,
            1);
    }

    // ========================================================
    // Preview
    // ========================================================

    private void DrawShapePreview(IGraphicsContext context)
    {
        if (!_isDrawingShape)
            return;

        double left = Math.Min(_drawStart.X, _drawCurrent.X);
        double top = Math.Min(_drawStart.Y, _drawCurrent.Y);
        double right = Math.Max(_drawStart.X, _drawCurrent.X);
        double bottom = Math.Max(_drawStart.Y, _drawCurrent.Y);

        var color = CurrentLayer.Color;

        switch (CurrentTool)
        {
            case PrototypeDrawTool.Line:
                {
                    context.DrawLine(
                        WorldToView(_drawStart.X, _drawStart.Y),
                        WorldToView(_drawCurrent.X, _drawCurrent.Y),
                        color,
                        LineWidth);

                    break;
                }

            case PrototypeDrawTool.Rectangle:
                DrawRectangle(
                    context,
                    left,
                    top,
                    right,
                    bottom,
                    color,
                    LineWidth);
                break;

            case PrototypeDrawTool.Ellipse:
                DrawEllipse(
                    context,
                    left,
                    top,
                    right,
                    bottom,
                    color,
                    LineWidth);
                break;

            case PrototypeDrawTool.Text:
                DrawRectangle(
                    context,
                    left,
                    top,
                    right,
                    bottom,
                    color,
                    1);

                var p1 = WorldToView(left, top);
                var p2 = WorldToView(right, bottom);

                DrawEngineText(
                    context,
                    "文本",
                    new Rect(
                        p1.X,
                        p1.Y,
                        Math.Max(1, p2.X - p1.X),
                        Math.Max(1, p2.Y - p1.Y)),
                    Color.FromRgb(100, 100, 100),
                    TextAlignment.Center,
                    TextAlignment.Center,
                    TextWrapping.NoWrap);

                break;

            case PrototypeDrawTool.Image:
                DrawRectangle(
                    context,
                    left,
                    top,
                    right,
                    bottom,
                    color,
                    1);
                break;
        }
    }

    private void DrawPathPreview(IGraphicsContext context)
    {
        if (Mode != PrototypeBoardMode.DrawPath ||
            _draftPath.Count == 0)
        {
            return;
        }

        var pathColor = Color.FromRgb(230, 70, 60);

        // 已经确定的路径线段。
        DrawPath(
            context,
            _draftPath,
            false,
            pathColor);

        // 最后一个点到鼠标当前位置的实时预览线。
        var last = _draftPath[^1];

        context.DrawLine(
            WorldToView(last.X, last.Y),
            WorldToView(
                _mouseWorldPoint.X,
                _mouseWorldPoint.Y),
            pathColor,
            1.5);

        // 鼠标靠近路径起点时绘制闭合提示圆圈。
        // 这里只绘制提示，不会自动闭合路径。
        if (IsPathCloseHover())
        {
            var first = _draftPath[0];

            var center = WorldToView(
                first.X,
                first.Y);

            // 半径使用屏幕像素，换算成世界坐标。
            double radius = 8 / ActualScale;

            DrawEllipse(
                context,
                first.X - radius,
                first.Y - radius,
                first.X + radius,
                first.Y + radius,
                Color.FromRgb(40, 180, 90),
                2);

            // 在圆圈中心补一个小十字提示。
            context.DrawLine(
                new Point(center.X - 3, center.Y),
                new Point(center.X + 3, center.Y),
                Color.FromRgb(40, 180, 90),
                1.5);

            context.DrawLine(
                new Point(center.X, center.Y - 3),
                new Point(center.X, center.Y + 3),
                Color.FromRgb(40, 180, 90),
                1.5);
        }
    }

    // ========================================================
    // Selection Rendering
    // ========================================================

    private void DrawSelection(IGraphicsContext context)
    {
        if (_selectedShapes.Count == 0)
            return;

        double left = _selectedShapes.Min(x => x.Left);
        double top = _selectedShapes.Min(x => x.Top);
        double right = _selectedShapes.Max(x => x.Right);
        double bottom = _selectedShapes.Max(x => x.Bottom);

        DrawRectangle(
            context,
            left - 5,
            top - 5,
            right + 5,
            bottom + 5,
            SelectedColor,
            1);

        if (_selectedShapes.Count != 1)
            return;

        var shape = _selectedShapes.First();

        var points = new[]
        {
            WorldToView(shape.Left, shape.Top),
            WorldToView(shape.Right, shape.Top),
            WorldToView(shape.Right, shape.Bottom),
            WorldToView(shape.Left, shape.Bottom)
        };

        foreach (var point in points)
            DrawHandle(context, point);
    }

    private void DrawHandle(
        IGraphicsContext context,
        Point center)
    {
        var rect = new Rect(
            center.X - HandleSize / 2,
            center.Y - HandleSize / 2,
            HandleSize,
            HandleSize);

        context.FillRectangle(
            rect,
            Color.FromRgb(255, 255, 255));

        context.DrawLine(
            new Point(rect.X, rect.Y),
            new Point(rect.Right, rect.Y),
            SelectedColor,
            1.5);

        context.DrawLine(
            new Point(rect.Right, rect.Y),
            new Point(rect.Right, rect.Bottom),
            SelectedColor,
            1.5);

        context.DrawLine(
            new Point(rect.Right, rect.Bottom),
            new Point(rect.X, rect.Bottom),
            SelectedColor,
            1.5);

        context.DrawLine(
            new Point(rect.X, rect.Bottom),
            new Point(rect.X, rect.Y),
            SelectedColor,
            1.5);
    }

    private void DrawMarquee(IGraphicsContext context)
    {
        if (!_isSelecting || !_isMouseDown)
            return;

        double left = Math.Min(
            _mouseDownPoint.X,
            _lastMousePoint.X);

        double top = Math.Min(
            _mouseDownPoint.Y,
            _lastMousePoint.Y);

        double right = Math.Max(
            _mouseDownPoint.X,
            _lastMousePoint.X);

        double bottom = Math.Max(
            _mouseDownPoint.Y,
            _lastMousePoint.Y);

        if (right - left < 1 || bottom - top < 1)
            return;

        var rect = new Rect(
            left,
            top,
            right - left,
            bottom - top);

        Color color = SelectedColor;

        context.DrawLine(
            new Point(rect.X, rect.Y),
            new Point(rect.Right, rect.Y),
            color,
            1.5);

        context.DrawLine(
            new Point(rect.Right, rect.Y),
            new Point(rect.Right, rect.Bottom),
            color,
            1.5);

        context.DrawLine(
            new Point(rect.Right, rect.Bottom),
            new Point(rect.X, rect.Bottom),
            color,
            1.5);

        context.DrawLine(
            new Point(rect.X, rect.Bottom),
            new Point(rect.X, rect.Y),
            color,
            1.5);
    }

    // ========================================================
    // Geometry Helpers
    // ========================================================

    private static double Distance(
        double x1,
        double y1,
        double x2,
        double y2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;

        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistanceToSegment(
        double px,
        double py,
        double x1,
        double y1,
        double x2,
        double y2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;

        double lengthSquared = dx * dx + dy * dy;

        if (lengthSquared < 0.000001)
            return Distance(px, py, x1, y1);

        double t = ((px - x1) * dx + (py - y1) * dy) /
                   lengthSquared;

        t = Math.Clamp(t, 0, 1);

        double nearestX = x1 + t * dx;
        double nearestY = y1 + t * dy;

        return Distance(px, py, nearestX, nearestY);
    }

    // ========================================================
    // Local / Screen Coordinate Helpers
    // ========================================================

    private Point GetLocalPointer(MouseEventArgs e)
    {
        return e.GetPosition(this);
    }

    private Point ScreenToWorld(Point local)
    {
        return new Point(
            (local.X - RulerSize - _panX) / ActualScale,
            (local.Y - RulerSize - _panY) / ActualScale);
    }

    private Point WorldToScreen(Point world)
    {
        return new Point(
            RulerSize + _panX + world.X * ActualScale,
            RulerSize + _panY + world.Y * ActualScale);
    }

    private Point WorldToWindow(Point world)
    {
        var screen = WorldToScreen(world);

        return new Point(
            Bounds.X + screen.X,
            Bounds.Y + screen.Y);
    }

    public bool SetImageToSelected(IImageSource imageSource)
    {
        ArgumentNullException.ThrowIfNull(imageSource);

        var targets = _selectedShapes
            .Where(x => x.Type == PrototypeShapeType.Image)
            .ToArray();

        if (targets.Length == 0)
            return false;

        var image = imageSource.CreateImage(GetGraphicsFactory());

        if (image == null ||
            image.PixelWidth <= 0 ||
            image.PixelHeight <= 0)
        {
            return false;
        }

        foreach (var shape in targets)
        {
            shape.SetImage(
                imageSource,
                image.PixelWidth,
                image.PixelHeight);

            ClampShapeCoordinates(shape);

            // SetImage 会重置 RenderImage，因此在它之后赋值。
            shape.RenderImage = image;
        }

        UpdateScrollMetrics();

        DataChanged?.Invoke();
        InvalidateVisual();

        return true;
    }
}