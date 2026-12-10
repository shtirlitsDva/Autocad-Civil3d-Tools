using Autodesk.AutoCAD.DatabaseServices;
using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;

namespace IntersectUtilities.MPE.PipePlanDE;

/// <summary>
/// The pipe system of a PDDRAW run, kept as its own Xrecord "pipeGeometrySystemDE" (one Text
/// value, the system's name) in the extension dictionary of each of the run's three polylines.
/// The V1/V2 record of <see cref="PipePlanDEMetadata"/> beside it stays exactly as it was, so a
/// run drawn before systems existed has no such Xrecord and is Isoplus.
/// </summary>
internal static class PipePlanDERunSystem
{
    private const string SystemKey = "pipeGeometrySystemDE";

    public static void Write(Polyline polyline, PipePlanDESystem system, Transaction transaction)
    {
        if (polyline.ExtensionDictionary == ObjectId.Null)
        {
            polyline.CreateExtensionDictionary();
        }

        DBDictionary dict = (DBDictionary)transaction.GetObject(polyline.ExtensionDictionary, OpenMode.ForWrite);
        ResultBuffer payload = new(new TypedValue((int)DxfCode.Text, system.Name));

        if (dict.Contains(SystemKey))
        {
            Xrecord existing = (Xrecord)transaction.GetObject(dict.GetAt(SystemKey), OpenMode.ForWrite);
            existing.Data = payload;
        }
        else
        {
            Xrecord record = new() { Data = payload };
            dict.SetAt(SystemKey, record);
            transaction.AddNewlyCreatedDBObject(record, add: true);
        }
    }

    /// <summary>The run's system: Isoplus when the polyline carries none; a failure when it
    /// carries a name no system has.</summary>
    public static Result<PipePlanDESystem, AecError> Read(Polyline polyline, Transaction transaction)
    {
        if (polyline.ExtensionDictionary == ObjectId.Null)
        {
            return Result.Success<PipePlanDESystem, AecError>(PipePlanDESystem.Isoplus);
        }

        DBDictionary dict = (DBDictionary)transaction.GetObject(polyline.ExtensionDictionary, OpenMode.ForRead);
        if (!dict.Contains(SystemKey))
        {
            return Result.Success<PipePlanDESystem, AecError>(PipePlanDESystem.Isoplus);
        }

        Xrecord record = (Xrecord)transaction.GetObject(dict.GetAt(SystemKey), OpenMode.ForRead);
        Maybe<string> name = Maybe.From(record.Data)
            .Map(data => data.AsArray())
            .Where(values => values.Length == 1 && values[0].TypeCode == (short)DxfCode.Text)
            .Map(values => (string)values[0].Value);
        string shown = name.Match(text => text, () => string.Empty);

        return name
            .Bind(PipePlanDESystem.FromName)
            .ToResult(AecError.Drawing($"Ukendt rørsystem '{shown}'."));
    }
}
