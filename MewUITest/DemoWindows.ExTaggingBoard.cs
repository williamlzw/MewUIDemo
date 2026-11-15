using System;
using System.IO;
using System.Linq;

using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Resources;

using MewUI.Extended;

namespace MewUIDemo;

static partial class DemoWindows
{
    public static Window CreateExTaggingBoardWindow()
    {
        var window = new Window();

        window.Title("ExTaggingBoard 标注画板");
        window.Resizable(1200, 850);
        window.Padding(10);

        var board = new ExTaggingBoard
        {
            PenColor = Color.FromRgb(0, 255, 0),
            SelectedColor = Color.FromRgb(255, 80, 40),
            CanvasBackground = Color.FromRgb(35, 35, 35),
            LineWidth = 2
        };
        var imageSource = ImageSource.FromFile(
            @"assets/images/3.jpeg"
        );
        
        board.SetBackground(
            imageSource,
            imageSource.PixelWidth,
            imageSource.PixelHeight);

        // --------------------------------------------------------
        // 坐标显示
        // --------------------------------------------------------

        var coordinateLabel = new TextBlock()
            .Text("X: 0    Y: 0");

        board.ImageMouseMoved += (x, y) =>
        {
            coordinateLabel.Text(
                $"X: {(int)x}    Y: {(int)y}");
        };

        // --------------------------------------------------------
        // 选中路径显示
        // --------------------------------------------------------

        var selectedLabel = new TextBlock()
            .Text("当前未选中路径");

        board.PathSelected += index =>
        {
            selectedLabel.Text(
                index >= 0
                    ? $"当前选中路径：{index}"
                    : "当前未选中路径");
        };

        // --------------------------------------------------------
        // 工具栏
        // --------------------------------------------------------

        var toolbar = new StackPanel()
            .Horizontal()
            .Spacing(6)
            .Children(
                new Button()
                    .Content("开始绘图")
                    .OnClick(() =>
                    {
                        board.StartTagging();
                    }),

                new Button()
                    .Content("结束绘图")
                    .OnClick(() =>
                    {
                        board.StopTagging();
                    }),

                new Button()
                    .Content("清空绘图")
                    .OnClick(() =>
                    {
                        board.Clear();
                    }),

                new Button()
                    .Content("删除选中路径")
                    .OnClick(() =>
                    {
                        board.DeleteSelected();
                    }),

                new Button()
                    .Content("读取数据")
                    .OnClick(() =>
                    {
                        var polygons = board.GetData();

                        foreach (var polygon in polygons)
                        {
                            foreach (var point in polygon.Points)
                            {
                                Console.WriteLine(
                                    $"X={point.X:F2}, Y={point.Y:F2}");
                            }
                        }

                        Console.WriteLine(
                            $"多边形数量：{polygons.Count}");
                    }),

                new Button()
                    .Content("设置测试数据")
                    .OnClick(() =>
                    {
                        var testPolygon = new TaggingPolygon(
                            new[]
                            {
                                new TaggingPoint(356, 377),
                                new TaggingPoint(329, 398),
                                new TaggingPoint(331, 419),
                                new TaggingPoint(388, 419),
                                new TaggingPoint(388, 392)
                            });

                        board.SetData(new[]
                        {
                            testPolygon
                        });
                    }),

                new Button()
                    .Content("适应窗口")
                    .OnClick(() =>
                    {
                        board.FitImage();
                    }),

                new Button()
                    .Content("放大")
                    .OnClick(() =>
                    {
                        board.ZoomBy(1.25);
                    }),

                new Button()
                    .Content("缩小")
                    .OnClick(() =>
                    {
                        board.ZoomBy(0.8);
                    })
            );

        // --------------------------------------------------------
        // 状态栏
        // --------------------------------------------------------

        var statusBar = new StackPanel()
            .Horizontal()
            .Spacing(20)
            .Children(
                coordinateLabel,
                selectedLabel
            );

        // --------------------------------------------------------
        // 右侧操作说明
        // --------------------------------------------------------

        var helpText = new TextBlock()
            .Text(
                "操作说明：\n\n" +
                "1. 点击【开始绘图】进入标注模式。\n\n" +
                "2. 在图片上单击左键添加多边形顶点。\n\n" +
                "3. 添加三个或更多顶点后，点击起点附近闭合多边形。\n\n" +
                "4. 绘制过程中按鼠标右键撤销最后一个顶点。\n\n" +
                "5. 点击【结束绘图】退出绘制模式，未闭合的临时点会被清除。\n\n" +
                "6. 在选择模式下，单击闭合区域可以选中多边形。\n\n" +
                "7. 点击【删除选中路径】删除当前选中的多边形。\n\n" +
                "8. 标注数据保存的是原图像素坐标。\n\n" +
                "9. 可以调用 ZoomAt() 和 PanBy() 实现缩放和平移。\n\n" +
                "10. Ctrl+滚轮可以改变图像大小。" 
            );

        // --------------------------------------------------------
        // 布局
        // --------------------------------------------------------

        var rightPanel = new StackPanel()
            .Spacing(12)
            .Children(
                statusBar,
                helpText
            );

        var content = new Grid()
            .Columns("*,240")
            .Rows("Auto,*")
            .Children(
                toolbar.Column(0).ColumnSpan(2).Row(0),
                board.Column(0).Row(1),
                rightPanel.Column(1).Row(1)
            );

        window.Content(content);

        return window;
    }
}