using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.UI;
using DB=Autodesk.Revit.DB;

namespace FireAudit
{
    internal partial class AuditWindow : IExternalEventHandler
    {
        readonly DB.Document project;
        ExternalEvent request;
        Action pending;
        UIApplication ownerApp;
        bool closed;
        const string WindowKey="FireAudit.2022.Window";

        public static void Open(UIApplication app)
        {
            var domain=AppDomain.CurrentDomain;
            var old=domain.GetData(WindowKey) as Window;
            if(old is AuditWindow existing && existing.project.IsValidObject && existing.project.Equals(app.ActiveUIDocument.Document))
            {
                if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;
                existing.Activate();
                return;
            }
            old?.Close();
            var win=new AuditWindow(app.ActiveUIDocument);
            new System.Windows.Interop.WindowInteropHelper(win).Owner=app.MainWindowHandle;
            win.ownerApp=app;
            win.request=ExternalEvent.Create(win);
            win.Closed+=(s,e)=>win.Detach();
            try
            {
                app.Idling+=win.OnIdle;
                domain.SetData(WindowKey,win);
                win.Show();
            }
            catch{win.Detach();throw;}
        }
        // Event subscriptions must be removed from a valid Revit API context.
        void OnIdle(object sender,Autodesk.Revit.UI.Events.IdlingEventArgs e)
        {
            if(!closed && !project.IsValidObject)Close();
            if(!closed)return;
            ownerApp.Idling-=OnIdle;
            request.Dispose();
        }
        void Detach()
        {
            if(closed)return;
            closed=true;
            pending=null;
            if(ReferenceEquals(AppDomain.CurrentDomain.GetData(WindowKey),this))
                AppDomain.CurrentDomain.SetData(WindowKey,null);
        }
        public string GetName()=>"Аудит извещателей • проверка и навигация";
        void Post(Action work)
        {
            if(closed || pending!=null)return;
            pending=work;
            try
            {
                var result=request.Raise();
                if(result!=ExternalEventRequest.Accepted)
                    throw new InvalidOperationException("Revit занят. Завершите текущую команду и повторите.");
                ((UIElement)Content).IsEnabled=false;
            }
            catch{pending=null;throw;}
        }
        public void Execute(UIApplication application)
        {
            var work=pending;
            pending=null;
            if(closed || work==null)return;
            try
            {
                if(!project.IsValidObject){Close();return;}
                ui=application.ActiveUIDocument;
                if(ui==null || !project.Equals(ui.Document))
                {
                    status.Text="Перейдите в проект, из которого открыт аудит.";
                    return;
                }
                work();
            }
            catch(Exception e){status.Text="Не удалось выполнить действие. "+e.GetBaseException().Message;}
            finally{if(!closed)((UIElement)Content).IsEnabled=true;}
        }

        void Navigate(Row row,bool zoom)
        {
            var ids=row.HostIds().Select(i=>new DB.ElementId(i)).Where(id=>project.GetElement(id)!=null).ToList();
            if(!zoom || row.IsDevice)
            {
                if(ids.Count==0){status.Text="Нет элементов текущего проекта для выделения.";return;}
                ui.Selection.SetElementIds(ids);
                if(zoom)ui.ShowElements(ids);
                return;
            }
            var planView=ui.ActiveGraphicalView as DB.ViewPlan;
            var view=planView==null ? null : ui.GetOpenUIViews().FirstOrDefault(v=>v.ViewId==planView.Id);
            if(view==null || project.ActiveView.Id!=planView.Id)
            {
                status.Text="Откройте план уровня «"+row.Level+"» и повторите двойной щелчок.";
                return;
            }
            DB.RevitLinkInstance link=row.Linked ? Link : null;
            var sourceDoc=row.Linked ? link?.GetLinkDocument() : project;
            var room=sourceDoc?.GetElement(new DB.ElementId(row.Id)) as DB.SpatialElement;
            if(room==null || room.UniqueId!=row.RoomUid || row.Parts.Any(p=>sourceDoc.GetElement(new DB.ElementId(p.Id))?.UniqueId!=p.RoomUid))
            {
                status.Text="Помещение или связь изменились. Повторите проверку.";
                return;
            }
            var transform=link?.GetTotalTransform()??DB.Transform.Identity;
            var level=sourceDoc.GetElement(room.LevelId) as DB.Level;
            double z=level?.ProjectElevation??0;
            var points=row.Loops.SelectMany(l=>l).Select(p=>
                transform.OfPoint(new DB.XYZ(p.X/0.3048,p.Y/0.3048,z))).ToList();
            if(points.Count==0)
            {
                var box=room.get_BoundingBox(null);
                if(box==null){status.Text="Не найдены границы для приближения.";return;}
                foreach(var x in new[]{box.Min.X,box.Max.X})
                    foreach(var y in new[]{box.Min.Y,box.Max.Y})
                        points.Add(transform.OfPoint(box.Transform.OfPoint(new DB.XYZ(x,y,box.Min.Z))));
            }
            var right=planView.RightDirection;
            var up=planView.UpDirection;
            var origin=points[0];
            var bounds=PlanBounds.Fit(points.Select(p=>new Pt((p-origin).DotProduct(right),(p-origin).DotProduct(up))));
            DB.XYZ Corner(Pt pt)=>origin+right*pt.X+up*pt.Y;
            view.ZoomAndCenterRectangle(Corner(bounds.Min),Corner(bounds.Max));
            status.Text=row.Number+" "+row.Name+" · "+row.Level+" · "+row.Status;
        }
    }
}
