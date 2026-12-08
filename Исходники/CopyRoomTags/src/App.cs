using System;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace CopyRoomTags
{
    public sealed class App : IExternalApplication
    {
        internal const string Title = "Скопировать марки";

        public Result OnStartup(UIControlledApplication application)
        {
            const string tabName = "ВИС";
            const string panelName = "Общие";
            try
            {
                application.CreateRibbonTab(tabName);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // Вкладка уже создана другим плагином комплекта.
            }

            var panel = application.GetRibbonPanels(tabName).FirstOrDefault(item => item.Name == panelName)
                ?? application.CreateRibbonPanel(tabName, panelName);
            var data = new PushButtonData("CopyRoomTags.FromLink", "Скопировать\nмарки",
                Assembly.GetExecutingAssembly().Location, typeof(CopyCommand).FullName)
            {
                ToolTip = "Копирует марки помещений с выбранных планов связи на текущий план.",
                Image = MakeIcon(16),
                LargeImage = MakeIcon(32)
            };
            panel.AddItem(data);
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        private static ImageSource MakeIcon(int size)
        {
            var orange = new SolidColorBrush(Color.FromRgb(206, 93, 10));
            var fill = new SolidColorBrush(Color.FromRgb(255, 227, 188));
            var outline = new Pen(orange, 1.65)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
                drawing.DrawGeometry(null, outline,
                    Geometry.Parse("M 11,8 L 15,5 L 27,5 Q 29,5 29,7 L 29,22 Q 29,24 27,24 L 23,24"));
                drawing.DrawGeometry(fill, outline,
                    Geometry.Parse("M 7,17 L 11,13 L 21,13 Q 22,13 22,14 L 22,26 Q 22,27 21,27 L 11,27 L 7,23 Z"));
                drawing.DrawGeometry(null, outline,
                    Geometry.Parse("M 3,20 L 13,20 M 10,17 L 13,20 L 10,23 M 16,18 L 19,18 M 16,22 L 19,22"));
                drawing.Pop();
            }
            var image = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            image.Freeze();
            return image;
        }
    }
}
