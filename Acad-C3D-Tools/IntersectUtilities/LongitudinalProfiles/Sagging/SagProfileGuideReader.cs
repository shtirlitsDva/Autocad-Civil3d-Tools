using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;
using R = CSharpFunctionalExtensions.Result;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;

namespace IntersectUtilities.LongitudinalProfiles.Sagging;

internal static class SagProfileGuideReader
{
    // The picked entity is the outline inside the block, not the whole profile-view block.
    internal static Result<Guide, AecError> Read(ObjectId outlineId, Matrix3d toWorld, Transaction tx)
    {
        try
        {
            var outline = (Entity)tx.GetObject(outlineId, OpenMode.ForRead);
            return ReadOutline(outline, toWorld, tx).Map(selected =>
            {
                var concentric = new List<Guide>();
                var owner = (BlockTableRecord)tx.GetObject(outline.OwnerId, OpenMode.ForRead);
                foreach (ObjectId id in owner)
                {
                    if (tx.GetObject(id, OpenMode.ForRead) is Entity sibling && sibling.Visible &&
                        sibling is Circle or Arc or Ellipse or Polyline)
                        ReadOutline(sibling, toWorld, tx).Match(
                            guide => { concentric.Add(guide); return true; },
                            _ => false);
                }
                // Other crossings in this same parent block have different centres and
                // are intentionally excluded. Clicking the inner circle still finds the outer clearance.
                return Geometry.OuterConcentric(selected, concentric);
            });
        }
        catch (Autodesk.AutoCAD.Runtime.Exception error)
        {
            return R.Failure<Guide, AecError>(new(AecError.HostCode, $"Cannot read the nested guide: {error.Message}"));
        }
    }

    internal static Result<Guide, AecError> ReadOutline(Entity outline, Matrix3d toWorld, Transaction tx)
    {
        switch (outline)
        {
            case Circle circle:
                return CircleEnvelope(circle.Center, new Vector3d(circle.Radius, 0, 0),
                    new Vector3d(0, circle.Radius, 0), circle.Normal, toWorld);
            case Arc arc:
                return CircleEnvelope(arc.Center, new Vector3d(arc.Radius, 0, 0),
                    new Vector3d(0, arc.Radius, 0), arc.Normal, toWorld);
            case Ellipse ellipse:
                return CircleEnvelope(ellipse.Center, ellipse.MajorAxis, ellipse.MinorAxis, ellipse.Normal, toWorld);
            case Polyline polyline:
                return ReadPolyline(polyline, toWorld);
            case Line line:
                return ReadRectangleLines(line, toWorld, tx);
            default:
                return Bad("Pick a circle, arc or closed rectangle outline inside the crossing block.");
        }
    }

