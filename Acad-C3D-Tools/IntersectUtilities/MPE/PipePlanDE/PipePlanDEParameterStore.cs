using Autodesk.AutoCAD.DatabaseServices;
using CSharpFunctionalExtensions;

namespace IntersectUtilities.MPE.PipePlanDE;

internal sealed record PipePlanDEParameterEntry(
    int Dn,
    string Label,
    PipePlanDEParameters Parameters,
    bool IsOverride);

/// <summary>
/// Per-drawing overrides of the Regel-Grabenprofil parameters, per pipe system, stored in the
/// Named Objects Dictionary under the system's <see cref="PipePlanDESystem.StoreName"/>
/// ("PIPEPLANDE_PARAMS" for Isoplus, as before) — one Xrecord per DN row carrying the six
/// input Reals in storage order. Mirrors the storage pattern of <c>PipePlanRadiusStore</c>.
/// The effective value for a DN is the override when present, otherwise the system's default.
/// </summary>
internal static class PipePlanDEParameterStore
{
    public static Maybe<PipePlanDEParameters> GetEffective(Database db, PipePlanDESystem system, int dn) =>
        ReadOverride(db, system, dn).Match(
            overrideValue => Maybe.From(overrideValue),
            () => system.Row(dn).Map(row => row.Parameters));

    /// <summary>Persists every (DN, parameters) override of one system in a single transaction.</summary>
    public static void SetMany(Database db, PipePlanDESystem system, IReadOnlyCollection<(int Dn, PipePlanDEParameters Parameters)> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        using Transaction tx = db.TransactionManager.StartTransaction();
        try
        {
            DBDictionary nod = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            DBDictionary store = GetOrCreateDictionary(nod, system.StoreName, tx);

            foreach ((int dn, PipePlanDEParameters parameters) in items)
            {
                string key = MakeKey(dn);
                ResultBuffer payload = Serialize(parameters);
                if (store.Contains(key))
                {
                    Xrecord existing = (Xrecord)tx.GetObject(store.GetAt(key), OpenMode.ForWrite);
                    existing.Data = payload;
                }
                else
                {
                    Xrecord record = new() { Data = payload };
                    store.SetAt(key, record);
                    tx.AddNewlyCreatedDBObject(record, add: true);
                }
            }

            tx.Commit();
        }
        catch
        {
            tx.Abort();
            throw;
        }
    }

    /// <summary>Removes every override of one system (resetting its DNs to its defaults) in one
    /// transaction by erasing that system's overrides dictionary. Other systems keep theirs.</summary>
    public static void ResetAll(Database db, PipePlanDESystem system)
    {
        using Transaction tx = db.TransactionManager.StartTransaction();
        try
        {
            DBDictionary nod = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (nod.Contains(system.StoreName))
            {
                nod.UpgradeOpen();
                DBObject store = tx.GetObject(nod.GetAt(system.StoreName), OpenMode.ForWrite);
                nod.Remove(system.StoreName);
                store.Erase();
            }

            tx.Commit();
        }
        catch
        {
            tx.Abort();
            throw;
        }
    }

    public static IReadOnlyList<PipePlanDEParameterEntry> EnumerateAll(Database db, PipePlanDESystem system)
    {
        Dictionary<int, PipePlanDEParameters> overrides = ReadAllOverrides(db, system);
        List<PipePlanDEParameterEntry> entries = new();

        foreach (PipePlanDEStandardRow row in system.Rows)
        {
            if (overrides.TryGetValue(row.Dn, out PipePlanDEParameters? overrideValue))
            {
                entries.Add(new PipePlanDEParameterEntry(row.Dn, row.Label, overrideValue, IsOverride: true));
            }
            else
            {
                entries.Add(new PipePlanDEParameterEntry(row.Dn, row.Label, row.Parameters, IsOverride: false));
            }
        }

        return entries;
    }

    private static Maybe<PipePlanDEParameters> ReadOverride(Database db, PipePlanDESystem system, int dn)
    {
        using Transaction tx = db.TransactionManager.StartTransaction();
        try
        {
            DBDictionary nod = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!nod.Contains(system.StoreName))
            {
                tx.Commit();
                return Maybe<PipePlanDEParameters>.None;
            }

            DBDictionary store = (DBDictionary)tx.GetObject(nod.GetAt(system.StoreName), OpenMode.ForRead);
            string key = MakeKey(dn);
            if (!store.Contains(key))
            {
                tx.Commit();
                return Maybe<PipePlanDEParameters>.None;
            }

            Xrecord record = (Xrecord)tx.GetObject(store.GetAt(key), OpenMode.ForRead);
            Maybe<ResultBuffer> buffer = Maybe.From(record.Data);
            tx.Commit();

            return Deserialize(buffer);
        }
        catch
        {
            tx.Abort();
            throw;
        }
    }

    private static Dictionary<int, PipePlanDEParameters> ReadAllOverrides(Database db, PipePlanDESystem system)
    {
        Dictionary<int, PipePlanDEParameters> result = new();
        using Transaction tx = db.TransactionManager.StartTransaction();
        try
        {
            DBDictionary nod = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!nod.Contains(system.StoreName))
            {
                tx.Commit();
                return result;
            }

            DBDictionary store = (DBDictionary)tx.GetObject(nod.GetAt(system.StoreName), OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in store)
            {
                if (!int.TryParse(entry.Key, out int dn))
                {
                    continue;
                }

                Xrecord record = (Xrecord)tx.GetObject(entry.Value, OpenMode.ForRead);
                Deserialize(Maybe.From(record.Data)).Match(
                    parameters => result[dn] = parameters,
                    // A corrupt override is left out, so the row shows the system's default.
                    () => { });
            }

            tx.Commit();
            return result;
        }
        catch
        {
            tx.Abort();
            throw;
        }
    }

    private static ResultBuffer Serialize(PipePlanDEParameters parameters)
    {
        TypedValue[] values = new TypedValue[PipePlanDEParameters.InputCount];
        for (int i = 0; i < PipePlanDEParameters.InputCount; i++)
        {
            values[i] = new TypedValue((int)DxfCode.Real, parameters[i]);
        }

        return new ResultBuffer(values);
    }

    private static Maybe<PipePlanDEParameters> Deserialize(Maybe<ResultBuffer> buffer) =>
        buffer
            .Map(data => data.AsArray())
            .Where(values => values.Length == PipePlanDEParameters.InputCount
                && values.All(value => value.Value is double))
            .Map(values => new PipePlanDEParameters(values.Select(value => (double)value.Value).ToArray()))
            // Ignore corrupt/invalid overrides so callers fall back to the system's defaults
            // rather than feeding bad geometry into PDDRAW/PDTRENCH.
            .Where(candidate => candidate.TryValidate(out _));

    private static DBDictionary GetOrCreateDictionary(DBDictionary nod, string name, Transaction tx)
    {
        if (nod.Contains(name))
        {
            return (DBDictionary)tx.GetObject(nod.GetAt(name), OpenMode.ForWrite);
        }

        nod.UpgradeOpen();
        DBDictionary store = new();
        nod.SetAt(name, store);
        tx.AddNewlyCreatedDBObject(store, add: true);
        return store;
    }

    private static string MakeKey(int dn) => dn.ToString();
}
