using System;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace CopyRoomTags
{
    [Transaction(TransactionMode.Manual)]
    public sealed class CopyCommand : IExternalCommand
    {
        internal static bool IsRoomPlan(ViewPlan view)
        {
            return view != null && !view.IsTemplate && view.GenLevel != null
                && (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.CeilingPlan
                    || view.ViewType == ViewType.EngineeringPlan);
        }

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var application = commandData.Application;
            var uiDocument = application.ActiveUIDocument;
            var document = uiDocument?.Document;
            var hostView = uiDocument?.ActiveView as ViewPlan;
            if (document == null || document.IsFamilyDocument || !IsRoomPlan(hostView))
            {
                TaskDialog.Show(App.Title, "Откройте план этажа, потолка или инженерный план в проекте.");
                return Result.Cancelled;
            }
            if (document.IsReadOnly)
            {
                TaskDialog.Show(App.Title, "Текущий проект доступен только для чтения. Откройте проект с правом редактирования.");
                return Result.Cancelled;
            }

            var links = new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .Where(link => link.GetLinkDocument() != null)
                .OrderBy(link => link.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(link => link.Id.ToString(), StringComparer.Ordinal)
                .ToList();
            if (links.Count == 0)
            {
                TaskDialog.Show(App.Title, "В проекте нет загруженных связей Revit.");
                return Result.Cancelled;
            }

            var dialog = new SourceWindow(hostView, links);
            new WindowInteropHelper(dialog) { Owner = application.MainWindowHandle };
            if (dialog.ShowDialog() != true)
                return Result.Cancelled;

            try
            {
                var result = TagCopy.Run(hostView, dialog.Link, dialog.SelectedPlans, dialog.ReplaceExisting);
                result.Show();
                return Result.Succeeded;
            }
            catch (Exception exception)
            {
                message = exception.Message;
                return Result.Failed;
            }
        }
    }
}
