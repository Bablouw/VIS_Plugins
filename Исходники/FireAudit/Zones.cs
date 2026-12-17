using System;
using System.Collections.Generic;
using System.Linq;

namespace FireAudit
{
    internal struct Edge
    {
        public Pt A,B;
        public Edge(Pt a,Pt b){A=a;B=b;}
        const double Epsilon=0.00001; // metres
        Pt At(double t)=>new Pt(A.X+(B.X-A.X)*t,A.Y+(B.Y-A.Y)*t);

        // A shared endpoint or separate portions of the same Revit line do not connect rooms.
        public bool Overlap(Edge other,out Edge shared)
        {
            shared=default;
            double length=A.Distance(B);
            if(length<Epsilon)return false;
            double dx=(B.X-A.X)/length,dy=(B.Y-A.Y)/length;
            Pt origin=A;
            double Offset(Pt p)=>(p.X-origin.X)*dy-(p.Y-origin.Y)*dx;
            double Along(Pt p)=>(p.X-origin.X)*dx+(p.Y-origin.Y)*dy;
            if(Math.Abs(Offset(other.A))>Epsilon || Math.Abs(Offset(other.B))>Epsilon)return false;
            double p1=Along(other.A),p2=Along(other.B);
            double lo=Math.Max(0,Math.Min(p1,p2)),hi=Math.Min(length,Math.Max(p1,p2));
            if(hi-lo<=Epsilon)return false;
            shared=new Edge(At(lo/length),At(hi/length));
            return true;
        }
        public IEnumerable<Edge> Outside(List<Edge> seams)
        {
            if(A.Distance(B)<Epsilon)yield break;
            var parts=new List<Edge>{this};
            foreach(var seam in seams)
                for(int i=parts.Count-1;i>=0;i--)
                {
                    var part=parts[i];
                    if(!part.Overlap(seam,out var cut))continue;
                    parts.RemoveAt(i);
                    if(part.A.Distance(cut.A)>Epsilon)parts.Add(new Edge(part.A,cut.A));
                    if(part.B.Distance(cut.B)>Epsilon)parts.Add(new Edge(cut.B,part.B));
                }
            foreach(var part in parts)yield return part;
        }
    }

    // Room IDs belong to one source document and one phase. Door direction is immaterial.
    internal sealed class DoorBarriers
    {
        readonly Dictionary<int,HashSet<int>> blocked=new Dictionary<int,HashSet<int>>();
        public IEnumerable<int> Neighbors(int id) =>
            blocked.TryGetValue(id,out var set) ? (IEnumerable<int>)set : Array.Empty<int>();

        public void Add(int? from,int? to)
        {
            if(!from.HasValue || !to.HasValue || from==to)return;
            void Block(int a,int b)
            {
                if(!blocked.TryGetValue(a,out var set))blocked[a]=set=new HashSet<int>();
                set.Add(b);
            }
            Block(from.Value,to.Value);
            Block(to.Value,from.Value);
        }
        public bool Resolve(int? from,int? to,Func<double,int?> sample,double halfWall)
        {
            if(from.HasValue && to.HasValue && from!=to){Add(from,to);return true;}
            if(sample==null)return false;
            foreach(double distance in new[]{halfWall+0.05,halfWall+0.20})
            {
                int? a=sample(-distance),b=sample(distance);
                if(!a.HasValue || !b.HasValue || a==b)continue;
                // Do not infer a third room across a nearby exterior opening.
                var known=from??to;
                if(known.HasValue && known!=a && known!=b)continue;
                Add(a,b);
                return true;
            }
            return false;
        }
    }

    internal static class Zones
    {
        public static List<Row> Group(IEnumerable<Row> input,DoorBarriers doors=null)
        {
            var rooms=input.OrderBy(r=>r.Id).ToList();
            doors=doors??new DoorBarriers();
            var members=rooms.ToDictionary(r=>r,r=>new HashSet<int>{r.Id});
            var forbidden=rooms.ToDictionary(r=>r,r=>new HashSet<int>(doors.Neighbors(r.Id)));
            foreach(var room in rooms)room.Seams.Clear();
            var parent=rooms.ToDictionary(r=>r,r=>r);
            Row Root(Row r)
            {
                while(parent[r]!=r){parent[r]=parent[parent[r]];r=parent[r];}
                return r;
            }
            var boundaries=rooms.Where(r=>r.Area>0 && r.Loops.Count>0 && r.Issues.Count==0)
                .SelectMany(r=>r.Separators.Select(s=>new {Room=r,Line=s.Key,Edges=s.Value}))
                .GroupBy(b=>new {b.Room.LevelId,b.Room.OptionId,b.Line}).OrderBy(g=>g.Key.Line);
            foreach(var group in boundaries)
            {
                var sides=group.ToList();
                for(int i=0;i<sides.Count;i++)
                    for(int j=0;j<i;j++)
                        foreach(var a in sides[i].Edges)
                            foreach(var b in sides[j].Edges)
                            {
                                if(!a.Overlap(b,out var overlap))continue;
                                var one=sides[i].Room;
                                var two=sides[j].Room;
                                var left=Root(one);
                                var right=Root(two);
                                if(left!=right)
                                {
                                    // Test whole components so a third room cannot reconnect a door pair.
                                    if(forbidden[left].Overlaps(members[right]))continue;
                                    parent[left]=right;
                                    members[right].UnionWith(members[left]);
                                    forbidden[right].UnionWith(forbidden[left]);
                                    members.Remove(left);
                                    forbidden.Remove(left);
                                }
                                one.Seams.Add(overlap);
                            }
            }
            return rooms.GroupBy(Root).Select(g=>Combine(g.OrderBy(r=>r.Number).ThenBy(r=>r.Id).ToList())).ToList();
        }
        static Row Combine(List<Row> parts)
        {
            var first=parts[0];
            if(parts.Count==1)return first;
            var zone=new Row{Id=first.Id,RoomUid=first.RoomUid,Linked=first.Linked,Level=first.Level,
                Source=first.Source,Parts=parts,Name=string.Join(" + ",parts.Select(r=>r.Name)),
                Number=string.Join(" + ",parts.Select(r=>r.Number)),Area=parts.Sum(r=>r.Area),
                Height=first.Height};
            foreach(var part in parts)
            {
                zone.Loops.AddRange(part.Loops);
                zone.Seams.AddRange(part.Seams);
                foreach(var pair in part.Devices)
                {
                    zone.Devices.Add(pair.Key,pair.Value);
                    zone.Families.Add(pair.Key,part.Families[pair.Key]);
                    zone.DeviceHeights.Add(pair.Key,part.Height);
                }
            }
            return zone;
        }
    }
}
