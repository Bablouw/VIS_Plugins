using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Point = System.Windows.Point;
using Transform = Autodesk.Revit.DB.Transform;
using WpfLineSegment = System.Windows.Media.LineSegment;

namespace ZkpsPlugin
{
    internal sealed class GeometryResult
    {
        public IList<IList<XYZ>> Loops { get; set; }
        public XYZ TagPoint { get; set; }
    }

    internal static class GeometryService
    {
        private const double MillimetersPerFoot = 304.8;

        public static GeometryResult Build(View view, RevitLinkInstance link, IEnumerable<ElementId> roomIds,
            double offsetMillimeters, bool outward, double minimumSegmentMillimeters)
        {
            if (view == null || link == null)
                throw new ArgumentNullException();

            Document linkedDocument = link.GetLinkDocument();
            if (linkedDocument == null)
                throw new InvalidOperationException("Выбранная связь не загружена.");

            Transform transform = link.GetTotalTransform();
            var options = new SpatialElementBoundaryOptions
            {
                SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish
            };

            Geometry combined = null;
            var boundaryUses = new Dictionary<long, List<BoundaryUse>>();
            var boundaryElementIds = new Dictionary<long, ElementId>();
            foreach (ElementId roomId in roomIds.Distinct(new ElementIdComparer()))
            {
                var room = linkedDocument.GetElement(roomId) as Room;
                if (room == null || room.Area <= 0)
                    continue;

                IList<IList<BoundarySegment>> boundaries = room.GetBoundarySegments(options);
                CollectBoundaryUses(room.Id, boundaries, boundaryUses, boundaryElementIds);
                Geometry roomGeometry = CreateRoomGeometry(view, transform, boundaries);
                if (roomGeometry == null)
                    continue;
                combined = combined == null
                    ? roomGeometry
                    : Geometry.Combine(combined, roomGeometry, GeometryCombineMode.Union, null);
            }

            if (combined == null || combined.Bounds.IsEmpty)
                throw new InvalidOperationException("У выбранных помещений не удалось получить замкнутые границы.");

            foreach (KeyValuePair<long, List<BoundaryUse>> entry in boundaryUses)
            {
                if (entry.Value.Select(x => x.RoomId).Distinct().Count() < 2)
                    continue;
                if (!(linkedDocument.GetElement(boundaryElementIds[entry.Key]) is Wall wall) || wall.Width <= 1e-7)
                    continue;

                IList<Curve> oppositeFaces = FindOppositeFaceCurves(view, transform, entry.Value, wall.Width);
                if (oppositeFaces.Count == 0)
                    continue;
                Geometry bridge = CreateBridgeGeometry(view, transform, oppositeFaces, wall.Width * 1.05);
                if (bridge != null && !bridge.Bounds.IsEmpty)
                    combined = Geometry.Combine(combined, bridge, GeometryCombineMode.Union, null);
            }

            double offset = Math.Max(0, offsetMillimeters) / MillimetersPerFoot;
            if (offset > 1e-7)
            {
                var pen = new Pen(Brushes.Black, offset * 2)
                {
                    LineJoin = PenLineJoin.Miter,
                    MiterLimit = 10
                };
                PathGeometry widened = combined.GetWidenedPathGeometry(pen, 0.0005, ToleranceType.Absolute);
                combined = Geometry.Combine(combined, widened,
                    outward ? GeometryCombineMode.Union : GeometryCombineMode.Exclude, null);
            }

            PathGeometry flattened = combined.GetFlattenedPathGeometry(0.0005, ToleranceType.Absolute);
            double minimum = Math.Max(0, minimumSegmentMillimeters) / MillimetersPerFoot;
            var loops2d = new List<List<Point>>();
            foreach (PathFigure figure in flattened.Figures)
            {
                List<Point> points = ReadFigurePoints(figure);
                points = Simplify(points, minimum);
                if (points.Count >= 3 && Math.Abs(SignedArea(points)) > 1e-8)
                    loops2d.Add(points);
            }

            if (loops2d.Count == 0)
                throw new InvalidOperationException("После применения отступа и минимальной длины контур исчез.");

            List<Point> largestLoop = loops2d.OrderByDescending(x => Math.Abs(SignedArea(x))).First();
            double outerOrientation = Math.Sign(SignedArea(largestLoop));
            loops2d = loops2d.Where(x => Math.Sign(SignedArea(x)) == outerOrientation).ToList();

            var loops = loops2d
                .Select(points => (IList<XYZ>)points.Select(p => FromViewPoint(view, p)).ToList())
                .ToList();
            List<Point> outer = loops2d.OrderByDescending(x => Math.Abs(SignedArea(x))).First();
            Point tagPoint = FindSafeTopLeftPoint(combined, outer);

            return new GeometryResult
            {
                Loops = loops,
                TagPoint = FromViewPoint(view, tagPoint)
            };
        }

