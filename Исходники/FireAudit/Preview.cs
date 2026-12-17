using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FireAudit
{
    internal static class Preview
    {
        static Brush EmptyRoom()
        {
            var tile=new DrawingGroup();
            using(var g=tile.Open())
            {
                g.DrawRectangle(Brushes.FloralWhite,null,new Rect(0,0,10,10));
                g.DrawLine(new Pen(Brushes.BurlyWood,1.5),new Point(0,10),new Point(10,0));
            }
            return new DrawingBrush(tile){ViewportUnits=BrushMappingMode.Absolute,
                Viewport=new Rect(0,0,10,10),TileMode=TileMode.Tile};
        }
        public static void Draw(Canvas plan,TextBlock caption,TextBlock legend,Row r)
        {
            plan.Children.Clear();
            caption.Text="";
            legend.Text="";
            if(r==null)return;
            caption.Text=r.IsDevice ? r.ExtraFamily : r.Name+"  ·  № "+r.Number+"\n"+r.Area.ToString("0.##")+" м²  ·  "+r.Coverage;
            legend.Text=r.IsDevice ? r.Status : r.Actual==0
                ? "Нет извещателей выбранных семейств в пределах проверки."
                : r.Coverage=="Не проверено" ? r.Status
                : "Извещателей — "+r.Actual+"\nГолубой — покрытие"+(r.Coverage=="Неполное"?"\nКрасный — вне покрытия":"");
            if(plan.ActualWidth<30 || plan.ActualHeight<30)return;
            var pts=r.Loops.SelectMany(l=>l).Concat(r.Devices.Values).ToList();
            if(pts.Count==0)return;
            double x=pts.Min(p=>p.X),y=pts.Min(p=>p.Y),w=pts.Max(p=>p.X)-x,h=pts.Max(p=>p.Y)-y;
            double scale=Math.Min((plan.ActualWidth-24)/Math.Max(w,1),(plan.ActualHeight-24)/Math.Max(h,1));
            Point At(Pt p)=>new Point(plan.ActualWidth/2+(p.X-x-w/2)*scale,plan.ActualHeight/2-(p.Y-y-h/2)*scale);
            var room=new PathGeometry{FillRule=FillRule.EvenOdd};
            foreach(var loop in r.Loops.Where(l=>l.Count>2))
                room.Figures.Add(new PathFigure(At(loop[0]),new[]{new PolyLineSegment(loop.Skip(1).Select(At),true)},true));
            Brush background=r.Actual==0 ? EmptyRoom() : r.Coverage=="Неполное" ? Brushes.LightCoral : Brushes.WhiteSmoke;
            plan.Children.Add(new Path{Data=room,Fill=background});
            var covered=new Canvas{Width=plan.ActualWidth,Height=plan.ActualHeight,Clip=room};
            plan.Children.Add(covered);
            foreach(var item in r.Radii)
            {
                var c=At(r.Devices[item.Key]);
                var radius=Math.Min(5000,scale*item.Value);
                covered.Children.Add(new Path{Data=new EllipseGeometry(c,radius,radius),Fill=Brushes.LightBlue});
            }
            foreach(var item in r.Radii)
            {
                double radius=Math.Min(5000,scale*item.Value);
                covered.Children.Add(new Path{Data=new EllipseGeometry(At(r.Devices[item.Key]),radius,radius),
                    Stroke=Brushes.SteelBlue,StrokeThickness=1});
            }
            if(r.Seams.Count==0)plan.Children.Add(new Path{Data=room,Stroke=Brushes.SlateGray,StrokeThickness=1.6});
            else
            {
                GeometryGroup Lines(System.Collections.Generic.IEnumerable<Edge> edges)
                {
                    var lines=new GeometryGroup();
                    foreach(var edge in edges)lines.Children.Add(new LineGeometry(At(edge.A),At(edge.B)));
                    return lines;
                }
                plan.Children.Add(new Path{Data=Lines(r.Outline()),Stroke=Brushes.SlateGray,StrokeThickness=1.6});
                plan.Children.Add(new Path{Data=Lines(r.Seams),Stroke=Brushes.DarkSlateGray,StrokeThickness=1.3,
                    StrokeDashArray=new DoubleCollection{4,3}});
                legend.Text+="\nПунктир — разделение помещений";
            }
            foreach(var p in r.Gaps.Take(3000))
                plan.Children.Add(new Path{Data=new EllipseGeometry(At(p),2,2),Fill=Brushes.Crimson});
            foreach(var device in r.Devices)
            {
                var dot=new Path{Data=new EllipseGeometry(At(device.Value),5,5),Fill=Brushes.RoyalBlue,Stroke=Brushes.White};
                if(r.Families.TryGetValue(device.Key,out string name))
                    dot.ToolTip=name+" · ID "+device.Key+(r.Radii.TryGetValue(device.Key,out double radius)?" · "+radius+" м":" · нет радиуса");
                plan.Children.Add(dot);
            }
        }
    }
}
