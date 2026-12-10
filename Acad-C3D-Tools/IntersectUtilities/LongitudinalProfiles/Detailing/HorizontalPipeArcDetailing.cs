using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;

using IntersectUtilities.LongitudinalProfiles.Detailing;
using IntersectUtilities.UtilsCommon.Enums;

using static IntersectUtilities.PipeScheduleV2.PipeScheduleV2;

namespace IntersectUtilities;

public partial class Intersect
{
    private static (
        Dictionary<(ObjectId Pipe, int Segment), HorizontalPipeArcAnnotations.Annotation> SharedLabels,
        HashSet<(ObjectId Pipe, int Segment)> Suppressed) FindHorizontalPipeArcPairs(
        Alignment alignment, Polyline alignmentPolyline, IEnumerable<Curve> curves, int profileViewCount)
    {
        var sharedLabels = new Dictionary<(ObjectId Pipe, int Segment), HorizontalPipeArcAnnotations.Annotation>();
        var suppressed = new HashSet<(ObjectId Pipe, int Segment)>();
        if (profileViewCount == 0)
            return (sharedLabels, suppressed);

        var arcs = new List<HorizontalPipeArcAnnotations.Arc>();
        var sources = new List<(ObjectId Pipe, int Segment)>();

        foreach (Polyline pipe in curves.OfType<Polyline>())
        {
            var pipeType = GetPipeType(pipe);
            if (pipeType is not (PipeTypeEnum.Frem or PipeTypeEnum.Retur))
                continue;

            var system = GetPipeSystem(pipe);
            int diameter = GetPipeDN(pipe);

            for (int i = 0; i < pipe.NumberOfVertices - 1; i++)
            {
                if (pipe.GetSegmentType(i) != SegmentType.Arc)
                    continue;

                using CircularArc2d arc = pipe.GetArcSegment2dAt(i);
                Point2d midpoint = ((Curve2d)arc).GetSamplePoints(11)[5];
                double centreStation = ProjectStation(new Point3d(midpoint.X, midpoint.Y, 0));
                double firstStation = ProjectStation(pipe.GetPoint3dAt(i));
                double lastStation = ProjectStation(pipe.GetPoint3dAt(i + 1));
                // Supply and return polylines can run in opposite directions.
                bool counterclockwiseByStation = (pipe.GetBulgeAt(i) > 0) == (lastStation > firstStation);
                double radius = arc.Radius;
                bool isElastic = radius >= GetPipeMinElasticRadiusHorizontalCharacteristic(pipe);

                arcs.Add(new HorizontalPipeArcAnnotations.Arc(
                    pipeType, system, diameter, counterclockwiseByStation,
                    new HorizontalPipeArcAnnotations.Annotation(
                        BendAnnotationSpan.FromEndpoints(firstStation, lastStation, centreStation),
                        radius, isElastic)));
                sources.Add((pipe.ObjectId, i));
            }
        }

        foreach (var pair in HorizontalPipeArcAnnotations.FindPairs(arcs))
        {
            sharedLabels.Add(sources[pair.Supply], pair.Annotation);
            suppressed.Add(sources[pair.Return]);
        }

        return (sharedLabels, suppressed);

        double ProjectStation(Point3d point)
        {
            Point3d location = alignmentPolyline.GetClosestPointTo(point, false);
            double station = 0;
            double offset = 0;
            alignment.StationOffset(location.X, location.Y, ref station, ref offset);
            return station;
        }
    }

}
