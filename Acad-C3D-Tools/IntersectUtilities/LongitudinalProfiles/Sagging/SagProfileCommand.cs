using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using R = CSharpFunctionalExtensions.Result;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;

namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>SAGPROFILE</command>
        /// <summary>Inserts tangent sag and fillet arcs below selected nested crossing guides.</summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("SAGPROFILE", CommandFlags.Modal)]
        public void SagProfile() => LongitudinalProfiles.Sagging.SagProfileCommand.Run();
    }
}

namespace IntersectUtilities.LongitudinalProfiles.Sagging
{
    internal static class SagProfileCommand
    {
        private static Maybe<double> sessionRadius = Maybe<double>.None;
        internal static void Reset() => sessionRadius = Maybe<double>.None;
        internal sealed record Applied(Vertex[] Before, SagPlan Plan);

        internal static void Run()
        {
            var document = AcApplication.DocumentManager.MdiActiveDocument;
            var editor = document.Editor;
            var database = document.Database;
            var completed = 0;
            var history = new Stack<Vertex[]>();
            try
            {
                var radiusOptions = new PromptDoubleOptions("\nSag and fillet radius")
                    { AllowNegative = false, AllowZero = false, AllowNone = false };
                sessionRadius.Match(
                    value => { radiusOptions.DefaultValue = value; radiusOptions.UseDefaultValue = true; return true; },
                    () => false);
                var radiusResult = editor.GetDouble(radiusOptions);
                if (radiusResult.Status != PromptStatus.OK) return;
                var radius = radiusResult.Value;
                if (!double.IsFinite(radius) || radius <= Geometry.Epsilon)
                {
                    editor.WriteMessage("\nEnter a positive radius greater than 0.0000001.");
                    return;
                }
                sessionRadius = Maybe.From(radius);
                var profileOptions = new PromptEntityOptions("\nSelect the 2D profile polyline: ")
                    { AllowNone = true, AllowObjectOnLockedLayer = false };
                profileOptions.SetRejectMessage("\nSelect a lightweight 2D polyline.");
                profileOptions.AddAllowedClass(typeof(Polyline), true);
                var profilePick = editor.GetEntity(profileOptions);
                if (profilePick.Status != PromptStatus.OK) return;
                var profileId = profilePick.ObjectId;
                using (var tx = database.TransactionManager.StartTransaction())
                {
                    var profile = (Polyline)tx.GetObject(profileId, OpenMode.ForRead);
                    var valid = Read(profile).Bind(vertices =>
                        Geometry.Validate(vertices[0].Point.X > vertices[^1].Point.X
                            ? Geometry.Reverse(vertices) : vertices).Map(() => true))
                        .Match(_ => true, error => { editor.WriteMessage($"\n{error.Message}"); return false; });
                    if (!valid) return;
                }

                var guideOptions = new PromptNestedEntityOptions("\nSelect crossing guide outline <finish>: ")
                    { AllowNone = true };
                guideOptions.Keywords.Add("Undo");
                editor.WriteMessage("\nPick guide outlines inside blocks. U undoes the last crossing; Enter/Esc finishes.");
                while (true)
                {
                    var pick = editor.GetNestedEntity(guideOptions);
                    if (pick.Status == PromptStatus.Keyword)
                    {
                        if (history.Count == 0) editor.WriteMessage("\nThere is no crossing to undo.");
                        else Restore(database, profileId, history.Peek()).Match(
                            () =>
                            {
                                history.Pop(); completed--; Refresh(document).Match(() => true, error => { editor.WriteMessage($"\nDisplay refresh failed: {error.Message}"); return false; });
                                editor.WriteMessage("\nLast crossing undone."); return true;
                            },
                            error => { editor.WriteMessage($"\nCannot undo: {error.Message}"); return false; });
                        continue;
                    }
                    if (pick.Status != PromptStatus.OK) break;
                    ApplyCrossing(database, profileId, pick.ObjectId, pick.Transform, pick.GetContainers(), radius).Match(
                        applied =>
                        {
                            history.Push(applied.Before); completed++; Refresh(document).Match(() => true, error => { editor.WriteMessage($"\nDisplay refresh failed: {error.Message}"); return false; });
                            editor.WriteMessage($"\nCrossing inserted. Grade {applied.Plan.GradeRadians * 180 / Math.PI:0.###} deg; radius {radius:0.###}.");
                            return true;
                        },
                        error => { editor.WriteMessage($"\nSkipped: {error.Message}"); return false; });


                }
            }
            catch (System.Exception error)
            {
                // Last-resort command boundary; expected fit and CAD failures are typed results.
                editor.WriteMessage($"\nSAGPROFILE stopped: {error.Message}");
            }
            finally
            {
                if (completed > 0) editor.WriteMessage($"\nFinished. Kept {completed} crossing(s) in the same polyline.");
            }
        }

