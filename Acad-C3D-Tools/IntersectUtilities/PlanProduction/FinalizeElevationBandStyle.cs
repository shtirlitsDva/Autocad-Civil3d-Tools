using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices.Styles;

using CSharpFunctionalExtensions;

using Norsyn.AecPropertySets;

namespace IntersectUtilities.PlanProduction;

internal static class FinalizeElevationBandStyle
{
    private static readonly string[] CompatibleStyles =
    [
        "DOUBLE PROFILE ELEVATIONS MGO",
        "MGO BAND - FJV",
        "Elevations and Stations",
        "Elevations and Stations DE Frem",
        "Elevations and Stations DE Retur",
    ];

    internal static Result<ObjectId, AecError> Resolve(
        BandStyleCollection styles, Transaction transaction, string bandName, string templatePath)
    {
        string restoredName = bandName + " - Restored";
        return FindUsableStyle(styles, transaction, bandName)
            .Match(id => Result.Success<ObjectId, AecError>(id), Restore);

        Result<ObjectId, AecError> Restore()
        {
            string availableName = restoredName;
            for (int version = 2; styles.Contains(availableName); version++)
            {
                var existing = FindUsableStyle(styles, transaction, availableName);
                if (existing.HasValue)
                    return existing.ToResult(AecError.Drawing($"Profile band {availableName} has missing elevation labels."));
                availableName = $"{restoredName} {version}";
            }

            foreach (string seedName in CompatibleStyles)
            {
                var seed = FindUsableStyle(styles, transaction, seedName);
                if (seed.HasValue)
                    return seed.Match(id => CopyFromSeed(id, availableName), MissingSeed);
            }
            return MissingSeed();
        }

        Result<ObjectId, AecError> CopyFromSeed(ObjectId seedId, string availableName)
        {
            using var template = new Database(false, true);
            template.ReadDwgFile(templatePath, FileOpenMode.OpenForReadAndAllShare, false, null);
            template.CloseInput(true);
            using var templateTransaction = template.TransactionManager.StartTransaction();
            var templateStyles = CivilDocument.GetCivilDocument(template).Styles.BandStyles.ProfileViewProfileDataBandStyles;

            return FindUsableStyle(templateStyles, templateTransaction, bandName).Match(templateId =>
            {
                var standard = (ProfileDataBandStyle)templateTransaction.GetObject(templateId, OpenMode.ForRead);
                var seedStyle = (ProfileDataBandStyle)transaction.GetObject(seedId, OpenMode.ForWrite);
                // A local Civil 3D copy creates label definitions owned by this drawing.
                ObjectId restoredId = seedStyle.CopyAsSibling(availableName);
                var restored = (ProfileDataBandStyle)transaction.GetObject(restoredId, OpenMode.ForWrite);
                restored.TextBoxPosition = standard.TextBoxPosition;
                restored.TextBoxWidth = standard.TextBoxWidth;
                restored.BandHeight = standard.BandHeight;
                foreach (var feature in Enum.GetValues<ProfileDataDisplayStyleType>())
                    restored.GetDisplayStylePlan(feature).Visible = standard.GetDisplayStylePlan(feature).Visible;

                CopyTopColor(templateTransaction, standard.MajorIncrementLabelStyleId,
                    transaction, restored.MajorIncrementLabelStyleId);
                CopyTopColor(templateTransaction, standard.MinorIncrementLabelStyleId,
                    transaction, restored.MinorIncrementLabelStyleId);

                return FindUsableStyle(styles, transaction, availableName).ToResult(
                    AecError.Drawing($"Profile band {availableName} still has missing elevation labels."));
            }, () => Result.Failure<ObjectId, AecError>(
                AecError.Drawing($"The Civil styles template has missing elevation labels in {bandName}.")));
        }

        Result<ObjectId, AecError> MissingSeed() => Result.Failure<ObjectId, AecError>(
            AecError.Drawing($"Profile band {bandName} has missing elevation labels and the drawing has no compatible band to restore it from."));
    }

    private static Maybe<ObjectId> FindUsableStyle(BandStyleCollection styles, Transaction transaction, string name)
    {
        if (!styles.Contains(name))
            return Maybe<ObjectId>.None;

        ObjectId id = styles[name];
        var style = (ProfileDataBandStyle)transaction.GetObject(id, OpenMode.ForRead);
        return HasElevations(transaction, style.MajorIncrementLabelStyleId, id.Database) &&
            HasElevations(transaction, style.MinorIncrementLabelStyleId, id.Database)
            ? Maybe.From(id)
            : Maybe<ObjectId>.None;
    }

    private static bool HasElevations(Transaction transaction, ObjectId labelId, Database owner)
    {
        if (labelId.IsNull || !labelId.IsValid || labelId.IsErased || labelId.Database != owner)
            return false;

        var contents = ReadTextComponents(transaction, labelId)
            .Where(component => component.General.Visible.Value)
            .Select(component => component.Text.Contents.Value)
            .ToArray();
        return contents.Any(text => text.Contains("Profile1 Elevation(")) &&
            contents.Any(text => text.Contains("Profile2 Elevation("));
    }

    private static IEnumerable<LabelStyleTextComponent> ReadTextComponents(Transaction transaction, ObjectId labelId)
    {
        var label = (LabelStyle)transaction.GetObject(labelId, OpenMode.ForRead);
        return label.GetComponents(LabelStyleComponentType.Text).Cast<ObjectId>()
            .Select(id => (LabelStyleTextComponent)transaction.GetObject(id, OpenMode.ForRead));
    }

    private static void CopyTopColor(Transaction sourceTransaction, ObjectId sourceLabel,
        Transaction targetTransaction, ObjectId targetLabel)
    {
        var source = ReadTextComponents(sourceTransaction, sourceLabel)
            .First(component => component.Text.Contents.Value.Contains("Profile2 Elevation("));
        var target = ReadTextComponents(targetTransaction, targetLabel)
            .First(component => component.Text.Contents.Value.Contains("Profile2 Elevation("));
        target.UpgradeOpen();
        target.Text.Color.Value = source.Text.Color.Value;
    }
}
