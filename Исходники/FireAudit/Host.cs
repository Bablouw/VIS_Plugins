using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FireAuditHost
{
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication app)
        {
            const string tab = "ВИС";
            const string section = "СС";
            try { app.CreateRibbonTab(tab); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            var panel = app.GetRibbonPanels(tab).FirstOrDefault(item => item.Name == section)
                ?? app.CreateRibbonPanel(tab, section);
            var data = new PushButtonData("FireAudit2022", "Аудит\nизвещателей",
                typeof(App).Assembly.Location, typeof(Launch).FullName)
                { ToolTip = "Проверка количества и размещения извещателей по заданным правилам" };
            var visual = new DrawingVisual();
            using (var d = visual.RenderOpen())
            {
                var center = new System.Windows.Point(16, 16);
                d.DrawEllipse(Brushes.Firebrick, null, center, 15, 15);
                d.DrawEllipse(null, new Pen(Brushes.White, 2), center, 10, 10);
                d.DrawEllipse(Brushes.White, null, center, 5, 5);
            }
            var image = new RenderTargetBitmap(32,32,96,96,PixelFormats.Pbgra32);
            image.Render(visual);
            image.Freeze();
            data.LargeImage = image;
            panel.AddItem(data);
            return Result.Succeeded;
        }
        public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class Launch : IExternalCommand
    {
        static string hash;
        static IExternalCommand command;
        public Result Execute(ExternalCommandData data, ref string message, Autodesk.Revit.DB.ElementSet set)
        {
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(typeof(Launch).Assembly.Location), "FireAudit.dll");
                var bytes = File.ReadAllBytes(path);
                string key;
                using (var sha = SHA256.Create()) key = Convert.ToBase64String(sha.ComputeHash(bytes));
                if (hash != key)
                {
                    var type = Assembly.Load(bytes).GetType("FireAudit.Command", true);
                    command = (IExternalCommand)Activator.CreateInstance(type);
                    hash = key;
                }
                return command.Execute(data, ref message, set);
            }
            catch (Exception ex)
            {
                message = ex.GetBaseException().Message;
                return Result.Failed;
            }
        }
    }
}
