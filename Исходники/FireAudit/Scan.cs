using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;

namespace FireAudit
{
    internal static class Scan
    {
        const double M=0.3048;
        static Pt XY(XYZ p)=>new Pt(p.X*M,p.Y*M);
        public static IEnumerable<FamilyInstance> Devices(Document d,bool view) =>
            (view ? new FilteredElementCollector(d,d.ActiveView.Id) : new FilteredElementCollector(d))
            .OfCategory(BuiltInCategory.OST_FireAlarmDevices).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>();

        public static IEnumerable<RevitLinkInstance> Links(Document d) =>
            new FilteredElementCollector(d).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                .Where(x=>x.GetLinkDocument()!=null).OrderBy(x=>x.Name);

        public static string Label(RevitLinkInstance link) =>
            link==null ? "Текущая модель" : link.Name+" [ID "+link.Id.IntegerValue+"]";

        static DoorBarriers ReadDoors(Document source,Phase phase,Dictionary<int,Row> rooms)
        {
            var barriers=new DoorBarriers();
            var levels=new HashSet<int>(rooms.Values.Where(r=>r.Separators.Count>0).Select(r=>r.LevelId));
            if(levels.Count==0)return barriers;
            var doors=new FilteredElementCollector(source).OfCategory(BuiltInCategory.OST_Doors)
                .OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>();
            foreach(var door in doors)
            {
                var state=door.GetPhaseStatus(phase.Id);
                if(state!=ElementOnPhaseStatus.New && state!=ElementOnPhaseStatus.Existing &&
                    state!=ElementOnPhaseStatus.Temporary)continue;
                int? from=door.get_FromRoom(phase)?.Id.IntegerValue;
                int? to=door.get_ToRoom(phase)?.Id.IntegerValue;
                if(from.HasValue && to.HasValue && from!=to)
                {
                    if(rooms.ContainsKey(from.Value) && rooms.ContainsKey(to.Value))barriers.Add(from,to);
                    continue;
                }
                if(door.LevelId!=ElementId.InvalidElementId && !levels.Contains(door.LevelId.IntegerValue))continue;
                var point=(door.Location as LocationPoint)?.Point;
                var wall=door.Host as Wall;
                var facing=door.FacingOrientation;
                if(point==null || facing==null)continue;
                var axis=new XYZ(facing.X,facing.Y,0).Normalize();
                if(axis.IsZeroLength())continue;
                // All coordinates are in the room document, including when it is a link.
                var center=point+XYZ.BasisZ*(1.0/M);
                var halfWall=(wall?.Width??0)*M/2;
                int? RoomAt(double offset)
                {
                    var found=source.GetRoomAtPoint(center+axis*(offset/M),phase);
                    return found?.Id.IntegerValue;
                }
                barriers.Resolve(from,to,RoomAt,halfWall);
            }
            return barriers;
        }

