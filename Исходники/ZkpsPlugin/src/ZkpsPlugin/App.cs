using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace ZkpsPlugin
{
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                RibbonPanel panel = GetOrCreatePanel(application, "СС");
                var data = new PushButtonData(
                    "ZkpsPlugin.Open",
                    "Создать\nЗКПС",
                    Assembly.GetExecutingAssembly().Location,
                    typeof(ZkpsCommand).FullName)
                {
                    ToolTip = "Создать общий контур выбранных помещений связанной модели и установить марку ЗКПС"
                };

                if (panel.AddItem(data) is PushButton button)
                {
                    button.Image = CreateIcon(16);
                    button.LargeImage = CreateIcon(32);
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("ЗКПС", "Не удалось создать панель плагина.\n\n" + ex.Message);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        private static RibbonPanel GetOrCreatePanel(UIControlledApplication application, string panelName)
        {
            const string tabName = "ВИС";
            try
            {
                application.CreateRibbonTab(tabName);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // Вкладка уже создана другим плагином комплекта.
            }

            RibbonPanel panel = application.GetRibbonPanels(tabName)
                .FirstOrDefault(item => string.Equals(item.Name, panelName, StringComparison.Ordinal));
            return panel ?? application.CreateRibbonPanel(tabName, panelName);
        }

        private static BitmapSource CreateIcon(int size)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
                var green = new SolidColorBrush(Color.FromRgb(22, 84, 61));
                var white = Brushes.White;
                dc.DrawRoundedRectangle(green, null, new Rect(1, 1, 30, 30), 5, 5);
                var pen = new Pen(white, 2.2) { LineJoin = PenLineJoin.Miter };
                var geometry = new StreamGeometry();
                using (StreamGeometryContext c = geometry.Open())
                {
                    c.BeginFigure(new Point(7, 23), false, false);
                    c.LineTo(new Point(7, 9), true, false);
                    c.LineTo(new Point(15, 5), true, false);
                    c.LineTo(new Point(25, 10), true, false);
                    c.LineTo(new Point(25, 23), true, false);
                    c.LineTo(new Point(17, 27), true, false);
                    c.LineTo(new Point(7, 23), true, false);
                }
                dc.DrawGeometry(null, pen, geometry);
                dc.DrawEllipse(white, null, new Point(10, 11), 2, 2);
                dc.Pop();
            }

            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
    }
}
