using Autodesk.AutoCAD.ApplicationServices;
using IntersectUtilities.UtilsCommon.DataManager;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace IntersectUtilities;

public partial class Intersect
{
    internal static void StartP3Queue(string[] drawings, string project, string stage, string logPath)
    {
        if (drawings.Length == 0 || drawings.Distinct(StringComparer.OrdinalIgnoreCase).Count() != drawings.Length
            || drawings.Any(path => !Path.IsPathFullyQualified(path) || !File.Exists(path)))
            throw new ArgumentException("P3 requires a list of distinct, existing drawings.", nameof(drawings));
        new P3DrawingRunner(drawings, project, stage, logPath).Start();
    }

    private sealed class P3DrawingRunner(string[] drawings, string project, string stage, string logPath)
    {
        private readonly DocumentCollection manager = AcApp.DocumentManager;
        private readonly Intersect commands = new();
        private int next;
        private int failures;
        private int consecutiveFailures;

        public void Start()
        {
            Log("START", string.Empty, $"{drawings.Length} drawing(s), AutoCAD PID {Environment.ProcessId}");
            WhenIdle(OpenNext);
        }

        private void OpenNext()
        {
            if (next == drawings.Length)
            {
                Log("DONE", string.Empty, $"{failures} failed");
                return;
            }

            var path = drawings[next++];
            var fileName = Path.GetFileName(path);
            Log("OPENING", fileName);
            try
            {
                if (manager.Cast<Document>().Any(doc => SamePath(doc.Name, path)))
                {
                    Failed(fileName, "Drawing was already open. Its current in-memory state was preserved.");
                    return;
                }

                var before = File.GetLastWriteTimeUtc(path);
                var drawing = manager.Open(path, forReadOnly: false);
                if (drawing.IsReadOnly)
                {
                    Failed(fileName, "Drawing opened read-only.");
                    return;
                }
                manager.MdiActiveDocument = drawing;
                WhenIdle(() => Process(drawing, path, before));
            }
            catch (System.Exception ex)
            {
                Failed(fileName, "Open: " + ex.Message);
            }
        }

        private void Process(Document drawing, string path, DateTime before)
        {
            var fileName = Path.GetFileName(path);
            try
            {
                manager.MdiActiveDocument = drawing;
                manager.ExecuteInCommandContextAsync(_ =>
                {
                    try
                    {
                        if (manager.MdiActiveDocument != drawing || !SamePath(drawing.Name, path))
                            throw new InvalidOperationException("The active drawing changed.");

                        Log("FINALIZING", fileName);
                        AcApp.SetSystemVariable("TILEMODE", (short)1);
                        var options = new DataReferencesOptions(project, stage);
                        if (commands.finalizesheetscore(options))
                        {
                            Log("COMPLETED", fileName);
                            WhenIdle(() => Save(drawing, path, before));
                        }
                        else
                        {
                            Failed(fileName, "Civil 3D stopped finalization. See the drawing's command log.");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Failed(fileName, "Finalization: " + ex);
                    }
                    return Task.CompletedTask;
                }, null);
            }
            catch (System.Exception ex)
            {
                Failed(fileName, "Start command: " + ex.Message);
            }
        }

        private void Save(Document drawing, string path, DateTime before)
        {
            var fileName = Path.GetFileName(path);
            try
            {
                if (!SamePath(drawing.Name, path))
                    throw new InvalidOperationException("The drawing's path changed.");
                drawing.CloseAndSave(path);
                if (File.GetLastWriteTimeUtc(path) <= before)
                    throw new IOException("The drawing timestamp did not change after save.");
                Log("SAVED", fileName);
                consecutiveFailures = 0;
                WhenIdle(OpenNext);
            }
            catch (System.Exception ex)
            {
                Failed(fileName, "Save: " + ex.Message);
            }
        }

        private void Failed(string fileName, string reason)
        {
            failures++;
            consecutiveFailures++;
            Log("FAILED", fileName, reason);
            if (consecutiveFailures >= 3 && next < drawings.Length)
            {
                Log("HALTED", fileName, "Three consecutive failures. Pending drawings are available for retry.");
                return;
            }
            WhenIdle(OpenNext);
        }

        private void WhenIdle(Action action)
        {
            void RunOnIdle(object? sender, EventArgs e)
            {
                if (!manager.IsApplicationContext || !string.IsNullOrWhiteSpace(manager.MdiActiveDocument?.CommandInProgress))
                    return;
                AcApp.Idle -= RunOnIdle;
                try
                {
                    action();
                }
                catch (System.Exception ex)
                {
                    Log("HALTED", string.Empty, ex.ToString());
                }
            }

            AcApp.Idle += RunOnIdle;
        }

        private void Log(string status, string drawing, string detail = "")
        {
            var singleLine = detail.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{status}\t{drawing}\t{singleLine}{Environment.NewLine}");
        }

        private static bool SamePath(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