        public static List<Row> Run(Document d,bool view,bool spaces,Dictionary<string,FamilyRule> rules,
            RevitLinkInstance link,Level linkedLevel,bool mergeRooms,out string note)
        {
            mergeRooms=mergeRooms && !spaces;
            note="";
            var category=spaces ? BuiltInCategory.OST_MEPSpaces : BuiltInCategory.OST_Rooms;
            var phase=d.GetElement(d.ActiveView.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId()
                ?? ElementId.InvalidElementId) as Phase;
            if(phase==null) phase=d.Phases.get_Item(d.Phases.Size-1);
            note="Стадия «"+phase.Name+"»";
            var source=d;
            var roomPhase=phase;
            Transform toSource=null;
            if(link!=null)
            {
                if(spaces) throw new InvalidOperationException("Для связи АР выберите помещения.");
                source=link.GetLinkDocument() ?? throw new InvalidOperationException("Связь выгружена.");
                var type=(RevitLinkType)d.GetElement(link.GetTypeId());
                if(!type.GetPhaseMap().TryGetValue(phase.Id,out var phaseId) ||
                    (roomPhase=source.GetElement(phaseId) as Phase)==null)
                    throw new InvalidOperationException("Проверьте сопоставление стадий в свойствах связи АР.");
                toSource=link.GetTotalTransform().Inverse;
                note+=" → "+Label(link)+" · стадия АР «"+roomPhase.Name+"»";
                if(view)
                {
                    if(linkedLevel==null) throw new InvalidOperationException("Выберите уровень АР или область «Вся модель».");
                    note+=" · весь уровень АР «"+linkedLevel.Name+"»";
                }
            }
            IEnumerable<SpatialElement> Rooms(bool current) =>
                (current ? new FilteredElementCollector(d,d.ActiveView.Id) : new FilteredElementCollector(source))
                .OfCategory(category).WhereElementIsNotElementType().OfType<SpatialElement>()
                .Where(s=>s.Location!=null && (s.CreatedPhaseId==roomPhase.Id || s.get_Parameter(BuiltInParameter.ROOM_PHASE_ID)?.AsElementId()==roomPhase.Id));
            var rooms=Rooms(view && link==null)
                .Where(s=>link==null || !view || s.LevelId==linkedLevel.Id).ToList();
            if(link==null && view && rooms.Count==0 && d.ActiveView.GenLevel!=null)
            {
                rooms=Rooms(false).Where(s=>s.LevelId==d.ActiveView.GenLevel.Id).ToList();
                note+=" · помещения/пространства всего уровня вида";
            }
            var map=rooms.ToDictionary(s=>s.Id.IntegerValue,s=>new Row{Id=s.Id.IntegerValue,
                Source=Label(link),Linked=link!=null,
                Level=source.GetElement(s.LevelId)?.Name,RoomUid=s.UniqueId,Number=s.Number,
                Name=s.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? s.Name});
            var extras=new List<Row>();
            foreach(var device in Devices(d,view))
            {
                if(!view && device.GetPhaseStatus(phase.Id)!=ElementOnPhaseStatus.New &&
                    device.GetPhaseStatus(phase.Id)!=ElementOnPhaseStatus.Existing) continue;
                string family=device.Symbol.FamilyName;
                if(!rules.ContainsKey(family)) continue;
                int id=device.Id.IntegerValue;
                var point=(device.Location as LocationPoint)?.Point;
                if(point==null)
                {
                    var box=device.get_BoundingBox(null);
                    if(box!=null) point=(box.Min+box.Max)*0.5;
                }
                SpatialElement room=null;
                if(point!=null)
                {
                    // Room contours and detector coordinates must share the same local frame.
                    if(toSource!=null) point=toSource.OfPoint(point);
                    room=spaces ? (SpatialElement)source.GetSpaceAtPoint(point,roomPhase) : source.GetRoomAtPoint(point,roomPhase);
                }
                if(room!=null && map.TryGetValue(room.Id.IntegerValue,out var row))
                {
                    row.Devices[id]=XY(point);
                    row.Families[id]=family;
                }
                else
                {
                    var extra=new Row{Id=id,ExtraFamily=family,Source=Label(link),IsDevice=true};
                    extra.Issues.Add(point==null ? "Нет координат" : "Вне выбранных помещений / пространств");
                    if(point!=null) extra.Devices[id]=XY(point);
                    extras.Add(extra);
                }
            }
            using(var options=new SpatialElementBoundaryOptions())
            foreach(var s in rooms)
            {
                var row=map[s.Id.IntegerValue];
                try
                {
                    row.Area=s.Area*M*M;
                    row.LevelId=s.LevelId.IntegerValue;
                    row.OptionId=s.DesignOption?.Id.IntegerValue??-1;
                    row.Height=(s is Room r ? r.UnboundedHeight : ((Space)s).UnboundedHeight)*M;
                    options.SpatialElementBoundaryLocation=SpatialElementBoundaryLocation.Finish;
                    var loops=s.GetBoundarySegments(options);
                    if(loops==null || loops.Count==0)
                    {
                        options.SpatialElementBoundaryLocation=SpatialElementBoundaryLocation.Center;
                        loops=s.GetBoundarySegments(options);
                    }
                    if(loops!=null)
                        foreach(var loop in loops)
                        {
                            var points=new List<Pt>();
                            foreach(var boundary in loop)
                            {
                                var curve=boundary.GetCurve().Tessellate().Select(XY).ToList();
                                points.AddRange(curve);
                                if(!mergeRooms || boundary.ElementId==ElementId.InvalidElementId)continue;
                                var id=boundary.ElementId;
                                if(source.GetElement(id)?.Category?.Id.IntegerValue!=(int)BuiltInCategory.OST_RoomSeparationLines)continue;
                                if(!row.Separators.TryGetValue(id.IntegerValue,out var edges))
                                    row.Separators[id.IntegerValue]=edges=new List<Edge>();
                                for(int i=1;i<curve.Count;i++)edges.Add(new Edge(curve[i-1],curve[i]));
                            }
                            if(points.Count>=3) row.Loops.Add(points);
                        }
                }
                catch(Exception e){row.Issues.Add("Проверка не завершена. "+e.Message);}
            }
            var result=mergeRooms ? Zones.Group(map.Values,ReadDoors(source,roomPhase,map)) : map.Values.ToList();
            foreach(var row in result.Where(r=>r.Issues.Count==0))
            {
                try{row.Check(rules);}
                catch(Exception e){row.Issues.Add("Проверка не завершена. "+e.Message);}
            }
            if(mergeRooms)note+=" · объединённых групп "+result.Count(r=>r.Parts.Count>0);
            if(rooms.Count==0) note+=" · нет помещений или пространств выбранного вида";
            note+=" · объектов "+rooms.Count+" · вне границ "+extras.Count;
            return result.OrderBy(r=>r.Level).ThenBy(r=>r.Name).Concat(extras).ToList();
        }
    }
}