        private static void CollectBoundaryUses(ElementId roomId, IList<IList<BoundarySegment>> boundaries,
            IDictionary<long, List<BoundaryUse>> uses, IDictionary<long, ElementId> elementIds)
        {
            if (boundaries == null)
                return;

            long roomKey = RevitId.Value(roomId);
            foreach (BoundarySegment segment in boundaries.SelectMany(x => x))
            {
                ElementId elementId = segment.ElementId;
                long key = RevitId.Value(elementId);
                if (key < 0)
                    continue;
                if (!uses.TryGetValue(key, out List<BoundaryUse> list))
                {
                    list = new List<BoundaryUse>();
                    uses.Add(key, list);
                    elementIds.Add(key, elementId);
                }
                list.Add(new BoundaryUse { RoomId = roomKey, Curve = segment.GetCurve() });
            }
        }

        private static Geometry CreateBridgeGeometry(View view, Transform transform, IEnumerable<Curve> curves, double width)
        {
            Geometry combined = null;
            var pen = new Pen(Brushes.Black, width)
            {
                LineJoin = PenLineJoin.Miter,
                StartLineCap = PenLineCap.Flat,
                EndLineCap = PenLineCap.Flat,
                MiterLimit = 10
            };

            foreach (Curve curve in curves)
            {
                List<Point> points = curve.Tessellate()
                    .Select(x => ToViewPoint(view, transform.OfPoint(x)))
                    .ToList();
                if (points.Count < 2)
                    continue;
                var path = new PathGeometry();
                var figure = new PathFigure { StartPoint = points[0], IsClosed = false, IsFilled = false };
                figure.Segments.Add(new PolyLineSegment(points.Skip(1), true));
                path.Figures.Add(figure);
                PathGeometry widened = path.GetWidenedPathGeometry(pen, 0.0005, ToleranceType.Absolute);
                combined = combined == null
                    ? widened
                    : Geometry.Combine(combined, widened, GeometryCombineMode.Union, null);
            }
            return combined;
        }

        private static IList<Curve> FindOppositeFaceCurves(View view, Transform transform,
            IList<BoundaryUse> uses, double wallWidth)
        {
            var result = new List<Curve>();
            for (int i = 0; i < uses.Count; i++)
            {
                for (int j = i + 1; j < uses.Count; j++)
                {
                    if (uses[i].RoomId == uses[j].RoomId ||
                        !AreOppositeFaces(view, transform, uses[i].Curve, uses[j].Curve, wallWidth))
                        continue;
                    if (!result.Contains(uses[i].Curve))
                        result.Add(uses[i].Curve);
                    if (!result.Contains(uses[j].Curve))
                        result.Add(uses[j].Curve);
                }
            }
            return result;
        }

