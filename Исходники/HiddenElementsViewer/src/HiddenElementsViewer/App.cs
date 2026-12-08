using System;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace HiddenElementsViewer
{
    public sealed class App : IExternalApplication
    {
        private static HiddenElementsWindow _window;
        private static Document _document;
        private static ElementId _viewId;
        private static ShowElementsEventHandler _eventHandler;
        private static ExternalEvent _externalEvent;

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                RibbonPanel panel = GetOrCreatePanel(application, "Общие");
                string assemblyPath = Assembly.GetExecutingAssembly().Location;
                var data = new PushButtonData(
                    "HiddenElementsViewer.Show",
                    "Скрытые\nэлементы",
                    assemblyPath,
                    typeof(ShowHiddenElementsCommand).FullName)
                {
                    ToolTip = "Показать элементы, вручную скрытые на активном виде",
                    LongDescription = "Открывает список элементов, скрытых на активном виде командой «Скрыть на виде — Элементы», и позволяет отобразить выбранные."
                };

                var button = panel.AddItem(data) as PushButton;
                if (button != null)
                {
                    button.Image = CreateIcon(16);
                    button.LargeImage = CreateIcon(32);
                }

                _eventHandler = new ShowElementsEventHandler();
                _externalEvent = ExternalEvent.Create(_eventHandler);
                application.ControlledApplication.DocumentClosing += DocumentClosing;
                application.ViewActivating += ViewActivating;
                application.ApplicationClosing += ApplicationClosing;

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Скрытые элементы", "Не удалось создать кнопку плагина.\n\n" + ex.Message);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            application.ControlledApplication.DocumentClosing -= DocumentClosing;
            application.ViewActivating -= ViewActivating;
            application.ApplicationClosing -= ApplicationClosing;
            CloseInspector();
            _externalEvent?.Dispose();
            _externalEvent = null;
            _eventHandler = null;
            return Result.Succeeded;
        }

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

        internal static void ShowInspector(
            Document document,
            View view,
            HiddenElementNode root,
            int total,
            IntPtr owner)
        {
            CloseInspector();
            _document = document;
            _viewId = view.Id;
            _window = new HiddenElementsWindow(root, total, view.Name, owner);
            _window.Closed += InspectorClosed;
            _window.Show();
            _window.Activate();
        }

        internal static void RequestUnhide(HiddenElementsWindow sender, IReadOnlyCollection<ElementId> ids)
        {
            if (!ReferenceEquals(sender, _window) || ids == null || ids.Count == 0)
                return;

            sender.SetBusy(true);
            _eventHandler.SetRequest(_document, _viewId, ids, RequestCompleted);
            ExternalEventRequest result = _externalEvent.Raise();
            if (result != ExternalEventRequest.Accepted)
            {
                sender.SetBusy(false);
                TaskDialog.Show("Скрытые элементы", "Revit не смог поставить операцию в очередь. Повторите попытку.");
            }
        }

        private static void RequestCompleted(string error)
        {
            if (!string.IsNullOrWhiteSpace(error))
                TaskDialog.Show("Скрытые элементы", error);
            CloseInspector();
        }

        private static void InspectorClosed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _window))
                return;
            _window.Closed -= InspectorClosed;
            _window = null;
            _document = null;
            _viewId = null;
            _eventHandler?.CancelRequest();
        }

        private static void CloseInspector()
        {
            HiddenElementsWindow window = _window;
            if (window != null)
            {
                window.Closed -= InspectorClosed;
                _window = null;
                _document = null;
                _viewId = null;
                _eventHandler?.CancelRequest();
                window.Close();
            }
        }

        private static void DocumentClosing(object sender, DocumentClosingEventArgs e)
        {
            if (_document != null && e.Document != null && e.Document.Equals(_document))
                CloseInspector();
        }

        private static void ViewActivating(object sender, ViewActivatingEventArgs e)
        {
            if (_window == null || _document == null || _viewId == null)
                return;

            if (e.Document == null || !e.Document.Equals(_document) ||
                e.NewActiveView == null || !e.NewActiveView.Id.Equals(_viewId))
                CloseInspector();
        }

        private static void ApplicationClosing(object sender, ApplicationClosingEventArgs e) => CloseInspector();

        private static BitmapSource CreateIcon(int size)
        {
            var visual = new DrawingVisual();
            using (DrawingContext drawing = visual.RenderOpen())
            {
                drawing.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
                var blue = new SolidColorBrush(MediaColor.FromRgb(45, 105, 151));
                var pale = new SolidColorBrush(MediaColor.FromRgb(235, 244, 250));
                var outline = new Pen(blue, 2.4)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };

                drawing.DrawRoundedRectangle(pale, null, new Rect(1, 1, 30, 30), 5, 5);
                var eye = new StreamGeometry();
                using (StreamGeometryContext context = eye.Open())
                {
                    context.BeginFigure(new WpfPoint(4, 16), false, false);
                    context.BezierTo(new WpfPoint(10, 7), new WpfPoint(22, 7), new WpfPoint(28, 16), true, true);
                    context.BezierTo(new WpfPoint(22, 25), new WpfPoint(10, 25), new WpfPoint(4, 16), true, true);
                }
                eye.Freeze();
                drawing.DrawGeometry(null, outline, eye);
                drawing.DrawEllipse(blue, null, new WpfPoint(16, 16), 4.2, 4.2);
                drawing.DrawLine(new Pen(Brushes.White, 2.8), new WpfPoint(5, 27), new WpfPoint(27, 5));
                drawing.DrawLine(outline, new WpfPoint(5, 27), new WpfPoint(27, 5));
                drawing.Pop();
            }

            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
    }

    internal sealed class ShowElementsEventHandler : IExternalEventHandler
    {
        private Document _document;
        private ElementId _viewId;
        private List<ElementId> _elementIds;
        private Action<string> _completed;

        internal void SetRequest(
            Document document,
            ElementId viewId,
            IEnumerable<ElementId> elementIds,
            Action<string> completed)
        {
            _document = document;
            _viewId = viewId;
            _elementIds = elementIds.ToList();
            _completed = completed;
        }

        internal void CancelRequest()
        {
            _document = null;
            _viewId = null;
            _elementIds = null;
            _completed = null;
        }

        public void Execute(UIApplication application)
        {
            Document document = _document;
            ElementId viewId = _viewId;
            List<ElementId> requestedIds = _elementIds;
            Action<string> completed = _completed;
            CancelRequest();

            string error = null;
            try
            {
                if (document == null || !document.IsValidObject || viewId == null || requestedIds == null)
                    return;

                UIDocument uiDocument = application.ActiveUIDocument;
                View view = document.GetElement(viewId) as View;
                if (uiDocument == null || uiDocument.Document == null ||
                    !uiDocument.Document.Equals(document) || view == null ||
                    document.ActiveView == null || !document.ActiveView.Id.Equals(viewId))
                {
                    error = "Исходный документ или вид больше не активен.";
                    return;
                }

                List<ElementId> hiddenIds = requestedIds
                    .Where(id => IsHidden(document, view, id))
                    .ToList();
                if (hiddenIds.Count == 0)
                    return;

                using (var transaction = new Transaction(document, "Показать скрытые элементы"))
                {
                    transaction.Start();
                    view.UnhideElements(hiddenIds);
                    transaction.Commit();
                }
                uiDocument.RefreshActiveView();
            }
            catch (Exception ex)
            {
                error = "Не удалось показать выбранные элементы.\n\n" + ex.Message;
            }
            finally
            {
                completed?.Invoke(error);
            }
        }

        public string GetName() => "Показать скрытые элементы";

        private static bool IsHidden(Document document, View view, ElementId id)
        {
            try
            {
                Element element = document.GetElement(id);
                return ShowHiddenElementsCommand.IsEligibleHiddenElement(element, view);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                return false;
            }
        }
    }
}