    private static Result<Guide, AecError> CircleEnvelope(Point3d center, Vector3d axisX,
        Vector3d axisY, Vector3d normal, Matrix3d toWorld)
    {
        if (Math.Abs(normal.X) > 1e-9 || Math.Abs(normal.Y) > 1e-9)
            return Bad("The guide must lie parallel to the WCS XY plane.");
        var c = center.TransformBy(toWorld);
        var x = (center + axisX).TransformBy(toWorld) - c;
        var y = (center + axisY).TransformBy(toWorld) - c;
        if (Math.Abs(x.Z) > Geometry.Epsilon || Math.Abs(y.Z) > Geometry.Epsilon)
            return Bad("The transformed guide must lie parallel to the WCS XY plane.");
        // Largest singular value of the transformed two-axis matrix: exact
        // enclosing radius for uniform scale, nonuniform scale and nested shear.
        var xx = x.X * x.X + x.Y * x.Y;
        var yy = y.X * y.X + y.Y * y.Y;
        var xy = x.X * y.X + x.Y * y.Y;
        var radius = Math.Sqrt((xx + yy + Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy)) / 2);
        return radius > Geometry.Epsilon
            ? R.Success<Guide, AecError>(new(new(c.X, c.Y), radius))
            : Bad("The guide has no usable radius.");
    }

    private static Result<Guide, AecError> ReadPolyline(Polyline polyline, Matrix3d toWorld)
    {
        if (!polyline.Closed || polyline.NumberOfVertices < 2)
            return Bad("Pick a closed circular or rectangle outline.");
        if (Math.Abs(polyline.Normal.X) > 1e-9 || Math.Abs(polyline.Normal.Y) > 1e-9)
            return Bad("The guide must lie parallel to the WCS XY plane.");
        var points = new List<V>();
        var round = new List<Guide>();
        var hasStraight = false;
        for (var i = 0; i < polyline.NumberOfVertices; i++)
        {
            var p = polyline.GetPoint3dAt(i);
            var world = p.TransformBy(toWorld);
            if (Math.Abs(world.Z - polyline.GetPoint3dAt(0).TransformBy(toWorld).Z) > Geometry.Epsilon)
                return Bad("The transformed guide must lie parallel to the WCS XY plane.");
            points.Add(new(world.X, world.Y));
            var bulge = polyline.GetBulgeAt(i) * Math.Sign(polyline.Normal.Z);
            if (Math.Abs(bulge) <= 1e-12) { hasStraight = true; continue; }
            var end = polyline.GetPoint3dAt((i + 1) % polyline.NumberOfVertices);
            var arc = Geometry.FromBulge(new(p.X, p.Y), new(end.X, end.Y), bulge);
            round.Add(new(arc.Center, arc.Radius));
        }
        if (round.Count == 0) return Envelope(points);
        var reference = round[0];
        if (hasStraight || round.Any(c => c.Center.Distance(reference.Center) > Geometry.Epsilon ||
                Math.Abs(c.Radius - reference.Radius) > Geometry.Epsilon))
            return Bad("Use a circular guide or straight-edged closed rectangle; this outline mixes curves.");
        return CircleEnvelope(new Point3d(reference.Center.X, reference.Center.Y, polyline.Elevation),
            new(reference.Radius, 0, 0), new(0, reference.Radius, 0), Vector3d.ZAxis, toWorld);
    }

    private static Result<Guide, AecError> ReadRectangleLines(Line selected, Matrix3d toWorld, Transaction tx)
    {
        var owner = (BlockTableRecord)tx.GetObject(selected.OwnerId, OpenMode.ForRead);
        if (owner.IsLayout) return Bad("Pick a circle, arc, rectangle polyline, or a rectangle inside a block.");
        var lines = owner.Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead))
            .OfType<Line>().Where(line => line.Visible).ToList();
        var component = new List<Line> { selected };
        lines.RemoveAll(line => line.ObjectId == selected.ObjectId);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var line in lines.ToArray())
            {
                if (component.Any(other => Touches(line, other)))
                {
                    component.Add(line);
                    lines.Remove(line);
                    changed = true;
                }
            }
            if (component.Count > 4) return Bad("Pick a closed four-edge rectangle outline.");
        }
        var endpoints = component.SelectMany(line => new[] { line.StartPoint, line.EndPoint }).ToArray();
        if (component.Count != 4 || endpoints.Any(p => endpoints.Count(q => q.DistanceTo(p) <= Geometry.Epsilon) != 2))
            return Bad("Pick a closed four-edge rectangle outline.");
        var transformed = endpoints.Select(p => p.TransformBy(toWorld)).ToArray();
        if (transformed.Any(p => Math.Abs(p.Z - transformed[0].Z) > Geometry.Epsilon))
            return Bad("The rectangle must lie parallel to WCS XY.");
        return Envelope(transformed.Select(p => new V(p.X, p.Y)).ToList());
    }

    private static bool Touches(Line a, Line b) =>
        a.StartPoint.DistanceTo(b.StartPoint) <= Geometry.Epsilon ||
        a.StartPoint.DistanceTo(b.EndPoint) <= Geometry.Epsilon ||
        a.EndPoint.DistanceTo(b.StartPoint) <= Geometry.Epsilon ||
        a.EndPoint.DistanceTo(b.EndPoint) <= Geometry.Epsilon;

    private static Result<Guide, AecError> Envelope(IReadOnlyList<V> points)
    {
        var center = new V((points.Min(p => p.X) + points.Max(p => p.X)) / 2,
            (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2);
        var radius = points.Max(p => p.Distance(center));
        return radius > Geometry.Epsilon
            ? R.Success<Guide, AecError>(new(center, radius))
            : Bad("The guide has no usable size.");
    }

    private static Result<Guide, AecError> Bad(string message) =>
        R.Failure<Guide, AecError>(AecError.Value(message));
}