        private static bool AreOppositeFaces(View view, Transform transform, Curve first, Curve second, double wallWidth)
        {
            List<Point> a = first.Tessellate().Select(x => ToViewPoint(view, transform.OfPoint(x))).ToList();
            List<Point> b = second.Tessellate().Select(x => ToViewPoint(view, transform.OfPoint(x))).ToList();
            if (a.Count < 2 || b.Count < 2)
                return false;

            Vector directionA = a[a.Count - 1] - a[0];
            Vector directionB = b[b.Count - 1] - b[0];
            if (directionA.Length < 1e-7 || directionB.Length < 1e-7)
                return false;
            directionA.Normalize();
            directionB.Normalize();
            if (Math.Abs(Vector.Multiply(directionA, directionB)) < 0.98)
                return false;

            Point middleA = new Point((a[0].X + a[a.Count - 1].X) * 0.5, (a[0].Y + a[a.Count - 1].Y) * 0.5);
            Point middleB = new Point((b[0].X + b[b.Count - 1].X) * 0.5, (b[0].Y + b[b.Count - 1].Y) * 0.5);
            Vector normal = new Vector(-directionA.Y, directionA.X);
            double perpendicularDistance = Math.Abs(Vector.Multiply(middleB - middleA, normal));
            if (perpendicularDistance < wallWidth * 0.25 || perpendicularDistance > wallWidth * 1.75)
                return false;

            double a0 = Vector.Multiply((Vector)a[0], directionA);
            double a1 = Vector.Multiply((Vector)a[a.Count - 1], directionA);
            double b0 = Vector.Multiply((Vector)b[0], directionA);
            double b1 = Vector.Multiply((Vector)b[b.Count - 1], directionA);
            double overlap = Math.Min(Math.Max(a0, a1), Math.Max(b0, b1)) -
                             Math.Max(Math.Min(a0, a1), Math.Min(b0, b1));
            double shorterLength = Math.Min((a[a.Count - 1] - a[0]).Length, (b[b.Count - 1] - b[0]).Length);
            return overlap > Math.Max(wallWidth, shorterLength * 0.15);
        }

        private static Geometry CreateRoomGeometry(View view, Transform transform, IList<IList<BoundarySegment>> boundaries)
        {
            if (boundaries == null || boundaries.Count == 0)
                return null;

            var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
            foreach (IList<BoundarySegment> boundary in boundaries)
            {
                var points = new List<Point>();
                foreach (BoundarySegment segment in boundary)
                {
                    IList<XYZ> tessellated = segment.GetCurve().Tessellate();
                    for (int i = 0; i < tessellated.Count - 1; i++)
                    {
                        XYZ hostPoint = transform.OfPoint(tessellated[i]);
                        Point point = ToViewPoint(view, hostPoint);
                        if (points.Count == 0 || Distance(points[points.Count - 1], point) > 1e-7)
                            points.Add(point);
                    }
                }

                if (points.Count < 3)
                    continue;
                var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
                figure.Segments.Add(new PolyLineSegment(points.Skip(1), true));
                geometry.Figures.Add(figure);
            }
            return geometry.Figures.Count == 0 ? null : geometry;
        }

        private static List<Point> ReadFigurePoints(PathFigure figure)
        {
            var points = new List<Point> { figure.StartPoint };
            foreach (PathSegment segment in figure.Segments)
            {
                if (segment is WpfLineSegment line)
                    points.Add(line.Point);
                else if (segment is PolyLineSegment polyline)
                    points.AddRange(polyline.Points);
            }
            if (points.Count > 1 && Distance(points[0], points[points.Count - 1]) < 1e-7)
                points.RemoveAt(points.Count - 1);
            return points;
        }

