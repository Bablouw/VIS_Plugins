using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace NonModeled.ScheduleEdition
{
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            string assembly = Assembly.GetExecutingAssembly().Location;
            string iconPath = Path.Combine(Path.GetDirectoryName(assembly), "ScheduleIcon.png");
            var icon = new BitmapImage();
            icon.BeginInit();
            icon.UriSource = new Uri(iconPath, UriKind.Absolute);
            icon.CacheOption = BitmapCacheOption.OnLoad;
            icon.EndInit();
            icon.Freeze();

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
            panel.AddItem(new PushButtonData("NonModeledSchedules.Open", "Позиции в\nспецификациях",
                assembly, typeof(OpenScheduleCommand).FullName)
            {
                ToolTip = "Добавить разделы и немоделируемые позиции прямо в спецификацию Revit.",
                Image = new TransformedBitmap(icon, new ScaleTransform(0.5, 0.5)),
                LargeImage = icon
            });
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class OpenScheduleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var app = data.Application;
            var document = app.ActiveUIDocument?.Document;
            if (document == null || document.IsFamilyDocument || document.IsReadOnly)
            {
                TaskDialog.Show("Позиции в спецификациях", "Откройте доступный для редактирования проект Revit.");
                return Result.Cancelled;
            }

            try
            {
                var project = new ProjectService(document);
                project.EnsureFamily();
                string warning = project.HideFromExport();
                if (!string.IsNullOrEmpty(warning))
                    TaskDialog.Show("Вид Navisworks", warning);

                var window = new ScheduleWindow(project);
                new WindowInteropHelper(window).Owner = app.MainWindowHandle;
                window.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