        internal static Result<Applied, AecError> ApplyCrossing(Database database, ObjectId profileId,
            ObjectId outlineId, Matrix3d transform, ObjectId[] containers, double radius)
        {
            try
            {
                using var tx = database.TransactionManager.StartTransaction();
                var profile = (Polyline)tx.GetObject(profileId, OpenMode.ForRead);
                var outerId = containers.Length > 0 ? containers[^1] : outlineId;
                var outer = (Entity)tx.GetObject(outerId, OpenMode.ForRead);
                if (profileId == outlineId)
                    return R.Failure<Applied, AecError>(AecError.Value("Select the crossing guide outline."));
                if (profile.OwnerId != outer.OwnerId)
                    return R.Failure<Applied, AecError>(AecError.Value("The guide and profile must be in the same drawing space."));
                return Read(profile).Bind(before =>
                    SagProfileGuideReader.Read(outlineId, transform, tx).Bind(guide =>
                        Geometry.Build(before, guide, radius).Bind(plan =>
                            Write(profile, plan.Vertices).Map(() =>
                            {
                                database.TransactionManager.QueueForGraphicsFlush();
                                tx.Commit();
                                return new Applied(before, plan);
                            }))));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return R.Failure<Applied, AecError>(new(AecError.HostCode, $"Cannot update the profile: {error.Message}"));
            }
        }

        internal static Result<Vertex[], AecError> Read(Polyline profile)
        {
            try
            {
                if (profile.Closed || profile.NumberOfVertices < 2)
                    return R.Failure<Vertex[], AecError>(AecError.Value("Select an open profile with at least two vertices."));
                if ((profile.Normal - Vector3d.ZAxis).Length > 1e-9)
                    return R.Failure<Vertex[], AecError>(AecError.Value("The profile must be in WCS XY with a +Z normal."));
                var vertices = new Vertex[profile.NumberOfVertices];
                for (var i = 0; i < vertices.Length; i++)
                {
                    var p = profile.GetPoint2dAt(i);
                    vertices[i] = new(new(p.X, p.Y), profile.GetBulgeAt(i),
                        profile.GetStartWidthAt(i), profile.GetEndWidthAt(i));
                }
                return R.Success<Vertex[], AecError>(vertices);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return R.Failure<Vertex[], AecError>(new(AecError.HostCode, $"Cannot read the profile: {error.Message}"));
            }
        }

        internal static UnitResult<AecError> Write(Polyline profile, IReadOnlyList<Vertex> vertices)
        {
            try
            {
                if (!profile.IsWriteEnabled) profile.UpgradeOpen();
                var common = Math.Min(profile.NumberOfVertices, vertices.Count);
                for (var i = 0; i < common; i++)
                {
                    var v = vertices[i];
                    profile.SetPointAt(i, new Point2d(v.Point.X, v.Point.Y));
                    profile.SetBulgeAt(i, v.Bulge);
                    profile.SetStartWidthAt(i, v.StartWidth);
                    profile.SetEndWidthAt(i, v.EndWidth);
                }
                while (profile.NumberOfVertices > vertices.Count)
                    profile.RemoveVertexAt(profile.NumberOfVertices - 1);
                for (var i = common; i < vertices.Count; i++)
                {
                    var v = vertices[i];
                    profile.AddVertexAt(i, new Point2d(v.Point.X, v.Point.Y),
                        v.Bulge, v.StartWidth, v.EndWidth);
                }
                profile.RecordGraphicsModified(true);
                return UnitResult.Success<AecError>();
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return UnitResult.Failure(new AecError(AecError.HostCode, $"Cannot write the profile: {error.Message}"));
            }
        }

        // Refresh queued changes to the edited polyline without regenerating every Civil object.
        internal static UnitResult<AecError> Refresh(Document document)
        {
            try
            {
                document.TransactionManager.FlushGraphics();
                document.Editor.UpdateScreen();
                return UnitResult.Success<AecError>();
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return UnitResult.Failure(new AecError(AecError.HostCode, error.Message));
            }
        }
        private static UnitResult<AecError> Restore(Database database, ObjectId id, Vertex[] vertices)
        {
            try
            {
                using var tx = database.TransactionManager.StartTransaction();
                var profile = (Polyline)tx.GetObject(id, OpenMode.ForRead);
                return Write(profile, vertices).Bind(() => { database.TransactionManager.QueueForGraphicsFlush(); tx.Commit(); return UnitResult.Success<AecError>(); });
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return UnitResult.Failure(new AecError(AecError.HostCode, $"Cannot restore the profile: {error.Message}"));
            }
        }
    }
}