        private static List<Point> Simplify(List<Point> source, double minimum)
        {
            if (source.Count < 3)
                return source;

            var points = new List<Point>();
            foreach (Point point in source)
            {
                if (points.Count == 0 || Distance(points[points.Count - 1], point) > 1e-7)
                    points.Add(point);
            }
            if (points.Count > 3 && Distance(points[points.Count - 1], points[0]) < 1e-7)
                points.RemoveAt(points.Count - 1);

            bool changed = true;
            while (changed && points.Count > 3)
            {
                changed = false;
                for (int i = 0; i < points.Count; i++)
                {
                    Point previous = points[(i - 1 + points.Count) % points.Count];
                    Point current = points[i];
                    Point next = points[(i + 1) % points.Count];
                    Vector a = current - previous;
                    Vector b = next - current;
                    double cross = Math.Abs(a.X * b.Y - a.Y * b.X);
                    double scale = Math.Max(1e-9, a.Length * b.Length);
                    double sine = cross / scale;
                    bool sameDirection = a.X * b.X + a.Y * b.Y > 0;
                    bool nearlyStraightShortSegment = minimum > 1e-7 &&
                                                      (a.Length < minimum || b.Length < minimum) &&
                                                      sameDirection && sine < 0.0872;
                    if (sine < 1e-6 || nearlyStraightShortSegment)
                    {
                        points.RemoveAt(i);
                        changed = true;
                        break;
                    }
                }
            }
            return points;
        }

        private static Point FindSafeTopLeftPoint(Geometry geometry, IList<Point> outer)
        {
            double minX = outer.Min(p => p.X);
            double maxX = outer.Max(p => p.X);
            double minY = outer.Min(p => p.Y);
            double maxY = outer.Max(p => p.Y);
            double inset = 200.0 / MillimetersPerFoot;
            double step = 50.0 / MillimetersPerFoot;
            var pen = new Pen(Brushes.Black, inset * 2) { LineJoin = PenLineJoin.Miter };
            Geometry boundaryBand = geometry.GetWidenedPathGeometry(pen, 0.0005, ToleranceType.Absolute);
            Geometry safeArea = Geometry.Combine(geometry, boundaryBand, GeometryCombineMode.Exclude, null);

            Point found = FindFirstContained(safeArea, minX, maxX, minY, maxY, step);
            if (!double.IsNaN(found.X))
                return found;

            found = FindFirstContained(geometry, minX, maxX, minY, maxY, step);
            if (!double.IsNaN(found.X))
                return found;

            Point corner = new Point(minX, maxY);
            return outer.OrderBy(p => Distance(p, corner)).First();
        }

        private static Point FindFirstContained(Geometry geometry, double minX, double maxX, double minY, double maxY, double step)
        {
            for (double y = maxY; y >= minY; y -= step)
            {
                for (double x = minX; x <= maxX; x += step)
                {
                    var point = new Point(x, y);
                    if (geometry.FillContains(point, 0.0005, ToleranceType.Absolute))
                        return point;
                }
            }
            return new Point(double.NaN, double.NaN);
        }

        private static double SignedArea(IList<Point> points)
        {
            double area = 0;
            for (int i = 0; i < points.Count; i++)
            {
                Point a = points[i];
                Point b = points[(i + 1) % points.Count];
                area += a.X * b.Y - b.X * a.Y;
            }
            return area * 0.5;
        }

        private static Point ToViewPoint(View view, XYZ point)
        {
            XYZ delta = point - view.Origin;
            return new Point(delta.DotProduct(view.RightDirection), delta.DotProduct(view.UpDirection));
        }

        private static XYZ FromViewPoint(View view, Point point) => view.Origin + view.RightDirection * point.X + view.UpDirection * point.Y;
        private static double Distance(Point a, Point b) => (a - b).Length;

        private sealed class ElementIdComparer : IEqualityComparer<ElementId>
        {
            public bool Equals(ElementId x, ElementId y) => RevitId.Value(x) == RevitId.Value(y);
            public int GetHashCode(ElementId obj) => RevitId.Value(obj).GetHashCode();
        }

        private sealed class BoundaryUse
        {
            public long RoomId { get; set; }
            public Curve Curve { get; set; }
        }
    }
}
