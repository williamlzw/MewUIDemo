using System;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Resources;
using MewUI.Extended;

namespace MewUIDemo;

static partial class DemoWindows
{
    public static Window CreatePrototypeBoardWindow()
    {
        Window window = null!;

        var board = new PrototypeBoard();

        var toolbar = new StackPanel()
            .Horizontal()
            .Spacing(6)
            .Padding(8)
            .Children(
                new Button()
                    .Content("选择")
                    .OnClick(() =>
                        board.SetTool(PrototypeDrawTool.Select)),

                new Button()
                    .Content("直线")
                    .OnClick(() =>
                        board.SetTool(PrototypeDrawTool.Line)),

                new Button()
                    .Content("矩形")
                    .OnClick(() =>
                        board.SetTool(PrototypeDrawTool.Rectangle)),

                new Button()
                    .Content("椭圆")
                    .OnClick(() =>
                        board.SetTool(PrototypeDrawTool.Ellipse)),

                new Button()
                    .Content("文本框")
                    .OnClick(() =>
                        board.SetTool(PrototypeDrawTool.Text)),

                new Button()
                    .Content("图片框")
                    .OnClick(() =>
                        board.SetTool(PrototypeDrawTool.Image)),

                new Button()
                    .Content("路径")
                    .OnClick(() =>
                        board.StartPathDrawing()),

                new Button()
                    .Content("插入图片")
                    .OnClick(() =>
                    {
                        InsertImage(window, board);
                    }),

                new Button()
                    .Content("缩小")
                    .OnClick(() =>
                        board.ZoomBy(1.0 / 1.2)),

                new Button()
                    .Content("放大")
                    .OnClick(() =>
                        board.ZoomBy(1.2)),

                new Button()
                    .Content("重置缩放")
                    .OnClick(board.ResetZoom),

                new Button()
                    .Content("删除")
                    .OnClick(board.DeleteSelected)
            );

        window = new Window()
            .Title("MewUI Prototype Board")
            .Resizable(1200, 800)
            .Padding(0)
            .Content(
                new DockPanel()
                    .LastChildFill()
                    .Children(
                        toolbar.DockTop(),
                        board
                    )
            );

       return  window;
    }

    private static void InsertImage(
        Window window,
        PrototypeBoard board)
    {
        var file = FileDialog.OpenFile(
            new OpenFileDialogOptions
            {
                Owner = window,
                Filters = FileFilter.Parse(
                    "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|" +
                    "所有文件 (*.*)|*.*")
            });

        if (string.IsNullOrWhiteSpace(file))
            return;

        var imageSource = ImageSource.FromFile(file);

        bool success = board.SetImageToSelected(imageSource);

        if (!success)
        {
            MessageBox.Notify(
                "请先创建并选中一个图片框，然后再插入图片。",
                owner: window);
        }
    }
}