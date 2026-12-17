using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Runtime.Serialization;

namespace FireAudit
{
    public class Band
    {
        public string Height {get;set;}
        public string Radius {get;set;}
        public double H => Rules.Number(Height);
        public double R => Rules.Number(Radius);
    }

    public class FamilyRule
    {
        public string Name {get;set;}
        public bool Enabled {get;set;}
        public System.Collections.ObjectModel.ObservableCollection<Band> Bands {get;set;}
        public Band Match(double h) => h>0 ? Bands.FirstOrDefault(b=>h<=b.H+1e-8) : null;
        public void Validate()
        {
            if(Bands==null || Bands.Count==0) throw new FormatException("Добавьте диапазон высоты.");
            double last=0;
            foreach(var b in Bands)
            {
                if(b.H<=last || b.R<=0)
                    throw new FormatException("Высоты должны возрастать, радиусы должны быть положительными.");
                last=b.H;
            }
        }
    }

    public class Rules
    {
        // Retain the old height table as a template when opening legacy profiles.
        public List<Band> Bands = new List<Band>();
        public bool MergeRooms {get;set;} = true;
        public List<FamilyRule> Families = new List<FamilyRule>();
        public static Rules Example() => new Rules { Bands = { new Band { Height="6", Radius="5,7" } } };
        public FamilyRule For(string name)
        {
            var rule=Families.FirstOrDefault(x=>x.Name==name);
            if(rule!=null)return rule;
            rule=new FamilyRule{Name=name,Bands=new System.Collections.ObjectModel.ObservableCollection<Band>(
                Bands.Select(b=>new Band{Height=b.Height,Radius=b.Radius}))};
            Families.Add(rule);
            return rule;
        }
        public static double Number(string s)
        {
            if (!double.TryParse(s?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double n) || double.IsInfinity(n))
                throw new FormatException("Введите неотрицательное число вместо «" + s + "».");
            return n;
        }
        internal static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FireAudit2022","rules.xml");
        public static Rules Load()
        {
            if(!File.Exists(FileName)) return Example();
            using(var f=File.OpenRead(FileName))
            {
                var rules=(Rules)new DataContractSerializer(typeof(Rules)).ReadObject(f);
                if(rules.Families==null)rules.Families=new List<FamilyRule>();
                return rules;
            }
        }
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName));
            string temp=FileName+Guid.NewGuid().ToString("N");
            using(var f=File.Create(temp)) new DataContractSerializer(typeof(Rules)).WriteObject(f,this);
            if(File.Exists(FileName)) File.Replace(temp,FileName,null);
            else File.Move(temp,FileName);
        }
    }

    public struct Pt
    {
        public double X,Y;
        public Pt(double x,double y){ X=x;Y=y; }
        public double Distance(Pt p) => Math.Sqrt((X-p.X)*(X-p.X)+(Y-p.Y)*(Y-p.Y));
        public double Segment(Pt a,Pt b)
        {
            double x=b.X-a.X,y=b.Y-a.Y,l=x*x+y*y;
            double t=l==0 ? 0 : Math.Max(0, Math.Min(1, ((X-a.X)*x+(Y-a.Y)*y)/l));
            return Distance(new Pt(a.X+t*x,a.Y+t*y));
        }
        public bool Inside(List<List<Pt>> loops)
        {
            bool inside=false;
            foreach(var loop in loops)
                for(int i=0,j=loop.Count-1;i<loop.Count;j=i++)
                {
                    Pt a=loop[i], b=loop[j];
                    if((a.Y>Y)!=(b.Y>Y) && X<(b.X-a.X)*(Y-a.Y)/(b.Y-a.Y)+a.X) inside=!inside;
                }
            return inside;
        }
    }
    internal struct PlanBounds
    {
        public Pt Min,Max;
        public static PlanBounds Fit(IEnumerable<Pt> points)
        {
            var list=points.ToList();
            double x0=list.Min(p=>p.X),x1=list.Max(p=>p.X);
            double y0=list.Min(p=>p.Y),y1=list.Max(p=>p.Y);
            double pad=Math.Max(1.5,Math.Max(x1-x0,y1-y0)*0.15);
            return new PlanBounds{Min=new Pt(x0-pad,y0-pad),Max=new Pt(x1+pad,y1+pad)};
        }
    }
    internal class Row
    {
        public int Id {get;set;}
        public string Level {get;set;}
        public string Name {get;set;}
        public string Number {get;set;}
        internal string RoomUid {get;set;}
        internal string ExtraFamily {get;set;}
        public double Area {get;set;}
        public double Height {get;set;}
        internal int LevelId {get;set;}
        internal int OptionId {get;set;}
        internal List<Row> Parts=new List<Row>();
        internal Dictionary<int,List<Edge>> Separators=new Dictionary<int,List<Edge>>();
        internal List<Edge> Seams=new List<Edge>();
        internal Dictionary<int,double> DeviceHeights=new Dictionary<int,double>();
        public string ReportIds => Parts.Count==0 ? Id.ToString() : string.Join(", ",Parts.Select(x=>x.Id));
        public string ReportHeight => IsDevice ? "" : Parts.Count==0 ? Height.ToString("0.##") :
            string.Join(" / ",Parts.Select(p=>p.Height.ToString("0.##")).Distinct());
        public IEnumerable<Edge> Outline()
        {
            foreach(var loop in Loops)
                for(int i=0;i<loop.Count;i++)
                {
                    var edge=new Edge(loop[i],loop[(i+1)%loop.Count]);
                    if(Seams.Count==0)yield return edge;
                    else foreach(var outside in edge.Outside(Seams))yield return outside;
                }
        }
        public int Actual => Devices.Count;
        public double? Wall {get;set;}
        public double? Pair {get;set;}
        internal Dictionary<int,string> Families=new Dictionary<int,string>();
        internal Dictionary<int,double> Radii=new Dictionary<int,double>();
        public string Details => IsDevice ? ExtraFamily : string.Join("; ",Families.GroupBy(x=>new {
            Name=x.Value, Radius=Radii.TryGetValue(x.Key,out var radius)?radius:0
        }).Select(g=>g.Key.Name+" × "+g.Count()+" ("+(g.Key.Radius>0?g.Key.Radius+" м":"нет радиуса")+")"));
        public string Coverage {get;set;}="Не проверено";
        public string Status => Issues.Count==0 ? "Без замечаний" : string.Join(" · ",Issues);
        public string Source {get;set;}
        public bool Linked {get;set;}
        public bool IsDevice {get;set;}
        public string IdKind => IsDevice ? "Устройство в проекте" : Linked ? "Помещение в связи" : "В проекте";
        public IEnumerable<int> HostIds()
        {
            if(Devices.Count>0) return Devices.Keys;
            if(Linked)return Array.Empty<int>();
            return Parts.Count>0 ? Parts.Select(p=>p.Id) : new[]{Id};
        }
        public string DeviceIds => string.Join(", ",Devices.Keys);
        internal List<string> Issues=new List<string>();
        internal Dictionary<int,Pt> Devices=new Dictionary<int,Pt>();
        internal List<List<Pt>> Loops=new List<List<Pt>>();
        internal List<Pt> Gaps=new List<Pt>();

        public void Check(Dictionary<string,FamilyRule> rules)
        {
            if(Actual==0){Coverage="Нет покрытия"; Issues.Add("Нет извещателей");return;}
            foreach(var group in Families.GroupBy(k=>new {Name=k.Value,H=DeviceHeights.TryGetValue(k.Key,out var h)?h:Height}))
            {
                var band=rules[group.Key.Name].Match(group.Key.H);
                if(band==null) Issues.Add("Нет радиуса для высоты "+group.Key.H.ToString("0.##")+" м — "+group.Key.Name);
                else foreach(var item in group)Radii[item.Key]=band.R;
            }
            if(Loops.Count==0 || Area<=0){Issues.Add("Нет замкнутого контура");return;}
            var pts=Devices.Values.ToArray();
            var edges=Outline().ToList();
            for(int i=0;i<pts.Length;i++)
            {
                for(int j=0;j<i;j++) Pair=Math.Min(Pair??double.MaxValue,pts[i].Distance(pts[j]));
                foreach(var edge in edges)
                    Wall=Math.Min(Wall??double.MaxValue,pts[i].Segment(edge.A,edge.B));
            }
            if(Radii.Count!=Actual)return;
            FindGaps();
            Coverage=Gaps.Count==0 ? "Полное" : "Неполное";
            if(Gaps.Count>0) Issues.Add("Есть непокрытые участки");
        }

        // Power diagram: inside a device's cell d²-r² is minimal for this device.
        // Its maximum over the clipped room occurs at a vertex of the intersection.
        void FindGaps()
        {
            var all=Loops.SelectMany(l=>l).ToArray();
            double left=all.Min(p=>p.X)-1,right=all.Max(p=>p.X)+1;
            double low=all.Min(p=>p.Y)-1,high=all.Max(p=>p.Y)+1;
            foreach(var p in all)
                if(Devices.All(k=>p.Distance(k.Value)>Radii[k.Key]+1e-8))Gaps.Add(p);
            if(Devices.Count==1 || Gaps.Count>0)return;
            foreach(var device in Devices)
            {
                var a=device.Value;
                var r=Radii[device.Key];
                var cell=new List<Pt>{new Pt(left,low),new Pt(right,low),new Pt(right,high),new Pt(left,high)};
                foreach(var other in Devices)
                {
                    if(device.Key==other.Key)continue;
                    double dx=other.Value.X-a.X,dy=other.Value.Y-a.Y,otherR=Radii[other.Key];
                    double bound=dx*dx+dy*dy+r*r-otherR*otherR;
                    double Side(Pt p)=>2*((p.X-a.X)*dx+(p.Y-a.Y)*dy)-bound;
                    var clipped=new List<Pt>();
                    var start=cell[cell.Count-1];
                    double u=Side(start);
                    foreach(var end in cell)
                    {
                        double v=Side(end);
                        if((u<=0)!=(v<=0))clipped.Add(Along(start,end,u/(u-v)));
                        if(v<=0)clipped.Add(end);
                        start=end;
                        u=v;
                    }
                    cell=clipped;
                    if(cell.Count==0)break;
                }
                for(int i=0;i<cell.Count;i++)
                {
                    Pt p=cell[i],q=cell[(i+1)%cell.Count];
                    if(p.Inside(Loops) && p.Distance(a)>r+1e-8){Gaps.Add(p);return;}
                    foreach(var loop in Loops)
                        for(int j=0;j<loop.Count;j++)
                            if(Cross(p,q,loop[j],loop[(j+1)%loop.Count],out Pt hit) && hit.Distance(a)>r+1e-8)
                            {Gaps.Add(hit);return;}
                }
            }
        }
        static Pt Along(Pt a,Pt b,double t)=>new Pt(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t);
        static bool Cross(Pt a,Pt b,Pt c,Pt d,out Pt hit)
        {
            hit=default;
            double x=b.X-a.X,y=b.Y-a.Y,u=d.X-c.X,v=d.Y-c.Y;
            double det=x*v-y*u;
            if(det==0)return false;
            double t=((c.X-a.X)*v-(c.Y-a.Y)*u)/det;
            double s=((c.X-a.X)*y-(c.Y-a.Y)*x)/det;
            if(t<0 || t>1 || s<0 || s>1)return false;
            hit=Along(a,b,t);
            return true;
        }
    }
}
